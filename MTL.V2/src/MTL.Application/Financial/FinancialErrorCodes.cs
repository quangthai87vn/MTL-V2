namespace MTL.Application.Financial;

public static class FinancialErrorCodes
{
    public const string CoreDisabled = "financial_core_disabled";
    public const string ValidationFailed = "financial_validation_failed";
    public const string PermissionDenied = "financial_permission_denied";
    public const string PeriodClosed = "financial_period_closed";
    public const string ConcurrencyConflict = "financial_concurrency_conflict";
    public const string AllocationExceedsAvailable = "financial_allocation_exceeds_available";
    public const string RefundExceedsRefundable = "financial_refund_exceeds_refundable";
    public const string CrossCompanyReference = "financial_cross_company_reference";
    public const string IdempotencyKeyRequired = "idempotency_key_required";
    public const string IdempotencyFingerprintConflict = "idempotency_key_reused_with_different_payload";
    public const string ResourceStateInvalid = "financial_resource_state_invalid";
}

public sealed record FinancialError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string[]>? Details = null);
