using MTL.Domain.Common;
using MTL.Domain.Sales;

namespace MTL.Domain.Finance;

public sealed class FinancialLedgerEntry : CompanyOwnedEntity
{
    public Guid FinancialAccountId { get; set; }
    public PaymentAccount FinancialAccount { get; set; } = null!;
    public Guid FinancialPeriodId { get; set; }
    public FinancialPeriod FinancialPeriod { get; set; } = null!;
    public Guid TransactionGroupId { get; set; }
    public decimal SignedAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public FinancialLedgerEntryType EntryType { get; set; }
    public FinancialRecordStatus Status { get; set; } = FinancialRecordStatus.Posted;
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? PaymentId { get; set; }
    public Payment? Payment { get; set; }
    public Guid? InternalTransferId { get; set; }
    public InternalTransfer? InternalTransfer { get; set; }
    public Guid? ReversalOfLedgerEntryId { get; set; }
    public FinancialLedgerEntry? ReversalOfLedgerEntry { get; set; }
    public FinancialLedgerEntry? ReversedByLedgerEntry { get; set; }
    public string? Reason { get; set; }
    public FinancialDataQualityStatus DataQualityStatus { get; set; } = FinancialDataQualityStatus.Verified;
}

public sealed class InternalTransfer : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public Guid FromFinancialAccountId { get; set; }
    public PaymentAccount FromFinancialAccount { get; set; } = null!;
    public Guid ToFinancialAccountId { get; set; }
    public PaymentAccount ToFinancialAccount { get; set; } = null!;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public InternalTransferStatus Status { get; set; } = InternalTransferStatus.Draft;
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PostedAtUtc { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public Guid? ReversalOfInternalTransferId { get; set; }
    public InternalTransfer? ReversalOfInternalTransfer { get; set; }
    public InternalTransfer? ReversedByInternalTransfer { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public ICollection<FinancialLedgerEntry> LedgerEntries { get; set; } = [];
}

public sealed class RevenueEvent : CompanyOwnedEntity
{
    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;
    public Guid? RepairOrderId { get; set; }
    public RepairOrder? RepairOrder { get; set; }
    public RevenueEventType EventType { get; set; }
    public FinancialRecordStatus Status { get; set; } = FinancialRecordStatus.Posted;
    public decimal Amount { get; set; }
    public DateTimeOffset RevenueDateUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ReversalOfRevenueEventId { get; set; }
    public RevenueEvent? ReversalOfRevenueEvent { get; set; }
    public RevenueEvent? ReversedByRevenueEvent { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public string? Reason { get; set; }
}

public sealed class FinancialPeriod : CompanyOwnedEntity
{
    public FinancialPeriodScope Scope { get; set; } = FinancialPeriodScope.Company;
    public Guid? FinancialAccountId { get; set; }
    public PaymentAccount? FinancialAccount { get; set; }
    public DateOnly BusinessDate { get; set; }
    public FinancialPeriodStatus Status { get; set; } = FinancialPeriodStatus.Open;
    public Guid? ClosedByUserId { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public Guid? ReopenedByUserId { get; set; }
    public DateTimeOffset? ReopenedAtUtc { get; set; }
    public string? CloseReason { get; set; }
    public string? ReopenReason { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public ICollection<FinancialLedgerEntry> LedgerEntries { get; set; } = [];
}

public sealed class DailyCashClosing : CompanyOwnedEntity
{
    public Guid FinancialAccountId { get; set; }
    public PaymentAccount FinancialAccount { get; set; } = null!;
    public Guid FinancialPeriodId { get; set; }
    public FinancialPeriod FinancialPeriod { get; set; } = null!;
    public DateOnly BusinessDate { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal TotalInflow { get; set; }
    public decimal TotalOutflow { get; set; }
    public decimal TransferIn { get; set; }
    public decimal TransferOut { get; set; }
    public decimal LedgerClosingBalance { get; set; }
    public decimal? CountedAmount { get; set; }
    public decimal? Difference { get; set; }
    public string? DifferenceReason { get; set; }
    public DailyCashClosingStatus Status { get; set; } = DailyCashClosingStatus.Draft;
    public Guid? ClosedByUserId { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public Guid? ReopenedByUserId { get; set; }
    public DateTimeOffset? ReopenedAtUtc { get; set; }
    public string? ReopenReason { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}

public sealed class IdempotencyRequest : CompanyOwnedEntity
{
    public string Scope { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string PayloadFingerprint { get; set; } = string.Empty;
    public IdempotencyRequestStatus Status { get; set; } = IdempotencyRequestStatus.Processing;
    public string? ResourceType { get; set; }
    public Guid? ResourceId { get; set; }
    public int? HttpStatusCode { get; set; }
    public string? ResponseJson { get; set; }
    public string? ErrorCode { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}
