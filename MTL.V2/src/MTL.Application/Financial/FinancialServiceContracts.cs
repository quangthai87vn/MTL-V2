using MTL.Domain.Finance;

namespace MTL.Application.Financial;

public sealed record FinancialPartyReference(
    FinancialPartyKind Kind,
    Guid? CustomerId = null,
    Guid? SupplierId = null,
    Guid? FinanceProviderId = null,
    string? CounterpartyName = null);

public sealed record RepairAllocationRequest(
    Guid RepairOrderId,
    decimal Amount);

public sealed record SalesPaymentAllocationRequest(
    Guid SalesInvoiceId,
    decimal Amount,
    FinancialAllocationPurpose Purpose,
    IReadOnlyCollection<RepairAllocationRequest>? RepairDetails = null);

public sealed record PurchasePaymentAllocationRequest(
    Guid PurchaseInvoiceId,
    decimal Amount,
    FinancialAllocationPurpose Purpose);

public sealed record TradeInPaymentAllocationRequest(
    Guid TradeInReceiptId,
    decimal Amount,
    FinancialAllocationPurpose Purpose);

public sealed record PostPaymentCommand(
    string Number,
    PaymentKind Kind,
    PaymentDirection Direction,
    FinancialBusinessSource BusinessSource,
    FinancialPaymentPurpose Purpose,
    FinancialPaymentMethod Method,
    FinancialPartyReference Party,
    Guid FinancialAccountId,
    decimal Amount,
    string Currency,
    DateTimeOffset PaidAtUtc,
    string? BankReference = null,
    string? Notes = null,
    IReadOnlyCollection<SalesPaymentAllocationRequest>? SalesAllocations = null,
    IReadOnlyCollection<PurchasePaymentAllocationRequest>? PurchaseAllocations = null,
    IReadOnlyCollection<TradeInPaymentAllocationRequest>? TradeInAllocations = null);

public sealed record PaymentPositionResult(
    Guid PaymentId,
    string Number,
    PaymentStatus Status,
    decimal Amount,
    decimal AllocatedAmount,
    decimal RefundedAmount,
    decimal UnallocatedAmount,
    Guid? LedgerEntryId);

public sealed record FinancialLedgerPostingRequest(
    Guid FinancialAccountId,
    Guid FinancialPeriodId,
    Guid TransactionGroupId,
    decimal SignedAmount,
    string Currency,
    FinancialLedgerEntryType EntryType,
    DateTimeOffset EffectiveAtUtc,
    Guid? PaymentId = null,
    Guid? InternalTransferId = null,
    Guid? ReversalOfLedgerEntryId = null,
    string? Reason = null);

public enum PaymentAllocationTargetType
{
    SalesInvoice,
    PurchaseInvoice,
    TradeInReceipt
}

public sealed record AllocatePaymentCommand(
    Guid PaymentId,
    PaymentAllocationTargetType TargetType,
    Guid TargetId,
    decimal Amount,
    FinancialAllocationPurpose Purpose,
    DateTimeOffset EffectiveAtUtc,
    IReadOnlyCollection<RepairAllocationRequest>? RepairDetails = null);

public sealed record RefundPaymentCommand(
    Guid OriginalPaymentId,
    string RefundNumber,
    Guid FinancialAccountId,
    decimal Amount,
    FinancialPaymentMethod Method,
    RefundSource Source,
    DateTimeOffset PaidAtUtc,
    string Reason,
    Guid? CreditNoteId = null,
    string? BankReference = null,
    string? Notes = null);

public sealed record ReversePaymentCommand(
    Guid OriginalPaymentId,
    string ReversalNumber,
    DateTimeOffset EffectiveAtUtc,
    string Reason);

public sealed record PostInternalTransferCommand(
    string Number,
    Guid FromFinancialAccountId,
    Guid ToFinancialAccountId,
    decimal Amount,
    string Currency,
    DateTimeOffset EffectiveAtUtc,
    string Reason);

public sealed record ReverseInternalTransferCommand(
    Guid OriginalTransferId,
    string ReversalNumber,
    DateTimeOffset EffectiveAtUtc,
    string Reason);

public sealed record InternalTransferResult(
    Guid TransferId,
    string Number,
    InternalTransferStatus Status,
    decimal Amount,
    Guid TransactionGroupId,
    IReadOnlyCollection<Guid> LedgerEntryIds);

public sealed record RecognizeRevenueCommand(
    Guid SalesInvoiceId,
    Guid? RepairOrderId,
    decimal Amount,
    DateTimeOffset RevenueDateUtc,
    string? Reason = null);

