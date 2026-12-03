namespace MTL.Domain.Finance;

public enum FinancialAccountType
{
    Cash,
    Bank,
    EWallet,
    Other
}

public enum PaymentStatus
{
    Draft,
    Posted,
    PartiallyRefunded,
    Refunded,
    Reversed,
    Failed
}

public enum PaymentKind
{
    Receipt,
    Disbursement,
    Refund,
    Reversal
}

public enum PaymentDirection
{
    Inbound,
    Outbound
}

public enum FinancialBusinessSource
{
    Sale,
    Repair,
    Purchase,
    TradeIn,
    Other
}

public enum FinancialPaymentPurpose
{
    Deposit,
    ImmediatePayment,
    DebtCollection,
    Refund,
    Other
}

public enum FinancialPaymentMethod
{
    Cash,
    BankTransfer,
    Other
}

public enum FinancialPartyKind
{
    Customer,
    Supplier,
    FinanceProvider,
    Other
}

public enum FinancialDataQualityStatus
{
    Verified,
    Unverified,
    LegacyInferred,
    NeedsReview
}

public enum FinancialRecordStatus
{
    Posted,
    Reversed
}

public enum FinancialAllocationPurpose
{
    Deposit,
    Settlement,
    DebtCollection,
    CustomerCredit,
    Reversal
}

public enum PaymentScheduleStatus
{
    Pending,
    Received,
    Cancelled,
    Overdue
}

public enum RefundSource
{
    UnallocatedPayment,
    CustomerCredit,
    DocumentOverpayment
}

public enum FinancialLedgerEntryType
{
    Receipt,
    Disbursement,
    Refund,
    Reversal,
    TransferIn,
    TransferOut,
    OpeningBalance,
    Adjustment
}

public enum InternalTransferStatus
{
    Draft,
    Posted,
    Reversed,
    Failed
}

public enum RevenueEventType
{
    Recognition,
    Adjustment,
    Reversal
}

public enum FinancialPeriodScope
{
    Company,
    FinancialAccount
}

public enum FinancialPeriodStatus
{
    Open,
    Closed,
    Reopened
}

public enum DailyCashClosingStatus
{
    Draft,
    Closed,
    Approved,
    Reopened
}

public enum IdempotencyRequestStatus
{
    Processing,
    Succeeded,
    FailedFinal
}

public enum FinancialAdjustmentStatus
{
    Posted,
    Reversed
}

public enum FinanceReceivableStatus
{
    Pending,
    PartiallySettled,
    Settled,
    Cancelled
}

public enum FinanceDisbursementStatus
{
    Posted,
    Reversed
}

public enum LegacyFinancialSource
{
    SalesPayment,
    PurchasePayment
}

public enum LegacyFinancialDecisionType
{
    MapToFinancialAccount,
    Exclude
}
