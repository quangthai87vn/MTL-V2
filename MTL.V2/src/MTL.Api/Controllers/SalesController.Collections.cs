using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    public sealed record CollectBalanceRequest(Guid InvoiceVersion, decimal ExpectedBalance,
        DateTimeOffset ReceivedAtUtc, decimal Cash, decimal Transfer, Guid? BankId, string? Reason);

    private static bool BlocksReceipt(SalesInvoice invoice) =>
        invoice.IsInstallment || invoice.Status is InvoiceStatus.Cancelled or InvoiceStatus.Refunded ||
        (invoice.Type == SalesInvoiceType.Sale && invoice.SalesOrderStatus is SalesOrderStatus.Draft or SalesOrderStatus.Returned or SalesOrderStatus.Cancelled) ||
        (invoice.Type == SalesInvoiceType.Repair && invoice.RepairStatus is RepairStatus.Cancelled or RepairStatus.Stopped);

    // Separate command: a receipt never delivers a machine, posts stock, or replays previous payments.
    [Authorize(Policy = InvoiceEditPolicy)]
    [HttpPost("{id:guid}/collections")]
    public async Task<ActionResult<SalesInvoiceDetails>> CollectBalance(
        Guid id, CollectBalanceRequest request, CancellationToken ct)
    {
        if (currentUser.CompanyId is not Guid company || currentUser.UserId is not Guid actor ||
            !CanPerformExact(Permissions.PaymentsPost)) return Forbid();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Cần sổ thanh toán Financial Core. Dùng luồng thu tiền hiện tại.", code = "financial_core_required" });
        var key = GetFinancialIdempotencyKey();
        if (key == null) return BadRequest(new { message = "Thiếu mã yêu cầu thu tiền.", code = "idempotency_key_required" });
        var when = request.ReceivedAtUtc.ToUniversalTime();
        var now = DateTimeOffset.UtcNow;
        var zone = GetBusinessTimeZone();
        var reason = Clean(request.Reason);
        if (when == default || when > now || reason?.Length > 500)
            return BadRequest(new { message = "Kiểm tra ngày thực nhận và lý do thu tiền." });
        if (request.Cash < 0 || request.Transfer < 0 || request.Cash > 999999999999999m ||
            request.Transfer > 999999999999999m || request.Cash != decimal.Truncate(request.Cash) ||
            request.Transfer != decimal.Truncate(request.Transfer) || request.Cash + request.Transfer <= 0 ||
            (request.Transfer > 0) != request.BankId.HasValue)
            return BadRequest(new { message = "Số tiền hoặc nguồn tiền không hợp lệ." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var claim = await financialPayments.BeginDocumentRequestAsync($"collect:{id:N}:{actor:N}", key, request, ct);
            if (!claim.IsReplay)
            {
                if (TimeZoneInfo.ConvertTime(when, zone).Date < TimeZoneInfo.ConvertTime(now, zone).Date)
                {
                    if (!CanPerformExact(Permissions.PaymentsBackdate)) return Forbid();
                    if (reason == null) return BadRequest(new { message = "Nhập lý do thu lùi ngày." });
                }
                var invoice = await db.SalesInvoices
                    .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} AND \"CompanyId\" = {company} FOR UPDATE")
                    .SingleOrDefaultAsync(ct);
                if (invoice == null) return NotFound();
                if (invoice.ConcurrencyToken != request.InvoiceVersion)
                    return Conflict(new { message = "Phiếu đã thay đổi. Mở lại phiếu trước khi thu.", code = "invoice_changed" });
                if (BlocksReceipt(invoice) ||
                    await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
                    return Conflict(new { message = "Phiếu này không được thu thêm theo luồng thông thường." });
                if (request.BankId.HasValue && !await db.PaymentAccounts.AnyAsync(a => a.Id == request.BankId &&
                    a.CompanyId == company && a.IsActive && a.Currency == "VND" && a.AccountType == FinancialAccountType.Bank, ct))
                    return BadRequest(new { message = "Chọn tài khoản nhận tiền đang hoạt động." });

                var before = await financialPayments.GetSalesAsync(id, ct);
                var net = await NetTotalAsync(invoice, ct);
                var amount = request.Cash + request.Transfer;
                if (net - before.SettledAmount != request.ExpectedBalance || amount > net - before.SettledAmount)
                    return Conflict(new { message = "Dư nợ thay đổi hoặc số thu vượt phần còn lại.", code = "balance_changed" });
                var parts = new List<FinancialDocumentPaymentDraft>(2);
                if (request.Cash > 0)
                    parts.Add(ToFinancialDraft(new CreateSalesPaymentRequest(PaymentMethod.Cash, null, request.Cash, when, null, reason)));
                if (request.Transfer > 0)
                    parts.Add(ToFinancialDraft(new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, request.BankId, request.Transfer, when, null, reason)));
                var repair = invoice.Type == SalesInvoiceType.Repair;
                var delivered = repair ? invoice.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned
                                       : invoice.SalesOrderStatus == SalesOrderStatus.Delivered;
                var after = await financialPayments.PostSalesAsync(new FinancialSalesPaymentRequest(
                    id, invoice.CustomerId, invoice.CustomerName, invoice.Number,
                    repair ? FinancialBusinessSource.Repair : FinancialBusinessSource.Sale,
                    delivered ? FinancialPaymentPurpose.DebtCollection : FinancialPaymentPurpose.Deposit,
                    parts, $"collect-{claim.Id:N}", HttpContext.TraceIdentifier), ct);
                if (after.SettledAmount != before.SettledAmount + amount || after.SettledAmount > net)
                    return Conflict(new { message = "Tổng đã thu không khớp. Chưa ghi khoản thu.", code = "balance_changed" });
                invoice.PaidAmount = after.SettledAmount;
                invoice.Status = ResolveStatus(net, after.SettledAmount);
                invoice.ConcurrencyToken = Guid.NewGuid();
                await db.SaveChangesAsync(ct);
                if (bot != null) await bot.Invoice(invoice, "Payment", ct, before, net: net);
                await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, ct);
            }
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "Phiếu đã thay đổi. Mở lại để đối chiếu.", code = "invoice_changed" });
        }
        catch (FinancialServiceException)
        {
            return Conflict(new { message = "Không thể ghi nhận. Kiểm tra quyền, nguồn tiền, số dư và kỳ chốt quỹ.", code = "receipt_conflict" });
        }
        db.ChangeTracker.Clear();
        return await GetById(id, ct);
    }
}
