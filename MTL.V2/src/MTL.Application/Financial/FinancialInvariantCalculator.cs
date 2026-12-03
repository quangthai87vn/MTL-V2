namespace MTL.Application.Financial;

public readonly record struct DocumentFinancialPosition(
    decimal OutstandingAmount,
    decimal OverpaymentAmount);

public static class FinancialInvariantCalculator
{
    public static decimal CalculateUnallocated(
        decimal paymentAmount,
        decimal activeAllocatedAmount,
        decimal refundFromUnallocatedAmount,
        decimal invalidatedAmount)
    {
        EnsureNonNegative(
            paymentAmount,
            activeAllocatedAmount,
            refundFromUnallocatedAmount,
            invalidatedAmount);

        var consumed = activeAllocatedAmount + refundFromUnallocatedAmount + invalidatedAmount;
        if (consumed > paymentAmount)
        {
            throw new FinancialInvariantViolationException(
                FinancialErrorCodes.AllocationExceedsAvailable,
                "Allocated, refunded and invalidated amounts exceed the payment amount.");
        }

        return paymentAmount - consumed;
    }

    public static DocumentFinancialPosition CalculateDocumentPosition(
        decimal grossObligation,
        decimal activeCreditNotes,
        decimal activeWriteOffs,
        decimal activePaymentAllocations,
        decimal activeDocumentOffsets)
    {
        EnsureNonNegative(
            grossObligation,
            activeCreditNotes,
            activeWriteOffs,
            activePaymentAllocations,
            activeDocumentOffsets);

        var obligationReductions = activeCreditNotes + activeWriteOffs;
        if (obligationReductions > grossObligation)
        {
            throw new FinancialInvariantViolationException(
                FinancialErrorCodes.ValidationFailed,
                "Credit notes and write-offs exceed the gross document obligation.");
        }

        var netObligation = grossObligation - obligationReductions;
        var settlement = activePaymentAllocations + activeDocumentOffsets;

        return settlement <= netObligation
            ? new DocumentFinancialPosition(netObligation - settlement, 0m)
            : new DocumentFinancialPosition(0m, settlement - netObligation);
    }

    public static decimal CalculateRefundable(
        decimal eligibleReceivedAmount,
        decimal postedRefundAmount,
        decimal reversedAmount)
    {
        EnsureNonNegative(eligibleReceivedAmount, postedRefundAmount, reversedAmount);

        var consumed = postedRefundAmount + reversedAmount;
        if (consumed > eligibleReceivedAmount)
        {
            throw new FinancialInvariantViolationException(
                FinancialErrorCodes.RefundExceedsRefundable,
                "Refunded and reversed amounts exceed the eligible received amount.");
        }

        return eligibleReceivedAmount - consumed;
    }

    public static decimal CalculateAccountBalance(
        decimal openingBalance,
        IEnumerable<decimal> postedSignedLedgerAmounts)
    {
        ArgumentNullException.ThrowIfNull(postedSignedLedgerAmounts);
        return openingBalance + postedSignedLedgerAmounts.Sum();
    }

    public static decimal CalculateRevenue(
        decimal recognizedAmount,
        decimal adjustmentAmount,
        decimal reversedAmount)
    {
        EnsureNonNegative(recognizedAmount, reversedAmount);
        var result = recognizedAmount + adjustmentAmount - reversedAmount;
        if (result < 0m)
        {
            throw new FinancialInvariantViolationException(
                FinancialErrorCodes.ValidationFailed,
                "Revenue reversals exceed recognized revenue and adjustments.");
        }

        return result;
    }

    private static void EnsureNonNegative(params decimal[] values)
    {
        if (values.Any(value => value < 0m))
        {
            throw new FinancialInvariantViolationException(
                FinancialErrorCodes.ValidationFailed,
                "Financial amounts must not be negative.");
        }
    }
}

public sealed class FinancialInvariantViolationException(
    string code,
    string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
