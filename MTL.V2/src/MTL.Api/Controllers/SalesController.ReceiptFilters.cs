using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    // Keep this query upstream of the page, total count and amounts. A matching
    // invoice contributes once, even if it was paid in several installments.
    private async Task<IQueryable<SalesInvoice>> FilterReceiptSourcesAsync(
        IQueryable<SalesInvoice> invoices, bool core, string? method, Guid? accountId, CancellationToken ct)
    {
        var filter = method?.Trim().ToLowerInvariant();
        if (!accountId.HasValue && filter is not ("cash" or "bank" or "mixed" or "combined" or
            "mbbank" or "other-bank" or "unallocated")) return invoices;

        var receipts = core
            ? ValidCoreSalesAllocations(db)
                .Where(a => a.Amount > 0 && a.Payment.Kind == PaymentKind.Receipt &&
                    a.Payment.Direction == PaymentDirection.Inbound &&
                    (a.Payment.Status == PaymentStatus.Posted || a.Payment.Status == PaymentStatus.PartiallyRefunded))
                .Select(a => new
                {
                    a.SalesInvoiceId,
                    Cash = a.Payment.Method == FinancialPaymentMethod.Cash,
                    Bank = a.Payment.Method == FinancialPaymentMethod.BankTransfer,
                    AccountId = (Guid?)a.Payment.FinancialAccountId
                })
            : db.SalesPayments.AsNoTracking().Where(p => !p.IsScheduled && p.Amount > 0)
                .Select(p => new
                {
                    p.SalesInvoiceId,
                    Cash = p.Method == PaymentMethod.Cash,
                    Bank = p.Method == PaymentMethod.BankTransfer,
                    AccountId = p.PaymentAccountId
                });

        if (filter == "unallocated" && !accountId.HasValue)
            return invoices.Where(i => !receipts.Any(r => r.SalesInvoiceId == i.Id));
        if (filter == "unallocated") return invoices.Where(i => false);

        invoices = invoices.Where(i => i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Refunded &&
            i.SalesOrderStatus != SalesOrderStatus.Cancelled && i.SalesOrderStatus != SalesOrderStatus.Returned &&
            i.RepairStatus != RepairStatus.Cancelled);
        if (accountId.HasValue)
            invoices = invoices.Where(i => receipts.Any(r => r.SalesInvoiceId == i.Id && r.AccountId == accountId));

        var cash = receipts.Where(r => r.Cash).Select(r => r.SalesInvoiceId);
        var bank = receipts.Where(r => r.Bank);
        var transfers = bank.Select(r => r.SalesInvoiceId);
        switch (filter)
        {
            case "cash":
                return invoices.Where(i => cash.Contains(i.Id));
            case "bank":
                return invoices.Where(i => transfers.Contains(i.Id));
            case "mixed": // Original API contract: cash plus a transfer.
                return invoices.Where(i => cash.Contains(i.Id) && transfers.Contains(i.Id));
            case "combined":
                var multipleAccounts = bank.Where(r => r.AccountId.HasValue)
                    .GroupBy(r => r.SalesInvoiceId)
                    .Where(g => g.Select(r => r.AccountId).Distinct().Count() >= 2)
                    .Select(g => g.Key);
                return invoices.Where(i => (cash.Contains(i.Id) && transfers.Contains(i.Id)) ||
                    multipleAccounts.Contains(i.Id));
            case "mbbank":
            case "other-bank":
                // Normalize just the company's account catalog. Inactive accounts
                // still identify historical payments. Transactions stay in SQL.
                var accounts = await db.PaymentAccounts.AsNoTracking()
                    .Where(a => a.AccountType != FinancialAccountType.Cash)
                    .Select(a => new { a.Id, a.BankName, a.Name }).ToListAsync(ct);
                var bankIds = accounts.Where(a => BankGroup(a.BankName, a.Name) == filter)
                    .Select(a => a.Id).ToArray();
                if (bankIds.Length == 0) return invoices.Where(i => false);
                return invoices.Where(i => bank.Any(r => r.SalesInvoiceId == i.Id &&
                    r.AccountId.HasValue && bankIds.Contains(r.AccountId.Value)));
            default:
                return invoices;
        }
    }

    private static string? BankGroup(string bankName, string accountName)
    {
        // A nickname alone cannot prove that an unidentified transfer was from
        // some other bank. Only use the nickname for an exact, known MB alias.
        var named = !string.IsNullOrWhiteSpace(bankName);
        var key = string.Concat(NormalizeSearchKeyword(named ? bankName : accountName)
            .Where(char.IsAsciiLetterOrDigit));
        return key switch
        {
            "mb" or "mbbank" or "970422" or "quandoi" or "nganhangquandoi" or "nganhangtmcpquandoi" or
            "nganhangthuongmaicophanquandoi" or "tmcpquandoi" or "militarybank" or
            "militarycommercialjointstockbank" => "mbbank",
            "" or "khongro" or "chuaro" or "chuaxacdinh" or "chuyenkhoan" or "bank" or "unknown" => null,
            _ => named ? "other-bank" : null
        };
    }
}
