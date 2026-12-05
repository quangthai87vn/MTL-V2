using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Companies;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class FinancialServicesPostgresTests
{
    private static readonly DateTimeOffset EffectiveAtUtc = new(2026, 12, 2, 2, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task PaymentPost_IsAtomicAndIdempotent_AndRejectsFingerprintReuse()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var context = CommandContext(seed, "payment-post", "payment-001", EffectiveAtUtc, 'a');
        var command = Receipt(seed, "PT-001", 1_000_000m,
            [new SalesPaymentAllocationRequest(seed.InvoiceId, 1_000_000m, FinancialAllocationPurpose.Settlement)]);

        var first = await services.Payment.PostAsync(context, command);
        var replay = await services.Payment.PostAsync(context, command);

        Assert.False(first.IsReplay);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.Value.PaymentId, replay.Value.PaymentId);
        Assert.Equal(1, await db.FinancialPayments.CountAsync());
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(1, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(1, await db.IdempotencyRequests.CountAsync());

        var conflict = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            services.Payment.PostAsync(context with { PayloadFingerprint = Fingerprint('b') }, command));
        Assert.Equal(FinancialErrorCodes.IdempotencyFingerprintConflict, conflict.Code);
    }

    [PostgresFact]
    public async Task BackdatedPayment_RequiresAuditReason()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var backdatedAt = EffectiveAtUtc.AddDays(-1);
        var withoutReason = Receipt(seed, "PT-BACKDATE-NO-REASON", 100_000m) with
        {
            PaidAtUtc = backdatedAt,
            Notes = null
        };

        var rejected = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            services.Payment.PostAsync(
                CommandContext(seed, "payment-post", "backdate-no-reason", backdatedAt, '4'),
                withoutReason));
        Assert.Equal(FinancialErrorCodes.ValidationFailed, rejected.Code);
        Assert.Equal(0, await db.FinancialPayments.CountAsync());

        var accepted = withoutReason with { Number = "PT-BACKDATE-WITH-REASON", Notes = "Đối soát sao kê ngày trước" };
        await services.Payment.PostAsync(
            CommandContext(seed, "payment-post", "backdate-with-reason", backdatedAt, '5'),
            accepted);
        Assert.Equal(1, await db.FinancialPayments.CountAsync());
    }

    [PostgresFact]
    public async Task DocumentGateway_UsesAmbientTransaction_AndNeverWritesLegacyPaymentRows()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var coreOptions = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.FinancialCoreOnly,
            WriteMode = FinancialWriteMode.FinancialCore,
            CutoverEffectiveAtUtc = EffectiveAtUtc.AddDays(-1),
            ReconciliationApprovalReference = "P03-TEST-APPROVED"
        });
        var gateway = new FinancialDocumentPaymentGateway(
            db,
            new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            services.Payment,
            coreOptions);
        var request = new FinancialSalesPaymentRequest(
            seed.InvoiceId,
            seed.CustomerId,
            "Financial Test Customer",
            "HD-TEST",
            FinancialBusinessSource.Sale,
            FinancialPaymentPurpose.ImmediatePayment,
            [new FinancialDocumentPaymentDraft(
                FinancialPaymentMethod.Cash,
                null,
                1_000_000m,
                EffectiveAtUtc)],
            "sales-create-test",
            "sales-create-test-correlation");

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var staged = await gateway.PostSalesAsync(request);
            Assert.Equal(1_000_000m, staged.SettledAmount);
            await transaction.RollbackAsync();
        }

        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(0, await db.IdempotencyRequests.CountAsync());

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var committed = await gateway.PostSalesAsync(request);
            Assert.Equal(1_000_000m, committed.SettledAmount);
            await transaction.CommitAsync();
        }

        Assert.Equal(1, await db.FinancialPayments.CountAsync());
        Assert.Equal(1, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(1, await db.IdempotencyRequests.CountAsync());
        Assert.Equal(0, await db.SalesPayments.CountAsync());
    }

    [PostgresFact]
    public async Task DocumentGateway_PreservesHistoricalAccountNameAfterAccountIsRetired()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        await gateway.PostSalesAsync(new FinancialSalesPaymentRequest(
            seed.InvoiceId,
            seed.CustomerId,
            "Financial Test Customer",
            "HD-HISTORICAL-ACCOUNT",
            FinancialBusinessSource.Sale,
            FinancialPaymentPurpose.ImmediatePayment,
            [new FinancialDocumentPaymentDraft(FinancialPaymentMethod.BankTransfer, seed.BankAccountId, 100_000m, EffectiveAtUtc)],
            "historical-account-payment",
            "historical-account-correlation"));

        var account = await db.PaymentAccounts.SingleAsync(item => item.Id == seed.BankAccountId);
        var accountName = account.Name;
        account.IsActive = false;
        account.IsDeleted = true;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var state = await gateway.GetSalesAsync(seed.InvoiceId);
        var payment = Assert.Single(state.Items, item => !item.IsScheduled);
        Assert.Equal(accountName, payment.FinancialAccountName);
        Assert.Equal(seed.BankAccountId, payment.FinancialAccountId);
    }

    [PostgresFact]
    public async Task DocumentGateway_MultiplePayments_RollsBackWholeBatch_WhenLaterPaymentExceedsOutstanding()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var request = new FinancialSalesPaymentRequest(
            seed.InvoiceId,
            seed.CustomerId,
            "Financial Test Customer",
            "HD-ATOMIC-BATCH",
            FinancialBusinessSource.Sale,
            FinancialPaymentPurpose.ImmediatePayment,
            [
                new FinancialDocumentPaymentDraft(
                    FinancialPaymentMethod.Cash,
                    null,
                    600_000m,
                    EffectiveAtUtc),
                new FinancialDocumentPaymentDraft(
                    FinancialPaymentMethod.BankTransfer,
                    seed.BankAccountId,
                    600_000m,
                    EffectiveAtUtc)
            ],
            "sales-atomic-batch",
            "sales-atomic-batch-correlation");

        var exception = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            gateway.PostSalesAsync(request));

        Assert.Equal(FinancialErrorCodes.AllocationExceedsAvailable, exception.Code);
        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(0, await db.IdempotencyRequests.CountAsync());
        Assert.Equal(0, await db.SalesPayments.CountAsync());
    }

    [PostgresFact]
    public async Task SalesApi_CreateWithCoreWriter_CommitsInvoicePaymentAllocationAndLedgerTogether()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var coreOptions = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.FinancialCoreOnly,
            WriteMode = FinancialWriteMode.FinancialCore,
            CutoverEffectiveAtUtc = EffectiveAtUtc.AddDays(-1),
            ReconciliationApprovalReference = "P03-TEST-APPROVED"
        });
        var gateway = new FinancialDocumentPaymentGateway(db, user, services.Payment, coreOptions);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["Idempotency-Key"] = "sales-api-core-create";
        controller.HttpContext.TraceIdentifier = "sales-api-core-create-correlation";
        var request = new CreateSalesInvoiceRequest(
            SalesInvoiceType.Sale,
            "Financial Test Customer",
            "0900000000",
            null,
            null,
            null,
            EffectiveAtUtc,
            [new CreateSalesInvoiceLineRequest(null, "Dịch vụ Financial Core", 1, "Dịch vụ", 100_000m, 0m, null)],
            null,
            null,
            0m,
            null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 100_000m, EffectiveAtUtc, null, null)],
            false,
            null,
            null,
            null,
            null,
            null)
        {
            CustomerId = seed.CustomerId
        };

        var action = await controller.Create(request, CancellationToken.None);
        var replay = await controller.Create(request, CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(action.Result);
        var invoice = Assert.IsType<SalesInvoiceDetails>(created.Value);
        var replayedInvoice = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replay.Result).Value);
        Assert.Equal(invoice.Id, replayedInvoice.Id);
        Assert.Equal(100_000m, invoice.PaidAmount);
        Assert.Equal(0m, invoice.OutstandingAmount);
        Assert.Single(invoice.Payments);
        Assert.Equal(0, await db.SalesPayments.CountAsync(item => item.SalesInvoiceId == invoice.Id));
        Assert.Equal(1, await db.PaymentSalesAllocations.CountAsync(item => item.SalesInvoiceId == invoice.Id));
        Assert.Equal(1, await db.FinancialPayments.CountAsync(item => item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == invoice.Id)));
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync(item => item.Payment != null && item.Payment.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == invoice.Id)));
        Assert.Equal(1, await db.SalesInvoices.CountAsync(item => item.Id == invoice.Id));
    }

    [PostgresFact]
    public async Task SalesApi_RepairIntake_DoesNotCreateActualCashBeforeReturn()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var serviceType = new ServiceType
        {
            CompanyId = seed.CompanyId,
            Name = "Kiểm tra sửa chữa",
            Code = "TEST-REPAIR",
            IsActive = true
        };
        db.ServiceTypes.Add(serviceType);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["Idempotency-Key"] = "repair-intake-no-cash";
        controller.HttpContext.TraceIdentifier = "repair-intake-no-cash-correlation";
        var request = new CreateSalesInvoiceRequest(
            SalesInvoiceType.Repair,
            "Financial Test Customer",
            "0900000000",
            null,
            null,
            null,
            EffectiveAtUtc,
            [],
            null,
            null,
            0m,
            null,
            [],
            false,
            null,
            null,
            null,
            null,
            "Tiếp nhận máy")
        {
            CustomerId = seed.CustomerId,
            RepairStatus = RepairStatus.InProgress,
            Repairs =
            [
                new CreateRepairOrderRequest("Laptop test", null, null, "Không lên nguồn", null, null, 500_000m, null, null)
                {
                    Services = [new CreateRepairServiceRequest(serviceType.Id, 500_000m, "Kiểm tra", "3 tháng")]
                }
            ]
        };

        var action = await controller.Create(request, CancellationToken.None);
        var invoice = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(action.Result).Value);
        Assert.Equal(RepairStatus.InProgress, invoice.RepairStatus);
        Assert.Equal(0m, invoice.PaidAmount);
        Assert.Equal(500_000m, invoice.OutstandingAmount);
        Assert.Empty(invoice.Payments);
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
    }

    [PostgresFact]
    public async Task SalesApi_PaidRepair_AllowsOperationalStatusUpdateWithoutRewritingPayment()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var serviceType = new ServiceType
        {
            CompanyId = seed.CompanyId,
            Name = "Sửa nguồn test",
            Code = "TEST-PAID-REPAIR",
            IsActive = true
        };
        var finalBankAccount = new PaymentAccount
        {
            CompanyId = seed.CompanyId,
            Code = "BANK-REPAIR-FINAL",
            Name = "Ngân hàng nhận phần còn lại",
            AccountType = FinancialAccountType.Bank
        };
        db.ServiceTypes.Add(serviceType);
        db.PaymentAccounts.Add(finalBankAccount);
        await db.SaveChangesAsync();
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["Idempotency-Key"] = "paid-repair-create";
        controller.HttpContext.TraceIdentifier = "paid-repair-correlation";
        var repair = new CreateRepairOrderRequest("Laptop paid test", null, null, "Mất nguồn", null, null, 500_000m, null, null)
        {
            Services = [new CreateRepairServiceRequest(serviceType.Id, 500_000m, null, "3 tháng")]
        };
        var createRequest = new CreateSalesInvoiceRequest(
            SalesInvoiceType.Repair, "Financial Test Customer", "0900000000", null, null, null, EffectiveAtUtc,
            [], null, null, 0m, null,
            [new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, seed.BankAccountId, 100_000m, EffectiveAtUtc, null, "Đặt cọc sửa chữa")],
            false, null, null, null, null, "Đang sửa")
        {
            CustomerId = seed.CustomerId,
            RepairStatus = RepairStatus.InProgress,
            Repairs = [repair]
        };
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(createRequest, CancellationToken.None)).Result).Value);

        controller.Request.Headers["Idempotency-Key"] = "paid-repair-operation-update";
        var updateRequest = createRequest with
        {
            Notes = "Đã sửa xong, chờ khách nhận",
            Payments =
            [
                new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, seed.BankAccountId, 100_000m, EffectiveAtUtc, null, "Đặt cọc sửa chữa")
            ]
        };
        updateRequest = updateRequest with
        {
            RepairStatus = RepairStatus.ReadyForReturn,
            Repairs = [repair with { Status = RepairStatus.ReadyForReturn }]
        };
        var updated = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, updateRequest, CancellationToken.None)).Result).Value);

        Assert.Equal(RepairStatus.ReadyForReturn, updated.RepairStatus);
        Assert.Equal(100_000m, updated.PaidAmount);
        Assert.Equal(1, await db.FinancialPayments.CountAsync());
        Assert.Equal(1, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());

        var returnedAt = EffectiveAtUtc.AddDays(2);
        controller.Request.Headers["Idempotency-Key"] = "paid-repair-return-and-collect";
        var returnRequest = createRequest with
        {
            Notes = "Đã thu đủ và trả máy",
            RepairStatus = RepairStatus.Returned,
            Repairs = [repair with { Status = RepairStatus.Returned }],
            Payments =
            [
                new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, seed.BankAccountId, 100_000m, EffectiveAtUtc, null, "Đặt cọc sửa chữa"),
                new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, finalBankAccount.Id, 400_000m, returnedAt, null, "Thu phần còn lại khi trả máy")
            ]
        };
        var returned = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, returnRequest, CancellationToken.None)).Result).Value);
        Assert.Equal(RepairStatus.Returned, returned.RepairStatus);
        Assert.Equal(500_000m, returned.PaidAmount);
        Assert.Equal(2, await db.FinancialPayments.CountAsync());
        Assert.Equal(2, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(2, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(returnedAt, await db.FinancialPayments.OrderByDescending(item => item.PaidAtUtc).Select(item => item.PaidAtUtc).FirstAsync());
        Assert.Equal(finalBankAccount.Id, await db.FinancialPayments.OrderByDescending(item => item.PaidAtUtc).Select(item => item.FinancialAccountId).FirstAsync());

        controller.Request.Headers["Idempotency-Key"] = "paid-repair-later-note";
        var laterNoteRequest = returnRequest with { Notes = "Ghi chú mới hơn" };
        await controller.Update(created.Id, laterNoteRequest, CancellationToken.None);
        controller.Request.Headers["Idempotency-Key"] = "paid-repair-return-and-collect";
        var replayed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, returnRequest, CancellationToken.None)).Result).Value);
        Assert.Equal("Ghi chú mới hơn", replayed.Notes);
        Assert.Equal(2, await db.FinancialPayments.CountAsync());
    }

    [PostgresFact]
    public async Task PurchaseApi_CreateWithCoreWriter_CommitsDocumentDisbursementAndLedgerTogether()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var coreOptions = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.FinancialCoreOnly,
            WriteMode = FinancialWriteMode.FinancialCore,
            CutoverEffectiveAtUtc = EffectiveAtUtc.AddDays(-1),
            ReconciliationApprovalReference = "P03-TEST-APPROVED"
        });
        var gateway = new FinancialDocumentPaymentGateway(db, user, services.Payment, coreOptions);
        var controller = new PurchasesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["Idempotency-Key"] = "purchase-api-core-create";
        controller.HttpContext.TraceIdentifier = "purchase-api-core-create-correlation";
        var request = new SavePurchaseRequest(
            seed.SupplierId,
            EffectiveAtUtc,
            EffectiveAtUtc,
            null,
            PurchaseInvoiceStatus.InProgress,
            null,
            null,
            null,
            null,
            [new SavePurchaseLineRequest(null, "DV-CORE", "Dịch vụ nhập kiểm thử", 1m, 0m, "Dịch vụ", 100_000m, 0m, 0m, null, null)],
            [new SavePurchasePaymentRequest(PaymentMethod.Cash, null, 100_000m, EffectiveAtUtc, null)]);

        var action = await controller.Create(request, CancellationToken.None);
        var replay = await controller.Create(request, CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(action.Result);
        var invoice = Assert.IsType<PurchaseDetails>(created.Value);
        var replayedInvoice = Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(replay.Result).Value);
        Assert.Equal(invoice.Id, replayedInvoice.Id);
        Assert.Equal(100_000m, invoice.PaidAmount);
        Assert.Single(invoice.Payments);
        Assert.Equal(0, await db.PurchasePayments.CountAsync(item => item.PurchaseInvoiceId == invoice.Id));
        Assert.Equal(1, await db.PaymentPurchaseAllocations.CountAsync(item => item.PurchaseInvoiceId == invoice.Id));
        Assert.Equal(1, await db.FinancialPayments.CountAsync(item => item.PurchaseAllocations.Any(allocation => allocation.PurchaseInvoiceId == invoice.Id)));
        Assert.Equal(-100_000m, await db.FinancialLedgerEntries
            .Where(item => item.Payment != null && item.Payment.PurchaseAllocations.Any(allocation => allocation.PurchaseInvoiceId == invoice.Id))
            .SumAsync(item => item.SignedAmount));
        Assert.Equal(1, await db.PurchaseInvoices.CountAsync(item => item.Id == invoice.Id));

        controller.Request.Headers["Idempotency-Key"] = "purchase-api-process-after-prepayment";
        var processed = Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(invoice.Id, request with { Status = PurchaseInvoiceStatus.Processed }, CancellationToken.None)).Result).Value);
        Assert.Equal(PurchaseInvoiceStatus.Processed, processed.Status);
        Assert.Equal(100_000m, processed.PaidAmount);
        Assert.Equal(1, await db.FinancialPayments.CountAsync());
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());
    }

    [PostgresFact]
    public async Task PurchaseApi_PrepaidReceipt_AppliesReceivingFieldsOnce_AndReplaysOriginalUpdateSafely()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "SERIAL-PRODUCT",
            Name = "Sản phẩm nhận kho có serial",
            Unit = "Cái",
            CostPrice = 80_000m,
            TrackInventory = true
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new PurchasesController(db, user, new TestLegacyFinancialWriteGuard(), gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.TraceIdentifier = "purchase-receipt-fields";
        var orderedLines = new SavePurchaseLineRequest[]
        {
            new(product.Id, product.Sku, product.Name, 2m, 0m, "Cái", 100_000m, 0m, 0m, null, null),
            new(null, "VAT-SERVICE", "Dịch vụ VAT phân số", 0.333m, 0m, "Dịch vụ", 10_001m, 0m, 8m, null, null)
        };
        var total = orderedLines.Sum(line =>
        {
            var gross = decimal.Round(line.Quantity * line.UnitCost, 2);
            var discount = Math.Min(gross, line.DiscountAmount);
            var taxable = gross - discount;
            var tax = line.VatRate.HasValue
                ? decimal.Round(taxable * line.VatRate.Value / 100m, 2)
                : 0m;

            return taxable + tax;
        });
        var createRequest = new SavePurchaseRequest(
            seed.SupplierId,
            EffectiveAtUtc,
            EffectiveAtUtc,
            null,
            PurchaseInvoiceStatus.InProgress,
            null,
            null,
            null,
            "Đã trả trước",
            orderedLines,
            [new SavePurchasePaymentRequest(PaymentMethod.Cash, null, total, EffectiveAtUtc, null)]);
        controller.Request.Headers["Idempotency-Key"] = "purchase-receipt-create";
        var createAction = await controller.Create(createRequest, CancellationToken.None);
        if (createAction.Result is BadRequestObjectResult badRequest)
            throw new Xunit.Sdk.XunitException($"Unexpected purchase create rejection: {badRequest.Value}");
        var created = Assert.IsType<PurchaseDetails>(Assert.IsType<CreatedAtActionResult>(createAction.Result).Value);
        Assert.Equal(total, created.TotalAmount);

        var receivedLines = new SavePurchaseLineRequest[]
        {
            orderedLines[0] with { ReceivedQuantity = 2m, SerialNumbers = ["SERIAL-001", "SERIAL-002"] },
            orderedLines[1]
        };
        var processRequest = createRequest with
        {
            Status = PurchaseInvoiceStatus.Processed,
            Notes = "Nhận hàng đủ",
            Lines = receivedLines
        };
        controller.Request.Headers["Idempotency-Key"] = "purchase-receipt-process";
        var processed = Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, processRequest, CancellationToken.None)).Result).Value);
        Assert.True(processed.InventoryPosted);
        Assert.Equal(2m, processed.Lines.Single(item => item.ProductId == product.Id).ReceivedQuantity);
        Assert.Equal(2m, await db.Products.Where(item => item.Id == product.Id).Select(item => item.StockQuantity).SingleAsync());
        Assert.Equal(2, await db.ProductSerials.CountAsync(item => item.ProductId == product.Id));
        Assert.Equal(1, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id));

        controller.Request.Headers["Idempotency-Key"] = "purchase-receipt-later-note";
        await controller.Update(created.Id, processRequest with { Notes = "Ghi chú mới hơn" }, CancellationToken.None);
        controller.Request.Headers["Idempotency-Key"] = "purchase-receipt-process";
        var replayed = Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, processRequest, CancellationToken.None)).Result).Value);
        Assert.Equal("Ghi chú mới hơn", replayed.Notes);
        Assert.Equal(2m, await db.Products.Where(item => item.Id == product.Id).Select(item => item.StockQuantity).SingleAsync());
        Assert.Equal(2, await db.ProductSerials.CountAsync(item => item.ProductId == product.Id));
        Assert.Equal(1, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id));
    }

    [PostgresFact]
    public async Task PurchaseApi_ConcurrentPrepaidProcessing_PostsInventoryOnlyOnce()
    {
        var seed = await ResetDatabaseAsync();
        Guid productId;
        Guid purchaseId;
        SavePurchaseRequest processRequest;
        await using (var setup = CreateContext(seed))
        {
            var product = new Product
            {
                CompanyId = seed.CompanyId,
                Sku = "CONCURRENT-RECEIPT",
                Name = "Sản phẩm nhận đồng thời",
                Unit = "Cái",
                TrackInventory = true
            };
            setup.Products.Add(product);
            await setup.SaveChangesAsync();
            productId = product.Id;
            var services = CreateServices(setup, seed);
            var controller = new PurchasesController(
                setup,
                new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
                new TestLegacyFinancialWriteGuard(),
                CreateCoreGateway(setup, seed, services.Payment))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var line = new SavePurchaseLineRequest(product.Id, product.Sku, product.Name, 10m, 0m, "Cái", 50_000m, 0m, 0m, null, null);
            var createRequest = new SavePurchaseRequest(
                seed.SupplierId, EffectiveAtUtc, EffectiveAtUtc, null, PurchaseInvoiceStatus.InProgress,
                null, null, null, null, [line],
                [new SavePurchasePaymentRequest(PaymentMethod.Cash, null, 500_000m, EffectiveAtUtc, null)]);
            controller.Request.Headers["Idempotency-Key"] = "concurrent-receipt-create";
            var created = Assert.IsType<PurchaseDetails>(Assert.IsType<CreatedAtActionResult>(
                (await controller.Create(createRequest, CancellationToken.None)).Result).Value);
            purchaseId = created.Id;
            processRequest = createRequest with
            {
                Status = PurchaseInvoiceStatus.Processed,
                Lines = [line with { ReceivedQuantity = 10m }]
            };
        }

        async Task ProcessAsync(string key)
        {
            await using var context = CreateContext(seed);
            var services = CreateServices(context, seed);
            var controller = new PurchasesController(
                context,
                new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
                new TestLegacyFinancialWriteGuard(),
                CreateCoreGateway(context, seed, services.Payment))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.Request.Headers["Idempotency-Key"] = key;
            var result = await controller.Update(purchaseId, processRequest, CancellationToken.None);
            Assert.IsType<OkObjectResult>(result.Result);
        }

        await Task.WhenAll(ProcessAsync("concurrent-receipt-a"), ProcessAsync("concurrent-receipt-b"));
        await using var verify = CreateContext(seed);
        Assert.Equal(10m, await verify.Products.Where(item => item.Id == productId).Select(item => item.StockQuantity).SingleAsync());
        Assert.Equal(1, await verify.StockMovements.CountAsync(item => item.ReferenceId == purchaseId));
    }

    [PostgresFact]
    public async Task LegacyPurchasePayments_UseRowLockToPreventConcurrentOverpayment()
    {
        var seed = await ResetDatabaseAsync();
        Guid purchaseId;
        await using (var setup = CreateContext(seed))
        {
            var invoice = new PurchaseInvoice
            {
                CompanyId = seed.CompanyId,
                SupplierId = seed.SupplierId,
                Number = "PN-LEGACY-CONCURRENT",
                InvoiceDateUtc = EffectiveAtUtc,
                ReceivedAtUtc = EffectiveAtUtc,
                Status = PurchaseInvoiceStatus.InProgress,
                Subtotal = 100_000m,
                TotalAmount = 100_000m
            };
            setup.PurchaseInvoices.Add(invoice);
            await setup.SaveChangesAsync();
            purchaseId = invoice.Id;
        }

        async Task<bool> PayAsync(string suffix)
        {
            await using var context = CreateContext(seed);
            var controller = new PurchasesController(
                context,
                new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
                new TestLegacyFinancialWriteGuard(),
                new TestFinancialDocumentPaymentGateway())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.HttpContext.TraceIdentifier = $"legacy-purchase-{suffix}";
            var result = await controller.AddPayment(
                purchaseId,
                new AddPurchasePaymentRequest(PaymentMethod.Cash, null, 70_000m, EffectiveAtUtc, "Concurrent test"),
                CancellationToken.None);
            return result.Result is OkObjectResult;
        }

        var outcomes = await Task.WhenAll(PayAsync("a"), PayAsync("b"));
        Assert.Equal(1, outcomes.Count(item => item));
        await using var verify = CreateContext(seed);
        Assert.Equal(70_000m, await verify.PurchasePayments.Where(item => item.PurchaseInvoiceId == purchaseId).SumAsync(item => item.Amount));
        Assert.Equal(70_000m, (await verify.PurchaseInvoices.SingleAsync(item => item.Id == purchaseId)).PaidAmount);
    }

    [PostgresFact]
    public async Task PurchaseApi_AddPayment_ReplaysIdempotently_AndCoreReadsShowNoSupplierDebt()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new PurchasesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.TraceIdentifier = "purchase-add-payment-correlation";
        controller.Request.Headers["Idempotency-Key"] = "purchase-create-unpaid";
        var create = await controller.Create(
            new SavePurchaseRequest(
                seed.SupplierId,
                EffectiveAtUtc,
                EffectiveAtUtc,
                null,
                PurchaseInvoiceStatus.Processed,
                null,
                null,
                null,
                null,
                [new SavePurchaseLineRequest(null, "DV-DEBT", "Dịch vụ công nợ", 1m, 0m, "Dịch vụ", 100_000m, 0m, 0m, null, null)],
                []),
            CancellationToken.None);
        var created = Assert.IsType<CreatedAtActionResult>(create.Result);
        var invoice = Assert.IsType<PurchaseDetails>(created.Value);

        controller.Request.Headers["Idempotency-Key"] = "purchase-add-payment-replay";
        var request = new AddPurchasePaymentRequest(PaymentMethod.Cash, null, 100_000m, EffectiveAtUtc, "Chi đủ");
        var first = await controller.AddPayment(invoice.Id, request, CancellationToken.None);
        var replay = await controller.AddPayment(invoice.Id, request, CancellationToken.None);

        Assert.Equal(100_000m, Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(first.Result).Value).PaidAmount);
        Assert.Equal(100_000m, Assert.IsType<PurchaseDetails>(Assert.IsType<OkObjectResult>(replay.Result).Value).PaidAmount);
        Assert.Equal(1, await db.FinancialPayments.CountAsync(item => item.PurchaseAllocations.Any(allocation => allocation.PurchaseInvoiceId == invoice.Id)));
        Assert.Equal(1, await db.PaymentPurchaseAllocations.CountAsync(item => item.PurchaseInvoiceId == invoice.Id));
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync(item => item.Payment != null && item.Payment.PurchaseAllocations.Any(allocation => allocation.PurchaseInvoiceId == invoice.Id)));
        Assert.Equal(0, await db.PurchasePayments.CountAsync(item => item.PurchaseInvoiceId == invoice.Id));

        var paidPage = Assert.IsType<OkObjectResult>((await controller.GetAll(null, null, "paid", 1, 50, CancellationToken.None)).Result);
        var paidResult = Assert.IsType<PagedResult<PurchaseListItem>>(paidPage.Value);
        var paidInvoice = Assert.Single(paidResult.Items, item => item.Id == invoice.Id);
        Assert.Equal(100_000m, paidInvoice.PaidAmount);
        Assert.Equal(0m, paidInvoice.OutstandingAmount);
        var summary = Assert.IsType<PurchaseSummary>(Assert.IsType<OkObjectResult>((await controller.GetSummary(CancellationToken.None)).Result).Value);
        Assert.Equal(0m, summary.SupplierDebt);
    }

    [PostgresFact]
    public async Task Reports_CoreWriter_SeparatesActualReceiptsFromPendingSchedules()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        await gateway.PostSalesAsync(new FinancialSalesPaymentRequest(
            seed.InvoiceId,
            seed.CustomerId,
            "Financial Test Customer",
            "HD-TEST",
            FinancialBusinessSource.Sale,
            FinancialPaymentPurpose.ImmediatePayment,
            [new FinancialDocumentPaymentDraft(FinancialPaymentMethod.Cash, null, 300_000m, EffectiveAtUtc)],
            "report-actual-receipt",
            "report-actual-receipt-correlation"));
        db.PaymentSchedules.Add(new PaymentSchedule
        {
            CompanyId = seed.CompanyId,
            SalesInvoiceId = seed.InvoiceId,
            PayerKind = FinancialPartyKind.Customer,
            CustomerId = seed.CustomerId,
            ExpectedFinancialAccountId = seed.BankAccountId,
            Purpose = FinancialPaymentPurpose.DebtCollection,
            ExpectedMethod = FinancialPaymentMethod.BankTransfer,
            ExpectedAmount = 500_000m,
            ExpectedAtUtc = EffectiveAtUtc.AddDays(1),
            Status = PaymentScheduleStatus.Pending
        });
        await db.SaveChangesAsync();

        var controller = new ReportsController(db, gateway);
        var action = await controller.GetRevenue(
            "2026-12-02",
            "2026-12-03",
            "day",
            null,
            null,
            null,
            null,
            CancellationToken.None);
        var report = Assert.IsType<RevenueReportResponse>(Assert.IsType<OkObjectResult>(action.Result).Value);

        Assert.Equal(1_000_000m, report.Summary.InvoiceRevenue);
        Assert.Equal(300_000m, report.Summary.CollectedAmount);
        Assert.Equal(500_000m, report.Summary.ScheduledAmount);
        Assert.Equal(700_000m, report.Summary.OutstandingAmount);
        Assert.Equal(300_000m, report.Timeline.Sum(item => item.CollectedAmount));
        Assert.Equal(500_000m, report.Timeline.Sum(item => item.ScheduledAmount));
        Assert.Equal(300_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(0, await db.SalesPayments.CountAsync());

        var sales = new SalesController(
            db,
            new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(),
            gateway);
        var cashSearch = await sales.GetAll(
            "tiền mặt", null, null, null, null, null, null, null, null, 1, 25, CancellationToken.None);
        var cashPage = Assert.IsType<PagedResult<SalesInvoiceListItem>>(
            Assert.IsType<OkObjectResult>(cashSearch.Result).Value);
        Assert.Single(cashPage.Items, item => item.Id == seed.InvoiceId);
        var moneySearch = await sales.GetAll(
            "300000", null, null, null, null, null, null, null, null, 1, 25, CancellationToken.None);
        var moneyPage = Assert.IsType<PagedResult<SalesInvoiceListItem>>(
            Assert.IsType<OkObjectResult>(moneySearch.Result).Value);
        Assert.Single(moneyPage.Items, item => item.Id == seed.InvoiceId);
    }

    [PostgresFact]
    public async Task PaymentPost_RollsBackEveryFinancialRow_WhenGroupedAllocationsExceedDocument()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var context = CommandContext(seed, "payment-post", "payment-invalid", EffectiveAtUtc, 'c');
        var command = Receipt(seed, "PT-INVALID", 1_500_000m,
            [
                new SalesPaymentAllocationRequest(seed.InvoiceId, 600_000m, FinancialAllocationPurpose.Settlement),
                new SalesPaymentAllocationRequest(seed.InvoiceId, 500_001m, FinancialAllocationPurpose.Settlement)
            ]);

        var exception = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            services.Payment.PostAsync(context, command));

        Assert.Equal(FinancialErrorCodes.AllocationExceedsAvailable, exception.Code);
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(0, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(0, await db.IdempotencyRequests.CountAsync());
        Assert.Equal(0, await db.FinancialPeriods.CountAsync());
    }

    [PostgresFact]
    public async Task PostedFinancialRecords_RejectDirectMutationAndDeletion()
    {
        var seed = await ResetDatabaseAsync();
        Guid paymentId;
        Guid ledgerId;
        await using (var db = CreateContext(seed))
        {
            var services = CreateServices(db, seed);
            var posted = await services.Payment.PostAsync(
                CommandContext(seed, "payment-post", "immutable-source", EffectiveAtUtc, '0'),
                Receipt(seed, "PT-IMMUTABLE", 1_000_000m));
            paymentId = posted.Value.PaymentId;
            ledgerId = posted.Value.LedgerEntryId!.Value;
        }

        await using (var mutationDb = CreateContext(seed))
        {
            var payment = await mutationDb.FinancialPayments.SingleAsync(item => item.Id == paymentId);
            payment.Amount = 999_999m;
            var mutation = await Assert.ThrowsAsync<FinancialServiceException>(() => mutationDb.SaveChangesAsync());
            Assert.Equal(FinancialErrorCodes.ResourceStateInvalid, mutation.Code);
        }

        await using (var deletionDb = CreateContext(seed))
        {
            var ledger = await deletionDb.FinancialLedgerEntries.SingleAsync(item => item.Id == ledgerId);
            deletionDb.FinancialLedgerEntries.Remove(ledger);
            var deletion = await Assert.ThrowsAsync<FinancialServiceException>(() => deletionDb.SaveChangesAsync());
            Assert.Equal(FinancialErrorCodes.ResourceStateInvalid, deletion.Code);
        }

        await using var verify = CreateContext(seed);
        Assert.Equal(1_000_000m, (await verify.FinancialPayments.SingleAsync()).Amount);
        Assert.False((await verify.FinancialLedgerEntries.SingleAsync()).IsDeleted);
    }

    [PostgresFact]
    public async Task Refunds_AreCappedAndLedgerNetsToZeroAfterFullRefund()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var posted = await services.Payment.PostAsync(
            CommandContext(seed, "payment-post", "refund-source", EffectiveAtUtc, 'd'),
            Receipt(seed, "PT-REFUND-SOURCE", 1_000_000m));

        await services.Adjustment.RefundAsync(
            CommandContext(seed, "payment-refund", "refund-300", EffectiveAtUtc, 'e'),
            new RefundPaymentCommand(
                posted.Value.PaymentId,
                "HT-300",
                seed.CashAccountId,
                300_000m,
                FinancialPaymentMethod.Cash,
                RefundSource.UnallocatedPayment,
                EffectiveAtUtc,
                "Partial refund"));

        var overRefund = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            services.Adjustment.RefundAsync(
                CommandContext(seed, "payment-refund", "refund-over", EffectiveAtUtc, 'f'),
                new RefundPaymentCommand(
                    posted.Value.PaymentId,
                    "HT-OVER",
                    seed.CashAccountId,
                    700_001m,
                    FinancialPaymentMethod.Cash,
                    RefundSource.UnallocatedPayment,
                    EffectiveAtUtc,
                    "Must fail")));
        Assert.Equal(FinancialErrorCodes.RefundExceedsRefundable, overRefund.Code);

        await services.Adjustment.RefundAsync(
            CommandContext(seed, "payment-refund", "refund-700", EffectiveAtUtc, '1'),
            new RefundPaymentCommand(
                posted.Value.PaymentId,
                "HT-700",
                seed.CashAccountId,
                700_000m,
                FinancialPaymentMethod.Cash,
                RefundSource.UnallocatedPayment,
                EffectiveAtUtc,
                "Final refund"));

        db.ChangeTracker.Clear();
        var original = await db.FinancialPayments.SingleAsync(item => item.Id == posted.Value.PaymentId);
        Assert.Equal(PaymentStatus.Refunded, original.Status);
        Assert.Equal(2, await db.PaymentRefunds.CountAsync());
        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.DoesNotContain(await db.IdempotencyRequests.ToListAsync(), item => item.IdempotencyKey == "refund-over");
    }

    [PostgresFact]
    public async Task Reversal_RestoresDocumentOutstanding_AndOffsetsLedger()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var posted = await services.Payment.PostAsync(
            CommandContext(seed, "payment-post", "reverse-source", EffectiveAtUtc, '2'),
            Receipt(seed, "PT-REVERSE-SOURCE", 1_000_000m,
                [new SalesPaymentAllocationRequest(seed.InvoiceId, 1_000_000m, FinancialAllocationPurpose.Settlement)]));

        var reversedAtUtc = EffectiveAtUtc.AddDays(1);
        await services.Adjustment.ReverseAsync(
            CommandContext(seed, "payment-reverse", "reverse-payment", reversedAtUtc, '3'),
            new ReversePaymentCommand(posted.Value.PaymentId, "DP-001", reversedAtUtc, "Operator correction"));

        db.ChangeTracker.Clear();
        var source = await db.FinancialPayments.SingleAsync(item => item.Id == posted.Value.PaymentId);
        Assert.Equal(PaymentStatus.Reversed, source.Status);
        Assert.Equal(2, await db.FinancialPayments.CountAsync());
        Assert.Equal(2, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(2, await db.PaymentSalesAllocations.CountAsync());
        Assert.Equal(1_000_000m, await new FinancialPositionReader(db).GetSalesOutstandingAsync(seed.InvoiceId, default));

        var reports = new ReportsController(db, CreateCoreGateway(db, seed, services.Payment));
        var receiptDay = Assert.IsType<RevenueReportResponse>(Assert.IsType<OkObjectResult>((await reports.GetRevenue(
            "2026-12-02", "2026-12-02", "day", null, null, null, null, CancellationToken.None)).Result).Value);
        var reversalDay = Assert.IsType<RevenueReportResponse>(Assert.IsType<OkObjectResult>((await reports.GetRevenue(
            "2026-12-03", "2026-12-03", "day", null, null, null, null, CancellationToken.None)).Result).Value);
        Assert.Equal(1_000_000m, receiptDay.Summary.CollectedAmount);
        Assert.Equal(-1_000_000m, reversalDay.Summary.CollectedAmount);
    }

    [PostgresFact]
    public async Task InternalTransfer_PostAndReverse_NeverCreatesRevenueOrNetCash()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var posted = await services.Transfer.PostAsync(
            CommandContext(seed, "internal-transfer", "transfer-post", EffectiveAtUtc, '4'),
            new PostInternalTransferCommand(
                "CK-001",
                seed.CashAccountId,
                seed.BankAccountId,
                500_000m,
                "VND",
                EffectiveAtUtc,
                "Deposit cash to bank"));

        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(0, await db.RevenueEvents.CountAsync());

        await services.Transfer.ReverseAsync(
            CommandContext(seed, "internal-transfer-reverse", "transfer-reverse", EffectiveAtUtc, '5'),
            new ReverseInternalTransferCommand(posted.Value.TransferId, "CK-001-R", EffectiveAtUtc, "Correction"));

        db.ChangeTracker.Clear();
        Assert.Equal(4, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(0, await db.RevenueEvents.CountAsync());
        Assert.Equal(
            InternalTransferStatus.Reversed,
            (await db.InternalTransfers.SingleAsync(item => item.Id == posted.Value.TransferId)).Status);
    }

    [PostgresFact]
    public async Task ClosedAccountPeriod_BlocksLaterPostingUntilExplicitReopen()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        await services.Period.CloseAsync(
            CommandContext(seed, "period-close", "close-cash", EffectiveAtUtc, '6'),
            new CloseFinancialPeriodCommand(
                FinancialPeriodScope.FinancialAccount,
                FinancialBusinessTime.ToBusinessDate(EffectiveAtUtc),
                seed.CashAccountId,
                0m,
                null));

        var blocked = await Assert.ThrowsAsync<FinancialServiceException>(() =>
            services.Payment.PostAsync(
                CommandContext(seed, "payment-post", "closed-period-payment", EffectiveAtUtc, '7'),
                Receipt(seed, "PT-CLOSED", 100_000m)));

        Assert.Equal(FinancialErrorCodes.PeriodClosed, blocked.Code);
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.DoesNotContain(await db.IdempotencyRequests.ToListAsync(), item => item.IdempotencyKey == "closed-period-payment");

        var periodId = await db.FinancialPeriods
            .Where(item => item.Scope == FinancialPeriodScope.FinancialAccount &&
                item.FinancialAccountId == seed.CashAccountId)
            .Select(item => item.Id)
            .SingleAsync();
        await services.Period.ReopenAsync(
            CommandContext(seed, "period-reopen", "reopen-cash", EffectiveAtUtc, 'd'),
            new ReopenFinancialPeriodCommand(periodId, "Approved correction window"));
        await services.Payment.PostAsync(
            CommandContext(seed, "payment-post", "reopened-period-payment", EffectiveAtUtc, 'e'),
            Receipt(seed, "PT-REOPENED", 100_000m));

        Assert.Equal(1, await db.FinancialPayments.CountAsync());
    }

    [PostgresFact]
    public async Task LaterAllocation_ChangesSettlementWithoutCreatingSecondCashEntry()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var posted = await services.Payment.PostAsync(
            CommandContext(seed, "payment-post", "unallocated-source", EffectiveAtUtc, 'f'),
            Receipt(seed, "PT-UNALLOCATED", 1_000_000m));

        var allocated = await services.Allocation.AllocateAsync(
            CommandContext(seed, "payment-allocation", "allocate-later", EffectiveAtUtc, '1'),
            new AllocatePaymentCommand(
                posted.Value.PaymentId,
                PaymentAllocationTargetType.SalesInvoice,
                seed.InvoiceId,
                400_000m,
                FinancialAllocationPurpose.Deposit,
                EffectiveAtUtc));

        Assert.Equal(400_000m, allocated.Value.AllocatedAmount);
        Assert.Equal(600_000m, allocated.Value.UnallocatedAmount);
        Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());
        Assert.Equal(1_000_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
    }

    [PostgresFact]
    public async Task RevenueRecognitionAndReversal_NeverCreateCashflow()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var recognition = await services.Revenue.RecognizeAsync(
            CommandContext(seed, "revenue-recognition", "recognize-revenue", EffectiveAtUtc, '2'),
            new RecognizeRevenueCommand(seed.InvoiceId, null, 1_000_000m, EffectiveAtUtc));

        await services.Revenue.ReverseAsync(
            CommandContext(seed, "revenue-reversal", "reverse-revenue", EffectiveAtUtc, '3'),
            new ReverseRevenueCommand(recognition.Value.RevenueEventId, EffectiveAtUtc, "Delivery was reverted"));

        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.RevenueEvents.CountAsync());
        Assert.Equal(
            FinancialRecordStatus.Reversed,
            (await db.RevenueEvents.SingleAsync(item => item.Id == recognition.Value.RevenueEventId)).Status);
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
    }

    [PostgresFact]
    public async Task ConcurrentCollections_CannotOverAllocateSameInvoice()
    {
        var seed = await ResetDatabaseAsync();
        var first = RunConcurrentCollectionAsync(seed, "PT-CONCURRENT-1", "concurrent-1", '8');
        var second = RunConcurrentCollectionAsync(seed, "PT-CONCURRENT-2", "concurrent-2", '9');

        var outcomes = await Task.WhenAll(first, second);

        Assert.Equal(1, outcomes.Count(item => item));
        await using var verify = CreateContext(seed);
        Assert.Equal(1, await verify.FinancialPayments.CountAsync());
        Assert.Equal(1, await verify.FinancialLedgerEntries.CountAsync());
        Assert.Equal(700_000m, await verify.PaymentSalesAllocations.SumAsync(item => item.Amount));
    }

    [PostgresFact]
    public async Task ConcurrentRefunds_CannotExceedOriginalPayment()
    {
        var seed = await ResetDatabaseAsync();
        Guid paymentId;
        await using (var db = CreateContext(seed))
        {
            var services = CreateServices(db, seed);
            var posted = await services.Payment.PostAsync(
                CommandContext(seed, "payment-post", "concurrent-refund-source", EffectiveAtUtc, 'a'),
                Receipt(seed, "PT-CONCURRENT-REFUND", 1_000_000m));
            paymentId = posted.Value.PaymentId;
        }

        var first = RunConcurrentRefundAsync(seed, paymentId, "HT-CONCURRENT-1", "concurrent-refund-1", 'b');
        var second = RunConcurrentRefundAsync(seed, paymentId, "HT-CONCURRENT-2", "concurrent-refund-2", 'c');
        var outcomes = await Task.WhenAll(first, second);

        Assert.Equal(1, outcomes.Count(item => item));
        await using var verify = CreateContext(seed);
        Assert.Equal(1, await verify.PaymentRefunds.CountAsync());
        Assert.Equal(700_000m, await verify.PaymentRefunds.SumAsync(item => item.Amount));
        Assert.Equal(300_000m, await verify.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
    }

    [PostgresFact]
    public async Task ScheduledPayment_DoesNotCreatePaymentOrLedgerBalance()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        db.PaymentSchedules.Add(new PaymentSchedule
        {
            CompanyId = seed.CompanyId,
            SalesInvoiceId = seed.InvoiceId,
            PayerKind = FinancialPartyKind.Customer,
            CustomerId = seed.CustomerId,
            ExpectedFinancialAccountId = seed.CashAccountId,
            Purpose = FinancialPaymentPurpose.Deposit,
            ExpectedMethod = FinancialPaymentMethod.Cash,
            ExpectedAmount = 500_000m,
            ExpectedAtUtc = EffectiveAtUtc.AddDays(1),
            Status = PaymentScheduleStatus.Pending
        });

        await db.SaveChangesAsync();

        Assert.Equal(1, await db.PaymentSchedules.CountAsync());
        Assert.Equal(0, await db.FinancialPayments.CountAsync());
        Assert.Equal(0, await db.FinancialLedgerEntries.CountAsync());
    }

    private static async Task<bool> RunConcurrentCollectionAsync(
        SeedData seed,
        string number,
        string key,
        char fingerprint)
    {
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        try
        {
            await services.Payment.PostAsync(
                CommandContext(seed, "payment-post", key, EffectiveAtUtc, fingerprint),
                Receipt(seed, number, 700_000m,
                    [new SalesPaymentAllocationRequest(seed.InvoiceId, 700_000m, FinancialAllocationPurpose.Settlement)]));
            return true;
        }
        catch (FinancialServiceException exception)
            when (exception.Code == FinancialErrorCodes.AllocationExceedsAvailable)
        {
            return false;
        }
    }

    private static async Task<bool> RunConcurrentRefundAsync(
        SeedData seed,
        Guid paymentId,
        string number,
        string key,
        char fingerprint)
    {
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        try
        {
            await services.Adjustment.RefundAsync(
                CommandContext(seed, "payment-refund", key, EffectiveAtUtc, fingerprint),
                new RefundPaymentCommand(
                    paymentId,
                    number,
                    seed.CashAccountId,
                    700_000m,
                    FinancialPaymentMethod.Cash,
                    RefundSource.UnallocatedPayment,
                    EffectiveAtUtc,
                    "Concurrent refund test"));
            return true;
        }
        catch (FinancialServiceException exception)
            when (exception.Code is FinancialErrorCodes.RefundExceedsRefundable or FinancialErrorCodes.ResourceStateInvalid)
        {
            return false;
        }
    }

    private static async Task<SeedData> ResetDatabaseAsync()
    {
        var seed = new SeedData(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid());
        await using var db = CreateContext(seed);
        await db.Database.EnsureDeletedAsync();
        Assert.True(await db.Database.EnsureCreatedAsync());
        db.Companies.Add(new Company
        {
            Id = seed.CompanyId,
            Name = "Financial Services Test",
            Code = $"FST-{seed.CompanyId:N}"
        });
        db.Customers.Add(new Customer
        {
            Id = seed.CustomerId,
            CompanyId = seed.CompanyId,
            Code = "KH-TEST",
            FullName = "Financial Test Customer",
            Phone = "0900000000"
        });
        db.Suppliers.Add(new Supplier
        {
            Id = seed.SupplierId,
            CompanyId = seed.CompanyId,
            Code = "NCC-TEST",
            Name = "Financial Test Supplier",
            IsActive = true
        });
        db.PaymentAccounts.AddRange(
            new PaymentAccount
            {
                Id = seed.CashAccountId,
                CompanyId = seed.CompanyId,
                Code = "CASH-TEST",
                Name = "Test Cash",
                AccountType = FinancialAccountType.Cash
            },
            new PaymentAccount
            {
                Id = seed.BankAccountId,
                CompanyId = seed.CompanyId,
                Code = "BANK-TEST",
                Name = "Test Bank",
                AccountType = FinancialAccountType.Bank
            });
        db.SalesInvoices.Add(new SalesInvoice
        {
            Id = seed.InvoiceId,
            CompanyId = seed.CompanyId,
            Number = "HD-TEST",
            CustomerId = seed.CustomerId,
            CustomerName = "Financial Test Customer",
            Status = InvoiceStatus.Confirmed,
            RepairStatus = RepairStatus.Returned,
            InvoiceDateUtc = EffectiveAtUtc,
            TotalAmount = 1_000_000m
        });
        await db.SaveChangesAsync();
        return seed;
    }

    private static ServiceBundle CreateServices(AppDbContext db, SeedData seed)
    {
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var clock = new TestFinancialClock(EffectiveAtUtc);
        var authorization = new AllowAllFinancialAuthorization();
        var executor = new FinancialCommandExecutor(
            db,
            user,
            Options.Create(new FinancialCoreOptions { Enabled = true }));
        var guard = new FinancialPeriodGuard(db);
        var locks = new FinancialLockManager(db);
        var posting = new FinancialPostingService(db, clock);
        var positions = new FinancialPositionReader(db);
        return new ServiceBundle(
            new PaymentService(db, executor, guard, locks, posting, authorization, clock, positions),
            new PaymentAllocationService(db, executor, guard, locks, authorization, clock, positions),
            new PaymentAdjustmentService(db, executor, guard, locks, posting, authorization, clock, positions),
            new InternalTransferService(db, executor, guard, locks, posting, authorization, clock),
            new RevenueRecognitionService(db, executor, guard, locks, authorization, clock),
            new FinancialPeriodService(db, executor, guard, locks, authorization, clock));
    }

    private static FinancialDocumentPaymentGateway CreateCoreGateway(
        AppDbContext db,
        SeedData seed,
        IPaymentService paymentService) =>
        new(
            db,
            new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            paymentService,
            Options.Create(new FinancialCoreOptions
            {
                Enabled = true,
                ReadMode = FinancialReadMode.FinancialCoreOnly,
                WriteMode = FinancialWriteMode.FinancialCore,
                CutoverEffectiveAtUtc = EffectiveAtUtc.AddDays(-1),
                ReconciliationApprovalReference = "P03-TEST-APPROVED"
            }));

    private static AppDbContext CreateContext(SeedData seed)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString())
            .EnableDetailedErrors()
            .Options;
        return new AppDbContext(options, new TestCurrentUser(seed.CompanyId, seed.ActorUserId));
    }

    private static PostPaymentCommand Receipt(
        SeedData seed,
        string number,
        decimal amount,
        IReadOnlyCollection<SalesPaymentAllocationRequest>? allocations = null) =>
        new(
            number,
            PaymentKind.Receipt,
            PaymentDirection.Inbound,
            FinancialBusinessSource.Sale,
            FinancialPaymentPurpose.ImmediatePayment,
            FinancialPaymentMethod.Cash,
            new FinancialPartyReference(FinancialPartyKind.Customer, CustomerId: seed.CustomerId),
            seed.CashAccountId,
            amount,
            "VND",
            EffectiveAtUtc,
            SalesAllocations: allocations);

    private static FinancialCommandContext CommandContext(
        SeedData seed,
        string scope,
        string key,
        DateTimeOffset effectiveAtUtc,
        char fingerprint) =>
        new(
            seed.CompanyId,
            seed.ActorUserId,
            scope,
            key,
            Fingerprint(fingerprint),
            effectiveAtUtc,
            $"test-{key}");

    private static string Fingerprint(char value) => new(value, 64);

    private sealed record SeedData(
        Guid CompanyId,
        Guid ActorUserId,
        Guid CustomerId,
        Guid SupplierId,
        Guid CashAccountId,
        Guid BankAccountId,
        Guid InvoiceId);

    private sealed record ServiceBundle(
        IPaymentService Payment,
        IPaymentAllocationService Allocation,
        IPaymentAdjustmentService Adjustment,
        IInternalTransferService Transfer,
        IRevenueRecognitionService Revenue,
        IFinancialPeriodService Period);

    private sealed class TestCurrentUser(Guid companyId, Guid actorUserId) : ICurrentUser
    {
        public Guid? UserId { get; } = actorUserId;
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "financial-services-test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestFinancialClock(DateTimeOffset now) : IFinancialClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class AllowAllFinancialAuthorization : IFinancialAuthorization
    {
        public Task EnsureAllowedAsync(string permission, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
