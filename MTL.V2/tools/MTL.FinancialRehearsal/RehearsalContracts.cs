using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Sales;

namespace MTL.FinancialRehearsal;

public enum FinancialBackfillTarget
{
    IsolatedCopy,
    Production
}

public sealed record FinancialRehearsalManifest(
    string BatchId,
    Guid CompanyId,
    DateTimeOffset AsOfUtc,
    DateTimeOffset CutoverEffectiveAtUtc,
    string ReconciliationApprovalReference,
    IReadOnlyCollection<FinancialAccountResolution> Accounts,
    IReadOnlyCollection<LegacyPaymentMappingRule> PaymentMappings,
    IReadOnlyCollection<LegacyPaymentExclusion> Exclusions);

public sealed record FinancialAccountResolution(
    Guid Id,
    bool CreateIfMissing,
    string Code,
    string Name,
    FinancialAccountType AccountType,
    string Currency,
    decimal? OpeningBalance,
    DateTimeOffset LedgerStartAtUtc,
    DateTimeOffset CutoverAtUtc,
    string ReconciliationReference,
    string EvidenceReference);

public sealed record LegacyPaymentMappingRule(
    LegacyFinancialSource Source,
    PaymentMethod Method,
    Guid FinancialAccountId,
    string Reason,
    string EvidenceReference);

public sealed record LegacyPaymentExclusion(
    LegacyFinancialSource Source,
    Guid LegacyRecordId,
    string Reason,
    string EvidenceReference);

public sealed record RehearsalCandidatePlan(
    LegacyFinancialSource Source,
    Guid LegacyRecordId,
    Guid DocumentId,
    Guid? ResolvedFinancialAccountId,
    decimal Amount,
    DateTimeOffset EffectiveAtUtc,
    bool IsScheduled,
    LegacyFinancialDataClassification Classification,
    string Reason);

public sealed record RehearsalPlanSummary(
    int VerifiedCount,
    decimal VerifiedAmount,
    int ScheduledCount,
    decimal ScheduledAmount,
    int ExcludedCount,
    decimal ExcludedAmount,
    int NeedsReviewCount,
    decimal NeedsReviewAmount,
    int InvalidCount,
    decimal InvalidAmount);

public sealed record FinancialRehearsalExecutionReport(
    string BatchId,
    string DatabaseName,
    bool Applied,
    DateTimeOffset GeneratedAtUtc,
    string SourceFingerprint,
    RehearsalPlanSummary PlanSummary,
    IReadOnlyCollection<RehearsalCandidatePlan> ReviewCandidates,
    int PaymentsInserted,
    int AllocationsInserted,
    int LedgerEntriesInserted,
    int SchedulesInserted,
    int DecisionsInserted,
    int StaleP03RecordsDetected,
    int PaymentsRetired,
    int AllocationsRetired,
    int LedgerEntriesRetired,
    int SchedulesRetired,
    int DecisionsRetired,
    IReadOnlyCollection<string> PlanBlockers,
    FinancialReconciliationReport? Reconciliation);
