using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    [Authorize(Policy = SalesController.InvoiceEditPolicy)]
    [HttpPut("{id:guid}/adjust")]
    public async Task<ActionResult<SalesInvoiceDetails>> AdjustPosted(
        Guid id, CreateSalesInvoiceRequest request, CancellationToken ct)
    {
        var admin = User.IsInRole(SystemRoles.Administrator);
        var key = GetFinancialIdempotencyKey();
        if (key == null || request.RepairEditToken == null || request.ExpectedRepairTotal == null)
            return BadRequest(new { message = "Hãy tải lại hóa đơn để kiểm tra phiên bản và tổng tiền." });
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Cần bật sổ tài chính để điều chỉnh." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claim = await financialPayments.BeginDocumentRequestAsync($"posted-adjust:{id:N}:{currentUser.UserId:N}", key, request, ct);
        if (claim.IsReplay)
        {
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return await GetById(id, ct);
        }
        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(x => x.Lines).Include(x => x.Discounts).Include(x => x.ServiceTypes)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes)
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (invoice == null || invoice.CompanyId != currentUser.CompanyId) return NotFound();
        if (await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Phiếu đã lưu trữ. Hãy kiểm tra lịch sử trước khi điều chỉnh." });
        if (invoice.ConcurrencyToken != request.RepairEditToken)
            return Conflict(new { message = "Phiếu vừa thay đổi. Hãy mở lại trước khi điều chỉnh." });
        var recognized = IsRevenueEligible(invoice) && !invoice.CancelledAtUtc.HasValue;
        if (invoice.Type != request.Type || (!admin && (!recognized ||
            await db.RepairStatusHistories.AnyAsync(x => x.RepairOrder.SalesInvoiceId == id && x.ToStatus == RepairStatus.Stopped, ct))))
            return Conflict(new { message = "Chỉ điều chỉnh hóa đơn đã giao hoặc phiếu đã trả máy còn hiệu lực." });
        var editStamp = bot == null ? null : new StaffBot.InvoiceEditStamp(invoice);
        var previous = invoice.TotalAmount;
        var reason = Clean(request.AdjustmentReason);
        var fields = new List<string>();
        if (invoice.Notes != Clean(request.Notes)) fields.Add("Ghi chú nội bộ");
        if (invoice.PrintNotes != Clean(request.PrintNotes)) fields.Add("Ghi chú in");
        if (!admin)
        {
            if (request.ExpectedRepairTotal != previous || request.Lines.Any(x =>
                !invoice.Lines.Any(y => y.Id == x.LineId && y.ProductId == x.ProductId &&
                    y.Quantity == x.Quantity && y.UnitPrice == x.UnitPrice && y.DiscountAmount == x.DiscountAmount)))
                return Forbid();
            // Staff can update only the two note fields. Never map the rest of their payload.
        }
        else
        {
            var state = await financialPayments.GetSalesAsync(id, ct);
            if (invoice.IsInstallment != request.IsInstallment ||
                (request.ExpectedRepairTotal != previous && (state.Items.Any(x => x.IsScheduled) ||
                await db.CreditNotes.AnyAsync(c=>c.SalesInvoiceId==id && c.Status==FinancialAdjustmentStatus.Posted,ct))))
                return Conflict(new { message = "Cần đối chiếu khoản trả góp, hoàn tiền hoặc trả hàng trước khi điều chỉnh." });
            if (invoice.Type == SalesInvoiceType.Repair)
            {
                var inputs = GetRepairRequests(request);
                if (inputs.Count < invoice.Repairs.Count || (recognized && inputs.Count != invoice.Repairs.Count))
                    return Conflict(new { message = "Không thể thay đổi số máy đã bàn giao." });
                if (request.ExpectedReturnAtUtc is {} due && due != invoice.ExpectedReturnAtUtc)
                {
                    invoice.ExpectedReturnAtUtc = due.ToUniversalTime();
                    foreach (var r in invoice.Repairs) r.ExpectedReturnAtUtc = invoice.ExpectedReturnAtUtc;
                    fields.Add("Ngày dự kiến trả");
                }
                var error = await UpdateRepairQuoteAsync(invoice, request, state, ct, true);
                if (error != null) return Conflict(new { message = error });
            }
            var lineError = await AdjustPostedLinesAsync(invoice, request, ct, recognized);
            if (lineError != null) return Conflict(new { message = lineError });
            var metadataError = await AdjustPostedMetadataAsync(invoice, request, previous, ct);
            if (metadataError != null) return Conflict(new { message = metadataError });
            if (recognized && MissingContact(invoice) && invoice.TotalAmount > state.SettledAmount && invoice.TotalAmount > previous)
                return BadRequest(new { message = "Bổ sung SĐT trước khi tăng công nợ." });
            if (invoice.TotalAmount != request.ExpectedRepairTotal)
                return Conflict(new { message = "Tổng tiền sau điều chỉnh chưa khớp. Kiểm tra đơn giá và giảm giá." });
            if (invoice.TotalAmount < state.SettledAmount && invoice.TotalAmount != previous && request.ConfirmedExcess != state.SettledAmount - invoice.TotalAmount)
                return Conflict(new { message = $"Tổng mới thấp hơn tiền đã thu. Cần xử lý hoàn {state.SettledAmount-invoice.TotalAmount:N0} đ trước." });
            if (previous != invoice.TotalAmount)
            {
                invoice.PaidAmount = state.SettledAmount;
                if (invoice.Status is not (InvoiceStatus.Cancelled or InvoiceStatus.Refunded))
                    invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
                if (invoice.TotalAmount < state.SettledAmount) fields.Add($"Thu dư {state.SettledAmount-invoice.TotalAmount:N0} đ");
                fields.Add("Tổng tiền");
            }
            if (db.ChangeTracker.Entries<SalesDiscountLine>().Any(x => x.State != EntityState.Unchanged))
                fields.Add("Khuyến mãi và giảm giá");
            if (db.Entry(invoice).Property(x => x.InvoiceDateUtc).IsModified) fields.Add("Ngày lập");
            if (db.Entry(invoice).Property(x => x.CustomerName).IsModified ||
                db.Entry(invoice).Property(x => x.CustomerId).IsModified) fields.Add("Khách hàng");
            if (db.ChangeTracker.Entries<SalesInvoiceLine>().Any(x => x.State != EntityState.Unchanged))
                fields.Add("Sản phẩm và dịch vụ");
        }
        if (admin && reason is null)
            reason = previous != invoice.TotalAmount
                ? $"Cập nhật giá trị hóa đơn {invoice.Number} từ {previous:0} đ thành {invoice.TotalAmount:0} đ"
                : $"Cập nhật thông tin hóa đơn {invoice.Number}";
        invoice.Notes = Clean(request.Notes);
        invoice.PrintNotes = Clean(request.PrintNotes);
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
        {
            CompanyId = invoice.CompanyId, EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
            UserId = currentUser.UserId, Action = "PostedAdjustment",
            ChangesJson = JsonSerializer.Serialize(new { previous, total = invoice.TotalAmount, reason, fields })
        });
        await db.SaveChangesAsync(ct);
        if (recognized && previous != invoice.TotalAmount)
        {
            var error = await AdjustPostedRevenueAsync(invoice, previous, reason!, key, ct);
            if (error != null) return Conflict(new { message = error });
        }
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, ct);
        if (bot != null && editStamp != null && editStamp.Change(invoice) is { } edit)
            await bot.Edited(invoice, claim.Id.ToString(), edit, ct, editStamp.Paid);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await GetById(id, ct);
    }
}
