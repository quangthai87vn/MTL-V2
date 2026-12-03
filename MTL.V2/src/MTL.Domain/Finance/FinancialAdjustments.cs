using MTL.Domain.Common;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;

namespace MTL.Domain.Finance;

public sealed class CreditNote : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public Guid? SalesInvoiceId { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }
    public Guid? PurchaseInvoiceId { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public FinancialAdjustmentStatus Status { get; set; } = FinancialAdjustmentStatus.Posted;
    public Guid? ReversalOfCreditNoteId { get; set; }
    public CreditNote? ReversalOfCreditNote { get; set; }
    public CreditNote? ReversedByCreditNote { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class WriteOff : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public Guid? SalesInvoiceId { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }
    public Guid? PurchaseInvoiceId { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }
    public Guid? TradeInReceiptId { get; set; }
    public TradeInReceipt? TradeInReceipt { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public FinancialAdjustmentStatus Status { get; set; } = FinancialAdjustmentStatus.Posted;
    public Guid? ReversalOfWriteOffId { get; set; }
    public WriteOff? ReversalOfWriteOff { get; set; }
    public WriteOff? ReversedByWriteOff { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class DocumentOffset : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;
    public Guid TradeInReceiptId { get; set; }
    public TradeInReceipt TradeInReceipt { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public FinancialAdjustmentStatus Status { get; set; } = FinancialAdjustmentStatus.Posted;
    public Guid? ReversalOfDocumentOffsetId { get; set; }
    public DocumentOffset? ReversalOfDocumentOffset { get; set; }
    public DocumentOffset? ReversedByDocumentOffset { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class FinanceReceivable : CompanyOwnedEntity
{
    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;
    public Guid FinanceProviderId { get; set; }
    public InstallmentProvider FinanceProvider { get; set; } = null!;
    public decimal ApprovedGrossAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTimeOffset? DueAtUtc { get; set; }
    public FinanceReceivableStatus Status { get; set; } = FinanceReceivableStatus.Pending;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public ICollection<FinanceDisbursement> Disbursements { get; set; } = [];
}

public sealed class FinanceDisbursement : CompanyOwnedEntity
{
    public Guid FinanceReceivableId { get; set; }
    public FinanceReceivable FinanceReceivable { get; set; } = null!;
    public Guid PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;
    public decimal GrossAmount { get; set; }
    public decimal WithheldFeeAmount { get; set; }
    public decimal NetCashAmount { get; set; }
    public DateTimeOffset EffectiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PostedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public FinanceDisbursementStatus Status { get; set; } = FinanceDisbursementStatus.Posted;
    public string? BankReference { get; set; }
    public Guid? ReversalOfFinanceDisbursementId { get; set; }
    public FinanceDisbursement? ReversalOfFinanceDisbursement { get; set; }
    public FinanceDisbursement? ReversedByFinanceDisbursement { get; set; }
}
