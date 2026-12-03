namespace MTL.Application.Financial;

public enum FinancialDocumentType
{
    SalesInvoice,
    PurchaseInvoice
}

public enum LegacyFinancialRecordKind
{
    ActualReceipt,
    ActualDisbursement,
    ScheduledReceipt
}

public enum LegacyFinancialDataClassification
{
    Verified,
    Scheduled,
    Excluded,
    NeedsReview,
    Invalid
}

public sealed record LegacyFinancialWriteDecision(
    bool IsAllowed,
    string Code,
    string Message);

public sealed record FinancialDocumentReadResult(
    FinancialDocumentType DocumentType,
    Guid DocumentId,
    decimal GrossAmount,
    decimal LegacySettledAmount,
    decimal LegacyScheduledAmount,
    decimal FinancialCoreSettledAmount,
    decimal SelectedSettledAmount,
    decimal SelectedOutstandingAmount,
    decimal Discrepancy,
    FinancialReadMode ReadMode,
    bool HasDiscrepancy);

public sealed record FinancialAccountReadResult(
    Guid FinancialAccountId,
    string AccountName,
    DateTimeOffset? LedgerStartAtUtc,
    DateTimeOffset? CutoverAtUtc,
    decimal? OpeningBalance,
    decimal LegacyNetMovement,
    decimal FinancialCoreNetMovement,
    decimal? LegacyBalance,
    decimal? FinancialCoreBalance,
    decimal? SelectedBalance,
    decimal? Discrepancy,
    FinancialReadMode ReadMode,
    bool HasDiscrepancy,
    bool HasOpeningBalanceDoubleCountRisk);

public sealed record LegacyFinancialCandidate(
    LegacyFinancialRecordKind Kind,
    Guid LegacyRecordId,
    FinancialDocumentType DocumentType,
    Guid DocumentId,
    Guid? FinancialAccountId,
    decimal Amount,
    DateTimeOffset EffectiveAtUtc,
    LegacyFinancialDataClassification Classification,
    string Reason);

public sealed record LegacyFinancialCandidateSummary(
    int VerifiedCount,
    decimal VerifiedAmount,
    int ScheduledCount,
    decimal ScheduledAmount,
    int NeedsReviewCount,
    decimal NeedsReviewAmount,
    int InvalidCount,
    decimal InvalidAmount,
    int ExcludedCount,
    decimal ExcludedAmount);

public sealed record FinancialAccountReconciliation(
    Guid FinancialAccountId,
    string AccountName,
    decimal? OpeningBalance,
    DateTimeOffset? LedgerStartAtUtc,
    DateTimeOffset? CutoverAtUtc,
    string? ReconciliationReference,
    decimal LegacyNetMovement,
    decimal FinancialCoreNetMovement,
    decimal? LegacyBalance,
    decimal? FinancialCoreBalance,
    decimal? Difference,
    bool HasOpeningBalanceDoubleCountRisk,
    bool IsReady,
    IReadOnlyCollection<string> Issues);

public sealed record FinancialReconciliationReport(
    DateTimeOffset GeneratedAtUtc,
    DateTimeOffset AsOfUtc,
    FinancialReadMode ReadMode,
    FinancialWriteMode WriteMode,
    LegacyFinancialCandidateSummary CandidateSummary,
    IReadOnlyCollection<FinancialAccountReconciliation> Accounts,
    IReadOnlyCollection<LegacyFinancialCandidate> ReviewCandidates,
    IReadOnlyCollection<string> Blockers,
    bool IsCutoverReady);

public interface ILegacyFinancialWriteGuard
{
    LegacyFinancialWriteDecision Check(DateTimeOffset effectiveAtUtc, string operation);
}

public interface IFinancialReadService
{
    Task<FinancialDocumentReadResult> GetSalesDocumentAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default);

    Task<FinancialDocumentReadResult> GetPurchaseDocumentAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken = default);

    Task<FinancialAccountReadResult> GetAccountAsync(
        Guid financialAccountId,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}

public interface IFinancialReconciliationService
{
    Task<FinancialReconciliationReport> BuildReportAsync(
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}
