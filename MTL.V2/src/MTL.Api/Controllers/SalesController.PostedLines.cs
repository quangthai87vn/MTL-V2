using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    private async Task<string?> AdjustPostedLinesAsync(
        SalesInvoice invoice, CreateSalesInvoiceRequest request, CancellationToken ct, bool recognized)
    {
        if (!User.IsInRole(SystemRoles.Administrator))
            return "Không có quyền điều chỉnh dòng hàng của hóa đơn này.";

        return await ApplyInvoiceLinesAsync(invoice, request, ct, recognized);
    }

    private async Task<string?> ApplyInvoiceLinesAsync(SalesInvoice invoice, CreateSalesInvoiceRequest request, CancellationToken ct, bool recognized)
    {
        const string repairSku = "DICH-VU-SUA-CHUA";
        var old = invoice.Lines.Where(x => x.Sku != repairSku).ToDictionary(x => x.Id);
        var removed = new Dictionary<Guid, SalesInvoiceLine>(old);
        var rows = new List<(SalesInvoiceLine Line, CreateSalesInvoiceLineRequest Input, List<string> Numbers)>();
        foreach (var input in request.Lines)
        {
            SalesInvoiceLine line;
            if (input.LineId is Guid id)
            {
                if (invoice.Lines.Any(x => x.Id == id && x.Sku == repairSku)) continue;
                if (!removed.Remove(id, out var match) || match.ProductId != input.ProductId)
                    return "Dòng hàng không thuộc hóa đơn, bị trùng hoặc đã đổi sản phẩm.";
                line = match;
            }
            else
            {
                line = new SalesInvoiceLine
                {
                    CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id, ProductId = input.ProductId
                };
            }

            if (input.Quantity <= 0 || input.UnitPrice < 0 || input.DiscountAmount < 0 ||
                input.DiscountAmount > input.Quantity * input.UnitPrice)
                return "Số lượng, đơn giá hoặc chiết khấu không hợp lệ.";
            var numbers = input.SerialNumbers is null
                ? DeserializeSerialNumbers(line.SerialNumbersJson)
                : NormalizeSerialNumbers(input.SerialNumbers);
            if (input.SerialNumbers is { } supplied && supplied.Count != numbers.Count)
                return "Serial không được để trống hoặc trùng nhau.";
            if (input.ProductId is null && (numbers.Count > 0 || Clean(input.ProductName) is null))
                return "Dòng dịch vụ cần có tên và không dùng serial.";
            rows.Add((line, input, numbers));
        }
        if (invoice.Type == SalesInvoiceType.Sale && rows.Count == 0)
            return "Hóa đơn bán hàng phải có ít nhất một dòng hàng.";

        // Defer tracked mutations until all products and serial assignments pass validation.
        var changes = new List<Action>();
        var now = DateTimeOffset.UtcNow;
        var ids = old.Values.Select(x => x.ProductId).Concat(rows.Select(x => x.Line.ProductId))
            .OfType<Guid>().Distinct().OrderBy(x => x);
        foreach (var productId in ids)
        {
            var before = old.Values.Where(x => x.ProductId == productId).ToList();
            var after = rows.Where(x => x.Line.ProductId == productId).ToList();
            if (before.All(x => !removed.ContainsKey(x.Id)) && after.All(x =>
                x.Line.Quantity == x.Input.Quantity &&
                x.Numbers.SequenceEqual(DeserializeSerialNumbers(x.Line.SerialNumbersJson)))) continue;

            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {productId} FOR UPDATE")
                .SingleOrDefaultAsync(x => x.CompanyId == invoice.CompanyId, ct);
            var delta = after.Sum(x => x.Input.Quantity) - before.Sum(x => x.Quantity);
            var added = after.Where(x => !old.ContainsKey(x.Line.Id)).ToList();
            if (product is null || product.Sku == repairSku ||
                (product.Status != ProductStatus.Active && (delta > 0 || added.Count > 0)))
                return "Sản phẩm không tồn tại hoặc không còn được bán.";
            foreach (var row in added)
            {
                row.Line.ProductName = product.Name;
                row.Line.Sku = product.Sku;
                row.Line.UnitName = product.Unit;
            }

            if (!recognized)
            {
                if (invoice.InventoryPostedAtUtc.HasValue || await db.SalesInventoryReservations.AnyAsync(x =>
                    x.SalesInvoiceId == invoice.Id && x.ProductId == productId && x.Status == SalesReservationStatus.Active,ct))
                    return "Cần đối soát hàng đã xuất hoặc đang giữ trước khi thay đổi số lượng.";
                continue;
            }
            var issued = -await db.StockMovements.Where(x => x.CompanyId == invoice.CompanyId &&
                x.ProductId == productId && x.ReferenceType == nameof(SalesInvoice) && x.ReferenceId == invoice.Id &&
                (x.Type == StockMovementType.Sale || x.Type == StockMovementType.ReturnIn))
                .SumAsync(x => x.Quantity, ct);
            if (!product.TrackInventory)
            {
                if (issued != 0 || after.Any(x => x.Numbers.Count > 0) || before.Any(x => x.SerialNumbersJson != null))
                    return $"Cần kiểm tra lịch sử kho của {product.Name}.";
                continue;
            }
            if (issued != before.Sum(x => x.Quantity))
                return $"Lịch sử xuất kho của {product.Name} không khớp với hóa đơn.";
            if (delta != 0)
            {
                var reserved = await db.SalesInventoryReservations.Where(x => x.ProductId == productId &&
                    x.Status == SalesReservationStatus.Active).SumAsync(x => x.Quantity, ct);
                if (delta > 0 && delta > product.StockQuantity - reserved)
                    return $"Không đủ tồn kho cho {product.Name}.";
                changes.Add(() =>
                {
                    product.StockQuantity -= delta;
                    product.Availability = product.StockQuantity > 0 ? ProductAvailability.InStock : ProductAvailability.OutOfStock;
                    product.ConcurrencyToken = Guid.NewGuid();
                    db.StockMovements.Add(new StockMovement
                    {
                        CompanyId = invoice.CompanyId, ProductId = productId,
                        Type = delta > 0 ? StockMovementType.Sale : StockMovementType.ReturnIn,
                        Quantity = -delta, UnitCost = product.CostPrice, OccurredAtUtc = now,
                        ReferenceType = nameof(SalesInvoice), ReferenceId = invoice.Id,
                        Notes = $"Điều chỉnh {invoice.Number}"
                    });
                    invoice.InventoryPostedAtUtc ??= now;
                });
            }

            var targets = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in after)
                foreach (var number in row.Numbers)
                    if (!targets.TryAdd(number, row.Line.Id)) return $"Serial {number} bị trùng.";

            var inventory = db.ProductSerials.Where(x => x.CompanyId == invoice.CompanyId && x.ProductId == productId);
            if (targets.Count == 0 && before.All(x => x.SerialNumbersJson == null) && !await inventory.AnyAsync(ct))
                continue;
            if (after.Any(x => x.Numbers.Count != x.Input.Quantity))
                return $"Nhập đủ serial cho {product.Name}.";

            var oldIds = before.Select(x => x.Id).ToList();
            var requested = targets.Keys.ToList();
            var serials = await inventory.Where(x => requested.Contains(x.SerialNumber) ||
                (x.SalesInvoiceLineId.HasValue && oldIds.Contains(x.SalesInvoiceLineId.Value))).ToListAsync(ct);
            foreach (var line in before)
            {
                var owned = serials.Where(x => x.SalesInvoiceLineId == line.Id).ToList();
                if (owned.Count != line.Quantity || owned.Any(x => x.Status != ProductSerialStatus.Sold) ||
                    !NormalizeSerialNumbers(owned.Select(x => x.SerialNumber)).SequenceEqual(DeserializeSerialNumbers(line.SerialNumbersJson)))
                    return $"Cần đối chiếu serial đã bán của {product.Name}.";
            }
            if (!requested.All(number => serials.Any(x => x.SerialNumber == number)))
                return $"Serial của {product.Name} không tồn tại.";
            foreach (var serial in serials)
            {
                if (targets.TryGetValue(serial.SerialNumber, out var target))
                {
                    if (serial.SalesInvoiceLineId == target) continue;
                    if (serial.SalesInvoiceLineId is Guid owner ? !oldIds.Contains(owner) : serial.Status != ProductSerialStatus.InStock)
                        return $"Serial {serial.SerialNumber} không còn trong kho.";
                    changes.Add(() =>
                    {
                        serial.Status = ProductSerialStatus.Sold;
                        serial.SalesInvoiceLineId = target;
                        serial.SoldAtUtc ??= now;
                    });
                }
                else
                {
                    changes.Add(() =>
                    {
                        serial.Status = ProductSerialStatus.InStock;
                        serial.SalesInvoiceLineId = null;
                        serial.SoldAtUtc = null;
                    });
                }
            }
        }

        foreach (var apply in changes) apply();
        foreach (var line in removed.Values)
        {
            invoice.Lines.Remove(line);
            db.SalesInvoiceLines.Remove(line);
        }
        foreach (var (line, input, numbers) in rows)
        {
            if (line.ProductId is null)
            {
                line.Sku = "DICH-VU";
                line.ProductName = input.ProductName!.Trim();
                line.UnitName = Clean(input.UnitName) ?? line.UnitName;
            }
            line.Quantity = input.Quantity;
            line.UnitPrice = input.UnitPrice;
            line.DiscountAmount = input.DiscountAmount;
            line.LineTotal = input.Quantity * input.UnitPrice - input.DiscountAmount;
            line.WarrantyPeriod = Clean(input.WarrantyPeriod) ?? line.WarrantyPeriod;
            line.Notes = Clean(input.Notes);
            if (input.SerialNumbers != null)
                line.SerialNumbersJson = numbers.Count == 0 ? null : JsonSerializer.Serialize(numbers);
            if (old.ContainsKey(line.Id)) continue;
            invoice.Lines.Add(line);
            db.SalesInvoiceLines.Add(line);
        }
        invoice.Subtotal = invoice.Lines.Sum(x => x.LineTotal);
        return null;
    }
}
