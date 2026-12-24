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
    public sealed record ReceiptChange(Guid PaymentId, ReceiptPart[] Parts);
    public sealed record SourceChange(Guid PaymentId, Guid AccountId, string Reason, Guid Key, decimal? Amount = null,
        ReceiptChange[]? Changes = null, Guid? InvoiceVersion = null);

    private IQueryable<Payment> Receipts(Guid id)
    {
        var manager = User.IsInRole(SystemRoles.Administrator) || User.IsInRole(SystemRoles.Manager);
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, GetBusinessTimeZone());
        var start = new DateTimeOffset(today.Date, today.Offset).ToUniversalTime();
        var end = start.AddDays(1);
        var valid = ValidCoreSalesAllocations(db).Where(a => a.SalesInvoiceId == id && a.Amount == a.Payment.Amount);
        return db.FinancialPayments.AsNoTracking().Where(x => valid.Any(a => a.PaymentId == x.Id) && x.CompanyId == currentUser.CompanyId &&
                x.Kind == PaymentKind.Receipt && x.Status == PaymentStatus.Posted && x.Currency == "VND" &&
                x.Direction == PaymentDirection.Inbound && x.SalesAllocations.Count == 1 &&
                (x.Method == FinancialPaymentMethod.Cash || x.Method == FinancialPaymentMethod.BankTransfer) &&
                (manager || (x.ConfirmedByUserId == currentUser.UserId && x.PaidAtUtc >= start && x.PaidAtUtc < end)));
    }

    [Authorize(Policy = SalesController.InvoiceEditPolicy)]
    [HttpGet("{id:guid}/sources")]
    public async Task<IActionResult> Sources(Guid id, CancellationToken ct)
    {
        if (!User.IsInRole(SystemRoles.Administrator)) return Forbid();
        var invoice = await db.SalesInvoices.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == currentUser.CompanyId, ct);
        if (invoice == null) return NotFound();
        var state = await financialPayments.GetSalesAsync(id, ct);
        var receipts = await Receipts(id).OrderByDescending(x => x.PaidAtUtc)
            .Select(x => new { x.Id, x.Amount, x.PaidAtUtc, x.FinancialAccountId, x.FinancialAccount.Name, x.FinancialAccount.BankName }).ToListAsync(ct);
        var accounts = await db.PaymentAccounts.Where(x => x.CompanyId == currentUser.CompanyId && x.IsActive &&
            x.Currency == "VND" && (x.AccountType == FinancialAccountType.Cash || x.AccountType == FinancialAccountType.Bank))
            .OrderBy(x => x.DisplayOrder).Select(x => new { x.Id, x.Name, x.BankName, x.AccountNumber,
                cash = x.AccountType == FinancialAccountType.Cash }).ToListAsync(ct);
        return Ok(new { receipts, accounts, invoiceVersion = invoice.ConcurrencyToken, totalAmount = await NetTotalAsync(invoice, ct), paidAmount = state.SettledAmount });
    }

    [Authorize(Policy = SalesController.InvoiceEditPolicy)]
    [HttpPost("{id:guid}/sources")]
    public async Task<IActionResult> ChangeSource(Guid id, SourceChange request,
        [FromServices] IPaymentAdjustmentService adjustments, [FromServices] IPaymentService payments, CancellationToken ct)
    {
        if (!User.IsInRole(SystemRoles.Administrator)) return Forbid();
        if (currentUser.UserId is not Guid actor || currentUser.CompanyId is not Guid company) return Forbid();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Chỉ điều chỉnh khoản thu trên Financial Core." });
        if (request.Key == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
            return BadRequest("Vui lòng nhập lý do điều chỉnh.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var key = request.Key.ToString("N");
            var claim = await financialPayments.BeginDocumentRequestAsync($"sales-source:{id:N}:{actor:N}", key, request, ct);
            if (!claim.IsReplay)
            {
                var invoice = await db.SalesInvoices
                    .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(x => x.CompanyId == company, ct);
                if (invoice == null) return NotFound();
                if (BlocksReceipt(invoice) || await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
                    return Conflict(new { message = "Trạng thái phiếu không cho phép điều chỉnh khoản thu." });
                if (request.Changes != null && request.InvoiceVersion != invoice.ConcurrencyToken)
                    return Conflict(new { message = "Phiếu đã thay đổi. Đóng và mở lại để xem khoản thu mới nhất." });

                var receipts = await Receipts(id).Include(x => x.FinancialAccount).ToDictionaryAsync(x => x.Id, ct);
                var changes = request.Changes;
                if (changes == null)
                {
                    // Older clients send a single replacement without an invoice version.
                    if (!receipts.TryGetValue(request.PaymentId, out var original))
                        return Conflict(new { message = "Khoản thu đã thay đổi." });
                    changes = [new(original.Id, [new(request.AccountId, request.Amount ?? original.Amount)])];
                }
                if (changes.Length == 0 || changes.Any(x => x == null || x.Parts == null ||
                        x.Parts.Any(p => p == null || p.Amount <= 0 || p.Amount > invoice.TotalAmount ||
                            p.Amount != decimal.Truncate(p.Amount))) ||
                    changes.Select(x => x.PaymentId).Distinct().Count() != changes.Length)
                    return BadRequest(new { message = "Kiểm tra khoản thu bị trùng hoặc số tiền không hợp lệ." });
                if (changes.Any(x => !receipts.ContainsKey(x.PaymentId)))
                    return Conflict(new { message = "Khoản thu đã thay đổi hoặc không được phép điều chỉnh." });

                var before = await financialPayments.GetSalesAsync(id, ct);
                decimal Delta(ReceiptChange change) => change.Parts.Sum(p => p.Amount) - receipts[change.PaymentId].Amount;
                var expected = before.SettledAmount + changes.Sum(Delta);
                var net = await NetTotalAsync(invoice, ct);
                if (expected < 0 || expected > net)
                    return Conflict(new { message = "Tổng thực nhận sau điều chỉnh phải nằm trong giá trị hóa đơn." });

                var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, actor, request })));
                // Release allocations before increasing other receipts on a fully paid invoice.
                foreach (var change in changes.OrderBy(Delta))
                {
                    var old = receipts[change.PaymentId];
                    var context = new FinancialCommandContext(company, actor, "sales-source-reverse",
                        $"{key}:{old.Id:N}", hash, old.PaidAtUtc, key);
                    var replacements = await adjustments.CorrectSalesSourceAsync(context, id, old.Id, change.Parts,
                        request.Reason.Trim(), payments, ct);
                    var parts = replacements.Select(x => new { paymentId = x.PaymentId, accountId = x.AccountId,
                        name = x.Name, amount = x.Amount }).ToArray();
                    var sourceName = old.Method == FinancialPaymentMethod.Cash ? "Tiền mặt" :
                        string.IsNullOrWhiteSpace(old.FinancialAccount.BankName) ? old.FinancialAccount.Name : old.FinancialAccount.BankName;
                    db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
                    {
                        CompanyId = company, UserId = actor, Action = "PaymentSource",
                        EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
                        ChangesJson = JsonSerializer.Serialize(new { actor, original = old.Id, amount = old.Amount,
                            fromId = old.FinancialAccountId, from = sourceName,
                            parts, reason = request.Reason.Trim(), key })
                    });
                }
                var state = await financialPayments.GetSalesAsync(id, ct);
                if (state.SettledAmount != expected)
                    return Conflict(new { message = "Tổng thu chưa khớp. Vui lòng tải lại hóa đơn." });
                invoice.PaidAmount = state.SettledAmount;
                if (invoice.Status is not (InvoiceStatus.Cancelled or InvoiceStatus.Refunded))
                    invoice.Status = ResolveStatus(net, state.SettledAmount);
                invoice.ConcurrencyToken = Guid.NewGuid();
                await db.SaveChangesAsync(ct);
                await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, ct);
                if (bot != null)
                    await bot.Edited(invoice, claim.Id.ToString(), StaffBot.EditCategory.Payment, ct, before.SettledAmount);
            }
            await tx.CommitAsync(ct);
            return Ok(new { id });
        }
        catch (FinancialServiceException ex)
        {
            return Conflict(new { message = "Không thể điều chỉnh khoản thu. Kiểm tra quyền, kỳ chốt quỹ và khoản thu. " + ex.Message });
        }
    }
}
