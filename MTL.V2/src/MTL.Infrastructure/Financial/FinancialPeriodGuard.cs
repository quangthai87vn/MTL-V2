using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialPeriodGuard(AppDbContext db) : IFinancialPeriodGuard
{
    public async Task<FinancialPeriodLock> EnsureOpenAndLockAsync(
        Guid companyId,
        DateOnly businessDate,
        IReadOnlyCollection<Guid> financialAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Financial period protection requires an active database transaction.");
        }

        var accountIds = financialAccountIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();
        var advisoryKey = $"financial-period:{companyId:N}:{businessDate:yyyyMMdd}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({advisoryKey}, 0))",
            cancellationToken);

        var companyPeriod = await EnsurePeriodAsync(
            companyId,
            FinancialPeriodScope.Company,
            businessDate,
            null,
            cancellationToken);
        EnsureOpen(companyPeriod);

        var accountPeriods = new Dictionary<Guid, Guid>();
        foreach (var accountId in accountIds)
        {
            var accountPeriod = await EnsurePeriodAsync(
                companyId,
                FinancialPeriodScope.FinancialAccount,
                businessDate,
                accountId,
                cancellationToken);
            EnsureOpen(accountPeriod);
            accountPeriods.Add(accountId, accountPeriod.Id);
        }

        return new FinancialPeriodLock(companyPeriod.Id, accountPeriods);
    }

    private async Task<FinancialPeriod> EnsurePeriodAsync(
        Guid companyId,
        FinancialPeriodScope scope,
        DateOnly businessDate,
        Guid? financialAccountId,
        CancellationToken cancellationToken)
    {
        var scopeName = scope.ToString();
        var period = financialAccountId.HasValue
            ? await db.FinancialPeriods
                .FromSqlInterpolated($$"""
                    SELECT *
                    FROM "FinancialPeriods"
                    WHERE "CompanyId" = {{companyId}}
                      AND "Scope" = {{scopeName}}
                      AND "BusinessDate" = {{businessDate}}
                      AND "FinancialAccountId" = {{financialAccountId.Value}}
                      AND "IsDeleted" = false
                    FOR UPDATE
                    """)
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(cancellationToken)
            : await db.FinancialPeriods
                .FromSqlInterpolated($$"""
                    SELECT *
                    FROM "FinancialPeriods"
                    WHERE "CompanyId" = {{companyId}}
                      AND "Scope" = {{scopeName}}
                      AND "BusinessDate" = {{businessDate}}
                      AND "FinancialAccountId" IS NULL
                      AND "IsDeleted" = false
                    FOR UPDATE
                    """)
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(cancellationToken);

        if (period is not null)
        {
            return period;
        }

        period = new FinancialPeriod
        {
            CompanyId = companyId,
            Scope = scope,
            FinancialAccountId = financialAccountId,
            BusinessDate = businessDate,
            Status = FinancialPeriodStatus.Open
        };
        db.FinancialPeriods.Add(period);
        await db.SaveChangesAsync(cancellationToken);

        return await db.FinancialPeriods
            .FromSqlInterpolated($$"""
                SELECT *
                FROM "FinancialPeriods"
                WHERE "CompanyId" = {{companyId}} AND "Id" = {{period.Id}}
                FOR UPDATE
                """)
            .IgnoreQueryFilters()
            .SingleAsync(cancellationToken);
    }

    private static void EnsureOpen(FinancialPeriod period)
    {
        if (period.Status is not (FinancialPeriodStatus.Open or FinancialPeriodStatus.Reopened))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.PeriodClosed,
                $"Financial period {period.BusinessDate:yyyy-MM-dd} is not open.");
        }
    }
}