public sealed record AdjustRevenueCommand(
    Guid SalesInvoiceId,
    Guid? RepairOrderId,
    decimal Amount,
    DateTimeOffset RevenueDateUtc,
    string Reason);

public sealed record ReverseRevenueCommand(
    Guid OriginalRevenueEventId,
    DateTimeOffset RevenueDateUtc,
    string Reason);

public sealed record RevenueEventResult(
    Guid RevenueEventId,
    RevenueEventType EventType,
    FinancialRecordStatus Status,
    decimal Amount,
    DateTimeOffset RevenueDateUtc);

public sealed record CloseFinancialPeriodCommand(
    FinancialPeriodScope Scope,
    DateOnly BusinessDate,
    Guid? FinancialAccountId,
    decimal? CountedAmount,
    string? DifferenceReason);

public sealed record ReopenFinancialPeriodCommand(
    Guid FinancialPeriodId,
    string Reason);

public sealed record FinancialPeriodResult(
    Guid FinancialPeriodId,
    FinancialPeriodScope Scope,
    DateOnly BusinessDate,
    Guid? FinancialAccountId,
    FinancialPeriodStatus Status,
    Guid? DailyCashClosingId,
    decimal? LedgerClosingBalance,
    decimal? CountedAmount,
    decimal? Difference);

public interface IPaymentService
{
    Task<FinancialCommandExecution<PaymentPositionResult>> PostAsync(
        FinancialCommandContext context,
        PostPaymentCommand command,
        CancellationToken cancellationToken = default);
}

public interface IFinancialPostingService
{
    FinancialLedgerEntry Stage(
        FinancialCommandContext context,
        FinancialLedgerPostingRequest request);
}

public interface IPaymentAllocationService
{
    Task<FinancialCommandExecution<PaymentPositionResult>> AllocateAsync(
        FinancialCommandContext context,
        AllocatePaymentCommand command,
        CancellationToken cancellationToken = default);
}

public sealed record CorrectedReceipt(Guid PaymentId, Guid AccountId, string Name, decimal Amount);
public sealed record ReceiptPart(Guid AccountId, decimal Amount);

public interface IPaymentAdjustmentService
{
    Task<IReadOnlyList<CorrectedReceipt>> CorrectSalesSourceAsync(FinancialCommandContext context, Guid invoiceId, Guid paymentId,
        IReadOnlyList<ReceiptPart> parts, string reason, IPaymentService payments, CancellationToken ct);

    Task<FinancialCommandExecution<PaymentPositionResult>> RefundAsync(
        FinancialCommandContext context,
        RefundPaymentCommand command,
        CancellationToken cancellationToken = default);

    Task<FinancialCommandExecution<PaymentPositionResult>> ReverseAsync(
        FinancialCommandContext context,
        ReversePaymentCommand command,
        CancellationToken cancellationToken = default);
}

public interface IInternalTransferService
{
    Task<FinancialCommandExecution<InternalTransferResult>> PostAsync(
        FinancialCommandContext context,
        PostInternalTransferCommand command,
        CancellationToken cancellationToken = default);

    Task<FinancialCommandExecution<InternalTransferResult>> ReverseAsync(
        FinancialCommandContext context,
        ReverseInternalTransferCommand command,
        CancellationToken cancellationToken = default);
}

public interface IRevenueRecognitionService
{
    Task<FinancialCommandExecution<RevenueEventResult>> RecognizeAsync(
        FinancialCommandContext context,
        RecognizeRevenueCommand command,
        CancellationToken cancellationToken = default);

    Task<FinancialCommandExecution<RevenueEventResult>> AdjustAsync(
        FinancialCommandContext context,
        AdjustRevenueCommand command,
        CancellationToken cancellationToken = default);

    Task<FinancialCommandExecution<RevenueEventResult>> ReverseAsync(
        FinancialCommandContext context,
        ReverseRevenueCommand command,
        CancellationToken cancellationToken = default);
}

public interface IFinancialPeriodService
{
    Task<FinancialCommandExecution<FinancialPeriodResult>> CloseAsync(
        FinancialCommandContext context,
        CloseFinancialPeriodCommand command,
        CancellationToken cancellationToken = default);

    Task<FinancialCommandExecution<FinancialPeriodResult>> ReopenAsync(
        FinancialCommandContext context,
        ReopenFinancialPeriodCommand command,
        CancellationToken cancellationToken = default);
}
