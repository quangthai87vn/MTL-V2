using MTL.Application.Financial;
using Xunit;

namespace MTL.Application.Tests;

public sealed class FinancialInvariantCalculatorTests
{
    [Fact]
    public void FinancialCoreFeature_IsDisabledByDefault()
    {
        var options = new FinancialCoreOptions();

        Assert.False(options.Enabled);
        Assert.Equal("FinancialCore", FinancialCoreOptions.SectionName);
        Assert.Equal(FinancialReadMode.LegacyOnly, options.ReadMode);
        Assert.Equal(FinancialWriteMode.Legacy, options.WriteMode);
        Assert.Null(options.CutoverEffectiveAtUtc);
        Assert.Null(options.ReconciliationApprovalReference);
    }

    [Fact]
    public void UnallocatedAmount_SubtractsAllocationsRefundsAndInvalidatedAmount()
    {
        var result = FinancialInvariantCalculator.CalculateUnallocated(
            paymentAmount: 100m,
            activeAllocatedAmount: 60m,
            refundFromUnallocatedAmount: 10m,
            invalidatedAmount: 5m);

        Assert.Equal(25m, result);
    }

    [Fact]
    public void UnallocatedAmount_RejectsOverConsumption()
    {
        var exception = Assert.Throws<FinancialInvariantViolationException>(() =>
            FinancialInvariantCalculator.CalculateUnallocated(100m, 80m, 15m, 10m));

        Assert.Equal(FinancialErrorCodes.AllocationExceedsAvailable, exception.Code);
    }

    [Fact]
    public void DocumentPosition_SeparatesOutstandingFromOverpayment()
    {
        var outstanding = FinancialInvariantCalculator.CalculateDocumentPosition(
            grossObligation: 100m,
            activeCreditNotes: 10m,
            activeWriteOffs: 5m,
            activePaymentAllocations: 60m,
            activeDocumentOffsets: 10m);
        var overpaid = FinancialInvariantCalculator.CalculateDocumentPosition(
            grossObligation: 100m,
            activeCreditNotes: 20m,
            activeWriteOffs: 0m,
            activePaymentAllocations: 90m,
            activeDocumentOffsets: 0m);

        Assert.Equal(new DocumentFinancialPosition(15m, 0m), outstanding);
        Assert.Equal(new DocumentFinancialPosition(0m, 10m), overpaid);
    }

    [Fact]
    public void RefundableAmount_RejectsRefundAndReversalAboveEligibleAmount()
    {
        var exception = Assert.Throws<FinancialInvariantViolationException>(() =>
            FinancialInvariantCalculator.CalculateRefundable(100m, 70m, 40m));

        Assert.Equal(FinancialErrorCodes.RefundExceedsRefundable, exception.Code);
    }

    [Fact]
    public void AccountBalance_UsesOpeningBalanceAndSignedPostedEntries()
    {
        var result = FinancialInvariantCalculator.CalculateAccountBalance(
            openingBalance: 1_000m,
            postedSignedLedgerAmounts: [500m, -200m, 50m]);

        Assert.Equal(1_350m, result);
    }

    [Fact]
    public void Revenue_UsesRecognitionAdjustmentAndReversalIndependentlyFromCash()
    {
        var result = FinancialInvariantCalculator.CalculateRevenue(
            recognizedAmount: 1_000m,
            adjustmentAmount: 100m,
            reversedAmount: 250m);

        Assert.Equal(850m, result);
    }
}
