using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialLockManager(AppDbContext db) : IFinancialLockManager
{
    public async Task AcquireAsync(
        FinancialLockRequest request,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Financial row locks require an active database transaction.");
        }

        foreach (var accountId in request.FinancialAccountIds.Distinct().OrderBy(id => id))
        {
            var account = await db.PaymentAccounts
                .FromSqlInterpolated($$"""
                    SELECT * FROM "PaymentAccounts"
                    WHERE "CompanyId" = {{request.CompanyId}} AND "Id" = {{accountId}} AND "IsDeleted" = false
                    FOR UPDATE
                    """)
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(cancellationToken);
            EnsureFound(account, "FinancialAccount", accountId);
        }

        foreach (var paymentId in request.PaymentIds.Distinct().OrderBy(id => id))
        {
            var payment = await db.FinancialPayments
                .FromSqlInterpolated($$"""
                    SELECT * FROM "Payments"
                    WHERE "CompanyId" = {{request.CompanyId}} AND "Id" = {{paymentId}} AND "IsDeleted" = false
                    FOR UPDATE
                    """)
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(cancellationToken);
            EnsureFound(payment, nameof(Payment), paymentId);
        }

        foreach (var document in request.Documents
                     .Distinct()
                     .OrderBy(item => item.DocumentType, StringComparer.Ordinal)
                     .ThenBy(item => item.DocumentId))
        {
            await LockDocumentAsync(request.CompanyId, document, cancellationToken);
        }

        foreach (var resource in request.InventoryResources
                     .Distinct()
                     .OrderBy(item => item.ResourceType, StringComparer.Ordinal)
                     .ThenBy(item => item.ResourceId))
        {
            await LockInventoryAsync(request.CompanyId, resource, cancellationToken);
        }
    }

    private async Task LockDocumentAsync(
        Guid companyId,
        FinancialDocumentLock document,
        CancellationToken cancellationToken)
    {
        switch (document.DocumentType)
        {
            case "SalesInvoice":
                EnsureFound(
                    await db.SalesInvoices.FromSqlInterpolated($$"""
                        SELECT * FROM "SalesInvoices"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "PurchaseInvoice":
                EnsureFound(
                    await db.PurchaseInvoices.FromSqlInterpolated($$"""
                        SELECT * FROM "PurchaseInvoices"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "TradeInReceipt":
                EnsureFound(
                    await db.TradeInReceipts.FromSqlInterpolated($$"""
                        SELECT * FROM "TradeInReceipts"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "RepairOrder":
                EnsureFound(
                    await db.RepairOrders.FromSqlInterpolated($$"""
                        SELECT * FROM "RepairOrders"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "RevenueEvent":
                EnsureFound(
                    await db.RevenueEvents.FromSqlInterpolated($$"""
                        SELECT * FROM "RevenueEvents"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "InternalTransfer":
                EnsureFound(
                    await db.InternalTransfers.FromSqlInterpolated($$"""
                        SELECT * FROM "InternalTransfers"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "CreditNote":
                EnsureFound(
                    await db.CreditNotes.FromSqlInterpolated($$"""
                        SELECT * FROM "CreditNotes"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            case "FinancialPeriod":
                EnsureFound(
                    await db.FinancialPeriods.FromSqlInterpolated($$"""
                        SELECT * FROM "FinancialPeriods"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{document.DocumentId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    document.DocumentType,
                    document.DocumentId);
                break;
            default:
                throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    $"Unsupported financial document lock type '{document.DocumentType}'.");
        }
    }

    private async Task LockInventoryAsync(
        Guid companyId,
        FinancialInventoryLock resource,
        CancellationToken cancellationToken)
    {
        switch (resource.ResourceType)
        {
            case "Product":
                EnsureFound(
                    await db.Products.FromSqlInterpolated($$"""
                        SELECT * FROM "Products"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{resource.ResourceId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    resource.ResourceType,
                    resource.ResourceId);
                break;
            case "ProductSerial":
                EnsureFound(
                    await db.ProductSerials.FromSqlInterpolated($$"""
                        SELECT * FROM "ProductSerials"
                        WHERE "CompanyId" = {{companyId}} AND "Id" = {{resource.ResourceId}} AND "IsDeleted" = false
                        FOR UPDATE
                        """).IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken),
                    resource.ResourceType,
                    resource.ResourceId);
                break;
            default:
                throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    $"Unsupported inventory lock type '{resource.ResourceType}'.");
        }
    }

    private static void EnsureFound(object? value, string resourceType, Guid resourceId)
    {
        if (value is null)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                $"{resourceType} '{resourceId}' was not found in the current company.");
        }
    }
}
