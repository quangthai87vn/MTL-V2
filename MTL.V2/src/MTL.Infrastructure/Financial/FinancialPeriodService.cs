using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialPeriodService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialAuthorization authorization,
    IFinancialClock clock) : IFinancialPeriodService
{
    public async Task<FinancialCommandExecution<FinancialPeriodResult>> CloseAsync(
        FinancialCommandContext context,
        CloseFinancialPeriodCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.FinancialPeriodsClose, cancellationToken);
        ValidateClose(command);
        EnsureContextBusinessDate(context, command.BusinessDate);

        return await commandExecutor.ExecuteAsync(
            context,
            token => CloseCoreAsync(context, command, token),
            cancellationToken);
    }

    public async Task<FinancialCommandExecution<FinancialPeriodResult>> ReopenAsync(
        FinancialCommandContext context,
        ReopenFinancialPeriodCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.FinancialPeriodsReopen, cancellationToken);
        FinancialServiceSupport.EnsureRequired(command.Reason, "Period reopen reason", 1000);

        return await commandExecutor.ExecuteAsync(
            context,
            token => ReopenCoreAsync(context, command, token),
            cancellationToken);
    }

    private async Task<FinancialPeriodResult> CloseCoreAsync(
        FinancialCommandContext context,
        CloseFinancialPeriodCommand command,
        CancellationToken cancellationToken)
    {
        var accountIds = command.FinancialAccountId.HasValue
            ? new[] { command.FinancialAccountId.Value }
            : [];
        var locked = await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            command.BusinessDate,
            accountIds,
            cancellationToken);
        if (accountIds.Length > 0)
        {
            await lockManager.AcquireAsync(
                new FinancialLockRequest(
                    context.CompanyId,
                    command.BusinessDate,
                    accountIds,
                    [],
                    [],
                    []),
                cancellationToken);
        }

        var periodId = command.Scope == FinancialPeriodScope.Company
            ? locked.CompanyPeriodId
            : locked.AccountPeriodIds[command.FinancialAccountId!.Value];
        var period = await db.FinancialPeriods.SingleAsync(item => item.Id == periodId, cancellationToken);
        DailyCashClosing? closing = null;
        if (command.Scope == FinancialPeriodScope.FinancialAccount)
        {
            closing = await CreateDailyClosingAsync(context, command, period, cancellationToken);
        }

        period.Status = FinancialPeriodStatus.Closed;
        period.ClosedByUserId = context.ActorUserId;
        period.ClosedAtUtc = clock.UtcNow;
        period.CloseReason = command.DifferenceReason?.Trim();
        period.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        return ToResult(period, closing);
    }

    private async Task<DailyCashClosing> CreateDailyClosingAsync(
        FinancialCommandContext context,
        CloseFinancialPeriodCommand command,
        FinancialPeriod period,
        CancellationToken cancellationToken)
    {
        var accountId = command.FinancialAccountId!.Value;
        if (await db.DailyCashClosings.AnyAsync(
                item => item.FinancialAccountId == accountId && item.BusinessDate == command.BusinessDate,
                cancellationToken))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "A daily cash closing already exists for this account and business date.");
        }

        var account = await db.PaymentAccounts.SingleAsync(item => item.Id == accountId, cancellationToken);
        var (startUtc, endUtc) = GetBusinessDayUtcRange(command.BusinessDate);
        var ledgerStart = account.LedgerStartAtUtc ?? account.CutoverAtUtc;
        var historyStart = ledgerStart.HasValue && ledgerStart.Value > DateTimeOffset.MinValue
            ? ledgerStart.Value
            : DateTimeOffset.MinValue;
        var openingEntries = await db.FinancialLedgerEntries
            .Where(item => item.FinancialAccountId == accountId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.EffectiveAtUtc >= historyStart &&
                item.EffectiveAtUtc < startUtc)
            .SumAsync(item => (decimal?)item.SignedAmount, cancellationToken) ?? 0m;
        var dayEntries = await db.FinancialLedgerEntries
            .Where(item => item.FinancialAccountId == accountId &&
                item.Status == FinancialRecordStatus.Posted &&
                item.EffectiveAtUtc >= startUtc &&
                item.EffectiveAtUtc < endUtc)
            .Select(item => new { item.SignedAmount, item.EntryType })
            .ToListAsync(cancellationToken);
        var opening = (account.OpeningBalance ?? 0m) + openingEntries;
        var transferIn = dayEntries.Where(item => item.EntryType == FinancialLedgerEntryType.TransferIn)
            .Sum(item => item.SignedAmount);
        var transferOut = -dayEntries.Where(item => item.EntryType == FinancialLedgerEntryType.TransferOut)
            .Sum(item => item.SignedAmount);
        var inflow = dayEntries.Where(item => item.SignedAmount > 0m && item.EntryType != FinancialLedgerEntryType.TransferIn)
            .Sum(item => item.SignedAmount);
        var outflow = -dayEntries.Where(item => item.SignedAmount < 0m && item.EntryType != FinancialLedgerEntryType.TransferOut)
            .Sum(item => item.SignedAmount);
        var closingBalance = opening + dayEntries.Sum(item => item.SignedAmount);
        decimal? difference = command.CountedAmount.HasValue
            ? command.CountedAmount.Value - closingBalance
            : null;
        if (difference is not null && difference != 0m && string.IsNullOrWhiteSpace(command.DifferenceReason))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A cash-count difference requires a reason.");
        }

        var closing = new DailyCashClosing
        {
            CompanyId = context.CompanyId,
            FinancialAccountId = accountId,
            FinancialPeriodId = period.Id,
            BusinessDate = command.BusinessDate,
            OpeningBalance = opening,
            TotalInflow = inflow,
            TotalOutflow = outflow,
            TransferIn = transferIn,
            TransferOut = transferOut,
            LedgerClosingBalance = closingBalance,
            CountedAmount = command.CountedAmount,
            Difference = difference,
            DifferenceReason = command.DifferenceReason?.Trim(),
            Status = DailyCashClosingStatus.Closed,
            ClosedByUserId = context.ActorUserId,
            ClosedAtUtc = clock.UtcNow
        };
        db.DailyCashClosings.Add(closing);
        return closing;
    }

    private async Task<FinancialPeriodResult> ReopenCoreAsync(
        FinancialCommandContext context,
        ReopenFinancialPeriodCommand command,
        CancellationToken cancellationToken)
    {
        var snapshot = await db.FinancialPeriods.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.FinancialPeriodId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The financial period was not found in the current company.");
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                snapshot.BusinessDate,
                [],
                [],
                [new FinancialDocumentLock("FinancialPeriod", snapshot.Id)],
                []),
            cancellationToken);

        var period = await db.FinancialPeriods.SingleAsync(item => item.Id == command.FinancialPeriodId, cancellationToken);
        if (period.Status != FinancialPeriodStatus.Closed)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "Only a closed financial period can be reopened.");
        }

        period.Status = FinancialPeriodStatus.Reopened;
        period.ReopenedByUserId = context.ActorUserId;
        period.ReopenedAtUtc = clock.UtcNow;
        period.ReopenReason = command.Reason.Trim();
        period.ConcurrencyToken = Guid.NewGuid();
        var closing = await db.DailyCashClosings.SingleOrDefaultAsync(
            item => item.FinancialPeriodId == period.Id,
            cancellationToken);
        if (closing is not null)
        {
            closing.Status = DailyCashClosingStatus.Reopened;
            closing.ReopenedByUserId = context.ActorUserId;
            closing.ReopenedAtUtc = clock.UtcNow;
            closing.ReopenReason = command.Reason.Trim();
            closing.ConcurrencyToken = Guid.NewGuid();
        }

        await db.SaveChangesAsync(cancellationToken);
        return ToResult(period, closing);
    }

    private static FinancialPeriodResult ToResult(FinancialPeriod period, DailyCashClosing? closing) =>
        new(
            period.Id,
            period.Scope,
            period.BusinessDate,
            period.FinancialAccountId,
            period.Status,
            closing?.Id,
            closing?.LedgerClosingBalance,
            closing?.CountedAmount,
            closing?.Difference);

    private static void ValidateClose(CloseFinancialPeriodCommand command)
    {
        if ((command.Scope == FinancialPeriodScope.Company && command.FinancialAccountId.HasValue) ||
            (command.Scope == FinancialPeriodScope.FinancialAccount && !command.FinancialAccountId.HasValue))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Financial period scope and account are inconsistent.");
        }

        if (command.CountedAmount.HasValue && command.CountedAmount.Value < 0m)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Counted amount cannot be negative.");
        }
    }

    private static void EnsureContextBusinessDate(FinancialCommandContext context, DateOnly businessDate)
    {
        if (FinancialBusinessTime.ToBusinessDate(context.EffectiveAtUtc) != businessDate)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "The command business date must match the financial command context.");
        }
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetBusinessDayUtcRange(DateOnly date)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var localStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var localEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return (
            new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, timeZone), TimeSpan.Zero),
            new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localEnd, timeZone), TimeSpan.Zero));
    }
}
