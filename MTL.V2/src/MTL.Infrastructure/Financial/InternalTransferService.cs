using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class InternalTransferService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialPostingService postingService,
    IFinancialAuthorization authorization,
    IFinancialClock clock) : IInternalTransferService
{
    public async Task<FinancialCommandExecution<InternalTransferResult>> PostAsync(
        FinancialCommandContext context,
        PostInternalTransferCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.TransfersManage, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.EffectiveAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        Validate(command.Number, command.FromFinancialAccountId, command.ToFinancialAccountId, command.Amount, command.Currency, command.Reason);
        FinancialServiceSupport.EnsureContextDate(context, command.EffectiveAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => PostCoreAsync(context, command, token),
            cancellationToken);
    }

    public async Task<FinancialCommandExecution<InternalTransferResult>> ReverseAsync(
        FinancialCommandContext context,
        ReverseInternalTransferCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.TransfersManage, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.EffectiveAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        FinancialServiceSupport.EnsureRequired(command.ReversalNumber, "Transfer reversal number", 80);
        FinancialServiceSupport.EnsureRequired(command.Reason, "Transfer reversal reason", 1000);
        FinancialServiceSupport.EnsureContextDate(context, command.EffectiveAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => ReverseCoreAsync(context, command, token),
            cancellationToken);
    }

    private async Task<InternalTransferResult> PostCoreAsync(
        FinancialCommandContext context,
        PostInternalTransferCommand command,
        CancellationToken cancellationToken)
    {
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.EffectiveAtUtc);
        var period = await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [command.FromFinancialAccountId, command.ToFinancialAccountId],
            cancellationToken);
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [command.FromFinancialAccountId, command.ToFinancialAccountId],
                [],
                [],
                []),
            cancellationToken);

        var now = clock.UtcNow;
        var transfer = new InternalTransfer
        {
            CompanyId = context.CompanyId,
            Number = command.Number.Trim(),
            FromFinancialAccountId = command.FromFinancialAccountId,
            ToFinancialAccountId = command.ToFinancialAccountId,
            Amount = command.Amount,
            Currency = command.Currency.Trim().ToUpperInvariant(),
            Status = InternalTransferStatus.Posted,
            EffectiveAtUtc = command.EffectiveAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            ConfirmedByUserId = context.ActorUserId,
            Reason = command.Reason.Trim()
        };
        db.InternalTransfers.Add(transfer);
        var entries = AddLedgerPair(transfer, period.CompanyPeriodId, context, null);
        await db.SaveChangesAsync(cancellationToken);
        return ToResult(transfer, entries);
    }

    private async Task<InternalTransferResult> ReverseCoreAsync(
        FinancialCommandContext context,
        ReverseInternalTransferCommand command,
        CancellationToken cancellationToken)
    {
        var snapshot = await db.InternalTransfers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.OriginalTransferId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The original internal transfer was not found in the current company.");
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.EffectiveAtUtc);
        var period = await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [snapshot.FromFinancialAccountId, snapshot.ToFinancialAccountId],
            cancellationToken);
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [snapshot.FromFinancialAccountId, snapshot.ToFinancialAccountId],
                [],
                [new FinancialDocumentLock("InternalTransfer", snapshot.Id)],
                []),
            cancellationToken);

        var original = await db.InternalTransfers
            .Include(item => item.LedgerEntries)
            .SingleAsync(item => item.Id == command.OriginalTransferId, cancellationToken);
        if (original.Status != InternalTransferStatus.Posted || original.ReversedByInternalTransfer is not null)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The internal transfer cannot be reversed in its current state.");
        }

        var now = clock.UtcNow;
        var reversal = new InternalTransfer
        {
            CompanyId = context.CompanyId,
            Number = command.ReversalNumber.Trim(),
            FromFinancialAccountId = original.ToFinancialAccountId,
            ToFinancialAccountId = original.FromFinancialAccountId,
            Amount = original.Amount,
            Currency = original.Currency,
            Status = InternalTransferStatus.Posted,
            EffectiveAtUtc = command.EffectiveAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            ConfirmedByUserId = context.ActorUserId,
            ReversalOfInternalTransferId = original.Id,
            Reason = command.Reason.Trim()
        };
        db.InternalTransfers.Add(reversal);
        var entries = AddLedgerPair(reversal, period.CompanyPeriodId, context, original.LedgerEntries);
        original.Status = InternalTransferStatus.Reversed;
        original.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        return ToResult(reversal, entries);
    }

    private List<FinancialLedgerEntry> AddLedgerPair(
        InternalTransfer transfer,
        Guid financialPeriodId,
        FinancialCommandContext context,
        IEnumerable<FinancialLedgerEntry>? originalEntries)
    {
        var originalByAccount = originalEntries?.ToDictionary(item => item.FinancialAccountId);
        var entries = new List<FinancialLedgerEntry>
        {
            postingService.Stage(
                context,
                new FinancialLedgerPostingRequest(
                    transfer.FromFinancialAccountId,
                    financialPeriodId,
                    transfer.Id,
                    -transfer.Amount,
                    transfer.Currency,
                    FinancialLedgerEntryType.TransferOut,
                    transfer.EffectiveAtUtc,
                    InternalTransferId: transfer.Id,
                    ReversalOfLedgerEntryId: originalByAccount?.GetValueOrDefault(transfer.FromFinancialAccountId)?.Id,
                    Reason: transfer.Reason)),
            postingService.Stage(
                context,
                new FinancialLedgerPostingRequest(
                    transfer.ToFinancialAccountId,
                    financialPeriodId,
                    transfer.Id,
                    transfer.Amount,
                    transfer.Currency,
                    FinancialLedgerEntryType.TransferIn,
                    transfer.EffectiveAtUtc,
                    InternalTransferId: transfer.Id,
                    ReversalOfLedgerEntryId: originalByAccount?.GetValueOrDefault(transfer.ToFinancialAccountId)?.Id,
                    Reason: transfer.Reason))
        };
        return entries;
    }

    private static InternalTransferResult ToResult(
        InternalTransfer transfer,
        IReadOnlyCollection<FinancialLedgerEntry> entries) =>
        new(
            transfer.Id,
            transfer.Number,
            transfer.Status,
            transfer.Amount,
            transfer.Id,
            entries.Select(item => item.Id).ToArray());

    private static void Validate(
        string number,
        Guid fromAccountId,
        Guid toAccountId,
        decimal amount,
        string currency,
        string reason)
    {
        FinancialServiceSupport.EnsureRequired(number, "Transfer number", 80);
        FinancialServiceSupport.EnsureRequired(reason, "Transfer reason", 1000);
        FinancialServiceSupport.EnsureRequired(currency, "Currency", 3);
        FinancialServiceSupport.EnsurePositive(amount, "Transfer amount");
        if (fromAccountId == Guid.Empty || toAccountId == Guid.Empty || fromAccountId == toAccountId)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Internal transfer source and destination accounts must be different.");
        }
    }
}
