using MTL.Domain.Common;
using MTL.Domain.Crm;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;

namespace MTL.Domain.Finance;

public sealed class Payment : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public PaymentKind Kind { get; set; } = PaymentKind.Receipt;
    public PaymentDirection Direction { get; set; } = PaymentDirection.Inbound;
    public FinancialBusinessSource BusinessSource { get; set; } = FinancialBusinessSource.Other;
    public FinancialPaymentPurpose Purpose { get; set; } = FinancialPaymentPurpose.Other;
    public FinancialPaymentMethod Method { get; set; } = FinancialPaymentMethod.Cash;
    public PaymentStatus Status { get; set; } = PaymentStatus.Draft;
    public FinancialPartyKind PartyKind { get; set; } = FinancialPartyKind.Other;
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }
    public Guid? FinanceProviderId { get; set; }
    public InstallmentProvider? FinanceProvider { get; set; }
    public string? CounterpartyName { get; set; }
    public Guid FinancialAccountId { get; set; }
    public PaymentAccount FinancialAccount { get; set; } = null!;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTimeOffset PaidAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PostedAtUtc { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public string? BankReference { get; set; }
    public string? Notes { get; set; }
    public string? Reason { get; set; }
    public string? CorrelationId { get; set; }
    public FinancialDataQualityStatus DataQualityStatus { get; set; } = FinancialDataQualityStatus.Verified;
    public Guid? ReversalOfPaymentId { get; set; }
    public Payment? ReversalOfPayment { get; set; }
    public Payment? ReversedByPayment { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public ICollection<PaymentSalesAllocation> SalesAllocations { get; set; } = [];
    public ICollection<PaymentPurchaseAllocation> PurchaseAllocations { get; set; } = [];
    public ICollection<PaymentTradeInAllocation> TradeInAllocations { get; set; } = [];
    public ICollection<FinancialLedgerEntry> LedgerEntries { get; set; } = [];
    public ICollection<PaymentRefund> Refunds { get; set; } = [];
    public PaymentRefund? RefundOf { get; set; }
}

public sealed class PaymentSalesAllocation : CompanyOwnedEntity
{
    public Guid PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;
    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;
    public decimal Amount { get; set; }
    public FinancialAllocationPurpose Purpose { get; set; } = FinancialAllocationPurpose.Settlement;
    public FinancialRecordStatus Status { get; set; } = FinancialRecordStatus.Posted;
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ConfirmedByUserId { get; set; }
    public Guid? ReversalOfAllocationId { get; set; }
    public PaymentSalesAllocation? ReversalOfAllocation { get; set; }
    public PaymentSalesAllocation? ReversedByAllocation { get; set; }
    public ICollection<PaymentRepairAllocationDetail> RepairDetails { get; set; } = [];
}

public sealed class PaymentPurchaseAllocation : CompanyOwnedEntity
{
    public Guid PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;
    public Guid PurchaseInvoiceId { get; set; }
    public PurchaseInvoice PurchaseInvoice { get; set; } = null!;
    public decimal Amount { get; set; }
    public FinancialAllocationPurpose Purpose { get; set; } = FinancialAllocationPurpose.Settlement;
    public FinancialRecordStatus Status { get; set; } = FinancialRecordStatus.Posted;
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ConfirmedByUserId { get; set; }
    public Guid? ReversalOfAllocationId { get; set; }
    public PaymentPurchaseAllocation? ReversalOfAllocation { get; set; }
    public PaymentPurchaseAllocation? ReversedByAllocation { get; set; }
}

public sealed class PaymentTradeInAllocation : CompanyOwnedEntity
{
    public Guid PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;
    public Guid TradeInReceiptId { get; set; }
    public TradeInReceipt TradeInReceipt { get; set; } = null!;
    public decimal Amount { get; set; }
    public FinancialAllocationPurpose Purpose { get; set; } = FinancialAllocationPurpose.Settlement;
    public FinancialRecordStatus Status { get; set; } = FinancialRecordStatus.Posted;
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset EnteredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ConfirmedByUserId { get; set; }
    public Guid? ReversalOfAllocationId { get; set; }
    public PaymentTradeInAllocation? ReversalOfAllocation { get; set; }
    public PaymentTradeInAllocation? ReversedByAllocation { get; set; }
}

public sealed class PaymentRepairAllocationDetail : CompanyOwnedEntity
{
    public Guid SalesInvoiceId { get; set; }
    public Guid PaymentSalesAllocationId { get; set; }
    public PaymentSalesAllocation PaymentSalesAllocation { get; set; } = null!;
    public Guid RepairOrderId { get; set; }
    public RepairOrder RepairOrder { get; set; } = null!;
    public decimal Amount { get; set; }
}

public sealed class PaymentSchedule : CompanyOwnedEntity
{
    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;
    public FinancialPartyKind PayerKind { get; set; } = FinancialPartyKind.Customer;
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? FinanceProviderId { get; set; }
    public InstallmentProvider? FinanceProvider { get; set; }
    public Guid? ExpectedFinancialAccountId { get; set; }
    public PaymentAccount? ExpectedFinancialAccount { get; set; }
    public FinancialPaymentPurpose Purpose { get; set; } = FinancialPaymentPurpose.Other;
    public FinancialPaymentMethod? ExpectedMethod { get; set; }
    public decimal ExpectedAmount { get; set; }
    public DateTimeOffset ExpectedAtUtc { get; set; }
    public PaymentScheduleStatus Status { get; set; } = PaymentScheduleStatus.Pending;
    public Guid? ActualPaymentId { get; set; }
    public Payment? ActualPayment { get; set; }
    public string? Notes { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}

public sealed class PaymentRefund : CompanyOwnedEntity
{
    public Guid OriginalPaymentId { get; set; }
    public Payment OriginalPayment { get; set; } = null!;
    public Guid RefundPaymentId { get; set; }
    public Payment RefundPayment { get; set; } = null!;
    public RefundSource Source { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreditNoteId { get; set; }
    public CreditNote? CreditNote { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}
