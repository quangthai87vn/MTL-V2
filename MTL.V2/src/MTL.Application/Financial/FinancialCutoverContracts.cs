using MTL.Domain.Finance;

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

public sealed record FinancialDocumentPaymentDraft(
    FinancialPaymentMethod Method,
    Guid? FinancialAccountId,
    decimal Amount,
    DateTimeOffset PaidAtUtc,
    string? Reference = null,
    string? Notes = null);

public sealed record FinancialDocumentPaymentItem(
    Guid Id,
    FinancialPaymentMethod Method,
    Guid? FinancialAccountId,
    string? FinancialAccountName,
    decimal Amount,
    DateTimeOffset EffectiveAtUtc,
    bool IsScheduled,
    string? Reference,
    string? Notes,
    bool IsRefund = false)
{
    public string? BankName { get; init; }
}

public sealed record FinancialDocumentPaymentState(
    decimal SettledAmount,
    decimal ScheduledAmount,
    IReadOnlyList<FinancialDocumentPaymentItem> Items);

public sealed record FinancialDocumentRequestClaim(
    Guid Id,
    bool IsReplay,
    Guid? ResourceId);

public sealed record FinancialSalesPaymentRequest(
    Guid SalesInvoiceId,
    Guid? CustomerId,
    string CustomerName,
    string InvoiceNumber,
    FinancialBusinessSource BusinessSource,
    FinancialPaymentPurpose Purpose,
    IReadOnlyList<FinancialDocumentPaymentDraft> Payments,
    string IdempotencyKey,
    string CorrelationId);

public sealed record FinancialPurchasePaymentRequest(
    Guid PurchaseInvoiceId,
    Guid SupplierId,
    string InvoiceNumber,
    IReadOnlyList<FinancialDocumentPaymentDraft> Payments,
    string IdempotencyKey,
    string CorrelationId);

public sealed record FinancialSalesScheduleRequest(
    Guid SalesInvoiceId,
    Guid? CustomerId,
    Guid? FinanceProviderId,
    Guid ExpectedFinancialAccountId,
    decimal ExpectedAmount,
    DateTimeOffset ExpectedAtUtc,
    string? Notes);

public sealed record TradeInPosition(decimal Outstanding, decimal Offset, bool HasHistory,
    IReadOnlyList<FinancialDocumentPaymentItem> Payments);

public sealed record FinancialTradeInRequest(Guid ReceiptId, Guid CustomerId, string Number,
    IReadOnlyList<FinancialDocumentPaymentDraft> Payments, string IdempotencyKey, string CorrelationId);

public interface IFinancialDocumentPaymentGateway
{
    Task<TradeInPosition> GetTradeInAsync(Guid receiptId, CancellationToken cancellationToken = default);
    Task PostTradeInAsync(FinancialTradeInRequest request, CancellationToken cancellationToken = default);

    bool IsFinancialCoreWriter { get; }

    Task<FinancialDocumentRequestClaim> BeginDocumentRequestAsync(
        string scope,
        string idempotencyKey,
        object payload,
        CancellationToken cancellationToken = default);

    Task CompleteDocumentRequestAsync(
        Guid claimId,
        Guid resourceId,
        CancellationToken cancellationToken = default);

    Task<FinancialDocumentPaymentState> GetSalesAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default);

    Task<FinancialDocumentPaymentState> GetPurchaseAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken = default);

    Task<FinancialDocumentPaymentState> PostSalesAsync(
        FinancialSalesPaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<FinancialDocumentPaymentState> PostPurchaseAsync(
        FinancialPurchasePaymentRequest request,
        CancellationToken cancellationToken = default);

    Task ReplacePendingSalesScheduleAsync(
        FinancialSalesScheduleRequest? request,
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default);
}

public interface IFinancialReconciliationService
{
    Task<FinancialReconciliationReport> BuildReportAsync(
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}
