using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

public sealed class FinancialReadService(
    AppDbContext db,
    IOptions<FinancialCoreOptions> options) : IFinancialReadService
{
    public async Task<FinancialDocumentReadResult> GetSalesDocumentAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default)
    {
        var excludedLegacyIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.SalesPayment &&
                item.DecisionType == LegacyFinancialDecisionType.Exclude)
            .Select(item => item.LegacyRecordId);
        var document = await db.SalesInvoices
            .AsNoTracking()
            .Where(item => item.Id == salesInvoiceId)
            .Select(item => new
            {
                item.Id,
                item.TotalAmount,
                LegacySettled = item.Payments
                    .Where(payment => !payment.IsScheduled &&
                        payment.Amount > 0m &&
                        !excludedLegacyIds.Contains(payment.Id))
                    .Sum(payment => (decimal?)payment.Amount) ?? 0m,
                LegacyScheduled = item.Payments
                    .Where(payment => payment.IsScheduled &&
                        payment.Amount > 0m &&
                        !excludedLegacyIds.Contains(payment.Id))
                    .Sum(payment => (decimal?)payment.Amount) ?? 0m
            })
            .SingleAsync(cancellationToken);

        var coreSettled = options.Value.ReadMode == FinancialReadMode.LegacyOnly
            ? 0m
            : await ActiveSalesAllocationsAsync(salesInvoiceId, cancellationToken);

        return BuildDocumentResult(
            FinancialDocumentType.SalesInvoice,
            document.Id,
            document.TotalAmount,
            document.LegacySettled,
            document.LegacyScheduled,
            coreSettled);
    }

    public async Task<FinancialDocumentReadResult> GetPurchaseDocumentAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken = default)
    {
        var excludedLegacyIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.PurchasePayment &&
                item.DecisionType == LegacyFinancialDecisionType.Exclude)
            .Select(item => item.LegacyRecordId);
        var document = await db.PurchaseInvoices
            .AsNoTracking()
            .Where(item => item.Id == purchaseInvoiceId)
            .Select(item => new
            {
                item.Id,
                item.TotalAmount,
                LegacySettled = item.Payments
                    .Where(payment => payment.Amount > 0m &&
                        !excludedLegacyIds.Contains(payment.Id))
                    .Sum(payment => (decimal?)payment.Amount) ?? 0m
            })
            .SingleAsync(cancellationToken);

        var coreSettled = options.Value.ReadMode == FinancialReadMode.LegacyOnly
            ? 0m
            : await ActivePurchaseAllocationsAsync(purchaseInvoiceId, cancellationToken);

        return BuildDocumentResult(
            FinancialDocumentType.PurchaseInvoice,
            document.Id,
            document.TotalAmount,
            document.LegacySettled,
            0m,
            coreSettled);
    }

    public async Task<FinancialAccountReadResult> GetAccountAsync(
        Guid financialAccountId,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default)
    {
        var account = await db.PaymentAccounts
            .AsNoTracking()
            .SingleAsync(item => item.Id == financialAccountId, cancellationToken);
        var startAtUtc = account.LedgerStartAtUtc ?? account.CutoverAtUtc;

        var mappedSalesIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.SalesPayment &&
                item.DecisionType == LegacyFinancialDecisionType.MapToFinancialAccount &&
                item.FinancialAccountId == financialAccountId)
            .Select(item => item.LegacyRecordId);
        var excludedSalesIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.SalesPayment &&
                item.DecisionType == LegacyFinancialDecisionType.Exclude)
            .Select(item => item.LegacyRecordId);
        var mappedPurchaseIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.PurchasePayment &&
                item.DecisionType == LegacyFinancialDecisionType.MapToFinancialAccount &&
                item.FinancialAccountId == financialAccountId)
            .Select(item => item.LegacyRecordId);
        var excludedPurchaseIds = db.LegacyFinancialDecisions
            .Where(item => item.Source == LegacyFinancialSource.PurchasePayment &&
                item.DecisionType == LegacyFinancialDecisionType.Exclude)
            .Select(item => item.LegacyRecordId);

        var legacyReceipts = await db.SalesPayments
            .AsNoTracking()
            .Where(item => (item.PaymentAccountId == financialAccountId ||
                    (item.PaymentAccountId == null && mappedSalesIds.Contains(item.Id))) &&
                !excludedSalesIds.Contains(item.Id) &&
                !item.IsScheduled &&
                item.Amount > 0m &&
                item.PaidAtUtc <= asOfUtc &&
                (!startAtUtc.HasValue || item.PaidAtUtc >= startAtUtc.Value))
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var legacyDisbursements = await db.PurchasePayments
            .AsNoTracking()
            .Where(item => (item.PaymentAccountId == financialAccountId ||
                    (item.PaymentAccountId == null && mappedPurchaseIds.Contains(item.Id))) &&
                !excludedPurchaseIds.Contains(item.Id) &&
                item.Amount > 0m &&
                item.PaidAtUtc <= asOfUtc &&
                (!startAtUtc.HasValue || item.PaidAtUtc >= startAtUtc.Value))
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var legacyMovement = legacyReceipts - legacyDisbursements;

        var coreMovement = 0m;
        var openingLedgerAmount = 0m;
        if (options.Value.ReadMode != FinancialReadMode.LegacyOnly)
        {
            coreMovement = await db.FinancialLedgerEntries
                .AsNoTracking()
                .Where(item => item.FinancialAccountId == financialAccountId &&
                    item.Status == FinancialRecordStatus.Posted &&
                    item.DataQualityStatus == FinancialDataQualityStatus.Verified &&
                    item.EntryType != FinancialLedgerEntryType.OpeningBalance &&
                    item.EffectiveAtUtc <= asOfUtc &&
                    (!startAtUtc.HasValue || item.EffectiveAtUtc >= startAtUtc.Value))
                .SumAsync(item => (decimal?)item.SignedAmount, cancellationToken) ?? 0m;
            openingLedgerAmount = await db.FinancialLedgerEntries
                .AsNoTracking()
                .Where(item => item.FinancialAccountId == financialAccountId &&
                    item.Status == FinancialRecordStatus.Posted &&
                    item.DataQualityStatus == FinancialDataQualityStatus.Verified &&
                    item.EntryType == FinancialLedgerEntryType.OpeningBalance &&
                    item.EffectiveAtUtc <= asOfUtc)
                .SumAsync(item => (decimal?)item.SignedAmount, cancellationToken) ?? 0m;
        }

        var hasDoubleCountRisk = account.OpeningBalance.HasValue && openingLedgerAmount != 0m;
        decimal? legacyBalance = account.OpeningBalance.HasValue
            ? account.OpeningBalance.Value + legacyMovement
            : null;
        decimal? coreBalance = options.Value.ReadMode != FinancialReadMode.LegacyOnly && account.OpeningBalance.HasValue
            ? account.OpeningBalance.Value + coreMovement
            : null;
        var selectedBalance = options.Value.ReadMode switch
        {
            FinancialReadMode.FinancialCoreOnly => coreBalance,
            _ => legacyBalance
        };
        decimal? discrepancy = legacyBalance.HasValue && coreBalance.HasValue
            ? coreBalance.Value - legacyBalance.Value
            : null;

        return new FinancialAccountReadResult(
            account.Id,
            account.Name,
            account.LedgerStartAtUtc,
            account.CutoverAtUtc,
            account.OpeningBalance,
            legacyMovement,
            coreMovement,
            legacyBalance,
            coreBalance,
            selectedBalance,
            discrepancy,
            options.Value.ReadMode,
            discrepancy.HasValue && Math.Abs(discrepancy.Value) > options.Value.ReconciliationTolerance,
            hasDoubleCountRisk);
    }

    private FinancialDocumentReadResult BuildDocumentResult(
        FinancialDocumentType documentType,
        Guid documentId,
        decimal grossAmount,
        decimal legacySettled,
        decimal legacyScheduled,
        decimal coreSettled)
    {
        var selectedSettled = options.Value.ReadMode == FinancialReadMode.FinancialCoreOnly
            ? coreSettled
            : legacySettled;
        var discrepancy = coreSettled - legacySettled;
        return new FinancialDocumentReadResult(
            documentType,
            documentId,
            grossAmount,
            legacySettled,
            legacyScheduled,
            coreSettled,
            selectedSettled,
            Math.Max(0m, grossAmount - selectedSettled),
            discrepancy,
            options.Value.ReadMode,
            options.Value.ReadMode != FinancialReadMode.LegacyOnly &&
                Math.Abs(discrepancy) > options.Value.ReconciliationTolerance);
    }

    private async Task<decimal> ActiveSalesAllocationsAsync(
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        var original = await db.PaymentSalesAllocations
            .AsNoTracking()
            .Where(item => item.SalesInvoiceId == invoiceId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentSalesAllocations
            .AsNoTracking()
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.SalesInvoiceId == invoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActivePurchaseAllocationsAsync(
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        var original = await db.PaymentPurchaseAllocations
            .AsNoTracking()
            .Where(item => item.PurchaseInvoiceId == invoiceId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentPurchaseAllocations
            .AsNoTracking()
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.PurchaseInvoiceId == invoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }
}
