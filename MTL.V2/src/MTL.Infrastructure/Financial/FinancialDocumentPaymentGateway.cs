using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialDocumentPaymentGateway(
    AppDbContext db,
    ICurrentUser currentUser,
    IPaymentService paymentService,
    IOptions<FinancialCoreOptions> options) : IFinancialDocumentPaymentGateway
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public bool IsFinancialCoreWriter => options.Value.WriteMode == FinancialWriteMode.FinancialCore;

    public async Task<FinancialDocumentPaymentState> GetSalesAsync(
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default)
    {
        var actual = await db.PaymentSalesAllocations
            .AsNoTracking()
            .Where(allocation =>
                allocation.SalesInvoiceId == salesInvoiceId &&
                allocation.Status == FinancialRecordStatus.Posted &&
                allocation.ReversalOfAllocationId == null &&
                allocation.Payment.Status != PaymentStatus.Reversed &&
                allocation.Payment.Status != PaymentStatus.Failed &&
                !db.PaymentSalesAllocations.Any(reversal =>
                    reversal.ReversalOfAllocationId == allocation.Id &&
                    reversal.Status == FinancialRecordStatus.Posted))
            .OrderBy(allocation => allocation.EffectiveAtUtc)
            .ThenBy(allocation => allocation.Id)
            .Select(allocation => new FinancialDocumentPaymentItem(
                allocation.Payment.Id,
                allocation.Payment.Method,
                allocation.Payment.FinancialAccountId,
                allocation.Payment.FinancialAccount.Name,
                allocation.Amount,
                allocation.EffectiveAtUtc,
                false,
                allocation.Payment.BankReference,
                allocation.Payment.Notes))
            .ToListAsync(cancellationToken);

        var schedules = await db.PaymentSchedules
            .AsNoTracking()
            .Where(schedule =>
                schedule.SalesInvoiceId == salesInvoiceId &&
                schedule.Status == PaymentScheduleStatus.Pending &&
                schedule.ActualPaymentId == null)
            .OrderBy(schedule => schedule.ExpectedAtUtc)
            .ThenBy(schedule => schedule.Id)
            .Select(schedule => new FinancialDocumentPaymentItem(
                schedule.Id,
                schedule.ExpectedMethod ?? FinancialPaymentMethod.Other,
                schedule.ExpectedFinancialAccountId,
                schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.Name,
                schedule.ExpectedAmount,
                schedule.ExpectedAtUtc,
                true,
                null,
                schedule.Notes))
            .ToListAsync(cancellationToken);

        return new FinancialDocumentPaymentState(
            actual.Sum(item => item.Amount),
            schedules.Sum(item => item.Amount),
            [.. actual, .. schedules]);
    }

    public async Task<FinancialDocumentPaymentState> GetPurchaseAsync(
        Guid purchaseInvoiceId,
        CancellationToken cancellationToken = default)
    {
        var actual = await db.PaymentPurchaseAllocations
            .AsNoTracking()
            .Where(allocation =>
                allocation.PurchaseInvoiceId == purchaseInvoiceId &&
                allocation.Status == FinancialRecordStatus.Posted &&
                allocation.ReversalOfAllocationId == null &&
                allocation.Payment.Status != PaymentStatus.Reversed &&
                allocation.Payment.Status != PaymentStatus.Failed &&
                !db.PaymentPurchaseAllocations.Any(reversal =>
                    reversal.ReversalOfAllocationId == allocation.Id &&
                    reversal.Status == FinancialRecordStatus.Posted))
            .OrderBy(allocation => allocation.EffectiveAtUtc)
            .ThenBy(allocation => allocation.Id)
            .Select(allocation => new FinancialDocumentPaymentItem(
                allocation.Payment.Id,
                allocation.Payment.Method,
                allocation.Payment.FinancialAccountId,
                allocation.Payment.FinancialAccount.Name,
                allocation.Amount,
                allocation.EffectiveAtUtc,
                false,
                allocation.Payment.BankReference,
                allocation.Payment.Notes))
            .ToListAsync(cancellationToken);

        return new FinancialDocumentPaymentState(
            actual.Sum(item => item.Amount),
            0m,
            actual);
    }

    public async Task<FinancialDocumentPaymentState> PostSalesAsync(
        FinancialSalesPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureCoreWriter();
        if (request.Payments.Count > 1 && db.Database.CurrentTransaction is null)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var state = await PostSalesCoreAsync(request, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return state;
        }

        return await PostSalesCoreAsync(request, cancellationToken);
    }

    private async Task<FinancialDocumentPaymentState> PostSalesCoreAsync(
        FinancialSalesPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var (companyId, actorUserId) = GetIdentity();
        for (var index = 0; index < request.Payments.Count; index++)
        {
            var draft = request.Payments[index];
            EnsurePositive(draft.Amount);
            var accountId = await ResolveAccountAsync(draft.Method, draft.FinancialAccountId, cancellationToken);
            var command = new PostPaymentCommand(
                BuildNumber("THU", request.InvoiceNumber, request.IdempotencyKey, index),
                PaymentKind.Receipt,
                PaymentDirection.Inbound,
                request.BusinessSource,
                request.Purpose,
                draft.Method,
                request.CustomerId.HasValue
                    ? new FinancialPartyReference(FinancialPartyKind.Customer, CustomerId: request.CustomerId)
                    : new FinancialPartyReference(FinancialPartyKind.Other, CounterpartyName: request.CustomerName),
                accountId,
                draft.Amount,
                "VND",
                draft.PaidAtUtc.ToUniversalTime(),
                draft.Reference,
                draft.Notes,
                SalesAllocations:
                [
                    new SalesPaymentAllocationRequest(
                        request.SalesInvoiceId,
                        draft.Amount,
                        ToAllocationPurpose(request.Purpose))
                ]);
            var context = BuildContext(
                companyId,
                actorUserId,
                "sales-payment-post",
                request.IdempotencyKey,
                index,
                request.CorrelationId,
                command);
            await paymentService.PostAsync(context, command, cancellationToken);
        }

        return await GetSalesAsync(request.SalesInvoiceId, cancellationToken);
    }

    public async Task<FinancialDocumentPaymentState> PostPurchaseAsync(
        FinancialPurchasePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureCoreWriter();
        if (request.Payments.Count > 1 && db.Database.CurrentTransaction is null)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var state = await PostPurchaseCoreAsync(request, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return state;
        }

        return await PostPurchaseCoreAsync(request, cancellationToken);
    }

    private async Task<FinancialDocumentPaymentState> PostPurchaseCoreAsync(
        FinancialPurchasePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var (companyId, actorUserId) = GetIdentity();
        for (var index = 0; index < request.Payments.Count; index++)
        {
            var draft = request.Payments[index];
            EnsurePositive(draft.Amount);
            var accountId = await ResolveAccountAsync(draft.Method, draft.FinancialAccountId, cancellationToken);
            var command = new PostPaymentCommand(
                BuildNumber("CHI", request.InvoiceNumber, request.IdempotencyKey, index),
                PaymentKind.Disbursement,
                PaymentDirection.Outbound,
                FinancialBusinessSource.Purchase,
                FinancialPaymentPurpose.ImmediatePayment,
                draft.Method,
                new FinancialPartyReference(FinancialPartyKind.Supplier, SupplierId: request.SupplierId),
                accountId,
                draft.Amount,
                "VND",
                draft.PaidAtUtc.ToUniversalTime(),
                draft.Reference,
                draft.Notes,
                PurchaseAllocations:
                [
                    new PurchasePaymentAllocationRequest(
                        request.PurchaseInvoiceId,
                        draft.Amount,
                        FinancialAllocationPurpose.Settlement)
                ]);
            var context = BuildContext(
                companyId,
                actorUserId,
                "purchase-payment-post",
                request.IdempotencyKey,
                index,
                request.CorrelationId,
                command);
            await paymentService.PostAsync(context, command, cancellationToken);
        }

        return await GetPurchaseAsync(request.PurchaseInvoiceId, cancellationToken);
    }

    public async Task ReplacePendingSalesScheduleAsync(
        FinancialSalesScheduleRequest? request,
        Guid salesInvoiceId,
        CancellationToken cancellationToken = default)
    {
        EnsureCoreWriter();
        var pending = await db.PaymentSchedules
            .Where(schedule =>
                schedule.SalesInvoiceId == salesInvoiceId &&
                schedule.Status == PaymentScheduleStatus.Pending &&
                schedule.ActualPaymentId == null)
            .ToListAsync(cancellationToken);
        db.PaymentSchedules.RemoveRange(pending);

        if (request is not null)
        {
            if (request.ExpectedAmount <= 0m)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    "Scheduled payment amount must be positive.");
            }

            var account = await db.PaymentAccounts
                .AsNoTracking()
                .SingleOrDefaultAsync(item =>
                    item.Id == request.ExpectedFinancialAccountId &&
                    item.IsActive &&
                    item.AccountType != FinancialAccountType.Cash,
                    cancellationToken);
            if (account is null)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.CrossCompanyReference,
                    "The expected financial account is missing or inactive.");
            }

            db.PaymentSchedules.Add(new PaymentSchedule
            {
                CompanyId = GetIdentity().CompanyId,
                SalesInvoiceId = request.SalesInvoiceId,
                PayerKind = request.FinanceProviderId.HasValue
                    ? FinancialPartyKind.FinanceProvider
                    : FinancialPartyKind.Customer,
                CustomerId = request.FinanceProviderId.HasValue ? null : request.CustomerId,
                FinanceProviderId = request.FinanceProviderId,
                ExpectedFinancialAccountId = request.ExpectedFinancialAccountId,
                Purpose = FinancialPaymentPurpose.Other,
                ExpectedMethod = FinancialPaymentMethod.BankTransfer,
                ExpectedAmount = request.ExpectedAmount,
                ExpectedAtUtc = request.ExpectedAtUtc.ToUniversalTime(),
                Status = PaymentScheduleStatus.Pending,
                Notes = request.Notes
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Guid> ResolveAccountAsync(
        FinancialPaymentMethod method,
        Guid? requestedAccountId,
        CancellationToken cancellationToken)
    {
        if (method == FinancialPaymentMethod.Cash)
        {
            var cashAccounts = await db.PaymentAccounts
                .AsNoTracking()
                .Where(account => account.IsActive && account.AccountType == FinancialAccountType.Cash)
                .Select(account => account.Id)
                .Take(2)
                .ToListAsync(cancellationToken);
            if (cashAccounts.Count != 1)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.ResourceStateInvalid,
                    "Financial Core requires exactly one active cash account for this company.");
            }

            return cashAccounts[0];
        }

        if (!requestedAccountId.HasValue ||
            !await db.PaymentAccounts.AsNoTracking().AnyAsync(
                account => account.Id == requestedAccountId.Value &&
                    account.IsActive &&
                    account.AccountType != FinancialAccountType.Cash,
                cancellationToken))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The selected financial account is missing or inactive.");
        }

        return requestedAccountId.Value;
    }

    private (Guid CompanyId, Guid ActorUserId) GetIdentity() =>
        (currentUser.CompanyId ?? throw new UnauthorizedAccessException(),
            currentUser.UserId ?? throw new UnauthorizedAccessException());

    private void EnsureCoreWriter()
    {
        if (!IsFinancialCoreWriter)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The Financial Core payment gateway cannot write while the legacy writer is selected.");
        }
    }

    private static void EnsurePositive(decimal amount)
    {
        if (amount <= 0m)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Payment amount must be positive.");
        }
    }

    private static FinancialAllocationPurpose ToAllocationPurpose(FinancialPaymentPurpose purpose) => purpose switch
    {
        FinancialPaymentPurpose.Deposit => FinancialAllocationPurpose.Deposit,
        FinancialPaymentPurpose.DebtCollection => FinancialAllocationPurpose.DebtCollection,
        _ => FinancialAllocationPurpose.Settlement
    };

    private static FinancialCommandContext BuildContext(
        Guid companyId,
        Guid actorUserId,
        string scope,
        string idempotencyKey,
        int index,
        string correlationId,
        PostPaymentCommand command) =>
        new(
            companyId,
            actorUserId,
            scope,
            $"{idempotencyKey.Trim()}:{index + 1}",
            Fingerprint(command),
            command.PaidAtUtc,
            correlationId);

    private static string BuildNumber(
        string prefix,
        string invoiceNumber,
        string idempotencyKey,
        int index)
    {
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)))[..10];
        return $"{prefix}-{invoiceNumber}-{index + 1:00}-{suffix}";
    }

    private static string Fingerprint(PostPaymentCommand command) =>
        Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command, SerializerOptions))));
}
