using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Auditing;
using MTL.Domain.Catalog;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    private async Task<string?> AppendRepairProductsAsync(
        SalesInvoice invoice, CreateSalesInvoiceRequest request, CancellationToken cancellationToken)
    {
        // The cart sends the complete product list. Never replay an existing stock issue.
        var existing = invoice.Lines.Where(x => x.Sku != "DICH-VU-SUA-CHUA").ToDictionary(x => x.Id);
        var additions = new List<CreateSalesInvoiceLineRequest>();
        foreach (var input in request.Lines)
        {
            if (input.LineId is not Guid id)
            {
                additions.Add(input);
                continue;
            }

            if (!existing.Remove(id, out var old) || old.ProductId != input.ProductId ||
                old.Quantity != input.Quantity || old.UnitPrice != input.UnitPrice ||
                old.DiscountAmount != input.DiscountAmount ||
                (Clean(input.WarrantyPeriod) is string warranty && warranty != Clean(old.WarrantyPeriod)))
                return "Không thể thay đổi dòng sản phẩm đã lưu. Vui lòng tải lại phiếu.";
        }
        if (existing.Count != 0)
            return "Không thể xóa sản phẩm đã lưu trên phiếu sửa chữa.";
        if (additions.Count == 0) return null;

        if (invoice.Type != SalesInvoiceType.Repair || invoice.DeliveredAtUtc.HasValue ||
            invoice.RevenueRecognizedAtUtc.HasValue ||
            invoice.Repairs.All(x => x.Status is RepairStatus.Delivered or RepairStatus.Returned
                or RepairStatus.Cancelled or RepairStatus.Stopped))
            return "Phiếu đã kết thúc, không thể thêm sản phẩm.";

        if (additions.Any(x => (!x.ProductId.HasValue && (!request.IntakeEdit || string.IsNullOrWhiteSpace(x.ProductName))) || x.Quantity <= 0 || x.UnitPrice < 0 ||
            x.DiscountAmount < 0 || x.DiscountAmount > x.Quantity * x.UnitPrice))
            return "Kiểm tra sản phẩm, số lượng, đơn giá và giảm giá.";

        var products = new Dictionary<Guid, Product>();
        // Lock in a stable order and validate the combined demand across separate cart rows.
        foreach (var group in additions.Where(x => x.ProductId.HasValue).GroupBy(x => x.ProductId!.Value).OrderBy(x => x.Key))
        {
            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {group.Key} FOR UPDATE")
                .SingleOrDefaultAsync(x => x.CompanyId == invoice.CompanyId, cancellationToken);
            if (product is null || product.Status != ProductStatus.Active || product.Sku == "DICH-VU-SUA-CHUA")
                return "Sản phẩm không tồn tại hoặc không còn kinh doanh.";
            products.Add(product.Id, product);

            if (!product.TrackInventory) continue;

            var reserved = await db.SalesInventoryReservations
                .Where(x => x.ProductId == product.Id && x.Status == SalesReservationStatus.Active)
                .SumAsync(x => x.Quantity, cancellationToken);
            if (product.StockQuantity - reserved < group.Sum(x => x.Quantity) + invoice.Lines.Where(x => x.ProductId == product.Id).Sum(x => x.Quantity))
                return $"Sản phẩm {product.Name} không đủ tồn khả dụng.";
        }

        var active = await db.ServiceTypes.Where(x => x.IsActive).ToDictionaryAsync(x => x.Id, cancellationToken);
        var tags = new HashSet<Guid>();
        var added = new List<SalesInvoiceLine>();
        foreach (var input in additions)
        {
            var product = input.ProductId is Guid productId ? products[productId] : null;
            if (!TryAddServiceTypeIds(input.ServiceTypeIds, active, tags, out var error)) return error;
            if (product != null && input.ServiceTypeIds is not { Count: > 0 })
            {
                var code = DetectProductServiceTypeCode(product.Name, product.CategoryName);
                if (active.Values.FirstOrDefault(x => x.Code == code) is { } automatic)
                    tags.Add(automatic.Id);
            }
            added.Add(new SalesInvoiceLine
            {
                CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id,
                ProductId = product?.Id, Sku = product?.Sku ?? "DICH-VU", ProductName = product?.Name ?? input.ProductName!.Trim(),
                UnitName = product?.Unit ?? Clean(input.UnitName) ?? "Dịch vụ",
                Quantity = input.Quantity, UnitPrice = input.UnitPrice, DiscountAmount = input.DiscountAmount,
                LineTotal = input.Quantity * input.UnitPrice - input.DiscountAmount,
                WarrantyPeriod = Clean(input.WarrantyPeriod) ?? "3 tháng", Notes = Clean(input.Notes)
            });
        }

        var previous = invoice.TotalAmount;
        db.SalesInvoiceLines.AddRange(added);
        foreach (var tag in tags.Except(invoice.ServiceTypes.Select(x => x.ServiceTypeId)).ToArray())
            db.SalesInvoiceServiceTypes.Add(new SalesInvoiceServiceType
                { CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id, ServiceTypeId = tag });

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = invoice.CompanyId, UserId = currentUser.UserId, EntityType = nameof(SalesInvoice),
            EntityId = invoice.Id.ToString(), Action = "RepairProductsAdded",
            ChangesJson = JsonSerializer.Serialize(new
            {
                previous,
                Lines = added.Select(x => new { x.Id, x.ProductId, x.ProductName, x.Sku, x.Quantity, x.UnitPrice,
                    x.DiscountAmount, x.LineTotal, x.WarrantyPeriod })
            })
        });
        return null;
    }

    private async Task<string?> IssueRepairProductsAsync(SalesInvoice invoice, DeliverRepairRequest request, CancellationToken ct)
    {
        if (invoice.InventoryPostedAtUtc.HasValue) return null;
        var lines = await db.SalesInvoiceLines.Where(x => x.SalesInvoiceId == invoice.Id && x.ProductId != null)
            .OrderBy(x => x.ProductId).ToListAsync(ct);
        if (lines.Count == 0) return null;
        var now = request.DeliveredAtUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var selections = request.ProductLines ?? [];
        if (selections.Any(x => !lines.Any(line => line.Id == x.SalesInvoiceLineId)) ||
            selections.Select(x => x.SalesInvoiceLineId).Distinct().Count() != selections.Count)
            return "Dòng sản phẩm cần xuất kho không hợp lệ.";
        var issued = await db.StockMovements.Where(x => x.ReferenceType == nameof(SalesInvoice) &&
            x.ReferenceId == invoice.Id && (x.Type == StockMovementType.Sale || x.Type == StockMovementType.ReturnIn))
            .GroupBy(x => x.ProductId).Select(g => new { Id = g.Key, Qty = -g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.Id, x => x.Qty, ct);
        foreach (var group in lines.GroupBy(x => x.ProductId!.Value))
        {
            var quantity = group.Sum(x => x.Quantity) - issued.GetValueOrDefault(group.Key);
            if (quantity == 0) continue;
            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {group.Key} FOR UPDATE")
                .SingleOrDefaultAsync(x => x.CompanyId == invoice.CompanyId, ct);
            if (product == null || quantity < 0) return "Cần kiểm tra lại sản phẩm và lịch sử xuất kho.";
            if (!product.TrackInventory) continue;
            var reserved = await db.SalesInventoryReservations.Where(x => x.ProductId == product.Id &&
                x.Status == SalesReservationStatus.Active).SumAsync(x => x.Quantity, ct);
            if (quantity > product.StockQuantity - reserved) return $"Không đủ tồn kho cho {product.Name}.";
            if (await db.ProductSerials.AnyAsync(x => x.ProductId == product.Id, ct) ||
                selections.Any(x => group.Any(line => line.Id == x.SalesInvoiceLineId)))
            {
                if (issued.ContainsKey(product.Id)) return "Cần đối chiếu lịch sử xuất serial trước khi bàn giao.";
                foreach (var line in group)
                {
                    var numbers = NormalizeSerialNumbers(selections.SingleOrDefault(x => x.SalesInvoiceLineId == line.Id)?.SerialNumbers);
                    if (numbers.Count != line.Quantity)
                        return $"Nhập đủ {line.Quantity:0.##} serial cho {product.Name}.";
                    var serials = await db.ProductSerials.Where(x => x.ProductId == product.Id &&
                        numbers.Contains(x.SerialNumber)).ToListAsync(ct);
                    if (serials.Count != numbers.Count || serials.Any(x => x.Status != ProductSerialStatus.InStock))
                        return $"Serial {product.Name} không tồn tại, bị trùng hoặc không còn trong kho.";
                    foreach (var serial in serials)
                    {
                        serial.Status = ProductSerialStatus.Sold;
                        serial.SalesInvoiceLineId = line.Id;
                        serial.SoldAtUtc = now;
                    }
                    line.SerialNumbersJson = JsonSerializer.Serialize(numbers);
                }
            }
            product.StockQuantity -= quantity;
            product.Availability = product.StockQuantity > 0 ? ProductAvailability.InStock : ProductAvailability.OutOfStock;
            product.ConcurrencyToken = Guid.NewGuid();
            db.StockMovements.Add(new StockMovement
            {
                CompanyId = invoice.CompanyId, ProductId = product.Id, Type = StockMovementType.Sale,
                Quantity = -quantity, UnitCost = product.CostPrice, OccurredAtUtc = now,
                ReferenceType = nameof(SalesInvoice), ReferenceId = invoice.Id, Notes = invoice.Number
            });
        }

        invoice.InventoryPostedAtUtc = now;
        return null;
    }
}
