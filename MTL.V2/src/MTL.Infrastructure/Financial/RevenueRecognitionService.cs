using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class RevenueRecognitionService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialAuthorization authorization,
    IFinancialClock clock) : IRevenueRecognitionService
{
    public async Task<FinancialCommandExecution<RevenueEventResult>> RecognizeAsync(
        FinancialCommandContext context,
        RecognizeRevenueCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAnyAllowedAsync(
            [Permissions.SalesManage, Permissions.SalesDeliver, Permissions.RepairDeliver, Permissions.FinancialAdjustmentsApprove],
            cancellationToken);
        return await CreateAsync(
            context,
            command.SalesInvoiceId,
            command.RepairOrderId,
            command.Amount,
            command.RevenueDateUtc,
            RevenueEventType.Recognition,
            command.Reason,
            cancellationToken);
    }

    public async Task<FinancialCommandExecution<RevenueEventResult>> AdjustAsync(
        FinancialCommandContext context,
        AdjustRevenueCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.FinancialAdjustmentsApprove, cancellationToken);
        return await CreateAsync(
            context,
            command.SalesInvoiceId,
            command.RepairOrderId,
            command.Amount,
            command.RevenueDateUtc,
            RevenueEventType.Adjustment,
            command.Reason,
            cancellationToken);
    }

    public async Task<FinancialCommandExecution<RevenueEventResult>> ReverseAsync(
        FinancialCommandContext context,
        ReverseRevenueCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.FinancialAdjustmentsApprove, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.RevenueDateUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        FinancialServiceSupport.EnsureRequired(command.Reason, "Revenue reversal reason", 1000);
        FinancialServiceSupport.EnsureContextDate(context, command.RevenueDateUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => ReverseCoreAsync(context, command, token),
            cancellationToken);
    }

    private async Task<FinancialCommandExecution<RevenueEventResult>> CreateAsync(
        FinancialCommandContext context,
        Guid salesInvoiceId,
        Guid? repairOrderId,
        decimal amount,
        DateTimeOffset revenueDateUtc,
        RevenueEventType eventType,
        string? reason,
        CancellationToken cancellationToken)
    {
        // Recognition follows the actual repair handover in this transaction. It is
        // not a cash receipt. PaymentService still authorizes each backdated receipt.
        if (eventType == RevenueEventType.Recognition && repairOrderId.HasValue &&
            FinancialBusinessTime.ToBusinessDate(revenueDateUtc) < FinancialBusinessTime.ToBusinessDate(clock.UtcNow) &&
            context.Scope == $"repair-delivery-revenue:{repairOrderId:N}" && db.Database.CurrentTransaction is not null &&
            db.SalesInvoices.Local.Any(invoice => invoice.Id == salesInvoiceId &&
                invoice.CompanyId == context.CompanyId && invoice.Type == Domain.Sales.SalesInvoiceType.Repair &&
                invoice.DeliveredAtUtc == revenueDateUtc && invoice.CancelledAtUtc == null &&
                invoice.Repairs.Any(r => r.Id == repairOrderId && r.DeliveredAtUtc.HasValue)))
        {
            await authorization.EnsureAnyAllowedAsync(
                [Permissions.RepairDeliver, Permissions.SalesManage, Permissions.PaymentsBackdate], cancellationToken);
        }
        else
        {
            await FinancialServiceSupport.EnsureBackdatePermissionAsync(
                revenueDateUtc, clock, authorization, Permissions.PaymentsBackdate, cancellationToken);
        }
        FinancialServiceSupport.EnsurePositive(amount, "Revenue amount");
        if (eventType == RevenueEventType.Adjustment)
        {
            FinancialServiceSupport.EnsureRequired(reason, "Revenue adjustment reason", 1000);
        }

        FinancialServiceSupport.EnsureContextDate(context, revenueDateUtc);
        return await commandExecutor.ExecuteAsync(
            context,
            token => CreateCoreAsync(
                context,
                salesInvoiceId,
                repairOrderId,
                amount,
                revenueDateUtc,
                eventType,
                reason,
                token),
            cancellationToken);
    }

    private async Task<RevenueEventResult> CreateCoreAsync(
        FinancialCommandContext context,
        Guid salesInvoiceId,
        Guid? repairOrderId,
        decimal amount,
        DateTimeOffset revenueDateUtc,
        RevenueEventType eventType,
        string? reason,
        CancellationToken cancellationToken)
    {
        var businessDate = FinancialBusinessTime.ToBusinessDate(revenueDateUtc);
        await periodGuard.EnsureOpenAndLockAsync(context.CompanyId, businessDate, [], cancellationToken);
        var documents = new List<FinancialDocumentLock>
        {
            new("SalesInvoice", salesInvoiceId)
        };
        if (repairOrderId.HasValue)
        {
            documents.Add(new FinancialDocumentLock("RepairOrder", repairOrderId.Value));
        }

        await lockManager.AcquireAsync(
            new FinancialLockRequest(context.CompanyId, businessDate, [], [], documents, []),
            cancellationToken);
        if (repairOrderId.HasValue && !await db.RepairOrders.AnyAsync(
                item => item.Id == repairOrderId.Value && item.SalesInvoiceId == salesInvoiceId,
                cancellationToken))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The repair device does not belong to the revenue invoice.");
        }

        var revenueEvent = new RevenueEvent
        {
            CompanyId = context.CompanyId,
            SalesInvoiceId = salesInvoiceId,
            RepairOrderId = repairOrderId,
            EventType = eventType,
            Status = FinancialRecordStatus.Posted,
            Amount = amount,
            RevenueDateUtc = revenueDateUtc,
            PostedAtUtc = clock.UtcNow,
            ConfirmedByUserId = context.ActorUserId,
            Reason = reason?.Trim()
        };
        db.RevenueEvents.Add(revenueEvent);
        await db.SaveChangesAsync(cancellationToken);
        return ToResult(revenueEvent);
    }

    private async Task<RevenueEventResult> ReverseCoreAsync(
        FinancialCommandContext context,
        ReverseRevenueCommand command,
        CancellationToken cancellationToken)
    {
        var snapshot = await db.RevenueEvents.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.OriginalRevenueEventId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The original revenue event was not found in the current company.");
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.RevenueDateUtc);
        await periodGuard.EnsureOpenAndLockAsync(context.CompanyId, businessDate, [], cancellationToken);
        var documents = new List<FinancialDocumentLock>
        {
            new("RevenueEvent", snapshot.Id),
            new("SalesInvoice", snapshot.SalesInvoiceId)
        };
        if (snapshot.RepairOrderId.HasValue)
        {
            documents.Add(new FinancialDocumentLock("RepairOrder", snapshot.RepairOrderId.Value));
        }

        await lockManager.AcquireAsync(
            new FinancialLockRequest(context.CompanyId, businessDate, [], [], documents, []),
            cancellationToken);
        var original = await db.RevenueEvents.SingleAsync(
            item => item.Id == command.OriginalRevenueEventId,
            cancellationToken);
        if (original.Status != FinancialRecordStatus.Posted ||
            original.EventType == RevenueEventType.Reversal ||
            original.ReversedByRevenueEvent is not null)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The revenue event cannot be reversed in its current state.");
        }

        var reversal = new RevenueEvent
        {
            CompanyId = context.CompanyId,
            SalesInvoiceId = original.SalesInvoiceId,
            RepairOrderId = original.RepairOrderId,
            EventType = RevenueEventType.Reversal,
            Status = FinancialRecordStatus.Posted,
            Amount = original.Amount,
            RevenueDateUtc = command.RevenueDateUtc,
            PostedAtUtc = clock.UtcNow,
            ReversalOfRevenueEventId = original.Id,
            ConfirmedByUserId = context.ActorUserId,
            Reason = command.Reason.Trim()
        };
        db.RevenueEvents.Add(reversal);
        original.Status = FinancialRecordStatus.Reversed;
        await db.SaveChangesAsync(cancellationToken);
        return ToResult(reversal);
    }

    private static RevenueEventResult ToResult(RevenueEvent revenueEvent) =>
        new(
            revenueEvent.Id,
            revenueEvent.EventType,
            revenueEvent.Status,
            revenueEvent.Amount,
            revenueEvent.RevenueDateUtc);
}
