using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class PaymentAllocationService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialAuthorization authorization,
    IFinancialClock clock,
    FinancialPositionReader positionReader) : IPaymentAllocationService
{
    public async Task<FinancialCommandExecution<PaymentPositionResult>> AllocateAsync(
        FinancialCommandContext context,
        AllocatePaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.PaymentsPost, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.EffectiveAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        FinancialServiceSupport.EnsurePositive(command.Amount, "Allocation amount");
        FinancialServiceSupport.EnsureContextDate(context, command.EffectiveAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => AllocateCoreAsync(context, command, token),
            cancellationToken);
    }

    private async Task<PaymentPositionResult> AllocateCoreAsync(
        FinancialCommandContext context,
        AllocatePaymentCommand command,
        CancellationToken cancellationToken)
    {
        var paymentSnapshot = await db.FinancialPayments
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.PaymentId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The payment was not found in the current company.");
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.EffectiveAtUtc);
        await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [paymentSnapshot.FinancialAccountId],
            cancellationToken);
        var document = ToDocumentLock(command);
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [paymentSnapshot.FinancialAccountId],
                [command.PaymentId],
                [document, .. ToRepairLocks(command)],
                []),
            cancellationToken);

        var payment = await db.FinancialPayments.SingleAsync(
            item => item.Id == command.PaymentId,
            cancellationToken);
        if (payment.Status is PaymentStatus.Reversed or PaymentStatus.Refunded or PaymentStatus.Failed or PaymentStatus.Draft)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The payment cannot receive a new allocation in its current state.");
        }

        if (payment.Kind is PaymentKind.Refund or PaymentKind.Reversal)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "Refund and reversal payments cannot be allocated to business documents.");
        }

        ValidateDirection(payment, command.TargetType);
        var before = await positionReader.GetPaymentPositionAsync(payment, cancellationToken);
        if (command.Amount > before.UnallocatedAmount)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.AllocationExceedsAvailable,
                "The allocation exceeds the unallocated payment balance.");
        }

        await EnsureDocumentOutstandingAsync(command, cancellationToken);
        var now = clock.UtcNow;
        AddAllocation(payment, command, context, now);
        await db.SaveChangesAsync(cancellationToken);
        var after = await positionReader.GetPaymentPositionAsync(payment, cancellationToken);
        return PaymentService.ToResult(payment, after);
    }

    private async Task EnsureDocumentOutstandingAsync(
        AllocatePaymentCommand command,
        CancellationToken cancellationToken)
    {
        var outstanding = command.TargetType switch
        {
            PaymentAllocationTargetType.SalesInvoice =>
                await positionReader.GetSalesOutstandingAsync(command.TargetId, cancellationToken),
            PaymentAllocationTargetType.PurchaseInvoice =>
                await positionReader.GetPurchaseOutstandingAsync(command.TargetId, cancellationToken),
            PaymentAllocationTargetType.TradeInReceipt =>
                await positionReader.GetTradeInOutstandingAsync(command.TargetId, cancellationToken),
            _ => throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Unsupported allocation target type.")
        };

        if (command.Amount > outstanding)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.AllocationExceedsAvailable,
                "The allocation exceeds the target document outstanding amount.");
        }

        if (command.TargetType == PaymentAllocationTargetType.SalesInvoice)
        {
            var details = command.RepairDetails ?? [];
            if (details.Sum(item => item.Amount) > command.Amount || details.Any(item => item.Amount <= 0m))
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.AllocationExceedsAvailable,
                    "Repair attribution must be positive and cannot exceed the parent allocation.");
            }

            foreach (var detail in details)
            {
                var valid = await db.RepairOrders.AnyAsync(
                    item => item.Id == detail.RepairOrderId && item.SalesInvoiceId == command.TargetId,
                    cancellationToken);
                if (!valid)
                {
                    throw new FinancialServiceException(
                        FinancialErrorCodes.CrossCompanyReference,
                        "The repair attribution does not belong to the sales invoice.");
                }
            }
        }
        else if ((command.RepairDetails?.Count ?? 0) > 0)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Repair attribution is only valid for sales invoice allocations.");
        }
    }

    private void AddAllocation(
        Payment payment,
        AllocatePaymentCommand command,
        FinancialCommandContext context,
        DateTimeOffset now)
    {
        switch (command.TargetType)
        {
            case PaymentAllocationTargetType.SalesInvoice:
                var sales = new PaymentSalesAllocation
                {
                    CompanyId = context.CompanyId,
                    PaymentId = payment.Id,
                    SalesInvoiceId = command.TargetId,
                    Amount = command.Amount,
                    Purpose = command.Purpose,
                    Status = FinancialRecordStatus.Posted,
                    EffectiveAtUtc = command.EffectiveAtUtc,
                    EnteredAtUtc = now,
                    PostedAtUtc = now,
                    ConfirmedByUserId = context.ActorUserId
                };
                foreach (var detail in command.RepairDetails ?? [])
                {
                    sales.RepairDetails.Add(new PaymentRepairAllocationDetail
                    {
                        CompanyId = context.CompanyId,
                        SalesInvoiceId = command.TargetId,
                        PaymentSalesAllocationId = sales.Id,
                        RepairOrderId = detail.RepairOrderId,
                        Amount = detail.Amount
                    });
                }

                db.PaymentSalesAllocations.Add(sales);
                break;
            case PaymentAllocationTargetType.PurchaseInvoice:
                db.PaymentPurchaseAllocations.Add(new PaymentPurchaseAllocation
                {
                    CompanyId = context.CompanyId,
                    PaymentId = payment.Id,
                    PurchaseInvoiceId = command.TargetId,
                    Amount = command.Amount,
                    Purpose = command.Purpose,
                    Status = FinancialRecordStatus.Posted,
                    EffectiveAtUtc = command.EffectiveAtUtc,
                    EnteredAtUtc = now,
                    PostedAtUtc = now,
                    ConfirmedByUserId = context.ActorUserId
                });
                break;
            case PaymentAllocationTargetType.TradeInReceipt:
                db.PaymentTradeInAllocations.Add(new PaymentTradeInAllocation
                {
                    CompanyId = context.CompanyId,
                    PaymentId = payment.Id,
                    TradeInReceiptId = command.TargetId,
                    Amount = command.Amount,
                    Purpose = command.Purpose,
                    Status = FinancialRecordStatus.Posted,
                    EffectiveAtUtc = command.EffectiveAtUtc,
                    EnteredAtUtc = now,
                    PostedAtUtc = now,
                    ConfirmedByUserId = context.ActorUserId
                });
                break;
            default:
                throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    "Unsupported allocation target type.");
        }
    }

    private static void ValidateDirection(Payment payment, PaymentAllocationTargetType targetType)
    {
        var valid = targetType switch
        {
            PaymentAllocationTargetType.SalesInvoice => payment.Direction == PaymentDirection.Inbound,
            PaymentAllocationTargetType.PurchaseInvoice => payment.Direction == PaymentDirection.Outbound,
            PaymentAllocationTargetType.TradeInReceipt => payment.Direction == PaymentDirection.Outbound,
            _ => false
        };

        if (!valid)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The payment direction is incompatible with the allocation target.");
        }
    }

    private static FinancialDocumentLock ToDocumentLock(AllocatePaymentCommand command) =>
        new(
            command.TargetType switch
            {
                PaymentAllocationTargetType.SalesInvoice => "SalesInvoice",
                PaymentAllocationTargetType.PurchaseInvoice => "PurchaseInvoice",
                PaymentAllocationTargetType.TradeInReceipt => "TradeInReceipt",
                _ => throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    "Unsupported allocation target type.")
            },
            command.TargetId);

    private static IReadOnlyCollection<FinancialDocumentLock> ToRepairLocks(AllocatePaymentCommand command) =>
        (command.RepairDetails ?? [])
        .Select(item => new FinancialDocumentLock("RepairOrder", item.RepairOrderId))
        .ToArray();
}
