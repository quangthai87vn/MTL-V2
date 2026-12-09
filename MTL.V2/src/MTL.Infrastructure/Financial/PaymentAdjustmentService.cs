using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class PaymentAdjustmentService(
    AppDbContext db,
    IFinancialCommandExecutor commandExecutor,
    IFinancialPeriodGuard periodGuard,
    IFinancialLockManager lockManager,
    IFinancialPostingService postingService,
    IFinancialAuthorization authorization,
    IFinancialClock clock,
    FinancialPositionReader positionReader) : IPaymentAdjustmentService
{
    public async Task<FinancialCommandExecution<PaymentPositionResult>> RefundAsync(
        FinancialCommandContext context,
        RefundPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.PaymentsRefund, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.PaidAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        FinancialServiceSupport.EnsureRequired(command.RefundNumber, "Refund number", 80);
        FinancialServiceSupport.EnsureRequired(command.Reason, "Refund reason", 1000);
        FinancialServiceSupport.EnsurePositive(command.Amount, "Refund amount");
        FinancialServiceSupport.EnsureContextDate(context, command.PaidAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => RefundCoreAsync(context, command, token),
            cancellationToken);
    }

    public async Task<FinancialCommandExecution<PaymentPositionResult>> ReverseAsync(
        FinancialCommandContext context,
        ReversePaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAllowedAsync(Permissions.PaymentsReverse, cancellationToken);
        await FinancialServiceSupport.EnsureBackdatePermissionAsync(
            command.EffectiveAtUtc,
            clock,
            authorization,
            Permissions.PaymentsBackdate,
            cancellationToken);
        FinancialServiceSupport.EnsureRequired(command.ReversalNumber, "Reversal number", 80);
        FinancialServiceSupport.EnsureRequired(command.Reason, "Reversal reason", 1000);
        FinancialServiceSupport.EnsureContextDate(context, command.EffectiveAtUtc);

        return await commandExecutor.ExecuteAsync(
            context,
            token => ReverseCoreAsync(context, command, token),
            cancellationToken);
    }

    public async Task<Guid> CorrectSalesSourceAsync(FinancialCommandContext context, Guid invoiceId,
        Guid paymentId, Guid targetId, string reason, IPaymentService payments, CancellationToken ct, decimal? correctedAmount = null)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Transaction required");
        await authorization.EnsureAllowedAsync(Permissions.SalesManage, ct);
        await authorization.EnsureAllowedAsync(Permissions.PaymentsPost, ct);
        FinancialServiceSupport.EnsureRequired(reason, "Reason", 500);
        var source = await db.FinancialPayments.AsNoTracking()
            .Include(x => x.SalesAllocations).ThenInclude(x => x.RepairDetails)
            .SingleAsync(x => x.Id == paymentId && x.CompanyId == context.CompanyId, ct);
        var allocation = source.SalesAllocations.Single();
        var target = await db.PaymentAccounts.SingleOrDefaultAsync(x => x.Id == targetId &&
            x.CompanyId == context.CompanyId && x.IsActive && x.Currency == "VND" &&
            (x.AccountType == FinancialAccountType.Bank || x.AccountType == FinancialAccountType.Cash), ct);
        var amount = correctedAmount ?? source.Amount;
        if (amount <= 0 || (correctedAmount.HasValue && amount != decimal.Truncate(amount)))
            throw new FinancialServiceException(FinancialErrorCodes.ValidationFailed, "Số tiền thực nhận phải là số nguyên dương.");
        if (target == null || (source.FinancialAccountId == targetId && amount == source.Amount) || source.Currency != "VND" ||
            source.Kind != PaymentKind.Receipt || source.Direction != PaymentDirection.Inbound ||
            allocation.SalesInvoiceId != invoiceId || allocation.Amount != source.Amount ||
            allocation.Status != FinancialRecordStatus.Posted || allocation.ReversalOfAllocationId != null)
            throw new FinancialServiceException(FinancialErrorCodes.ValidationFailed, "Nguồn tiền hoặc khoản thu không hợp lệ.");

        FinancialServiceSupport.EnsureContextDate(context, source.PaidAtUtc);
        var date = FinancialBusinessTime.ToBusinessDate(source.PaidAtUtc);
        if (source.ConfirmedByUserId != context.ActorUserId || date != FinancialBusinessTime.ToBusinessDate(clock.UtcNow))
            await authorization.EnsureAllowedAsync(Permissions.PaymentsReverse, ct);
        await periodGuard.EnsureOpenAndLockAsync(context.CompanyId, date, [source.FinancialAccountId, targetId], ct);
        var reverse = new ReversePaymentCommand(source.Id, $"DC-R-{source.Id:N}", source.PaidAtUtc, reason);
        await commandExecutor.ExecuteAsync(context, token => ReverseCoreAsync(context, reverse, token), ct);
        // Round cumulative shares so individual machine amounts add up to the corrected attribution.
        var details = new List<RepairAllocationRequest>();
        decimal originalShare = 0, correctedShare = 0;
        foreach (var detail in allocation.RepairDetails.OrderBy(x => x.RepairOrderId))
        {
            originalShare += detail.Amount;
            var next = amount == source.Amount ? originalShare : decimal.Round(amount * originalShare / source.Amount);
            if (next > correctedShare) details.Add(new(detail.RepairOrderId, next - correctedShare));
            correctedShare = next;
        }
        var replacement = new PostPaymentCommand($"DC-P-{source.Id:N}", source.Kind, source.Direction,
            source.BusinessSource, source.Purpose, target.AccountType == FinancialAccountType.Cash
                ? FinancialPaymentMethod.Cash : FinancialPaymentMethod.BankTransfer,
            new(source.PartyKind, source.CustomerId, source.SupplierId, source.FinanceProviderId, source.CounterpartyName),
            targetId, amount, source.Currency, source.PaidAtUtc, Notes: reason,
            SalesAllocations: [new(invoiceId, amount, allocation.Purpose, details)]);
        var result = await payments.PostAsync(context with { Scope = "sales-source-post" }, replacement, ct);
        return result.Value.PaymentId;
    }

    private async Task<PaymentPositionResult> RefundCoreAsync(
        FinancialCommandContext context,
        RefundPaymentCommand command,
        CancellationToken cancellationToken)
    {
        var originalSnapshot = await db.FinancialPayments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.OriginalPaymentId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The original payment was not found in the current company.");
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.PaidAtUtc);
        await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [originalSnapshot.FinancialAccountId, command.FinancialAccountId],
            cancellationToken);
        var documents = command.CreditNoteId.HasValue
            ? new[] { new FinancialDocumentLock("CreditNote", command.CreditNoteId.Value) }
            : [];
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [originalSnapshot.FinancialAccountId, command.FinancialAccountId],
                [command.OriginalPaymentId],
                documents,
                []),
            cancellationToken);

        var original = await db.FinancialPayments.SingleAsync(
            item => item.Id == command.OriginalPaymentId,
            cancellationToken);
        if (original.Direction != PaymentDirection.Inbound ||
            original.Kind != PaymentKind.Receipt ||
            original.Status is PaymentStatus.Draft or PaymentStatus.Refunded or PaymentStatus.Reversed or PaymentStatus.Failed)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The original payment cannot be refunded in its current state.");
        }

        var originalPosition = await positionReader.GetPaymentPositionAsync(original, cancellationToken);
        var refundable = FinancialInvariantCalculator.CalculateRefundable(
            original.Amount,
            originalPosition.RefundedAmount,
            0m);
        if (command.Amount > refundable)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.RefundExceedsRefundable,
                "The requested refund exceeds the refundable balance.");
        }

        await ValidateRefundSourceAsync(original, originalPosition, command, cancellationToken);
        var now = clock.UtcNow;
        var refund = new Payment
        {
            CompanyId = context.CompanyId,
            Number = command.RefundNumber.Trim(),
            Kind = PaymentKind.Refund,
            Direction = PaymentDirection.Outbound,
            BusinessSource = original.BusinessSource,
            Purpose = FinancialPaymentPurpose.Refund,
            Method = command.Method,
            Status = PaymentStatus.Posted,
            PartyKind = original.PartyKind,
            CustomerId = original.CustomerId,
            SupplierId = original.SupplierId,
            FinanceProviderId = original.FinanceProviderId,
            CounterpartyName = original.CounterpartyName,
            FinancialAccountId = command.FinancialAccountId,
            Amount = command.Amount,
            Currency = original.Currency,
            PaidAtUtc = command.PaidAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            ConfirmedByUserId = context.ActorUserId,
            BankReference = command.BankReference?.Trim(),
            Notes = command.Notes?.Trim(),
            Reason = command.Reason.Trim(),
            CorrelationId = context.CorrelationId
        };
        db.FinancialPayments.Add(refund);
        postingService.Stage(
            context,
            new FinancialLedgerPostingRequest(
                command.FinancialAccountId,
                (await GetCompanyPeriodAsync(context.CompanyId, businessDate, cancellationToken)).Id,
                refund.Id,
                -command.Amount,
                refund.Currency,
                FinancialLedgerEntryType.Refund,
                command.PaidAtUtc,
                PaymentId: refund.Id,
                Reason: command.Reason));
        db.PaymentRefunds.Add(new PaymentRefund
        {
            CompanyId = context.CompanyId,
            OriginalPaymentId = original.Id,
            RefundPaymentId = refund.Id,
            Source = command.Source,
            Amount = command.Amount,
            EffectiveAtUtc = command.PaidAtUtc,
            CreditNoteId = command.CreditNoteId,
            ApprovedByUserId = context.ActorUserId,
            Reason = command.Reason.Trim()
        });

        var newRefundedAmount = originalPosition.RefundedAmount + command.Amount;
        original.Status = newRefundedAmount == original.Amount
            ? PaymentStatus.Refunded
            : PaymentStatus.PartiallyRefunded;
        original.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        return PaymentService.ToResult(
            refund,
            await positionReader.GetPaymentPositionAsync(refund, cancellationToken));
    }

    private async Task ValidateRefundSourceAsync(
        Payment original,
        PaymentPositionSnapshot originalPosition,
        RefundPaymentCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Source is RefundSource.UnallocatedPayment or RefundSource.CustomerCredit)
        {
            if (command.Amount > originalPosition.UnallocatedAmount)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.RefundExceedsRefundable,
                    "The refund exceeds the original payment's unallocated/customer-credit balance.");
            }

            return;
        }

        if (!command.CreditNoteId.HasValue)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A document-overpayment refund requires a posted credit note.");
        }

        var creditNote = await db.CreditNotes.SingleAsync(
            item => item.Id == command.CreditNoteId.Value,
            cancellationToken);
        if (creditNote.Status != FinancialAdjustmentStatus.Posted)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The credit note is not posted.");
        }

        decimal overpayment;
        bool originalAllocatedToDocument;
        if (creditNote.SalesInvoiceId.HasValue)
        {
            overpayment = (await positionReader.GetSalesDocumentPositionAsync(
                creditNote.SalesInvoiceId.Value,
                cancellationToken)).OverpaymentAmount;
            originalAllocatedToDocument = await db.PaymentSalesAllocations.AnyAsync(
                item => item.PaymentId == original.Id &&
                    item.SalesInvoiceId == creditNote.SalesInvoiceId &&
                    item.ReversalOfAllocationId == null,
                cancellationToken);
        }
        else if (creditNote.PurchaseInvoiceId.HasValue)
        {
            overpayment = (await positionReader.GetPurchaseDocumentPositionAsync(
                creditNote.PurchaseInvoiceId.Value,
                cancellationToken)).OverpaymentAmount;
            originalAllocatedToDocument = await db.PaymentPurchaseAllocations.AnyAsync(
                item => item.PaymentId == original.Id &&
                    item.PurchaseInvoiceId == creditNote.PurchaseInvoiceId &&
                    item.ReversalOfAllocationId == null,
                cancellationToken);
        }
        else
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The credit note has no supported source document.");
        }

        if (!originalAllocatedToDocument || command.Amount > overpayment)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.RefundExceedsRefundable,
                "The refund exceeds the verified document overpayment from the original payment.");
        }
    }

    private async Task<PaymentPositionResult> ReverseCoreAsync(
        FinancialCommandContext context,
        ReversePaymentCommand command,
        CancellationToken cancellationToken)
    {
        var originalSnapshot = await db.FinancialPayments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == command.OriginalPaymentId, cancellationToken)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The original payment was not found in the current company.");
        var documents = await BuildReversalDocumentLocksAsync(command.OriginalPaymentId, cancellationToken);
        var businessDate = FinancialBusinessTime.ToBusinessDate(command.EffectiveAtUtc);
        var period = await periodGuard.EnsureOpenAndLockAsync(
            context.CompanyId,
            businessDate,
            [originalSnapshot.FinancialAccountId],
            cancellationToken);
        await lockManager.AcquireAsync(
            new FinancialLockRequest(
                context.CompanyId,
                businessDate,
                [originalSnapshot.FinancialAccountId],
                [command.OriginalPaymentId],
                documents,
                []),
            cancellationToken);

        var original = await db.FinancialPayments
            .Include(item => item.SalesAllocations.Where(allocation => allocation.ReversalOfAllocationId == null))
                .ThenInclude(allocation => allocation.RepairDetails)
            .Include(item => item.PurchaseAllocations.Where(allocation => allocation.ReversalOfAllocationId == null))
            .Include(item => item.TradeInAllocations.Where(allocation => allocation.ReversalOfAllocationId == null))
            .Include(item => item.LedgerEntries)
            .SingleAsync(item => item.Id == command.OriginalPaymentId, cancellationToken);
        var originalPosition = await positionReader.GetPaymentPositionAsync(original, cancellationToken);
        if (original.Status != PaymentStatus.Posted ||
            original.Kind is PaymentKind.Refund or PaymentKind.Reversal ||
            originalPosition.RefundedAmount > 0m ||
            original.ReversedByPayment is not null)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The payment cannot be reversed in its current state.");
        }

        var originalLedger = original.LedgerEntries.SingleOrDefault()
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The original payment has no ledger entry.");
        var now = clock.UtcNow;
        var reversal = new Payment
        {
            CompanyId = context.CompanyId,
            Number = command.ReversalNumber.Trim(),
            Kind = PaymentKind.Reversal,
            Direction = original.Direction == PaymentDirection.Inbound
                ? PaymentDirection.Outbound
                : PaymentDirection.Inbound,
            BusinessSource = original.BusinessSource,
            Purpose = FinancialPaymentPurpose.Other,
            Method = original.Method,
            Status = PaymentStatus.Posted,
            PartyKind = original.PartyKind,
            CustomerId = original.CustomerId,
            SupplierId = original.SupplierId,
            FinanceProviderId = original.FinanceProviderId,
            CounterpartyName = original.CounterpartyName,
            FinancialAccountId = original.FinancialAccountId,
            Amount = original.Amount,
            Currency = original.Currency,
            PaidAtUtc = command.EffectiveAtUtc,
            EnteredAtUtc = now,
            PostedAtUtc = now,
            ConfirmedByUserId = context.ActorUserId,
            Reason = command.Reason.Trim(),
            CorrelationId = context.CorrelationId,
            ReversalOfPaymentId = original.Id
        };
        db.FinancialPayments.Add(reversal);
        postingService.Stage(
            context,
            new FinancialLedgerPostingRequest(
                original.FinancialAccountId,
                period.CompanyPeriodId,
                reversal.Id,
                -originalLedger.SignedAmount,
                original.Currency,
                FinancialLedgerEntryType.Reversal,
                command.EffectiveAtUtc,
                PaymentId: reversal.Id,
                ReversalOfLedgerEntryId: originalLedger.Id,
                Reason: command.Reason));
        AddAllocationReversals(original, reversal, context, command, now);
        original.Status = PaymentStatus.Reversed;
        original.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        return PaymentService.ToResult(
            reversal,
            await positionReader.GetPaymentPositionAsync(reversal, cancellationToken));
    }

    private void AddAllocationReversals(
        Payment original,
        Payment reversal,
        FinancialCommandContext context,
        ReversePaymentCommand command,
        DateTimeOffset now)
    {
        foreach (var source in original.SalesAllocations)
        {
            var allocation = new PaymentSalesAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = reversal.Id,
                SalesInvoiceId = source.SalesInvoiceId,
                Amount = source.Amount,
                Purpose = FinancialAllocationPurpose.Reversal,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.EffectiveAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId,
                ReversalOfAllocationId = source.Id
            };
            foreach (var detail in source.RepairDetails)
            {
                allocation.RepairDetails.Add(new PaymentRepairAllocationDetail
                {
                    CompanyId = context.CompanyId,
                    SalesInvoiceId = source.SalesInvoiceId,
                    PaymentSalesAllocationId = allocation.Id,
                    RepairOrderId = detail.RepairOrderId,
                    Amount = detail.Amount
                });
            }

            reversal.SalesAllocations.Add(allocation);
        }

        foreach (var source in original.PurchaseAllocations)
        {
            reversal.PurchaseAllocations.Add(new PaymentPurchaseAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = reversal.Id,
                PurchaseInvoiceId = source.PurchaseInvoiceId,
                Amount = source.Amount,
                Purpose = FinancialAllocationPurpose.Reversal,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.EffectiveAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId,
                ReversalOfAllocationId = source.Id
            });
        }

        foreach (var source in original.TradeInAllocations)
        {
            reversal.TradeInAllocations.Add(new PaymentTradeInAllocation
            {
                CompanyId = context.CompanyId,
                PaymentId = reversal.Id,
                TradeInReceiptId = source.TradeInReceiptId,
                Amount = source.Amount,
                Purpose = FinancialAllocationPurpose.Reversal,
                Status = FinancialRecordStatus.Posted,
                EffectiveAtUtc = command.EffectiveAtUtc,
                EnteredAtUtc = now,
                PostedAtUtc = now,
                ConfirmedByUserId = context.ActorUserId,
                ReversalOfAllocationId = source.Id
            });
        }
    }

    private async Task<IReadOnlyCollection<FinancialDocumentLock>> BuildReversalDocumentLocksAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var documents = new List<FinancialDocumentLock>();
        documents.AddRange(await db.PaymentSalesAllocations
            .Where(item => item.PaymentId == paymentId && item.ReversalOfAllocationId == null)
            .Select(item => new FinancialDocumentLock("SalesInvoice", item.SalesInvoiceId))
            .ToListAsync(cancellationToken));
        documents.AddRange(await db.PaymentPurchaseAllocations
            .Where(item => item.PaymentId == paymentId && item.ReversalOfAllocationId == null)
            .Select(item => new FinancialDocumentLock("PurchaseInvoice", item.PurchaseInvoiceId))
            .ToListAsync(cancellationToken));
        documents.AddRange(await db.PaymentTradeInAllocations
            .Where(item => item.PaymentId == paymentId && item.ReversalOfAllocationId == null)
            .Select(item => new FinancialDocumentLock("TradeInReceipt", item.TradeInReceiptId))
            .ToListAsync(cancellationToken));
        documents.AddRange(await db.PaymentRepairAllocationDetails
            .Where(item => item.PaymentSalesAllocation.PaymentId == paymentId &&
                item.PaymentSalesAllocation.ReversalOfAllocationId == null)
            .Select(item => new FinancialDocumentLock("RepairOrder", item.RepairOrderId))
            .ToListAsync(cancellationToken));
        return documents;
    }

    private Task<FinancialPeriod> GetCompanyPeriodAsync(
        Guid companyId,
        DateOnly businessDate,
        CancellationToken cancellationToken) =>
        db.FinancialPeriods.SingleAsync(
            item => item.CompanyId == companyId &&
                item.Scope == FinancialPeriodScope.Company &&
                item.BusinessDate == businessDate,
            cancellationToken);
}
