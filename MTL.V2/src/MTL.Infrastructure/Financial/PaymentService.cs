using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class PaymentService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialPostingService postingService,
    IFinancialAuthorization authorization,
    IFinancialClock clock,
    FinancialPositionReader positionReader) : IPaymentService
{
    public async Task<FinancialCommandExecution<PaymentPositionResult>> PostAsync(
        FinancialCommandContext context,
        PostPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.PaymentsPost, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.PaidAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        if (FinancialBusinessTime.ToBusinessDate(command.PaidAtUtc) <
            FinancialBusinessTime.ToBusinessDate(clock.UtcNow) &&
            string.IsNullOrWhiteSpace(command.Notes))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Backdated payments require an audit reason in notes.");
        }
        Validate(command);
        FinancialServiceSupport.EnsureContextDate(context, command.PaidAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => PostCoreAsync(context, command, token),
            cancellationToken);
    }

    private async Task<PaymentPositionResult> PostCoreAsync(
        FinancialCommandContext context,
        PostPaymentCommand command,
        CancellationToken cancellationToken)
    {
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.PaidAtUtc);
        var documents = BuildDocumentLocks(command);
        var period = await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [command.FinancialAccountId],
            cancellationToken);
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [command.FinancialAccountId],
                [],
                documents,
                []),
            cancellationToken);

        await ValidatePartyAsync(context.CompanyId, command.Party, cancellationToken);
        await ValidateDocumentBalancesAsync(command, cancellationToken);

        var now = clock.UtcNow;
        var payment = new Payment
        {
            CompanyId = context.CompanyId,
            Number = command.Number.Trim(),
            Kind = command.Kind,
            Direction = command.Direction,
            BusinessSource = command.BusinessSource,
            Purpose = command.Purpose,
            Method = command.Method,
            Status = PaymentStatus.Posted,
            PartyKind = command.Party.Kind,
            CustomerId = command.Party.CustomerId,
            SupplierId = command.Party.SupplierId,
            FinanceProviderId = command.Party.FinanceProviderId,
            CounterpartyName = command.Party.CounterpartyName?.Trim(),
            FinancialAccountId = command.FinancialAccountId,
            Amount = command.Amount,
            Currency = command.Currency.Trim().ToUpperInvariant(),
            PaidAtUtc = command.PaidAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            ConfirmedByUserId = context.ActorUserId,
            BankReference = command.BankReference?.Trim(),
            Notes = command.Notes?.Trim(),
            CorrelationId = context.CorrelationId
        };
        db.FinancialPayments.Add(payment);

        postingService.Stage(
            context,
            new FinancialLedgerPostingRequest(
                command.FinancialAccountId,
                period.CompanyPeriodId,
                payment.Id,
                command.Direction == PaymentDirection.Inbound ? command.Amount : -command.Amount,
                payment.Currency,
                command.Direction == PaymentDirection.Inbound
                    ? FinancialLedgerEntryType.Receipt
                    : FinancialLedgerEntryType.Disbursement,
                command.PaidAtUtc,
                PaymentId: payment.Id));

        AddAllocations(payment, command, context, now);
        await db.SaveChangesAsync(cancellationToken);
        var position = await positionReader.GetPaymentPositionAsync(payment, cancellationToken);
        return ToResult(payment, position);
    }

    private async Task ValidatePartyAsync(
        Guid companyId,
        FinancialPartyReference party,
        CancellationToken cancellationToken)
    {
        var isValid = party.Kind switch
        {
            FinancialPartyKind.Customer when party.CustomerId.HasValue =>
                await db.Customers.AnyAsync(
                    item => item.CompanyId == companyId && item.Id == party.CustomerId.Value,
                    cancellationToken),
            FinancialPartyKind.Supplier when party.SupplierId.HasValue =>
                await db.Suppliers.AnyAsync(
                    item => item.CompanyId == companyId && item.Id == party.SupplierId.Value,
                    cancellationToken),
            FinancialPartyKind.FinanceProvider when party.FinanceProviderId.HasValue =>
                await db.InstallmentProviders.AnyAsync(
                    item => item.CompanyId == companyId && item.Id == party.FinanceProviderId.Value,
                    cancellationToken),
            FinancialPartyKind.Other => !string.IsNullOrWhiteSpace(party.CounterpartyName),
            _ => false
        };

        if (!isValid)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The payment party is missing or does not belong to the current company.");
        }
    }

    private async Task ValidateDocumentBalancesAsync(
        PostPaymentCommand command,
        CancellationToken cancellationToken)
    {
        foreach (var group in (command.SalesAllocations ?? []).GroupBy(item => item.SalesInvoiceId))
        {
            var outstanding = await positionReader.GetSalesOutstandingAsync(
                group.Key,
                cancellationToken);
            EnsureAllocationFits(group.Sum(item => item.Amount), outstanding, "sales invoice");
            foreach (var allocation in group)
            {
                await ValidateRepairDetailsAsync(allocation, cancellationToken);
            }
        }

        foreach (var group in (command.PurchaseAllocations ?? []).GroupBy(item => item.PurchaseInvoiceId))
        {
            var outstanding = await positionReader.GetPurchaseOutstandingAsync(
                group.Key,
                cancellationToken);
            EnsureAllocationFits(group.Sum(item => item.Amount), outstanding, "purchase invoice");
        }

        foreach (var group in (command.TradeInAllocations ?? []).GroupBy(item => item.TradeInReceiptId))
        {
            var outstanding = await positionReader.GetTradeInOutstandingAsync(
                group.Key,
                cancellationToken);
            EnsureAllocationFits(group.Sum(item => item.Amount), outstanding, "trade-in receipt");
        }
    }

    private async Task ValidateRepairDetailsAsync(
        SalesPaymentAllocationRequest allocation,
        CancellationToken cancellationToken)
    {
        var details = allocation.RepairDetails ?? [];
        if (details.Sum(item => item.Amount) > allocation.Amount)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.AllocationExceedsAvailable,
                "Repair attribution exceeds the parent sales allocation.");
        }

        foreach (var detail in details)
        {
            FinancialServiceSupport.EnsurePositive(detail.Amount, "Repair allocation amount");
            var valid = await db.RepairOrders.AnyAsync(
                item => item.Id == detail.RepairOrderId && item.SalesInvoiceId == allocation.SalesInvoiceId,
                cancellationToken);
            if (!valid)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.CrossCompanyReference,
                    "The repair attribution does not belong to the allocated sales invoice.");
            }
        }
    }

    private void AddAllocations(
        Payment payment,
        PostPaymentCommand command,
        FinancialCommandContext context,
        DateTimeOffset now)
    {
        foreach (var request in command.SalesAllocations ?? [])
        {
            var allocation = new PaymentSalesAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = payment.Id,
                SalesInvoiceId = request.SalesInvoiceId,
                Amount = request.Amount,
                Purpose = request.Purpose,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.PaidAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId
            };
            foreach (var detail in request.RepairDetails ?? [])
            {
                allocation.RepairDetails.Add(new PaymentRepairAllocationDetail
                {
                    CompanyId = context.CompanyId,
                    SalesInvoiceId = request.SalesInvoiceId,
                    PaymentSalesAllocationId = allocation.Id,
                    RepairOrderId = detail.RepairOrderId,
                    Amount = detail.Amount
                });
            }

            payment.SalesAllocations.Add(allocation);
        }

        foreach (var request in command.PurchaseAllocations ?? [])
        {
            payment.PurchaseAllocations.Add(new PaymentPurchaseAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = payment.Id,
                PurchaseInvoiceId = request.PurchaseInvoiceId,
                Amount = request.Amount,
                Purpose = request.Purpose,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.PaidAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId
            });
        }

        foreach (var request in command.TradeInAllocations ?? [])
        {
            payment.TradeInAllocations.Add(new PaymentTradeInAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = payment.Id,
                TradeInReceiptId = request.TradeInReceiptId,
                Amount = request.Amount,
                Purpose = request.Purpose,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.PaidAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId
            });
        }
    }

    private static IReadOnlyCollection<FinancialDocumentLock> BuildDocumentLocks(PostPaymentCommand command)
    {
        var locks = new List<FinancialDocumentLock>();
        locks.AddRange((command.SalesAllocations ?? [])
            .Select(item => new FinancialDocumentLock("SalesInvoice", item.SalesInvoiceId)));
        locks.AddRange((command.PurchaseAllocations ?? [])
            .Select(item => new FinancialDocumentLock("PurchaseInvoice", item.PurchaseInvoiceId)));
        locks.AddRange((command.TradeInAllocations ?? [])
            .Select(item => new FinancialDocumentLock("TradeInReceipt", item.TradeInReceiptId)));
        locks.AddRange((command.SalesAllocations ?? [])
            .SelectMany(item => item.RepairDetails ?? [])
            .Select(item => new FinancialDocumentLock("RepairOrder", item.RepairOrderId)));
        return locks;
    }

    private static void Validate(PostPaymentCommand command)
    {
        FinancialServiceSupport.EnsureRequired(command.Number, "Payment number", 80);
        FinancialServiceSupport.EnsurePositive(command.Amount, "Payment amount");
        FinancialServiceSupport.EnsureRequired(command.Currency, "Currency", 3);

        if (command.Kind is PaymentKind.Refund or PaymentKind.Reversal)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "Refund and reversal payments must use their dedicated services.");
        }

        if ((command.Kind == PaymentKind.Receipt && command.Direction != PaymentDirection.Inbound) ||
            (command.Kind == PaymentKind.Disbursement && command.Direction != PaymentDirection.Outbound))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Payment kind and direction are inconsistent.");
        }

        var sales = command.SalesAllocations ?? [];
        var purchases = command.PurchaseAllocations ?? [];
        var tradeIns = command.TradeInAllocations ?? [];
        var allocated = sales.Sum(item => item.Amount) +
            purchases.Sum(item => item.Amount) +
            tradeIns.Sum(item => item.Amount);
        FinancialInvariantCalculator.CalculateUnallocated(command.Amount, allocated, 0m, 0m);

        if (sales.Any(item => item.Amount <= 0m) ||
            purchases.Any(item => item.Amount <= 0m) ||
            tradeIns.Any(item => item.Amount <= 0m))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Allocation amounts must be greater than zero.");
        }

        if (command.Direction == PaymentDirection.Inbound && (purchases.Count > 0 || tradeIns.Count > 0) ||
            command.Direction == PaymentDirection.Outbound && sales.Count > 0)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Payment direction is inconsistent with its allocation documents.");
        }
    }

    private static void EnsureAllocationFits(decimal amount, decimal outstanding, string documentName)
    {
        if (amount > outstanding)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.AllocationExceedsAvailable,
                $"The allocation exceeds the outstanding {documentName} amount.");
        }
    }

    internal static PaymentPositionResult ToResult(Payment payment, PaymentPositionSnapshot position) =>
        new(
            payment.Id,
            payment.Number,
            payment.Status,
            payment.Amount,
            position.AllocatedAmount,
            position.RefundedAmount,
            position.UnallocatedAmount,
            position.LedgerEntryId);
}
