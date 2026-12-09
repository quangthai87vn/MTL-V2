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
    public sealed record SourceChange(Guid PaymentId, Guid AccountId, string Reason, Guid Key, decimal? Amount = null);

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

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpGet("{id:guid}/sources")]
    public async Task<IActionResult> Sources(Guid id, CancellationToken ct)
    {
        if (!User.IsInRole(SystemRoles.Administrator)) return Forbid();
        var receipts = await Receipts(id).OrderByDescending(x => x.PaidAtUtc)
            .Select(x => new { x.Id, x.Amount, x.PaidAtUtc, x.FinancialAccountId, x.FinancialAccount.Name }).ToListAsync(ct);
        var accounts = await db.PaymentAccounts.Where(x => x.CompanyId == currentUser.CompanyId && x.IsActive &&
            x.Currency == "VND" && (x.AccountType == FinancialAccountType.Cash || x.AccountType == FinancialAccountType.Bank))
            .OrderBy(x => x.DisplayOrder).Select(x => new { x.Id, x.Name, x.BankName, x.AccountNumber,
                cash = x.AccountType == FinancialAccountType.Cash }).ToListAsync(ct);
        return Ok(new { receipts, accounts });
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("{id:guid}/sources")]
    public async Task<IActionResult> ChangeSource(Guid id, SourceChange request,
        [FromServices] IPaymentAdjustmentService adjustments, [FromServices] IPaymentService payments, CancellationToken ct)
    {
        if (!User.IsInRole(SystemRoles.Administrator)) return Forbid();
        if (currentUser.UserId is not Guid actor || currentUser.CompanyId is not Guid company) return Forbid();
        if (request.Key == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
            return BadRequest("Vui lòng nhập lý do điều chỉnh.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var key = request.Key.ToString("N");
            var claim = await financialPayments.BeginDocumentRequestAsync($"sales-source:{id:N}:{actor:N}", key, request, ct);
            if (!claim.IsReplay)
            {
                var old = await Receipts(id).Include(x => x.FinancialAccount).SingleOrDefaultAsync(x => x.Id == request.PaymentId, ct);
                if (old == null) return Conflict("Khoản thu đã thay đổi hoặc không được phép điều chỉnh.");
                var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, actor, request })));
                var context = new FinancialCommandContext(company, actor, "sales-source-reverse", key, hash, old.PaidAtUtc, key);
                var replacement = await adjustments.CorrectSalesSourceAsync(context, id, old.Id, request.AccountId,
                    request.Reason.Trim(), payments, ct, request.Amount);
                if (request.Amount.HasValue && request.Amount.Value != old.Amount)
                {
                    var invoice = await db.SalesInvoices.SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
                    var state = await financialPayments.GetSalesAsync(id, ct);
                    invoice.PaidAmount = state.SettledAmount;
                    if (invoice.Status is not (InvoiceStatus.Cancelled or InvoiceStatus.Refunded))
                        invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
                    invoice.ConcurrencyToken = Guid.NewGuid();
                }
                var target = await db.PaymentAccounts.SingleAsync(x => x.Id == request.AccountId, ct);
                db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
                {
                    CompanyId = company, UserId = actor, Action = "PaymentSource",
                    EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
                    ChangesJson = JsonSerializer.Serialize(new { actor, original = old.Id, replacement, amount = old.Amount, newAmount = request.Amount ?? old.Amount,
                        fromId = old.FinancialAccountId, from = old.FinancialAccount.Name, toId = target.Id,
                        to = target.Name, reason = request.Reason.Trim() })
                });
                await db.SaveChangesAsync(ct);
                await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, ct);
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
