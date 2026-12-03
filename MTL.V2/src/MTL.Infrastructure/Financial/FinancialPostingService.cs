using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialPostingService(
    AppDbContext db,
    IFinancialClock clock) : IFinancialPostingService
{
    public FinancialLedgerEntry Stage(
        FinancialCommandContext context,
        FinancialLedgerPostingRequest request)
    {
        if (request.SignedAmount == 0m)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A ledger posting amount cannot be zero.");
        }

        if ((request.PaymentId.HasValue ? 1 : 0) + (request.InternalTransferId.HasValue ? 1 : 0) > 1)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A ledger entry cannot reference both a payment and an internal transfer.");
        }

        var now = clock.UtcNow;
        var entry = new FinancialLedgerEntry
        {
            CompanyId = context.CompanyId,
            FinancialAccountId = request.FinancialAccountId,
            FinancialPeriodId = request.FinancialPeriodId,
            TransactionGroupId = request.TransactionGroupId,
            SignedAmount = request.SignedAmount,
            Currency = request.Currency.Trim().ToUpperInvariant(),
            EntryType = request.EntryType,
            Status = FinancialRecordStatus.Posted,
            EffectiveAtUtc = request.EffectiveAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            PaymentId = request.PaymentId,
            InternalTransferId = request.InternalTransferId,
            ReversalOfLedgerEntryId = request.ReversalOfLedgerEntryId,
            Reason = request.Reason?.Trim()
        };
        db.FinancialLedgerEntries.Add(entry);
        return entry;
    }
}
