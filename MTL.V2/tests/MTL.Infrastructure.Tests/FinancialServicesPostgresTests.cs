using Microsoft.Extensions.Configuration;
using System.Security.Claims;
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
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed partial class FinancialServicesPostgresTests
{
    [PostgresFact]
    public async Task Marketing_ImportScheduleAuditIsolation()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var api = new MarketingController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId), null!, null!);
        var batch = new MarketingController.Draft[] {
            new("Lịch cũ","campaign","active", External:"hardware"),
            new("Tìm hiểu RAM","item","review", External:"day1", Parent:"hardware", Delivery:"video1")
        };
        Assert.IsType<OkObjectResult>(await api.Save(batch, default, true));
        Assert.IsType<OkObjectResult>(await api.Save(batch, default, true));
        Assert.Equal(2, await db.MarketingEntries.CountAsync());
        var group = await db.MarketingEntries.SingleAsync(x=>x.Kind=="campaign");
        var item = new MarketingController.Draft("TÌM HIỂU ram!", "item","idea",group.Id);
        Assert.IsType<ConflictObjectResult>(await api.Save([item],default));
        Assert.IsType<OkObjectResult>(await api.Save(Enumerable.Range(1,30).Select(i => item with {
            Title="Ngày "+i, State="planned", Day=new DateOnly(2026,12,i) }).ToArray(),default));
        Assert.Equal(32,await db.MarketingEntries.CountAsync());
        Assert.Equal(32,await db.AuditLogs.CountAsync(x=>x.EntityType=="MarketingEntry"));
        Assert.IsType<OkObjectResult>(await api.List(default));
        Assert.IsType<OkObjectResult>(await api.Ideas(null,null,default));
        await using var other=CreateContext(seed with {CompanyId=Guid.NewGuid()});
        Assert.False(await other.MarketingEntries.AnyAsync());
    }

    [PostgresFact]
    public async Task Marketing_OptionalLocalPreview()
    {
        var path = Environment.GetEnvironmentVariable("MTL_MARKETING_PREVIEW_FILE");
        if (string.IsNullOrEmpty(path)) return;
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        Assert.False(db.Database.HasPendingModelChanges());
        var api = new MarketingController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new PreviewClientFactory(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var data = System.Text.Json.JsonSerializer.Deserialize<MarketingController.Draft[]>(
            await File.ReadAllTextAsync(path), System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.IsType<OkObjectResult>(await api.Save(data, default, true));
        Assert.IsType<OkObjectResult>(await api.Save(data, default, true));
        Assert.Equal(data.Length, await db.MarketingEntries.CountAsync());
        var group = await db.MarketingEntries.FirstAsync(x=>x.Kind=="campaign" && x.State=="active");
        var result = await api.Generate(new("Cách kiểm tra RAM laptop","item","idea",group.Id), default);
        Assert.True(result is OkObjectResult,System.Text.Json.JsonSerializer.Serialize((result as ObjectResult)?.Value));
        var json = System.Text.Json.JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Contains("#MyThoLaptop", json);
        Assert.True(json.Length > 400);
        var topics = Assert.IsType<OkObjectResult>(await api.Topics(group.Id,default));
        Assert.True(Assert.IsType<List<string>>(topics.Value).Count >= 20);
    }

    private sealed class PreviewClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { BaseAddress=new Uri("http://127.0.0.1:11434/") };
    }

    [PostgresFact]
    public async Task VideoStudio_RequiresMatchingPreviewAndIsolatesOutput()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId,seed.ActorUserId);
        var marketing = new MarketingController(db,user,null!,null!);
        Assert.IsType<OkObjectResult>(await marketing.Save([
            new("Studio","campaign","active",External:"studio"),
            new("Máy tính","item","draft",External:"topic",Parent:"studio")],default,true));
        var item = await db.MarketingEntries.SingleAsync(x=>x.Kind=="item");
        var root = Directory.CreateTempSubdirectory("mtl-studio-");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string,string?> {["Studio:Directory"]=root.FullName}).Build();
            var studio = new StudioController(db,user,config)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var spec = new StudioController.Spec(item.Id,"education","Học tập",[new("RAM","ram")],null);
            Assert.IsType<ConflictObjectResult>(await studio.Queue(spec with {ApprovedPreview=Guid.NewGuid()},default));
            Assert.IsType<OkObjectResult>(await studio.Queue(spec,default));
            Assert.IsType<ConflictObjectResult>(await studio.Queue(spec,default));
            var dir = root.GetDirectories().Single().GetDirectories().Single();
            var id = Guid.Parse(dir.Name);
            Assert.IsType<NotFoundResult>(studio.Download(id,"video.mp4"));
            File.WriteAllText(Path.Combine(dir.FullName,"status.json"),"""{"state":"review","note":"ok"}""");
            Assert.IsType<OkObjectResult>(studio.List());
            Assert.IsType<PhysicalFileResult>(studio.Download(id,"video.mp4"));
            Assert.IsType<NotFoundResult>(studio.Download(id,"request.json"));
            var other = new StudioController(db,new TestCurrentUser(Guid.NewGuid(),seed.ActorUserId),config);
            Assert.IsType<NotFoundResult>(other.Download(id,"video.mp4"));
            Assert.IsType<ConflictObjectResult>(await studio.Queue(spec with {ApprovedPreview=id,Headline="Khác"},default));
            Assert.IsType<OkObjectResult>(await studio.Queue(spec with {ApprovedPreview=id},default));
        }
        finally { root.Delete(true); }
    }

    private static readonly DateTimeOffset EffectiveAtUtc = new(2026, 12, 2, 2, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task InvoiceSearch_MatchesPhoneNameAndNotes_AndPreservesFilteredTotals()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue);
        var invoice = await db.SalesInvoices.SingleAsync();
        invoice.CustomerName = "Nguyễn Minh An";
        invoice.CustomerPhone = "0901234567";
        invoice.Notes = "Thay pin laptop";
        await db.SaveChangesAsync();

        async Task<PagedResult<SalesInvoiceListItem>> Search(string? search, int page = 1, string quick = "all")
        {
            var action = await controller.GetAll(search, null, null, null, null, null, null, null, null,
                page: page, pageSize: 1, recordView: "active", quick: quick);
            return Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(action.Result).Value);
        }

        var baseline = await Search(null);
        Assert.Single(baseline.Items);
        foreach (var term in new[] { "090123", "minh an", "thay pin" })
        {
            var result = await Search(term);
            Assert.Equal(invoice.Id, Assert.Single(result.Items).Id);
            Assert.Equal(1, result.Total);
            Assert.Equal(baseline.Totals, result.Totals);
        }

        var next = await Search("090123", page: 2);
        Assert.Empty(next.Items);
        Assert.Equal(1, next.Total);
        Assert.Equal(baseline.Totals, next.Totals);
        Assert.Equal(0, (await Search("unmatched-xyz")).Total);
        var otherType = invoice.Type == SalesInvoiceType.Sale ? "repair" : "sale";
        Assert.Equal(0, (await Search("minh an", quick: otherType)).Total);
    }

    [PostgresFact]
    public async Task InvoiceQuickFiltersAndAppointment_RespectDatesAndVersion()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var invoice = await db.SalesInvoices.SingleAsync();
        invoice.Type = SalesInvoiceType.Repair;
        invoice.SalesOrderStatus = null;
        invoice.RepairStatus = RepairStatus.Received;
        invoice.DeliveredAtUtc = null;
        invoice.InvoiceDateUtc = DateTimeOffset.Parse("2026-12-06T17:01:00Z");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        invoice = await db.SalesInvoices.SingleAsync();
        var counts = Assert.IsType<Dictionary<string,int>>(Assert.IsType<OkObjectResult>(await controller.QuickCounts(default)).Value);
        Assert.Equal(1, counts["received"]);
        Assert.Equal(0, counts["completed"]);
        await controller.GetSummary(default);
        var next = await controller.GetAll(null,null,null,null,null,null,null,null,null,
            quick: "received", page: 2, pageSize: 25);
        var nextPage = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(next.Result).Value);
        Assert.Empty(nextPage.Items);
        Assert.Equal(1, nextPage.Total);
        var totals = System.Text.Json.JsonSerializer.SerializeToElement(nextPage.Totals);
        Assert.Equal(invoice.TotalAmount, totals.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(0m, totals.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(invoice.TotalAmount, totals.GetProperty("outstandingAmount").GetDecimal());
        Assert.IsType<OkObjectResult>(await controller.CustomerBalance(seed.CustomerId, default));
        foreach (var sort in new[] { "debt", "total", "date", "updated" })
        {
            var sorted = await controller.GetAll(null,null,null,null,null,null,null,null,null,
                customerId: seed.CustomerId, sort: sort, asc: true);
            Assert.IsType<OkObjectResult>(sorted.Result);
        }
        foreach (var key in new[] { "received", "working", "pickup", "paid", "busy", "done", "completed", "closed" })
        {
            var result = await controller.GetAll(null,null,null,null,null,null,null,null,null,
                quick:key, from:new DateOnly(2026,12,7), to:new DateOnly(2026,12,7), customerId:seed.CustomerId);
            var data = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(result.Result).Value);
            Assert.Equal(key == "received" ? 1 : 0, data.Total);
        }
        var request = new SalesController.Appointment(invoice.InvoiceDateUtc.AddDays(3), invoice.UpdatedAtUtc);
        Assert.IsType<OkObjectResult>(await controller.SetAppointment(invoice.Id,request,default));
        Assert.IsType<ConflictObjectResult>(await controller.SetAppointment(invoice.Id,request,default));
        Assert.Equal(request.Due, (await db.SalesInvoices.AsNoTracking().SingleAsync()).ExpectedReturnAtUtc);
        Assert.True(await db.AuditLogs.AnyAsync(x => x.Action == "Appointment"));
        Assert.IsType<OkObjectResult>(await controller.Activity(invoice.Id, default));
    }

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
    public async Task Sale_PersistsZeroValueGiftAlongsideMonetaryPromotion()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var discount = new Promotion { CompanyId = seed.CompanyId, Name = "Giảm giá", Value = 200_000m, IsActive = true };
        var gift = new Promotion { CompanyId = seed.CompanyId, Name = "Tặng kèm chuột", Value = 0m, IsActive = true };
        db.Promotions.AddRange(discount, gift);
        await db.SaveChangesAsync();
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["Idempotency-Key"] = "sale-with-gift";
        controller.HttpContext.TraceIdentifier = "sale-with-gift-correlation";
        var request = new CreateSalesInvoiceRequest(
            SalesInvoiceType.Sale,
            "Financial Test Customer",
            "0900000000",
            null,
            null,
            null,
            EffectiveAtUtc,
            [new CreateSalesInvoiceLineRequest(null, "Dịch vụ Financial Core", 1, "Dịch vụ", 3_990_000m, 0m, null)],
            null,
            null,
            0m,
            null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 3_790_000m, EffectiveAtUtc, null, null)],
            false,
            null,
            null,
            null,
            null,
            null)
        {
            CustomerId = seed.CustomerId,
            Discounts =
            [
                new CreateSalesDiscountRequest(SalesDiscountSource.Promotion, discount.Id, null, null, 0m, null),
                new CreateSalesDiscountRequest(SalesDiscountSource.Promotion, gift.Id, null, null, 0m, null)
            ]
        };

        var result = await controller.Create(request, CancellationToken.None);
        var invoice = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(result.Result).Value);
        db.ChangeTracker.Clear();
        var reloaded = await controller.GetById(invoice.Id, CancellationToken.None);
        var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(reloaded.Result).Value);
        Assert.Equal(2, saved.Discounts.Count);
        Assert.Contains(saved.Discounts, d => d.PromotionId == gift.Id && d.Amount == 0m);
        Assert.Equal(200_000m, saved.DiscountAmount);
        Assert.Equal(3_790_000m, saved.TotalAmount);
        Assert.Equal(saved.TotalAmount, saved.PaidAmount);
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
            gateway,
            services.Revenue)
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
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == invoice.Id));
    }

    [PostgresFact]
    public async Task SaleWizard_PaidWaiting_DeliversOnlyOnceAndKeepsLineIdentities()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-RESERVE",
            Name = "SSD EAGET 120GB",
            SalePrice = 850_000m,
            CostPrice = 700_000m,
            StockQuantity = 5m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var httpContext = new DefaultHttpContext { User = AdministratorPrincipal() };
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway,
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        var ct = CancellationToken.None;
        var request = NewSaleRequest(seed, product.Id, SalesOrderStatus.Confirmed, SalesSettlementMode.PayLater, []) with {
            SaleWizard = true, ReserveInventory = true,
            Lines = [
                new CreateSalesInvoiceLineRequest(product.Id, null, 1, "Cái", 850_000, 0, null) { WarrantyPeriod = "12 tháng" },
                new CreateSalesInvoiceLineRequest(null, "Vệ sinh thùng máy bộ HP", 1, "Dịch vụ", 250_000, 0, null) { WarrantyPeriod = "Không BH" }
            ]
        };
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-reserve";
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(request, ct)).Result).Value);
        Assert.Equal(1_100_000m, created.TotalAmount);
        Assert.Equal(SalesOrderStatus.AwaitingDelivery, created.SalesOrderStatus);
        Assert.True(created.Lines.Single(l => l.ProductId != null).Reserved);
        db.ChangeTracker.Clear();
        var edit = request with {
            Notes = "Giao sau", RepairEditToken = created.ConcurrencyToken, ExpectedRepairTotal = created.TotalAmount,
            SalesOrderStatus = created.SalesOrderStatus,
            Lines = request.Lines.Select(x => x with { LineId = created.Lines.Single(l => l.ProductId == x.ProductId).Id }).ToList()
        };
        controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage);
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-notes";
        var updated = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.Update(created.Id, edit, ct)).Result).Value);
        Assert.Equal(created.Number,updated.Number);
        Assert.Equal(created.Lines.Select(l=>l.Id).Order(),updated.Lines.Select(l=>l.Id).Order());
        Assert.Equal("12 tháng",updated.Lines.Single(l=>l.ProductId != null).WarrantyPeriod);
        Assert.Empty(updated.Payments);
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-stale";
        Assert.IsType<ConflictObjectResult>((await controller.Update(created.Id, edit, ct)).Result);
        controller.HttpContext.User = AdministratorPrincipal();
        db.ChangeTracker.Clear();
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-paid";
        var paid = request with { SettlementMode = SalesSettlementMode.FullPayment, Payments = [
            new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 1_100_000, EffectiveAtUtc, null, null)] };
        var ticket = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(paid, ct)).Result).Value);
        Assert.Equal(0m,ticket.OutstandingAmount);
        Assert.Equal(SalesOrderStatus.AwaitingDelivery,ticket.SalesOrderStatus);
        Assert.Empty(await db.StockMovements.Where(m=>m.ReferenceId==ticket.Id).ToListAsync());
        db.ChangeTracker.Clear();
        Assert.IsType<OkObjectResult>(await controller.DeliveryOptions(ticket.Id,ct));
        var deliver = new DeliverSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), [], [], null, null)
            { ConcurrencyToken = ticket.ConcurrencyToken };
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-stale-delivery";
        Assert.IsType<ConflictObjectResult>((await controller.Deliver(ticket.Id, deliver with { ConcurrencyToken = Guid.NewGuid() }, ct)).Result);
        db.ChangeTracker.Clear();
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-hand-over";
        for(var i=0;i<2;i++) {
            var result = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.Deliver(ticket.Id,deliver,ct)).Result).Value);
            Assert.Equal(SalesOrderStatus.Delivered,result.SalesOrderStatus);
        }
        Assert.Equal(4m,(await db.Products.AsNoTracking().SingleAsync(p=>p.Id==product.Id)).StockQuantity);
        Assert.Equal(1,await db.StockMovements.CountAsync(m=>m.ReferenceId==ticket.Id));
        Assert.Equal(1_100_000m,await db.FinancialLedgerEntries.SumAsync(e=>e.SignedAmount));

        db.ChangeTracker.Clear();
        db.ProductSerials.Add(new ProductSerial { CompanyId = seed.CompanyId, ProductId = product.Id, SerialNumber = "SSD-01" });
        await db.SaveChangesAsync(ct);
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-immediate-serial";
        Assert.IsType<ConflictObjectResult>((await controller.Create(paid with {
            SalesOrderStatus = SalesOrderStatus.Delivered, ReserveInventory = false }, ct)).Result);
        db.ChangeTracker.Clear();
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-deposit";
        var deposit = request with { SettlementMode = SalesSettlementMode.Deposit, Payments = [
            new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 300_000, EffectiveAtUtc, null, null)] };
        var pending = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(deposit, ct)).Result).Value);
        Assert.Equal(800_000, pending.OutstandingAmount);
        db.ChangeTracker.Clear();
        Assert.IsType<OkObjectResult>(await controller.DeliveryOptions(pending.Id,ct));
        var collect = deliver with {
            ConcurrencyToken = pending.ConcurrencyToken,
            Lines = [new DeliverSalesLineRequest(pending.Lines.Single(x=>x.ProductId != null).Id, ["SSD-01"])],
            Payments = [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 800_000, EffectiveAtUtc.AddHours(1), null, null)]
        };
        controller.Request.Headers["Idempotency-Key"] = "sale-wizard-remaining";
        for (var i=0; i<2; i++)
        {
            var result = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.Deliver(pending.Id,collect,ct)).Result).Value);
            Assert.Equal(0, result.OutstandingAmount);
            Assert.Equal(1_100_000, result.PaidAmount);
        }
        Assert.Equal(ProductSerialStatus.Sold, (await db.ProductSerials.AsNoTracking().SingleAsync(x=>x.ProductId==product.Id)).Status);
        Assert.Equal(1,await db.StockMovements.CountAsync(m=>m.ReferenceId==pending.Id));
        Assert.Equal(2_200_000m,await db.FinancialLedgerEntries.SumAsync(e=>e.SignedAmount));
    }

    [PostgresFact]
    public async Task SalesWorkflow_DepositAndReservation_DoNotPostInventoryOrRevenue_UntilIdempotentDelivery()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-RESERVE",
            Name = "Laptop P1 reservation",
            SalePrice = 1_000_000m,
            CostPrice = 700_000m,
            StockQuantity = 5m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var httpContext = new DefaultHttpContext { User = AdministratorPrincipal() };
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway,
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.Request.Headers["Idempotency-Key"] = "p11-deposit-reservation";
        controller.HttpContext.TraceIdentifier = "p11-deposit-reservation-correlation";
        var createRequest = NewSaleRequest(
            seed,
            product.Id,
            SalesOrderStatus.Confirmed,
            SalesSettlementMode.Deposit,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 200_000m, EffectiveAtUtc, null, "Đặt cọc")]) with
        {
            ReserveInventory = true
        };

        var createdAction = await controller.Create(createRequest, CancellationToken.None);
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(createdAction.Result).Value);

        Assert.Equal(SalesOrderStatus.AwaitingDelivery, created.SalesOrderStatus);
        Assert.Equal(DocumentPaymentStatus.PartiallyPaid, created.PaymentStatus);
        Assert.Equal(5m, (await db.Products.SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(0, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id));
        Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));
        Assert.Equal(1m, await db.SalesInventoryReservations
            .Where(item => item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Active)
            .SumAsync(item => item.Quantity));
        Assert.Equal(200_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));

        controller.Request.Headers["Idempotency-Key"] = "p11-deliver-and-collect";
        var deliveryRequest = new DeliverSalesInvoiceRequest(
            EffectiveAtUtc.AddHours(1),
            null,
            [new CreateSalesPaymentRequest(PaymentMethod.BankTransfer, seed.BankAccountId, 800_000m, EffectiveAtUtc.AddHours(1), "VCB-P1", null)],
            null,
            null);
        var deliveredAction = await controller.Deliver(created.Id, deliveryRequest, CancellationToken.None);
        var replayedAction = await controller.Deliver(created.Id, deliveryRequest, CancellationToken.None);
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(deliveredAction.Result).Value);
        var replayed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replayedAction.Result).Value);

        Assert.Equal(delivered.Id, replayed.Id);
        Assert.Equal(SalesOrderStatus.Delivered, delivered.SalesOrderStatus);
        Assert.Equal(DocumentPaymentStatus.Paid, delivered.PaymentStatus);
        Assert.Equal(4m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(1, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id && item.Type == StockMovementType.Sale));
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id && item.EventType == RevenueEventType.Recognition));
        Assert.Equal(1_000_000m, await db.RevenueEvents.Where(item => item.SalesInvoiceId == created.Id).SumAsync(item => item.Amount));
        Assert.Equal(0, await db.SalesInventoryReservations.CountAsync(item => item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Active));
        Assert.Equal(1, await db.SalesInventoryReservations.CountAsync(item => item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Fulfilled));
        Assert.Equal(2, await db.FinancialPayments.CountAsync(item => item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == created.Id)));
        Assert.Equal(1_000_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
    }

    [PostgresFact]
    public async Task SalesWorkflow_FullReturn_IsIdempotentAndReversesCashRevenueAndInventory()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-FULL-RETURN",
            Name = "Laptop P1 full return",
            SalePrice = 1_000_000m,
            CostPrice = 700_000m,
            StockQuantity = 2m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            gateway,
            services.Revenue,
            services.Adjustment)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() }
            }
        };
        controller.HttpContext.TraceIdentifier = "p11-full-return-correlation";
        controller.Request.Headers["Idempotency-Key"] = "p11-full-return-create";
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(
                NewSaleRequest(
                    seed,
                    product.Id,
                    SalesOrderStatus.Delivered,
                    SalesSettlementMode.FullPayment,
                    [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 1_000_000m, EffectiveAtUtc, null, null)]),
                CancellationToken.None)).Result).Value);

        Assert.Equal(1m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(1_000_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));

        controller.Request.Headers["Idempotency-Key"] = "p11-full-return";
        var request = new ReturnSalesInvoiceRequest(
            EffectiveAtUtc.AddHours(2),
            PaymentMethod.Cash,
            null,
            null,
            "Khách trả toàn bộ hàng",
            created.ConcurrencyToken);
        var returnedAction = await controller.ReturnSale(created.Id, request, CancellationToken.None);
        var replayedAction = await controller.ReturnSale(created.Id, request, CancellationToken.None);
        var returned = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(returnedAction.Result).Value);
        var replayed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replayedAction.Result).Value);

        Assert.Equal(returned.Id, replayed.Id);
        Assert.Equal(SalesOrderStatus.Returned, returned.SalesOrderStatus);
        Assert.Equal(InvoiceStatus.Refunded, returned.Status);
        Assert.Equal(DocumentPaymentStatus.Refunded, returned.PaymentStatus);
        Assert.Equal(0m, returned.PaidAmount);
        Assert.Equal(0m, returned.OutstandingAmount);
        Assert.Equal(1_000_000m, returned.RefundedAmount);
        Assert.Equal(2, returned.Payments.Count);
        Assert.Single(returned.Payments, item => item.IsRefund);
        Assert.Equal(2m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(1, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id && item.Type == StockMovementType.Sale));
        Assert.Equal(1, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id && item.Type == StockMovementType.ReturnIn));
        Assert.Equal(1, await db.CreditNotes.CountAsync(item => item.SalesInvoiceId == created.Id));
        Assert.Equal(1, await db.PaymentRefunds.CountAsync(item => item.CreditNote!.SalesInvoiceId == created.Id));
        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id && item.EventType == RevenueEventType.Recognition));
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id && item.EventType == RevenueEventType.Reversal));
        Assert.Equal(1, await db.SalesStatusHistories.CountAsync(item => item.SalesInvoiceId == created.Id && item.ToStatus == SalesOrderStatus.Returned));
        Assert.Equal(0m, (await db.Customers.AsNoTracking().SingleAsync(item => item.Id == seed.CustomerId)).TotalSpent);
        Assert.Equal(0m, (await gateway.GetSalesAsync(created.Id)).SettledAmount);
    }

    [PostgresFact]
    public async Task SalesWorkflow_DeliveryWithDebt_RequiresPermissionDueDateAndReason_AndDoesNotInventCash()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-DEBT",
            Name = "Laptop P1 debt",
            SalePrice = 1_000_000m,
            CostPrice = 700_000m,
            StockQuantity = 2m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var httpContext = new DefaultHttpContext { User = PermissionPrincipal(Permissions.SalesDeliver) };
        var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway, services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.Request.Headers["Idempotency-Key"] = "p11-debt-create";
        var createdAction = await controller.Create(
            NewSaleRequest(seed, product.Id, SalesOrderStatus.AwaitingDelivery, SalesSettlementMode.PayLater, []),
            CancellationToken.None);
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(createdAction.Result).Value);

        controller.Request.Headers["Idempotency-Key"] = "p11-debt-no-permission";
        var forbidden = await controller.Deliver(
            created.Id,
            new DeliverSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), null, [], EffectiveAtUtc.AddDays(7), "Khách hẹn thanh toán"),
            CancellationToken.None);
        Assert.IsType<ForbidResult>(forbidden.Result);
        Assert.Equal(2m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);

        controller.HttpContext.User = PermissionPrincipal(Permissions.SalesDeliver, Permissions.SalesDeliverWithDebt);
        controller.Request.Headers["Idempotency-Key"] = "p11-debt-missing-due-date";
        var missingDueDate = await controller.Deliver(
            created.Id,
            new DeliverSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), null, [], null, "Khách hẹn thanh toán"),
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(missingDueDate.Result);

        controller.Request.Headers["Idempotency-Key"] = "p11-debt-approved";
        var deliveredAction = await controller.Deliver(
            created.Id,
            new DeliverSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), null, [], EffectiveAtUtc.AddDays(7), "Quản lý duyệt công nợ"),
            CancellationToken.None);
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(deliveredAction.Result).Value);

        Assert.Equal(SalesOrderStatus.Delivered, delivered.SalesOrderStatus);
        Assert.Equal(DocumentPaymentStatus.Unpaid, delivered.PaymentStatus);
        Assert.Equal(1_000_000m, delivered.OutstandingAmount);
        Assert.Equal(1m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));
        Assert.Equal(0, await db.FinancialPayments.CountAsync(item => item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == created.Id)));
        Assert.Equal(0m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));

        controller.Request.Headers["Idempotency-Key"] = "p11-debt-edit-after-delivery";
        var unsafeEdit = await controller.Update(
            delivered.Id,
            NewSaleRequest(seed, product.Id, SalesOrderStatus.Delivered, SalesSettlementMode.PayLater, []),
            CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(unsafeEdit.Result);
    }

    [PostgresFact]
    public async Task RepairIntake_StaffEditPreservesMachinesAndConsumesVoucherOnce()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var service = new ServiceType { CompanyId = seed.CompanyId, Name = "LCD test", Code = "TEST-LCD", IsActive = true };
        var product = new Product { CompanyId = seed.CompanyId, Name = "SSD test", Sku = "RI-SSD", SalePrice = 250000m,
            StockQuantity = 3m, TrackInventory = true, Status = ProductStatus.Active, Availability = ProductAvailability.InStock };
        var voucher = new Voucher { CompanyId = seed.CompanyId, Code = "RI20", Name = "Voucher test", IsActive = true,
            DiscountType = DiscountType.FixedAmount, Value = 20000m, UsageLimit = 1, MinimumOrderAmount = 250000m };
        db.AddRange(service, product, voucher);
        await db.SaveChangesAsync();
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", Permissions.SalesManage)], "staff"))
            }}
        };
        void Begin(string key)
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = key;
        }
        var first = new CreateRepairOrderRequest("Dell 5620", "TEST-A", null, null, "Test", null, 50000m, null, null)
        {
            Id = Guid.NewGuid(), Services = [new CreateRepairServiceRequest(service.Id, 50000m, "LCD", "3 tháng")]
        };
        var second = first with { Id = Guid.NewGuid(), SerialNumber = "TEST-B", Services = [], EstimatedCost = 0 };
        var create = new CreateSalesInvoiceRequest(SalesInvoiceType.Repair, "Financial Test Customer", "0900000000",
            null, null, null, EffectiveAtUtc, [], null, null, 0m, null, [], false, null, null, null, null, "Nội bộ")
        {
            CustomerId = seed.CustomerId, SettlementMode = SalesSettlementMode.PayLater,
            ExpectedReturnAtUtc = EffectiveAtUtc.AddDays(5), Repairs = [first, second]
        };
        Begin("intake-" + Guid.NewGuid());
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(create,default)).Result).Value);
        var history = await db.RepairStatusHistories.Select(x => x.Id).Order().ToListAsync();
        var edit = create with { IntakeEdit = true, RepairEditToken = created.ConcurrencyToken, ExpectedRepairTotal = 50000m,
            Repairs = [second with { Accessories = "Sạc" }, first], Discounts = [] };
        async Task<SalesInvoiceDetails> Save(string key, CreateSalesInvoiceRequest input)
        {
            Begin(key);
            var result = (await controller.Update(created.Id, input, default)).Result;
            var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.Equal(created.Id, saved.Id);
            Assert.Equal(created.Number, saved.Number);
            Assert.Equal(created.InvoiceDateUtc, saved.InvoiceDateUtc);
            Assert.Equal(created.ExpectedReturnAtUtc, saved.ExpectedReturnAtUtc);
            Assert.Equal(input.ExpectedRepairTotal, saved.TotalAmount);
            Assert.Equal("Sạc", saved.Repairs.Single(x => x.Id == second.Id).Accessories);
            var original = saved.Repairs.Single(x => x.Id == first.Id);
            Assert.Null(original.Accessories);
            Assert.Equal(50000m, Assert.Single(original.Services).Amount);
            return saved;
        }
        var changed = await Save("test-accessory", edit);
        Assert.Equal(created.Lines.Select(x => x.Id).Order(), changed.Lines.Select(x => x.Id).Order());
        Begin("test-conflict");
        Assert.IsType<ConflictObjectResult>((await controller.Update(created.Id, edit, default)).Result);
        var line = new CreateSalesInvoiceLineRequest(product.Id, null, 1, "Cái", 250000m, 0m, null);
        var add = edit with { RepairEditToken = changed.ConcurrencyToken, ExpectedRepairTotal = 280000m, Lines = [line],
            Discounts = [new CreateSalesDiscountRequest(SalesDiscountSource.Voucher, null, voucher.Code, voucher.Name, 20000m, null)] };
        var billed = await Save("test-goods", add);
        var replay = await Save("test-goods", add);
        var lineId = Assert.Single(billed.Lines, x => x.ProductId == product.Id).Id;
        Assert.Equal(lineId, Assert.Single(replay.Lines, x => x.ProductId == product.Id).Id);
        var savedAgain = await Save("test-due", add with { RepairEditToken = billed.ConcurrencyToken,
            Notes = "Đã kiểm tra", Lines = [line with { LineId = lineId }] });
        Assert.Equal(Assert.Single(billed.Discounts).Id, Assert.Single(savedAgain.Discounts).Id);
        Assert.Equal(1, await db.Vouchers.Where(v => v.Id == voucher.Id).Select(v => v.UsedCount).SingleAsync());
        Assert.Equal(history, await db.RepairStatusHistories.Select(x => x.Id).Order().ToListAsync());
        Assert.Equal(3m, await db.Products.Where(x => x.Id == product.Id).Select(x => x.StockQuantity).SingleAsync());
        Assert.False(await db.StockMovements.AnyAsync(x => x.ReferenceId == created.Id));
        Assert.False(await db.FinancialPayments.AnyAsync());
        Assert.False(await db.FinancialLedgerEntries.AnyAsync());

        // An added machine uses the same ID for its persisted record and subsequent image uploads.
        var newId = Guid.NewGuid();
        var extra = second with { Id = null, NewMachineId = newId, SerialNumber = "TEST-C" };
        var extended = await Save("test-extra", add with { RepairEditToken = savedAgain.ConcurrencyToken,
            Repairs = [.. edit.Repairs!, extra], Lines = [line with { LineId = lineId }] });
        Assert.Equal("TEST-C", extended.Repairs.Single(x => x.Id == newId).SerialNumber);
        Assert.Equal(3, extended.Repairs.Count);
        Assert.Equal(Assert.Single(billed.Discounts).Id, Assert.Single(extended.Discounts).Id);
    }

    [PostgresFact]
    public async Task RepairIntake_ReplayKeepsMachineKeysAndPhotoSlots()
    {
        foreach (var core in new[] { true, false })
        {
            var seed = await ResetDatabaseAsync();
            await using var db = CreateContext(seed);
            var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
            var services = CreateServices(db, seed);
            var gateway = core ? CreateCoreGateway(db, seed, services.Payment) :
                new FinancialDocumentPaymentGateway(db, user, services.Payment, Options.Create(new FinancialCoreOptions()));
            var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway, services.Revenue)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
            };
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var machine = new CreateRepairOrderRequest("Laptop", null, "Sạc", "Xước", "Mất nguồn", null, 0m, null, null) { Id = first };
            var request = new CreateSalesInvoiceRequest(SalesInvoiceType.Repair, "Financial Test Customer", "0900000000",
                null, null, null, EffectiveAtUtc, [], null, null, 0m, null, [], false, null, null, null, null, "Nội bộ")
            {
                CustomerId = seed.CustomerId, SettlementMode = SalesSettlementMode.PayLater,
                Repairs = [machine, machine with { Id = second, Accessories = "Túi" }]
            };
            controller.Request.Headers["Idempotency-Key"] = "intake-" + Guid.NewGuid();
            var result = await controller.Create(request, default);
            var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(result.Result).Value);
            Assert.Equal("Túi", saved.Repairs.Single(r => r.Id == second).Accessories);
            Assert.Equal("Sạc", saved.Repairs.Single(r => r.Id == first).Accessories);
            Assert.Equal(RepairStatus.Received, saved.RepairStatus);
            var found = await controller.IntakeResult(default);
            Assert.Equal(saved.Id, Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(found.Result).Value).Id);
            var replay = await controller.Create(request, default);
            Assert.Equal(saved.Id, Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replay.Result).Value).Id);
            Assert.Equal(2, await db.RepairOrders.CountAsync(r => r.SalesInvoiceId == saved.Id));
            Assert.Empty(saved.Payments);
            Assert.Equal(0m, saved.TotalAmount);

            var folder = Directory.CreateTempSubdirectory("mtl-intake-");
            try
            {
                var env = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder().Environment;
                env.ContentRootPath = folder.FullName;
                var photos = new RepairPhotosController(db, user, env, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
                var image = new RepairPhotosController.Upload("data:image/jpeg;base64,/9j/Af/Z");
                Assert.IsType<NotFoundResult>(await photos.Save(Guid.NewGuid(), second, 0, image, default));
                Assert.IsType<BadRequestObjectResult>(await photos.Save(saved.Id, second, 0, new("data:image/png;base64,AAAA"), default));
                Assert.IsType<NoContentResult>(await photos.Save(saved.Id, second, 0, image, default));
                Assert.IsType<NoContentResult>(await photos.Save(saved.Id, second, 0, image, default));
                Assert.IsType<ConflictObjectResult>(await photos.Save(saved.Id, second, 0, new("data:image/jpeg;base64,/9j/Av/Z"), default));
                Assert.Single(folder.GetFiles("*.bin", SearchOption.AllDirectories));
                Assert.IsType<NotFoundResult>(await photos.Read(saved.Id, first, 0, default));
                photos.ControllerContext = controller.ControllerContext;
                var read = Assert.IsType<FileContentResult>(await photos.Read(saved.Id, second, 0, default));
                Assert.Equal(Convert.FromBase64String("/9j/Af/Z"), read.FileContents);
            }
            finally { folder.Delete(true); }

            var newCustomer = request with
            {
                CustomerId = null, CustomerName = "Khách mới", CustomerPhone = "0900000002",
                Repairs = [machine with { Id = Guid.NewGuid() }]
            };
            controller.Request.Headers["Idempotency-Key"] = "intake-" + Guid.NewGuid();
            controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage);
            Assert.IsType<ForbidResult>((await controller.Create(newCustomer, default)).Result);
            controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage, Permissions.CustomersManage);
            var created = Assert.IsType<CreatedAtActionResult>((await controller.Create(newCustomer, default)).Result);
            var repeated = Assert.IsType<OkObjectResult>((await controller.Create(newCustomer, default)).Result);
            Assert.Equal(Assert.IsType<SalesInvoiceDetails>(created.Value).Id, Assert.IsType<SalesInvoiceDetails>(repeated.Value).Id);
            controller.Request.Headers["Idempotency-Key"] = "intake-" + Guid.NewGuid();
            Assert.IsType<ConflictObjectResult>((await controller.Create(newCustomer, default)).Result);
            Assert.Equal(1, await db.Customers.CountAsync(c => c.Phone == newCustomer.CustomerPhone));
        }
    }

    [PostgresFact]
    public async Task RepairIntake_UpdateWithoutPreselectedService_PreservesCustomerRequest()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            CreateCoreGateway(db, seed, services.Payment),
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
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
            "Tiếp nhận kiểm tra")
        {
            CustomerId = seed.CustomerId,
            SettlementMode = SalesSettlementMode.PayLater,
            Repairs =
            [
                new CreateRepairOrderRequest(
                    "Laptop chưa chẩn đoán",
                    "P1-NO-SERVICE",
                    "Sạc",
                    "Không lên nguồn",
                    "Kiểm tra và báo giá trước khi sửa",
                    null,
                    0m,
                    EffectiveAtUtc.AddDays(3),
                    null)
            ]
        };

        controller.Request.Headers["Idempotency-Key"] = "p12-intake-no-service";
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, CancellationToken.None)).Result).Value);
        Assert.Empty(created.Repairs.Single().Services);

        controller.Request.Headers["Idempotency-Key"] = "p12-intake-no-service-update";
        var updated = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Update(created.Id, request with { Notes = "Đã bổ sung mô tả tiếp nhận" }, CancellationToken.None)).Result).Value);

        Assert.Equal(RepairStatus.Received, updated.RepairStatus);
        Assert.Equal("Kiểm tra và báo giá trước khi sửa", updated.Repairs.Single().CustomerRequest);
        Assert.Empty(updated.Repairs.Single().Services);
        Assert.Equal(0, await db.FinancialPayments.CountAsync(item => item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == created.Id)));
    }

    [PostgresFact]
    public async Task SalesWorkflow_DeletingPendingOrder_DoesNotIncreaseStock()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-DELETE-PENDING",
            Name = "Laptop pending delete",
            SalePrice = 1_000_000m,
            StockQuantity = 3m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway, services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "p11-delete-pending-create";
        var createdAction = await controller.Create(
            NewSaleRequest(seed, product.Id, SalesOrderStatus.Confirmed, SalesSettlementMode.PayLater, []),
            CancellationToken.None);
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(createdAction.Result).Value);

        var deleted = await controller.Delete(created.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(deleted);
        Assert.Equal(3m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(0, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id));
    }

    [PostgresFact]
    public async Task SalesWorkflow_CancelPendingOrder_ReleasesReservationsWithoutCreatingFinancialEntries()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-CANCEL-PENDING",
            Name = "Laptop pending cancellation",
            SalePrice = 1_000_000m,
            StockQuantity = 3m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            CreateCoreGateway(db, seed, services.Payment),
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "p11-cancel-pending-create";
        var request = NewSaleRequest(
            seed,
            product.Id,
            SalesOrderStatus.Confirmed,
            SalesSettlementMode.PayLater,
            []) with
        {
            ReserveInventory = true
        };
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, CancellationToken.None)).Result).Value);
        Assert.Equal(1, await db.SalesInventoryReservations.CountAsync(item =>
            item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Active));

        controller.Request.Headers["Idempotency-Key"] = "p11-cancel-pending";
        var cancelRequest = new CancelSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), "Khách không còn nhu cầu mua");
        var cancelledAction = await controller.Cancel(created.Id, cancelRequest, CancellationToken.None);
        var replayedAction = await controller.Cancel(created.Id, cancelRequest, CancellationToken.None);
        var cancelled = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(cancelledAction.Result).Value);
        var replayed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replayedAction.Result).Value);
        controller.Request.Headers["Idempotency-Key"] = "p11-cancel-pending-already-cancelled";
        var alreadyCancelled = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Cancel(created.Id, cancelRequest, CancellationToken.None)).Result).Value);

        Assert.Equal(cancelled.Id, replayed.Id);
        Assert.Single(alreadyCancelled.Lines);
        Assert.Equal(SalesOrderStatus.Cancelled, cancelled.SalesOrderStatus);
        Assert.Equal(InvoiceStatus.Cancelled, cancelled.Status);
        Assert.Equal(3m, (await db.Products.AsNoTracking().SingleAsync(item => item.Id == product.Id)).StockQuantity);
        Assert.Equal(0, await db.SalesInventoryReservations.CountAsync(item =>
            item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Active));
        Assert.Equal(1, await db.SalesInventoryReservations.CountAsync(item =>
            item.SalesInvoiceId == created.Id && item.Status == SalesReservationStatus.Released));
        Assert.Equal(1, await db.SalesStatusHistories.CountAsync(item =>
            item.SalesInvoiceId == created.Id && item.ToStatus == SalesOrderStatus.Cancelled));
        Assert.Equal(0, await db.StockMovements.CountAsync(item => item.ReferenceId == created.Id));
        Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));
        Assert.Equal(0, await db.FinancialPayments.CountAsync(item =>
            item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == created.Id)));
    }

    [PostgresFact]
    public Task ReopenedUnpaidSale_CanCancelWithoutReversingAgain() => VerifyReopenedSaleAsync(false);

    [PostgresFact]
    public Task ReopenedUnpaidSale_DeleteCancelsAndArchivesWithoutRestockingAgain() => VerifyReopenedSaleAsync(true);

    private static async Task VerifyReopenedSaleAsync(bool delete)
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId, Sku = "REOPEN-CANCEL", Name = "RAM",
            StockQuantity = 2m, TrackInventory = true, SalePrice = 1_000_000m, CostPrice = 700_000m,
            Availability = ProductAvailability.InStock, Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "reopen-create";
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(NewSaleRequest(seed, product.Id, SalesOrderStatus.AwaitingDelivery,
                SalesSettlementMode.PayLater, []), default)).Result).Value);
        var id = created.Id;
        controller.Request.Headers["Idempotency-Key"] = "reopen-deliver";
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.Deliver(id,
            new DeliverSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), null, [], EffectiveAtUtc.AddDays(7),
                "Duyệt công nợ"), default)).Result).Value);
        Assert.IsType<ConflictObjectResult>(await controller.Delete(id, default));
        db.ChangeTracker.Clear();
        controller.Request.Headers["Idempotency-Key"] = "reopen-correction";
        var revision = new SalesController.AdminRevision(delivered.ConcurrencyToken, "Giao nhầm", EffectiveAtUtc,
            null, null, "pending", null, null, null, null, null, null);
        var reopened = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Revise(id, revision, default)).Result).Value);
        Assert.True(reopened.ArchiveOnDelete);
        var cancel = new CancelSalesInvoiceRequest(null, "Nhập nhầm phiếu");
        controller.Request.Headers["Idempotency-Key"] = "reopen-blocked";
        if (delete)
        {
            controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage);
            Assert.IsType<ForbidResult>(await controller.Delete(id, default));
            controller.HttpContext.User = AdministratorPrincipal();
        }
        else
        {
            // A matched pair must not hide a later, still active posting.
            var extra = await services.Revenue.RecognizeAsync(
                CommandContext(seed, "revenue-recognition", "extra-revenue", EffectiveAtUtc, '2'),
                new RecognizeRevenueCommand(id, null, 100_000m, EffectiveAtUtc));
            db.ChangeTracker.Clear();
            Assert.IsType<ConflictObjectResult>((await controller.Cancel(id, cancel, default)).Result);
            db.ChangeTracker.Clear();
            Assert.IsType<ConflictObjectResult>(await controller.Delete(id, default));
            db.ChangeTracker.Clear();
            await services.Revenue.ReverseAsync(
                CommandContext(seed, "revenue-reversal", "reverse-extra", EffectiveAtUtc, '3'),
                new ReverseRevenueCommand(extra.Value.RevenueEventId, EffectiveAtUtc, "Đảo phần ghi nhận bổ sung"));
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = "reopen-remove";
            if (delete) Assert.IsType<NoContentResult>(await controller.Delete(id, default));
            else Assert.IsType<OkObjectResult>((await controller.Cancel(id, cancel, default)).Result);
        }
        db.ChangeTracker.Clear();
        var result = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.GetById(id, default)).Result).Value);
        Assert.Equal(SalesOrderStatus.Cancelled, result.SalesOrderStatus);
        Assert.Equal(0m, result.OutstandingAmount);
        Assert.Equal(delete ? 1 : 0, await db.AuditLogs.CountAsync(x => x.EntityId == id.ToString() && x.Action == "Archive"));
        Assert.Equal(1, await db.SalesStatusHistories.CountAsync(x => x.SalesInvoiceId == id && x.ToStatus == SalesOrderStatus.Cancelled));
        Assert.Equal(2m, (await db.Products.SingleAsync(x => x.Id == product.Id)).StockQuantity);
        Assert.Equal(2, await db.StockMovements.CountAsync(x => x.ReferenceId == id));
        Assert.Equal(0m, await db.StockMovements.Where(x => x.ReferenceId == id).SumAsync(x => x.Quantity));
        Assert.Equal(delete ? 2 : 4, await db.RevenueEvents.CountAsync(x => x.SalesInvoiceId == id));
        Assert.False(await db.FinancialPayments.AnyAsync(x => x.SalesAllocations.Any(a => a.SalesInvoiceId == id)));
    }

    [PostgresFact]
    public async Task SalesWorkflow_CancelPaidPendingOrder_IsBlockedUntilRefund()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId,
            Sku = "P1-CANCEL-DEPOSIT",
            Name = "Laptop deposited cancellation",
            SalePrice = 1_000_000m,
            StockQuantity = 2m,
            TrackInventory = true,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            CreateCoreGateway(db, seed, services.Payment),
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "p11-cancel-deposit-create";
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(
                NewSaleRequest(
                    seed,
                    product.Id,
                    SalesOrderStatus.Confirmed,
                    SalesSettlementMode.Deposit,
                    [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 200_000m, EffectiveAtUtc, null, "Đặt cọc")]),
                CancellationToken.None)).Result).Value);

        controller.Request.Headers["Idempotency-Key"] = "p11-cancel-deposit-blocked";
        var blocked = await controller.Cancel(
            created.Id,
            new CancelSalesInvoiceRequest(EffectiveAtUtc.AddHours(1), "Khách yêu cầu hủy đơn đã đặt cọc"),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(blocked.Result);
        Assert.Equal(SalesOrderStatus.Confirmed, (await db.SalesInvoices.AsNoTracking().SingleAsync(item => item.Id == created.Id)).SalesOrderStatus);
        Assert.Equal(200_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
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
    public async Task RepairWorkflow_CompletionDoesNotPostMoneyOrRevenue_UntilIdempotentDelivery()
        => await VerifyRepairSettlementAsync(0m);

    [PostgresFact]
    public async Task RepairWorkflow_DepositThenCollectBalanceAtDelivery()
        => await VerifyRepairSettlementAsync(200_000m);

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(200000, 0, true)]
    [InlineData(200000, 100000, false)]
    [InlineData(0, 100000, false)]
    public async Task RepairStop_RefundAndHandover(decimal deposit, decimal fee, bool cancel)
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var serviceType = new ServiceType
        {
            CompanyId = seed.CompanyId,
            Name = "Sửa nguồn P1",
            Code = "P1-REPAIR-POWER",
            IsActive = true
        };
        db.ServiceTypes.Add(serviceType);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            CreateCoreGateway(db, seed, services.Payment),
            services.Revenue, services.Adjustment)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.HttpContext.TraceIdentifier = "p12-repair-workflow";
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-intake";
        var createRequest = new CreateSalesInvoiceRequest(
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
            "Tiếp nhận sửa chữa")
        {
            CustomerId = seed.CustomerId,
            SettlementMode = deposit > 0 ? SalesSettlementMode.Deposit : SalesSettlementMode.PayLater,
            Payments = deposit > 0 ? [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, deposit, EffectiveAtUtc, null, "Cọc khi nhận máy")] : [],
            Repairs =
            [
                new CreateRepairOrderRequest(
                    "Laptop P1 repair",
                    "SERIAL-P1",
                    "Sạc",
                    "Không lên nguồn",
                    "Kiểm tra và báo giá",
                    null,
                    500_000m,
                    EffectiveAtUtc.AddDays(3),
                    null)
                {
                    Services = [new CreateRepairServiceRequest(serviceType.Id, 500_000m, "Sửa nguồn", "3 tháng")]
                }
            ]
        };

        var baseline = Assert.IsType<SalesSummary>(Assert.IsType<OkObjectResult>((await controller.GetSummary(CancellationToken.None)).Result).Value);
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(createRequest, CancellationToken.None)).Result).Value);
        Assert.Equal(RepairStatus.Received, created.RepairStatus);
        Assert.Equal(deposit, created.PaidAmount);
        Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));


        controller.Request.Headers["Idempotency-Key"] = "stop-01";
        var stop = new StopRepairRequest(fee, deposit, "Khách từ chối", PaymentMethod.Cash, null, null, created.ConcurrencyToken, cancel);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var response = await controller.StopRepair(created.Id, stop, CancellationToken.None);
            var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(response.Result).Value);
            Assert.Equal(cancel ? RepairStatus.Cancelled : RepairStatus.Stopped, saved.RepairStatus);
            Assert.Equal(fee, saved.TotalAmount);
            Assert.Equal(Math.Max(0, deposit - fee), saved.RefundedAmount);
            Assert.Equal(Math.Max(0, fee - deposit), saved.OutstandingAmount);
            Assert.Equal(cancel, saved.DeliveredAtUtc.HasValue);
        }
        Assert.Empty(await db.RevenueEvents.ToListAsync());
        var page = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(
            (await controller.GetAll(null,null,null,null,null,null,null,null,null)).Result).Value);
        Assert.Equal(fee, Assert.Single(page.Items, row => row.Id == created.Id).TotalAmount);
        var debt = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(
            (await controller.GetAll(null,null,null,null,null,null,null,null,null, outstandingOnly: true)).Result).Value);
        Assert.Equal(fee > deposit, debt.Items.Any(row => row.Id == created.Id));
        var summary = Assert.IsType<SalesSummary>(Assert.IsType<OkObjectResult>((await controller.GetSummary(CancellationToken.None)).Result).Value);
        Assert.Equal(baseline.Outstanding + Math.Max(0, fee - deposit), summary.Outstanding);
        if (cancel)
        {
            Assert.IsType<NoContentResult>(await controller.Archive(created.Id, CancellationToken.None));
            Assert.IsType<NoContentResult>(await controller.Archive(created.Id, CancellationToken.None));
            foreach (var view in new[] { "active", "cancelled", "archived", "returned" })
            {
                var resultPage = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(
                    (await controller.GetAll(null,null,null,null,null,null,null,null,null, recordView: view)).Result).Value);
                Assert.Equal(view is "cancelled" or "archived", resultPage.Items.Any(row => row.Id == created.Id));
            }
            return;
        }
        Assert.IsType<ConflictObjectResult>(await controller.Archive(created.Id, CancellationToken.None));
        controller.Request.Headers["Idempotency-Key"] = "stop-deliver";
        var result = await controller.DeliverRepair(created.Id, new DeliverRepairRequest(null,
            fee > deposit ? [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, fee - deposit, null, null, null)] : [],
            null, null, "Trả máy"), CancellationToken.None);
        var returned = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(RepairStatus.Returned, returned.RepairStatus);
        Assert.Equal(0, returned.OutstandingAmount);
        Assert.Equal(fee, returned.PaidAmount);
        var after = Assert.IsType<SalesSummary>(Assert.IsType<OkObjectResult>((await controller.GetSummary(CancellationToken.None)).Result).Value);
        Assert.Equal(baseline.InvoiceTotalToday + fee, after.InvoiceTotalToday);
        Assert.Equal(baseline.Outstanding, after.Outstanding);
        Assert.Equal(fee, await db.RevenueEvents.SumAsync(e => e.Amount));
    }

    [PostgresFact]
    public Task RepairQuickNotes_PreserveStatusAndPayment() => VerifyRepairSettlementAsync(100_000m, true);

    [PostgresFact]
    public Task AdjustPosted_HandedOverRepair_StaffNotesAndAdminPriceIncrease() =>
        VerifyRepairSettlementAsync(0m, adjustPosted: true);

    [PostgresFact]
    public Task RepairWorkflow_StaffRecordsYesterdayPickupAndCollectsToday() =>
        VerifyRepairSettlementAsync(200_000m, late: true);

    [PostgresFact]
    public Task RepairWorkflow_CollectBeforePickup_ReplayAndStaleToken_DoNotDoubleCollect() =>
        VerifyRepairSettlementAsync(0m, standaloneReceipt: true);

    private async Task VerifyRepairSettlementAsync(decimal deposit, bool quick = false, bool adjustPosted = false, bool late = false,
        bool standaloneReceipt = false)
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var serviceType = new ServiceType
        {
            CompanyId = seed.CompanyId,
            Name = "Sửa nguồn P1",
            Code = "P1-REPAIR-POWER",
            IsActive = true
        };
        db.ServiceTypes.Add(serviceType);
        await db.SaveChangesAsync();

        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var controller = new SalesController(
            db,
            user,
            new TestLegacyFinancialWriteGuard(),
            CreateCoreGateway(db, seed, services.Payment),
            services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.HttpContext.TraceIdentifier = "p12-repair-workflow";
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-intake";
        var createRequest = new CreateSalesInvoiceRequest(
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
            "Tiếp nhận sửa chữa")
        {
            CustomerId = seed.CustomerId,
            SettlementMode = deposit > 0 ? SalesSettlementMode.Deposit : SalesSettlementMode.PayLater,
            Payments = deposit > 0 ? [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, deposit, EffectiveAtUtc, null, "Cọc khi nhận máy")] : [],
            Repairs =
            [
                new CreateRepairOrderRequest(
                    "Laptop P1 repair",
                    "SERIAL-P1",
                    "Sạc",
                    "Không lên nguồn",
                    "Kiểm tra và báo giá",
                    null,
                    500_000m,
                    EffectiveAtUtc.AddDays(3),
                    null)
                {
                    Services = [new CreateRepairServiceRequest(serviceType.Id, 500_000m, "Sửa nguồn", "3 tháng")]
                }
            ]
        };

        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(createRequest, CancellationToken.None)).Result).Value);
        Assert.Equal(RepairStatus.Received, created.RepairStatus);
        Assert.Equal(deposit, created.PaidAmount);
        Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));

        if (standaloneReceipt)
        {
            var when = DateTimeOffset.UtcNow.AddSeconds(-1);
            var mixed = new SalesController.CollectBalanceRequest(created.ConcurrencyToken,
                500_000m, when, 80_000m, 120_000m, seed.BankAccountId, "Khách đặt cọc");
            controller.Request.Headers["Idempotency-Key"] = "mix-independent-receipt";
            async Task<SalesInvoiceDetails> Collect(SalesController.CollectBalanceRequest request) =>
                Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
                    (await controller.CollectBalance(created.Id, request, default)).Result).Value);

            var partial = await Collect(mixed);
            Assert.Equal(200_000m, partial.PaidAmount);
            Assert.Equal(300_000m, partial.OutstandingAmount);
            Assert.Equal(RepairStatus.Received, partial.RepairStatus);
            Assert.Equal(200_000m, (await Collect(mixed)).PaidAmount);
            controller.Request.Headers["Idempotency-Key"] = "mix-stale-version";
            Assert.IsType<ConflictObjectResult>((await controller.CollectBalance(created.Id, mixed, default)).Result);
            db.ChangeTracker.Clear();
            var rest = mixed with { InvoiceVersion = partial.ConcurrencyToken, ExpectedBalance = 300_000m,
                Cash = 300_000m, Transfer = 0m, BankId = null };
            controller.Request.Headers["Idempotency-Key"] = "mix-overpayment";
            Assert.IsType<ConflictObjectResult>((await controller.CollectBalance(created.Id, rest with { Cash = 300_001m }, default)).Result);
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = "mix-remaining-only";
            var paid = await Collect(rest);
            Assert.Equal(500_000m, paid.PaidAmount);
            Assert.Equal(0m, paid.OutstandingAmount);
            Assert.Equal(RepairStatus.Received, paid.RepairStatus);
            Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));
            return;
        }

        if (quick)
        {
            controller.Request.Headers["Idempotency-Key"] = "quick-start";
            await controller.StartRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(1), null, null), default);
            controller.Request.Headers["Idempotency-Key"] = "quick-note";
            var note = new RepairWorkflowRequest(null, null, null, "Đang thử máy");
            await controller.AddRepairNote(created.Id, note, default);
            var replay = await controller.AddRepairNote(created.Id, note, default);
            var current = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replay.Result).Value);
            Assert.Equal(RepairStatus.Repairing, current.RepairStatus);
            Assert.Null(current.Repairs.Single().CustomerApprovedAtUtc);
            Assert.Single(current.Repairs.Single().StatusHistory, x => x.Reason == "Đang thử máy");
        }
        else
        {
            controller.Request.Headers["Idempotency-Key"] = "p12-repair-diagnose";
            await controller.DiagnoseRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(1), "Hỏng khối nguồn", "Đã kiểm tra"), CancellationToken.None);
            controller.Request.Headers["Idempotency-Key"] = "p12-repair-quote";
            await controller.QuoteRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(2), "Sửa khối nguồn", "Đã gửi báo giá"), CancellationToken.None);
            controller.Request.Headers["Idempotency-Key"] = "p12-repair-approve";
            await controller.ApproveRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(3), null, "Khách đồng ý"), CancellationToken.None);
        }
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-complete";
        var completedAction = await controller.CompleteRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddDays(1), null, "Sửa xong"), CancellationToken.None);
        var completed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(completedAction.Result).Value);

        Assert.Equal(RepairStatus.AwaitingPickup, completed.RepairStatus);
        Assert.NotNull(completed.Repairs.Single().CompletedAtUtc);
        Assert.Equal(deposit > 0 ? 1 : 0, await db.FinancialPayments.CountAsync());
        Assert.Equal(deposit, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(0, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id));

        var extra = new ServiceType { CompanyId = seed.CompanyId, Name = "Test Windows", Code = "WIN-TEST", IsActive = true };
        db.ServiceTypes.Add(extra);
        await db.SaveChangesAsync();
        var machineId = completed.Repairs.Single().Id;
        var oldHistory = await db.RepairStatusHistories.CountAsync();
        controller.Request.Headers["Idempotency-Key"] = "stale-repair-quote";
        Assert.IsType<ConflictObjectResult>((await controller.Update(created.Id, createRequest with
        {
            RepairEditToken = Guid.NewGuid(), RepairStatus = RepairStatus.AwaitingPickup
        }, default)).Result);
        async Task<ActionResult<SalesInvoiceDetails>> Edit(decimal amount, bool software)
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
            var services = new List<CreateRepairServiceRequest> { new(serviceType.Id, amount, "Vệ sinh", "Không BH") };
            if (software) services.Add(new(extra.Id, 150_000m, "Windows 10 22H2", "Không BH"));
            var expected = services.Sum(x => x.Amount);
            return await controller.Update(created.Id, createRequest with
            {
                RepairStatus = RepairStatus.AwaitingPickup, Notes = "Nội dung mới", ExpectedRepairTotal = expected,
                Repairs = [createRequest.Repairs!.Single() with { Id = machineId, Services = services, EstimatedCost = expected }]
            }, default);
        }
        if (deposit > 0) Assert.IsType<ConflictObjectResult>((await Edit(50_000m, false)).Result);
        var edited = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await Edit(300_000m, true)).Result).Value);
        Assert.Equal(450_000m, edited.TotalAmount);
        Assert.Equal(450_000m - deposit, edited.OutstandingAmount);
        Assert.Equal("Nội dung mới", edited.Notes);
        Assert.Equal(RepairStatus.AwaitingPickup, edited.RepairStatus);
        Assert.Equal(machineId, edited.Repairs.Single().Id);
        Assert.Equal(2, await db.RepairOrderServiceTypes.CountAsync(x => x.RepairOrderId == machineId));
        Assert.True(await db.RepairOrderServiceTypes.AnyAsync(x => x.RepairOrderId == machineId && x.Notes == "Windows 10 22H2"));
        Assert.IsType<OkObjectResult>((await Edit(500_000m, false)).Result);
        Assert.Single(await db.RepairOrderServiceTypes.Where(x => x.RepairOrderId == machineId).ToListAsync());
        Assert.Equal(oldHistory, await db.RepairStatusHistories.CountAsync());
        Assert.Equal(deposit > 0 ? 1 : 0, await db.FinancialPayments.CountAsync());
        db.ChangeTracker.Clear();
        var pickupTime = late ? EffectiveAtUtc.AddDays(1).AddHours(4) : EffectiveAtUtc.AddDays(2);
        if (late)
        {
            var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("permission", Permissions.RepairDeliver),
                new Claim("permission", Permissions.PaymentsPost),
                new Claim("permission", Permissions.SalesManage)
            ], "test")) };
            var staff = CreateServices(db, seed, EffectiveAtUtc.AddDays(2),
                new FinancialAuthorization(new HttpContextAccessor { HttpContext = http }));
            controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(),
                CreateCoreGateway(db, seed, staff.Payment), staff.Revenue)
            {
                ControllerContext = new ControllerContext { HttpContext = http }
            };
            foreach (var invalid in new[] { EffectiveAtUtc.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1) })
            {
                controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
                var result = await controller.DeliverRepair(created.Id,
                    new DeliverRepairRequest(invalid, [], null, null, "Sai giờ"), default);
                Assert.IsType<BadRequestObjectResult>(result.Result);
                db.ChangeTracker.Clear();
            }
        }
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-deliver";
        var deliveryRequest = new DeliverRepairRequest(
            pickupTime,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 500_000m - deposit, EffectiveAtUtc.AddDays(2), null, "Thu tiền và trả máy")],
            null,
            null,
            "Đã bàn giao");
        if (late)
        {
            // Entering yesterday's handover must not grant permission to backdate cash.
            controller.Request.Headers["Idempotency-Key"] = "p12-repair-cash-denied";
            var pastReceipt = deliveryRequest with
            {
                Payments = [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 500_000m - deposit, pickupTime, null, "Thu hôm qua")]
            };
            var error = await Assert.ThrowsAsync<FinancialServiceException>(() =>
                controller.DeliverRepair(created.Id, pastReceipt, default));
            Assert.Contains(Permissions.PaymentsBackdate, error.Message);
            db.ChangeTracker.Clear();
            Assert.Equal(1, await db.FinancialPayments.CountAsync());
            Assert.Empty(await db.RevenueEvents.ToListAsync());
            controller.Request.Headers["Idempotency-Key"] = "p12-repair-deliver";
        }
        var deliveredAction = await controller.DeliverRepair(created.Id, deliveryRequest, CancellationToken.None);
        var replayedAction = await controller.DeliverRepair(created.Id, deliveryRequest, CancellationToken.None);
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(deliveredAction.Result).Value);
        var replayed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(replayedAction.Result).Value);

        Assert.Equal(delivered.Id, replayed.Id);
        Assert.Equal(RepairStatus.Delivered, delivered.RepairStatus);
        Assert.Equal(DocumentPaymentStatus.Paid, delivered.PaymentStatus);
        var listResult = await controller.GetAll(null,null,null,null,null,null,null,null,null, customerId:seed.CustomerId);
        var listed = Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(listResult.Result).Value)
            .Items.Single(x => x.Id == created.Id);
        Assert.Equal("Laptop P1 repair", listed.Machines.Single().Model);
        Assert.NotNull(listed.Machines.Single().CompletedAtUtc);
        Assert.NotNull(listed.Machines.Single().DeliveredAtUtc);
        Assert.True(listed.CustomerInvoiceCount >= 1);
        var timeline = Assert.IsType<OkObjectResult>(await controller.Activity(created.Id, default));
        var json = System.Text.Json.JsonSerializer.Serialize(timeline.Value);
        Assert.Contains("Windows 10 22H2", json);
        Assert.Contains("actor", json);
        Assert.Equal(500_000m, delivered.PaidAmount);
        Assert.Equal(pickupTime, delivered.Repairs.Single().DeliveredAtUtc);
        Assert.Equal(pickupTime, listed.Machines.Single().DeliveredAtUtc);
        Assert.Equal(pickupTime, await db.RevenueEvents.Where(r => r.SalesInvoiceId == created.Id)
            .Select(r => r.RevenueDateUtc).SingleAsync());
        Assert.Equal(EffectiveAtUtc.AddDays(2), await db.FinancialPayments.MaxAsync(p => p.PaidAtUtc));
        Assert.Equal(deposit > 0 ? 2 : 1, await db.FinancialPayments.CountAsync(item => item.SalesAllocations.Any(allocation => allocation.SalesInvoiceId == created.Id)));
        Assert.Equal(500_000m, await db.FinancialLedgerEntries.SumAsync(item => item.SignedAmount));
        Assert.Equal(1, await db.RevenueEvents.CountAsync(item => item.SalesInvoiceId == created.Id && item.EventType == RevenueEventType.Recognition));
        Assert.Equal(500_000m, await db.RevenueEvents.Where(item => item.SalesInvoiceId == created.Id).SumAsync(item => item.Amount));
        if (adjustPosted)
        {
            var machine = delivered.Repairs.Single();
            await db.Customers.Where(x => x.Id == delivered.CustomerId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.FullName, "New profile name"));
            await VerifyPostedAdjustmentAsync(db, controller, delivered, total => createRequest with
            {
                IntakeEdit = true,
                RepairStatus = machine.Status,
                ExpectedReturnAtUtc = delivered.ExpectedReturnAtUtc,
                Repairs = [createRequest.Repairs!.Single() with
                {
                    Id = machine.Id, EstimatedCost = total, TechnicianAssessment = machine.TechnicianAssessment,
                    Services = [new CreateRepairServiceRequest(serviceType.Id, total, "Vệ sinh", "Không BH")]
                }]
            });
            Assert.Equal("New profile name", await db.Customers.AsNoTracking().Where(x => x.Id == delivered.CustomerId)
                .Select(x => x.FullName).SingleAsync());
        }
        if (quick)
        {
            var cash = await db.FinancialPayments.SingleAsync(x => x.Amount == 500_000m - deposit);
            var change = new SalesController.SourceChange(cash.Id, seed.BankAccountId, "Chọn nhầm tiền mặt", Guid.NewGuid());
            for (var n = 0; n < 2; n++)
            {
                db.ChangeTracker.Clear();
                Assert.IsType<OkObjectResult>(await controller.ChangeSource(created.Id, change, services.Adjustment, services.Payment, default));
            }
            Assert.Equal(deposit, await db.FinancialLedgerEntries.Where(x => x.FinancialAccountId == seed.CashAccountId).SumAsync(x => x.SignedAmount));
            Assert.Equal(500_000m - deposit, await db.FinancialLedgerEntries.Where(x => x.FinancialAccountId == seed.BankAccountId).SumAsync(x => x.SignedAmount));
            Assert.Single(await db.AuditLogs.Where(x => x.Action == "PaymentSource").ToListAsync());
            var detail = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.GetById(created.Id, default)).Result).Value);
            Assert.Equal(500_000m, detail.PaidAmount);
            Assert.Equal(RepairStatus.Delivered, detail.RepairStatus);
            db.ChangeTracker.Clear();
            Assert.IsType<ConflictObjectResult>(await controller.ChangeSource(created.Id, change with { Key = Guid.NewGuid() },
                services.Adjustment, services.Payment, default));
            db.ChangeTracker.Clear();
            var bank = await db.FinancialPayments.SingleAsync(x => x.FinancialAccountId == seed.BankAccountId);
            var back = new SalesController.SourceChange(bank.Id, seed.CashAccountId, "Kiểm tra đổi về tiền mặt", Guid.NewGuid());
            Assert.IsType<OkObjectResult>(await controller.ChangeSource(created.Id, back, services.Adjustment, services.Payment, default));
            Assert.Equal(500_000m, await db.FinancialLedgerEntries.Where(x => x.FinancialAccountId == seed.CashAccountId).SumAsync(x => x.SignedAmount));
            Assert.Equal(0m, await db.FinancialLedgerEntries.Where(x => x.FinancialAccountId == seed.BankAccountId).SumAsync(x => x.SignedAmount));
            Assert.Equal(500_000m, await db.RevenueEvents.Where(x => x.SalesInvoiceId == created.Id).SumAsync(x => x.Amount));
            var receipt = await db.FinancialPayments.SingleAsync(x => x.Number == $"DC-P-{bank.Id:N}");
            var correction = new SalesController.SourceChange(receipt.Id, seed.CashAccountId, "Nhập sai số tiền", Guid.NewGuid(), 200_000m);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                db.ChangeTracker.Clear();
                Assert.IsType<OkObjectResult>(await controller.ChangeSource(created.Id, correction, services.Adjustment, services.Payment, default));
            }
            Assert.Equal(deposit + 200_000m, await db.FinancialLedgerEntries.SumAsync(x => x.SignedAmount));
            var corrected = await db.SalesInvoices.AsNoTracking().SingleAsync(x => x.Id == created.Id);
            Assert.Equal(deposit + 200_000m, corrected.PaidAmount);
            Assert.Equal(200_000m, corrected.TotalAmount - corrected.PaidAmount);

        }
    }

    [PostgresFact]
    public async Task ReceiptCorrection_SplitEditAndRemove_AreAtomic()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId, Sku = "ADJUST-1", Name = "Laptop",
            StockQuantity = 5m, TrackInventory = true, SalePrice = 10_000_000m, CostPrice = 700_000m,
            Availability = ProductAvailability.InStock, Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "adjust-create-sale";
        var request = NewSaleRequest(seed, product.Id, SalesOrderStatus.Delivered, SalesSettlementMode.FullPayment,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, product.SalePrice, EffectiveAtUtc, null, null)]);
        request = request with { Lines = [request.Lines.Single() with { UnitPrice = product.SalePrice }] };
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, default)).Result).Value);
        Assert.Equal(SalesOrderStatus.Delivered, delivered.SalesOrderStatus);
        async Task<IActionResult> Save(SalesController.SourceChange batch)
        {
            db.ChangeTracker.Clear();
            return await controller.ChangeSource(delivered.Id, batch, services.Adjustment, services.Payment, default);
        }
        Task<Guid> Version() => db.SalesInvoices.AsNoTracking().Where(x => x.Id == delivered.Id)
            .Select(x => x.ConcurrencyToken).SingleAsync();
        Task<decimal> Net(Guid account) => db.FinancialLedgerEntries.Where(x => x.FinancialAccountId == account)
            .SumAsync(x => x.SignedAmount);
        var original = await db.FinancialPayments.SingleAsync();
        var split = new SalesController.SourceChange(Guid.Empty, Guid.Empty, "Tách nguồn thu", Guid.NewGuid(),
            Changes: [new(original.Id, [new(seed.BankAccountId, 6_000_000m), new(seed.CashAccountId, 4_000_000m)])],
            InvoiceVersion: await Version());
        Assert.IsType<OkObjectResult>(await Save(split));
        Assert.IsType<OkObjectResult>(await Save(split));
        Assert.IsType<ConflictObjectResult>(await Save(split with { Key = Guid.NewGuid() }));
        Assert.Equal(6_000_000m, await Net(seed.BankAccountId));
        Assert.Equal(4_000_000m, await Net(seed.CashAccountId));
        var active = await db.FinancialPayments.AsNoTracking().Where(x => x.Kind == PaymentKind.Receipt &&
            x.Status == PaymentStatus.Posted).OrderBy(x => x.Amount).ToListAsync();
        Assert.Equal(2, active.Count);
        Assert.All(active, x => Assert.Equal(original.PaidAtUtc, x.PaidAtUtc));
        var merge = split with { Key = Guid.NewGuid(), InvoiceVersion = await Version(),
            Changes = [new(active[0].Id, [new(seed.CashAccountId, 10_000_000m)]), new(active[1].Id, [])] };
        var invalid = merge with { Key = Guid.NewGuid(),
            Changes = [new(active[0].Id, [new(Guid.NewGuid(), 10_000_000m)]), new(active[1].Id, [])] };
        Assert.IsType<ConflictObjectResult>(await Save(invalid));
        Assert.Equal(6_000_000m, await Net(seed.BankAccountId));
        Assert.IsType<OkObjectResult>(await Save(merge));
        Assert.Equal(0m, await Net(seed.BankAccountId));
        Assert.Equal(10_000_000m, await Net(seed.CashAccountId));
        var last = await db.FinancialPayments.AsNoTracking().SingleAsync(x => x.Kind == PaymentKind.Receipt &&
            x.Status == PaymentStatus.Posted);
        Assert.IsType<OkObjectResult>(await Save(split with { Key = Guid.NewGuid(), InvoiceVersion = await Version(),
            Changes = [new(last.Id, [])] }));
        Assert.Equal(0m, await Net(seed.CashAccountId));
        Assert.Equal(0m, (await db.SalesInvoices.AsNoTracking().SingleAsync(x => x.Id == delivered.Id)).PaidAmount);
        Assert.Equal(10_000_000m, await db.RevenueEvents.Where(x => x.SalesInvoiceId == delivered.Id).SumAsync(x => x.Amount));
    }

    [PostgresFact]
    public async Task AdjustPosted_DeliveredSale_StaffNotesAndAdminPriceIncrease()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var product = new Product
        {
            CompanyId = seed.CompanyId, Sku = "ADJUST-1", Name = "Laptop",
            StockQuantity = 5m, TrackInventory = true, SalePrice = 1_000_000m, CostPrice = 700_000m,
            Availability = ProductAvailability.InStock, Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        controller.Request.Headers["Idempotency-Key"] = "adjust-create-sale";
        var request = NewSaleRequest(seed, product.Id, SalesOrderStatus.Delivered, SalesSettlementMode.FullPayment,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, product.SalePrice, EffectiveAtUtc, null, null)]);
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, default)).Result).Value);
        Assert.Equal(SalesOrderStatus.Delivered, delivered.SalesOrderStatus);
        var line = Assert.Single(delivered.Lines);
        await VerifyPostedAdjustmentAsync(db, controller, delivered, total => request with
        {
            Lines = [request.Lines.Single() with { LineId = line.Id, UnitPrice = total }]
        });
        Assert.Equal(4m, (await db.Products.AsNoTracking().SingleAsync(x => x.Id == product.Id)).StockQuantity);

        foreach (var quantity in new[] { 2, 1 })
        {
            db.ChangeTracker.Clear();
            var current = await db.SalesInvoices.AsNoTracking().SingleAsync(x => x.Id == delivered.Id);
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
            var edit = request with
            {
                RepairEditToken = current.ConcurrencyToken, AdjustmentReason = "Correct quantity",
                Payments = [], ExpectedRepairTotal = product.SalePrice * quantity,
                Lines = [request.Lines.Single() with { LineId = line.Id, Quantity = quantity, WarrantyPeriod = "6 tháng" }]
            };
            for (var retry = 0; retry < 2; retry++)
            {
                var result = await controller.AdjustPosted(delivered.Id, edit, default);
                var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(result.Result).Value);
                Assert.Equal("6 tháng", saved.Lines.Single().WarrantyPeriod);
                Assert.Equal(5m - quantity, (await db.Products.AsNoTracking().SingleAsync(x => x.Id == product.Id)).StockQuantity);
            }
        }
        db.ChangeTracker.Clear();
        var final = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.GetById(delivered.Id,default)).Result).Value);
        await VerifyReopening(db,controller,final);
        Assert.Equal(5m,(await db.Products.AsNoTracking().SingleAsync(x=>x.Id==product.Id)).StockQuantity);

    }

    private static async Task VerifyPostedAdjustmentAsync(AppDbContext db, SalesController controller,
        SalesInvoiceDetails original, Func<decimal, CreateSalesInvoiceRequest> priceRequest)
    {
        var id = original.Id;
        var paid = original.TotalAmount;
        const decimal increase = 100_000m;
        const string reason = "Correct agreed price";
        var paymentId = await db.FinancialPayments.Select(x => x.Id).SingleAsync();
        var movements = db.StockMovements.Where(x => x.ReferenceId == id).Select(x => x.Id);
        var stockIds = await movements.ToArrayAsync();
        Assert.Equal(original.Type == SalesInvoiceType.Sale ? 1 : 0, stockIds.Length);
        var revenue = db.RevenueEvents.Where(x => x.SalesInvoiceId == id);
        var audit = db.AuditLogs.Where(x => x.EntityType == nameof(SalesInvoice) && x.EntityId == id.ToString());
        var before = await audit.CountAsync();

        async Task<ActionResult<SalesInvoiceDetails>> Adjust(SalesInvoiceDetails current, decimal total, decimal? excess = null)
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
            return await controller.AdjustPosted(id, priceRequest(total) with
            {
                Payments = [], Notes = "Customer collected in person",
                AdjustmentReason = total == paid ? null : reason,
                ConfirmedExcess = excess, ExpectedRepairTotal = total, RepairEditToken = current.ConcurrencyToken
            }, default);
        }

        async Task<SalesInvoiceDetails> Read(decimal delta)
        {
            db.ChangeTracker.Clear();
            var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
                (await controller.GetById(id, default)).Result).Value);
            Assert.Equal(original.Number, saved.Number);
            Assert.Equal(original.SalesOrderStatus, saved.SalesOrderStatus);
            Assert.Equal(original.RepairStatus, saved.RepairStatus);
            Assert.Equal("Customer collected in person", saved.Notes);
            Assert.Equal(paid + delta, saved.TotalAmount);
            Assert.Equal(paid, saved.PaidAmount);
            Assert.Equal(delta, saved.OutstandingAmount);
            Assert.Equal(paymentId, await db.FinancialPayments.Select(x => x.Id).SingleAsync());
            Assert.Equal(paid, await db.FinancialLedgerEntries.SumAsync(x => x.SignedAmount));
            Assert.Equal(stockIds, await movements.ToArrayAsync());
            Assert.Equal(paid + delta, await revenue.SumAsync(x => x.Amount));
            return saved;
        }

        controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage);
        Assert.IsType<OkObjectResult>((await Adjust(original, paid)).Result);
        var noted = await Read(0m);
        Assert.True(await audit.CountAsync() > before);
        Assert.IsType<ForbidResult>((await Adjust(noted, paid + increase)).Result);
        var unchanged = await Read(0m);
        Assert.Equal(1, await revenue.CountAsync());

        controller.HttpContext.User = AdministratorPrincipal();
        Assert.IsType<OkObjectResult>((await Adjust(unchanged, paid + increase)).Result);
        var adjusted = await Read(increase);
        var adjustment = await revenue.SingleAsync(x => x.EventType == RevenueEventType.Adjustment);
        Assert.Equal(increase, adjustment.Amount);
        Assert.Equal(original.Repairs.SingleOrDefault()?.Id, adjustment.RepairOrderId);
        Assert.Equal(DocumentPaymentStatus.PartiallyPaid, adjusted.PaymentStatus);
        if (original.Type == SalesInvoiceType.Sale)
        {
            var line = Assert.Single(adjusted.Lines);
            Assert.Equal(original.Lines.Single().Id, line.Id);
            Assert.Equal(paid + increase, line.UnitPrice);
        }
        else
        {
            var machine = Assert.Single(adjusted.Repairs);
            Assert.Equal(original.Repairs.Single().Id, machine.Id);
            Assert.Equal(RepairStatus.Delivered, machine.Status);
            Assert.Equal(paid + increase, Assert.Single(machine.Services).Amount);
        }
        Assert.Contains(await audit.Select(x => x.ChangesJson).ToListAsync(), json => json?.Contains(reason) == true);
        Assert.IsType<ConflictObjectResult>((await Adjust(adjusted, paid - 1m)).Result);
        Assert.IsType<ConflictObjectResult>((await Adjust(original, paid)).Result);
        var corrected = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await Adjust(adjusted, paid)).Result).Value);
        Assert.Equal(0m, corrected.OutstandingAmount);
        Assert.Equal(paid, await revenue.Where(x => x.Status == FinancialRecordStatus.Posted &&
            x.EventType != RevenueEventType.Reversal).SumAsync(x => x.Amount));
        Assert.Equal(paymentId, await db.FinancialPayments.Select(x => x.Id).SingleAsync());
        var reduced = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await Adjust(corrected, paid - 1m, 1m)).Result).Value);
        Assert.Equal(paid,reduced.PaidAmount);
        Assert.Equal(paid-1m,reduced.TotalAmount);
        Assert.Equal(paymentId,await db.FinancialPayments.Select(x=>x.Id).SingleAsync());
        var restored = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await Adjust(reduced,paid)).Result).Value);
        if (corrected.Type == SalesInvoiceType.Repair)
        {
            var open = await VerifyReopening(db, controller, restored);
            var edited = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
                (await Adjust(open, paid+increase)).Result).Value);
            Assert.Equal(RepairStatus.Repairing, edited.RepairStatus);
            Assert.Equal(paid+increase,edited.TotalAmount);
            Assert.Empty(await revenue.Where(x=>x.Status==FinancialRecordStatus.Posted && x.EventType!=RevenueEventType.Reversal).ToListAsync());
        }
    }

    private static async Task<SalesInvoiceDetails> VerifyReopening(AppDbContext db, SalesController controller, SalesInvoiceDetails corrected)
    {
        var id = corrected.Id;
        var paid = corrected.PaidAmount;
        var paymentId = await db.FinancialPayments.Select(x=>x.Id).SingleAsync();
        var device = corrected.Repairs.SingleOrDefault();
        var time = DateTimeOffset.UtcNow;
        controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
        var revision = new SalesController.AdminRevision(corrected.ConcurrencyToken, null, time.AddDays(-1),
            null, device?.Id, device == null ? "pending" : "stopped", time.AddHours(-2), time.AddHours(-1),
            null, null, "Reopened", "Note");
        controller.HttpContext.User = PermissionPrincipal(Permissions.SalesManage);
        Assert.IsType<ForbidResult>((await controller.Revise(id,revision,default)).Result);
        controller.HttpContext.User = AdministratorPrincipal();
        var result = await controller.Revise(id,revision,default);
        var reopened = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(corrected.Number,reopened.Number);
        Assert.Equal(paid,reopened.PaidAmount);
        Assert.Equal("Reopened",reopened.Notes);
        Assert.Null(reopened.DeliveredAtUtc);
        var auditCount = await db.AuditLogs.CountAsync(x => x.EntityId == id.ToString() && x.Action == "AdminRevision");
        var replay = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.Revise(id, revision, default)).Result).Value);
        Assert.Equal(reopened.ConcurrencyToken, replay.ConcurrencyToken);
        Assert.Equal(paid, replay.PaidAmount);
        Assert.Equal(auditCount, await db.AuditLogs.CountAsync(x => x.EntityId == id.ToString() && x.Action == "AdminRevision"));
        if (device != null)
        {
            Assert.Equal(RepairStatus.Stopped, reopened.RepairStatus);
            Assert.Null(Assert.Single(reopened.Repairs).CompletedAtUtc);
            Assert.Equal(corrected.TotalAmount, reopened.TotalAmount);
            Assert.Empty(await db.CreditNotes.Where(x => x.SalesInvoiceId == id).ToListAsync());
            foreach (var (stage, status) in new[] {
                ("received", RepairStatus.Received), ("diagnosing", RepairStatus.Diagnosing),
                ("quoted", RepairStatus.Quoted), ("approval", RepairStatus.AwaitingCustomerApproval),
                ("parts", RepairStatus.AwaitingParts), ("completed", RepairStatus.RepairCompleted),
                ("ready", RepairStatus.AwaitingPickup), ("working", RepairStatus.Repairing) })
            {
                db.ChangeTracker.Clear();
                controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
                var change = revision with { Token = reopened.ConcurrencyToken, Stage = stage, Completed = time.AddMinutes(-5) };
                var response = await controller.Revise(id, change, default);
                reopened = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(response.Result).Value);
                Assert.Equal(status, reopened.RepairStatus);
                var machine = Assert.Single(reopened.Repairs);
                Assert.Equal(status, machine.Status);
                Assert.Equal(stage is "completed" or "ready", machine.CompletedAtUtc.HasValue);
                Assert.Null(machine.DeliveredAtUtc);
                Assert.Equal(paid, reopened.PaidAmount);
            }
        }
        else Assert.Equal(SalesOrderStatus.Confirmed,reopened.SalesOrderStatus);
        Assert.Equal(paymentId, await db.FinancialPayments.Select(x=>x.Id).SingleAsync());
        // A new command based on the pre-revision token must still fail.
        controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
        Assert.IsType<ConflictObjectResult>((await controller.Revise(id,revision,default)).Result);
        return reopened;

    }

    [PostgresFact]
    public async Task SalesApi_PostedRepair_AppendsProductAndSecondMachine_WithoutDuplicatingOnResave()
        => await MultiPickupAsync(0m);

    [PostgresFact]
    public async Task SalesApi_PartialPickup_CollectsOnceBeforeFinalStockIssue()
        => await MultiPickupAsync(300_000m);

    private async Task MultiPickupAsync(decimal collected)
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
        db.ServiceTypes.Add(serviceType);
        var product = new Product
        {
            CompanyId = seed.CompanyId, Sku = "REPAIR-SSD", Name = "SSD",
            SalePrice = 300_000m, CostPrice = 200_000m, StockQuantity = 5m,
            TrackInventory = true, Availability = ProductAvailability.InStock, Status = ProductStatus.Active
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var services = CreateServices(db, seed);
        var gateway = CreateCoreGateway(db, seed, services.Payment);
        var controller = new SalesController(db, user, new TestLegacyFinancialWriteGuard(), gateway, services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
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

        var first = Assert.Single(created.Repairs);
        var payment = await db.FinancialPayments.AsNoTracking().SingleAsync();
        var history = await db.RepairStatusHistories.AsNoTracking().Select(x => x.Id).ToListAsync();
        Assert.NotEmpty(history);
        var part = new CreateSalesInvoiceLineRequest(product.Id, null, 1m, "Cái", product.SalePrice, 0m, null);
        var existing = repair with { Id = first.Id, Status = first.Status };
        var second = repair with { DeviceModel = "Laptop 2", Status = RepairStatus.Received };

        async Task<SalesInvoiceDetails> Save(CreateSalesInvoiceRequest request, decimal total)
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
            var action = await controller.Update(created.Id, request with { ExpectedRepairTotal = total }, default);
            var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(action.Result).Value);
            Assert.Equal(created.Id, saved.Id);
            Assert.Equal(created.Number, saved.Number);
            Assert.Equal(total, saved.TotalAmount);
            Assert.Equal(100_000m, saved.PaidAmount);
            Assert.Equal(total - saved.PaidAmount, saved.OutstandingAmount);
            var original = Assert.Single(saved.Repairs, x => x.Id == first.Id);
            Assert.Equal(first.Status, original.Status);
            Assert.Equal(first.ReceivedAtUtc, original.ReceivedAtUtc);
            Assert.Equal(payment.Id, await db.FinancialPayments.Select(x => x.Id).SingleAsync());
            Assert.Equal(1, await db.PaymentSalesAllocations.CountAsync());
            Assert.Equal(1, await db.FinancialLedgerEntries.CountAsync());
            Assert.Equal(5m, await db.Products.Where(x => x.Id == product.Id).Select(x => x.StockQuantity).SingleAsync());
            Assert.False(await db.StockMovements.AnyAsync(x => x.ReferenceId == created.Id));
            Assert.Single(saved.Lines, x => x.ProductId == product.Id);
            return saved;
        }

        var withPart = await Save(createRequest with { Repairs = [existing], Lines = [part] }, 800_000m);
        Assert.Single(withPart.Repairs);
        var lineId = withPart.Lines.Single(x => x.ProductId == product.Id).Id;
        var append = createRequest with
        {
            Lines = [part with { LineId = lineId }],
            Repairs = [existing, second]
        };
        var both = await Save(append, 1_300_000m);
        Assert.Equal(2, both.Repairs.Count);
        var added = Assert.Single(both.Repairs, x => x.DeviceModel == second.DeviceModel);
        Assert.NotEqual(first.Id, added.Id);
        Assert.Equal(RepairStatus.Received, added.Status);
        Assert.Equal(lineId, both.Lines.Single(x => x.ProductId == product.Id).Id);
        var afterAppend = await db.RepairStatusHistories.Select(x => x.Id).OrderBy(x => x).ToListAsync();
        Assert.All(history, id => Assert.Contains(id, afterAppend));
        var repeat = append with { Repairs = [existing, second with { Id = added.Id }] };
        for (var i = 0; i < 2; i++)
        {
            var saved = await Save(repeat, 1_300_000m);
            Assert.Equal(2, saved.Repairs.Count);
            Assert.Single(saved.Repairs, x => x.Id == added.Id);
            Assert.Equal(both.Lines.Select(x => x.Id).Order(), saved.Lines.Select(x => x.Id).Order());
            Assert.Equal(afterAppend, await db.RepairStatusHistories.Select(x => x.Id).OrderBy(x => x).ToListAsync());
        }

        void Next()
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("N");
        }
        Next();
        Assert.IsType<OkObjectResult>((await controller.CompleteRepair(created.Id,
            new RepairWorkflowRequest([first.Id], null, null, null), default)).Result);
        Next();
        var paidAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        var pickup = new DeliverRepairRequest(null, collected == 0 ? [] :
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, collected, paidAt, null, null)],
            null, null, null, [first.Id]);
        var partialResult = await controller.DeliverRepair(created.Id, pickup, default);
        Assert.IsType<OkObjectResult>((await controller.DeliverRepair(created.Id, pickup, default)).Result);
        var partialInvoice = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(partialResult.Result).Value);
        Assert.Equal(100_000m + collected, partialInvoice.PaidAmount);
        Assert.Equal(1_200_000m - collected, partialInvoice.OutstandingAmount);
        if (collected > 0)
            Assert.Contains(partialInvoice.Payments, x => x.Amount == collected && (x.PaidAtUtc - paidAt).Duration() < TimeSpan.FromSeconds(1));
        Assert.Equal(RepairStatus.Received, partialInvoice.RepairStatus);
        Assert.False(await db.StockMovements.AnyAsync(x => x.ReferenceId == created.Id));
        Next();
        var workflow = new RepairWorkflowRequest([added.Id], null, null, null);
        Assert.IsType<OkObjectResult>((await controller.StartRepair(created.Id, workflow, default)).Result);
        Next();
        Assert.IsType<OkObjectResult>((await controller.CompleteRepair(created.Id, workflow, default)).Result);
        Next();
        var delivery = new DeliverRepairRequest(null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 1_200_000m - collected, null, null, null)], null, null, null, [added.Id]);
        var final = await controller.DeliverRepair(created.Id, delivery, default);
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(final.Result).Value);
        Assert.Equal(0m, delivered.OutstandingAmount);
        Assert.All(delivered.Repairs, item => Assert.Equal(RepairStatus.Delivered, item.Status));
        Assert.IsType<OkObjectResult>((await controller.DeliverRepair(created.Id, delivery, default)).Result);
        Assert.Equal(4m, await db.Products.Where(x => x.Id == product.Id).Select(x => x.StockQuantity).SingleAsync());
        Assert.Equal(1, await db.StockMovements.CountAsync(x => x.ReferenceId == created.Id));
        Assert.Equal(collected > 0 ? 3 : 2, await db.FinancialPayments.CountAsync());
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
    public async Task GetPanel_Administrator_ReturnsAllSevenReportPanels()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var reports = new ReportsController(db, CreateCoreGateway(db, seed, services.Payment))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() }
            }
        };
        var day = DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);

        foreach (var section in new[] { "sales", "repairs", "finance", "inventory", "staff", "customers", "closing" })
        {
            var response = await reports.GetPanel(section, day, day, CancellationToken.None);
            var panel = Assert.IsType<ReportsController.Panel>(response.Value);
            Assert.NotEmpty(panel.Metrics);
            Assert.NotEmpty(panel.Sheets);
        }
    }

    [PostgresFact]
    public async Task GetPanel_NonAdministrator_ForbidsFinanceAndClosing()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var reports = new ReportsController(db, CreateCoreGateway(db, seed, services.Payment))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = PermissionPrincipal() }
            }
        };
        var day = DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);

        foreach (var section in new[] { "finance", "closing" })
        {
            var response = await reports.GetPanel(section, day, day, CancellationToken.None);
            Assert.IsType<ForbidResult>(response.Result);
        }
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

    private static CreateSalesInvoiceRequest NewSaleRequest(
        SeedData seed,
        Guid productId,
        SalesOrderStatus status,
        SalesSettlementMode settlementMode,
        IReadOnlyList<CreateSalesPaymentRequest> payments) =>
        new(
            SalesInvoiceType.Sale,
            "Financial Test Customer",
            "0900000000",
            null,
            null,
            null,
            EffectiveAtUtc,
            [new CreateSalesInvoiceLineRequest(productId, null, 1m, "Cái", 1_000_000m, 0m, null)],
            null,
            null,
            0m,
            null,
            payments,
            false,
            null,
            null,
            null,
            null,
            null)
        {
            CustomerId = seed.CustomerId,
            SalesOrderStatus = status,
            SettlementMode = settlementMode
        };

    private static ClaimsPrincipal AdministratorPrincipal() =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, SystemRoles.Administrator)],
            "Test"));

    private static ClaimsPrincipal PermissionPrincipal(params string[] permissions) =>
        new(new ClaimsIdentity(
            permissions.Select(permission => new Claim("permission", permission)),
            "Test"));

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
            Type = SalesInvoiceType.Sale,
            CustomerId = seed.CustomerId,
            CustomerName = "Financial Test Customer",
            Status = InvoiceStatus.Confirmed,
            SalesOrderStatus = SalesOrderStatus.Delivered,
            DeliveredAtUtc = EffectiveAtUtc,
            InvoiceDateUtc = EffectiveAtUtc,
            TotalAmount = 1_000_000m
        });
        await db.SaveChangesAsync();
        return seed;
    }

    private static ServiceBundle CreateServices(AppDbContext db, SeedData seed,
        DateTimeOffset? now = null, IFinancialAuthorization? authorization = null)
    {
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var clock = new TestFinancialClock(now ?? EffectiveAtUtc);
        authorization ??= new AllowAllFinancialAuthorization();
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

        public Task EnsureAnyAllowedAsync(IReadOnlyCollection<string> permissions, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
