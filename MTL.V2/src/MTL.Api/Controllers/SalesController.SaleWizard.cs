using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("{id:guid}/delivery-options")]
    public async Task<IActionResult> DeliveryOptions(Guid id, CancellationToken ct)
    {
        if (!CanPerform(Permissions.SalesDeliver, Permissions.InventoryManage)) return Forbid();
        var invoice = await db.SalesInvoices.AsNoTracking().Include(x => x.Lines).Include(x => x.InventoryReservations)
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (invoice == null) return NotFound();
        if (!financialPayments.IsFinancialCoreWriter || invoice.Type != SalesInvoiceType.Sale ||
            invoice.SalesOrderStatus is not (SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery) ||
            await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Đơn không còn chờ bàn giao." });

        var ids = invoice.Lines.Select(x => x.ProductId).OfType<Guid>().Distinct().ToArray();
        var products = await db.Products.AsNoTracking().Where(x => ids.Contains(x.Id) && x.TrackInventory)
            .Select(x => new { x.Id, x.StockQuantity }).ToListAsync(ct);
        var reserved = await db.SalesInventoryReservations.Where(x => ids.Contains(x.ProductId) &&
            x.SalesInvoiceId != id && x.Status == SalesReservationStatus.Active)
            .GroupBy(x => x.ProductId).ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.Quantity), ct);
        var serials = await db.ProductSerials.Where(x => ids.Contains(x.ProductId) &&
            (x.Status == ProductSerialStatus.InStock || x.Status == ProductSerialStatus.Reserved))
            .OrderBy(x => x.SerialNumber).Select(x => new { x.Id, x.ProductId, x.SerialNumber, x.Status }).ToListAsync(ct);
        var tracked = await db.ProductSerials.Where(x => ids.Contains(x.ProductId)).Select(x => x.ProductId).Distinct().ToListAsync(ct);
        var rows = new List<object>();
        foreach (var product in products)
        {
            var lines = invoice.Lines.Where(x => x.ProductId == product.Id).ToArray();
            if (lines.Sum(x => x.Quantity) > product.StockQuantity - reserved.GetValueOrDefault(product.Id))
                return Conflict(new { message = $"Không đủ tồn khả dụng cho {lines[0].ProductName}." });
            var pool = serials.Where(x => x.ProductId == product.Id).ToList();
            if (!tracked.Contains(product.Id)) continue;
            var heldHere = invoice.InventoryReservations.Where(x => x.Status == SalesReservationStatus.Active)
                .Select(x => x.ProductSerialId).ToHashSet();
            if (pool.Count(x => x.Status == ProductSerialStatus.InStock || heldHere.Contains(x.Id)) < lines.Sum(l => l.Quantity))
                return Conflict(new { message = $"Không đủ serial khả dụng cho {lines[0].ProductName}." });
            foreach (var line in lines)
            {
                var held = invoice.InventoryReservations.Where(x => x.SalesInvoiceLineId == line.Id &&
                    x.Status == SalesReservationStatus.Active).Select(x => x.ProductSerialId).ToHashSet();
                rows.Add(new {
                    lineId = line.Id,
                    reserved = pool.Where(x => held.Contains(x.Id) && x.Status == ProductSerialStatus.Reserved).Select(x => x.SerialNumber),
                    available = pool.Where(x => x.Status == ProductSerialStatus.InStock).Select(x => x.SerialNumber)
                });
            }
        }
        return Ok(new { invoice.ConcurrencyToken, rows });
    }

    // Aggregate repeated SKUs and lock products before a direct sale or a pending order change.
    private async Task<string?> CheckSaleStockAsync(CreateSalesInvoiceRequest request, SalesInvoice? original, CancellationToken ct)
    {
        foreach (var group in request.Lines.Where(l => l.ProductId.HasValue).GroupBy(l => l.ProductId!.Value).OrderBy(g => g.Key))
        {
            var count = group.Sum(l => l.Quantity);
            if (original != null && count <= original.Lines.Where(x => x.ProductId == group.Key).Sum(x => x.Quantity)) continue;
            var product = await db.Products.FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {group.Key} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (product == null || product.Status != ProductStatus.Active || product.Availability != ProductAvailability.InStock)
                return "Sản phẩm không còn bán hoặc đã hết hàng.";
            if (!product.TrackInventory) continue;
            var reserved = await db.SalesInventoryReservations.Where(x => x.ProductId == group.Key &&
                x.Status == SalesReservationStatus.Active).SumAsync(x => x.Quantity, ct);
            if (product.StockQuantity - reserved < count) return $"Không đủ tồn khả dụng cho {product.Name}.";
            if (await db.ProductSerials.AnyAsync(x => x.ProductId == group.Key, ct))
            {
                if (group.Any(l => decimal.Truncate(l.Quantity) != l.Quantity)) return "Hàng có serial cần số lượng nguyên.";
                if (request.SalesOrderStatus == SalesOrderStatus.Delivered)
                    return $"Chọn Chờ giao để chọn serial cho {product.Name} khi bàn giao.";
            }
        }
        return null;
    }

    // A normal PUT used to rebuild all rows. For a mobile draft preserve identities,
    // reservations and CRM snapshots. Never use this path for a posted document.
    private async Task<ActionResult<SalesInvoiceDetails>> UpdatePendingSaleAsync(Guid id, CreateSalesInvoiceRequest request, CancellationToken ct)
    {
        var key = GetFinancialIdempotencyKey();
        if (!financialPayments.IsFinancialCoreWriter || key == null || request.Type != SalesInvoiceType.Sale ||
            request.Payments.Count != 0 || request.IntakeEdit || request.Lines.Any(l => l.SerialNumbers?.Count > 0))
            return Conflict(new { message = "Không thể cập nhật an toàn. Hãy mở lại đơn." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sale-edit:{id:N}:{currentUser.UserId:N}", key, request, ct);
        if (claim.IsReplay)
        {
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return await GetById(id, ct);
        }
        var invoice = await db.SalesInvoices.FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(x => x.Lines).Include(x => x.Discounts).Include(x => x.ServiceTypes).AsSplitQuery().SingleOrDefaultAsync(ct);
        if (invoice == null) return NotFound();
        if (ContactError(request, invoice) is { } contactIssue) return BadRequest(new { message = contactIssue });
        if (invoice.Type != SalesInvoiceType.Sale || invoice.CustomerId != request.CustomerId ||
            invoice.ConcurrencyToken != request.RepairEditToken || invoice.SalesOrderStatus != request.SalesOrderStatus ||
            invoice.InvoiceDateUtc != request.InvoiceDateUtc || await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Phiếu vừa thay đổi hoặc đang bị khóa. Hãy mở lại." });
        var state = await financialPayments.GetSalesAsync(id, ct);
        if (invoice.SalesOrderStatus is not (SalesOrderStatus.Draft or SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery) ||
            invoice.IsInstallment || request.IsInstallment || invoice.InventoryPostedAtUtc.HasValue || invoice.RevenueRecognizedAtUtc.HasValue ||
            state.SettledAmount > 0 || state.Items.Count > 0 ||
            await db.StockMovements.AnyAsync(m => m.ReferenceId == id && m.ReferenceType == nameof(SalesInvoice), ct))
            return Conflict(new { message = "Cần điều chỉnh riêng cho đơn đã ghi sổ.", code = "posted_financial_records_are_immutable" });
        var editStamp = bot == null ? null : new StaffBot.InvoiceEditStamp(invoice);
        var previous = invoice.TotalAmount;
        var error = await CheckSaleStockAsync(request, invoice, ct) ?? await ApplyInvoiceLinesAsync(invoice, request, ct, false);
        if (error != null) return Conflict(new { message = error });
        if (!SameDiscounts(invoice, request))
        {
            error = await ReplaceDiscountsAsync(invoice, request, DateTimeOffset.UtcNow, ct);
            if (error != null) return Conflict(new { message = error });
        }
        if (invoice.TotalAmount != request.ExpectedRepairTotal)
            return Conflict(new { message = "Tổng tiền đã thay đổi. Kiểm tra lại ưu đãi." });
        var types = (request.ServiceTypeIds ?? []).ToHashSet();
        var additions = types.Except(invoice.ServiceTypes.Select(x => x.ServiceTypeId)).ToArray();
        if (await db.ServiceTypes.CountAsync(x => additions.Contains(x.Id) && x.IsActive, ct) != additions.Length)
            return BadRequest(new { message = "Loại dịch vụ không còn hoạt động." });
        db.SalesInvoiceServiceTypes.RemoveRange(invoice.ServiceTypes.Where(x => !types.Contains(x.ServiceTypeId)));
        foreach (var type in additions)
            db.SalesInvoiceServiceTypes.Add(new SalesInvoiceServiceType { CompanyId = invoice.CompanyId, SalesInvoiceId = id, ServiceTypeId = type });
        invoice.Notes = Clean(request.Notes);
        invoice.PrintNotes = Clean(request.PrintNotes);
        invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        invoice.ConcurrencyToken = Guid.NewGuid();
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog {
            CompanyId = invoice.CompanyId, EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
            UserId = currentUser.UserId, Action = "SaleEdit",
            ChangesJson = System.Text.Json.JsonSerializer.Serialize(new { previous, total = invoice.TotalAmount })
        });
        await db.SaveChangesAsync(ct);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id,id,ct);
        if (bot != null && editStamp != null && editStamp.Change(invoice) is { } edit)
            await bot.Edited(invoice, claim.Id.ToString(), edit, ct, editStamp.Paid);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await GetById(id,ct);
    }
}
