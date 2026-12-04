using MTL.Application.Financial;

namespace MTL.Infrastructure.Tests;

internal sealed class TestFinancialDocumentPaymentGateway : IFinancialDocumentPaymentGateway
{
    public bool IsFinancialCoreWriter => false;

    public Task<FinancialDocumentPaymentState> GetSalesAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FinancialDocumentPaymentState> GetPurchaseAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FinancialDocumentPaymentState> PostSalesAsync(
        FinancialSalesPaymentRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FinancialDocumentPaymentState> PostPurchaseAsync(
        FinancialPurchasePaymentRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task ReplacePendingSalesScheduleAsync(
        FinancialSalesScheduleRequest? request,
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
