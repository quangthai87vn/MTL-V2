using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed record PaymentPositionSnapshot(
    decimal AllocatedAmount,
    decimal RefundedAmount,
    decimal UnallocatedAmount,
    Guid? LedgerEntryId);

internal sealed class FinancialPositionReader(AppDbContext db)
{
    public async Task<PaymentPositionSnapshot> GetPaymentPositionAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        var salesAllocated = await ActiveSalesAllocationsForPaymentAsync(payment.Id, cancellationToken);
        var purchaseAllocated = await ActivePurchaseAllocationsForPaymentAsync(payment.Id, cancellationToken);
        var tradeInAllocated = await ActiveTradeInAllocationsForPaymentAsync(payment.Id, cancellationToken);
        var allocated = salesAllocated + purchaseAllocated + tradeInAllocated;
        var refunded = await db.PaymentRefunds
            .Where(item => item.OriginalPaymentId == payment.Id &&
                item.RefundPayment.Status != PaymentStatus.Reversed &&
                item.RefundPayment.Status != PaymentStatus.Failed)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var refundFromUnallocated = await db.PaymentRefunds
            .Where(item => item.OriginalPaymentId == payment.Id &&
                item.Source != RefundSource.DocumentOverpayment &&
                item.RefundPayment.Status != PaymentStatus.Reversed &&
                item.RefundPayment.Status != PaymentStatus.Failed)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var unallocated = payment.Status == PaymentStatus.Reversed || payment.Kind == PaymentKind.Reversal
            ? 0m
            : FinancialInvariantCalculator.CalculateUnallocated(
                payment.Amount,
                allocated,
                refundFromUnallocated,
                0m);
        var ledgerEntryId = await db.FinancialLedgerEntries
            .Where(item => item.PaymentId == payment.Id)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken);

        return new PaymentPositionSnapshot(allocated, refunded, unallocated, ledgerEntryId);
    }

    public async Task<decimal> GetSalesOutstandingAsync(Guid salesInvoiceId, CancellationToken cancellationToken)
    {
        return (await GetSalesDocumentPositionAsync(salesInvoiceId, cancellationToken)).OutstandingAmount;
    }

    public async Task<DocumentFinancialPosition> GetSalesDocumentPositionAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken)
    {
        var gross = await db.SalesInvoices
            .Where(item => item.Id == salesInvoiceId)
            .Select(item => item.TotalAmount)
            .SingleAsync(cancellationToken);
        var credits = await ActiveCreditNotesAsync(salesInvoiceId, null, cancellationToken);
        var writeOffs = await ActiveWriteOffsAsync(salesInvoiceId, null, null, cancellationToken);
        var allocations = await ActiveSalesAllocationsForDocumentAsync(salesInvoiceId, cancellationToken);
        var refunds = await ActiveSalesDocumentRefundsAsync(salesInvoiceId, cancellationToken);
        var offsets = await ActiveOffsetsForSalesAsync(salesInvoiceId, cancellationToken);
        return FinancialInvariantCalculator.CalculateDocumentPosition(
            gross,
            credits,
            writeOffs,
            Math.Max(0m, allocations - refunds),
            offsets);
    }

    public async Task<decimal> GetPurchaseOutstandingAsync(Guid purchaseInvoiceId, CancellationToken cancellationToken)
    {
        return (await GetPurchaseDocumentPositionAsync(purchaseInvoiceId, cancellationToken)).OutstandingAmount;
    }

    public async Task<DocumentFinancialPosition> GetPurchaseDocumentPositionAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken)
    {
        var gross = await db.PurchaseInvoices
            .Where(item => item.Id == purchaseInvoiceId)
            .Select(item => item.TotalAmount)
            .SingleAsync(cancellationToken);
        var credits = await ActiveCreditNotesAsync(null, purchaseInvoiceId, cancellationToken);
        var writeOffs = await ActiveWriteOffsAsync(null, purchaseInvoiceId, null, cancellationToken);
        var allocations = await ActivePurchaseAllocationsForDocumentAsync(purchaseInvoiceId, cancellationToken);
        return FinancialInvariantCalculator.CalculateDocumentPosition(
            gross,
            credits,
            writeOffs,
            allocations,
            0m);
    }

    public async Task<decimal> GetTradeInOutstandingAsync(Guid tradeInReceiptId, CancellationToken cancellationToken)
    {
        var gross = await db.TradeInReceipts
            .Where(item => item.Id == tradeInReceiptId)
            .Select(item => item.TotalAmount)
            .SingleAsync(cancellationToken);
        var writeOffs = await ActiveWriteOffsAsync(null, null, tradeInReceiptId, cancellationToken);
        var allocations = await ActiveTradeInAllocationsForDocumentAsync(tradeInReceiptId, cancellationToken);
        var offsets = await ActiveOffsetsForTradeInAsync(tradeInReceiptId, cancellationToken);
        return FinancialInvariantCalculator.CalculateDocumentPosition(
            gross,
            0m,
            writeOffs,
            allocations,
            offsets).OutstandingAmount;
    }

    private async Task<decimal> ActiveSalesAllocationsForPaymentAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentSalesAllocations
            .Where(item => item.PaymentId == paymentId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentSalesAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActivePurchaseAllocationsForPaymentAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentPurchaseAllocations
            .Where(item => item.PaymentId == paymentId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentPurchaseAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveTradeInAllocationsForPaymentAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentTradeInAllocations
            .Where(item => item.PaymentId == paymentId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentTradeInAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveSalesAllocationsForDocumentAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentSalesAllocations
            .Where(item => item.SalesInvoiceId == invoiceId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentSalesAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.SalesInvoiceId == invoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveSalesDocumentRefundsAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        return await db.PaymentRefunds
            .Where(item =>
                item.Source == RefundSource.DocumentOverpayment &&
                item.CreditNote != null &&
                item.CreditNote.SalesInvoiceId == invoiceId &&
                item.RefundPayment.Status != PaymentStatus.Reversed &&
                item.RefundPayment.Status != PaymentStatus.Failed)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
    }

    private async Task<decimal> ActivePurchaseAllocationsForDocumentAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentPurchaseAllocations
            .Where(item => item.PurchaseInvoiceId == invoiceId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentPurchaseAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.PurchaseInvoiceId == invoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveTradeInAllocationsForDocumentAsync(Guid receiptId, CancellationToken cancellationToken)
    {
        var original = await db.PaymentTradeInAllocations
            .Where(item => item.TradeInReceiptId == receiptId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.PaymentTradeInAllocations
            .Where(item => item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocation != null &&
                item.ReversalOfAllocation.TradeInReceiptId == receiptId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveCreditNotesAsync(
        Guid? salesInvoiceId,
        Guid? purchaseInvoiceId,
        CancellationToken cancellationToken)
    {
        var original = await db.CreditNotes
            .Where(item => item.SalesInvoiceId == salesInvoiceId &&
                item.PurchaseInvoiceId == purchaseInvoiceId &&
                item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfCreditNoteId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.CreditNotes
            .Where(item => item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfCreditNote != null &&
                item.ReversalOfCreditNote.SalesInvoiceId == salesInvoiceId &&
                item.ReversalOfCreditNote.PurchaseInvoiceId == purchaseInvoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveWriteOffsAsync(
        Guid? salesInvoiceId,
        Guid? purchaseInvoiceId,
        Guid? tradeInReceiptId,
        CancellationToken cancellationToken)
    {
        var original = await db.WriteOffs
            .Where(item => item.SalesInvoiceId == salesInvoiceId &&
                item.PurchaseInvoiceId == purchaseInvoiceId &&
                item.TradeInReceiptId == tradeInReceiptId &&
                item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfWriteOffId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.WriteOffs
            .Where(item => item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfWriteOff != null &&
                item.ReversalOfWriteOff.SalesInvoiceId == salesInvoiceId &&
                item.ReversalOfWriteOff.PurchaseInvoiceId == purchaseInvoiceId &&
                item.ReversalOfWriteOff.TradeInReceiptId == tradeInReceiptId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    private async Task<decimal> ActiveOffsetsForSalesAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var original = await db.DocumentOffsets
            .Where(item => item.SalesInvoiceId == invoiceId &&
                item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfDocumentOffsetId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.DocumentOffsets
            .Where(item => item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfDocumentOffset != null &&
                item.ReversalOfDocumentOffset.SalesInvoiceId == invoiceId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }

    internal async Task<decimal> ActiveOffsetsForTradeInAsync(Guid receiptId, CancellationToken cancellationToken)
    {
        var original = await db.DocumentOffsets
            .Where(item => item.TradeInReceiptId == receiptId &&
                item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfDocumentOffsetId == null)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var reversed = await db.DocumentOffsets
            .Where(item => item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfDocumentOffset != null &&
                item.ReversalOfDocumentOffset.TradeInReceiptId == receiptId)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        return original - reversed;
    }
}
