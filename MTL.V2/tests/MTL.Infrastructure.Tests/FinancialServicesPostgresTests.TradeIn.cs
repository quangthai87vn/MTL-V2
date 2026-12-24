using Microsoft.AspNetCore.DataProtection;
using MTL.Domain.TradeIns;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;


public sealed partial class FinancialServicesPostgresTests
{
    private static readonly IDataProtectionProvider TradeKeys = new EphemeralDataProtectionProvider();

    [PostgresFact]
    public async Task TradeIn_Bank_SnapshotAndImages()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var api = TradeApi(db, seed, "test-images");
        api.HttpContext.User.AddIdentity(new ClaimsIdentity([new Claim("permission", Permissions.TradeInsManage),
            new Claim("permission", Permissions.CustomersManage)]));
        using var bitmap = new SkiaSharp.SKBitmap(200, 100);
        bitmap.Erase(SkiaSharp.SKColors.White);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        var jpeg = "data:image/jpeg;base64," + Convert.ToBase64String(data.ToArray());
        var input = TradeInput(seed);
        var result = await api.Create(input with { FrontAction = "Replace", BackAction = "Replace",
            CitizenIdFrontImageDataUrl = jpeg, CitizenIdBackImageDataUrl = jpeg }, default);
        var receipt = Assert.IsType<TradeInDetails>(Assert.IsType<CreatedAtActionResult>(result.Result).Value);
        Assert.Null(receipt.CitizenIdFrontImageDataUrl);
        Assert.IsType<OkObjectResult>(await api.Identity(receipt.Id, default));
        var original = await db.TradeInReceipts.AsNoTracking().SingleAsync();
        Assert.StartsWith("mtl:", original.CitizenIdFrontImageDataUrl);
        var limited = TradeApi(db, seed, "pay-bank");
        Assert.IsType<ForbidResult>(await limited.Identity(receipt.Id, default));
        var paid = await limited.Update(receipt.Id, input with { Intent = "ConfirmPaid", Revision = receipt.Revision,
            ExpectedOutstanding = 6500000, Payments = [new(FinancialPaymentMethod.BankTransfer, seed.BankAccountId, 6500000, EffectiveAtUtc)] }, default);
        Assert.IsType<OkObjectResult>(paid.Result);
        var persisted = await db.TradeInReceipts.AsNoTracking().SingleAsync();
        Assert.Equal(original.CitizenIdFrontImageDataUrl, persisted.CitizenIdFrontImageDataUrl);
        Assert.Equal(original.CitizenIdBackImageDataUrl, persisted.CitizenIdBackImageDataUrl);
        Assert.Equal("Financial Test Customer", (await db.Customers.SingleAsync()).FullName);
        Assert.Equal(-6500000, await db.FinancialLedgerEntries.SumAsync(x => x.SignedAmount));
    }

    [PostgresFact]
    public async Task TradeIn_Migration_PreservesLegacy()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var script = db.GetService<IMigrator>().GenerateScript("20261213090000_ZaloOrderNotifications",
            "20261216153000_TradeInSeller", MigrationsSqlGenerationOptions.NoTransactions);
        var statements = script.Split(';').Where(x => x.Contains("ALTER TABLE")).ToList();
        Assert.Equal(6, statements.Count);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE "TradeInReceipts" ("Number" text);
            INSERT INTO "TradeInReceipts" VALUES ('TH-DEMO');
            """);
        foreach (var sql in statements) await db.Database.ExecuteSqlRawAsync(sql);
        Assert.Equal("TH-DEMO", await db.Database.SqlQueryRaw<string>(
            """SELECT "Number" AS "Value" FROM "TradeInReceipts" WHERE "SellerName" IS NULL AND "Revision" IS NULL""").SingleAsync());
        await tx.RollbackAsync();
    }

    [PostgresFact]
    public async Task TradeIn_ClosedPeriodAndMissingPermissionLeaveNothing()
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

        var request = TradeInput(seed) with { Intent = "ConfirmPaid", ExpectedOutstanding = 0,
            Payments = [new(FinancialPaymentMethod.Cash, seed.CashAccountId, 6500000, EffectiveAtUtc)] };
        var noRole = TradeApi(db, seed, "denied");
        noRole.HttpContext.User = new ClaimsPrincipal();
        Assert.IsType<ForbidResult>((await noRole.Create(request,default)).Result);
        Assert.IsType<ConflictObjectResult>((await TradeApi(db, seed, "closed").Create(request,default)).Result);
        Assert.Empty(await db.TradeInReceipts.ToListAsync());
        Assert.Empty(await db.FinancialLedgerEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task TradeIn_InvalidCustomerDuplicateAndCancel()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var input = TradeInput(seed);
        await using (var stale = CreateContext(seed))
            Assert.IsType<BadRequestObjectResult>((await TradeApi(stale,seed,"mismatch").Create(
                input with { Customer = input.Customer with { Phone = "0900000001" } },default)).Result);
        await using (var duplicate = CreateContext(seed))
            Assert.IsType<BadRequestObjectResult>((await TradeApi(duplicate,seed,"dup").Create(
                input with { Customer = input.Customer with { Id = null } },default)).Result);
        Assert.Single(await db.Customers.ToListAsync());
        var saved = await TradeApi(db,seed,"valid").Create(input, default);
        var receipt = Assert.IsType<TradeInDetails>(Assert.IsType<CreatedAtActionResult>(saved.Result).Value);
        var cancel = await TradeApi(db,seed,"cancel").Update(receipt.Id, input with { Intent="Cancel", Revision=receipt.Revision }, default);
        Assert.IsType<OkObjectResult>(cancel.Result);
        Assert.Equal(TradeInReceiptStatus.Cancelled, (await db.TradeInReceipts.SingleAsync()).Status);
        Assert.Empty(await db.FinancialPayments.ToListAsync());
    }

    [PostgresFact]
    public async Task TradeIn_Profile_OnlyConfirmedFields_NewSellerReplayAndLockedRecovery()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var input = TradeInput(seed) with {
            Customer = new(null,"QA","84 910 111 222","Mỹ Tho","003456789012"),
            CustomerUpdate = new(["address"]), UpdateCustomer = true,
            Intent = "ConfirmPaid", ExpectedOutstanding = 0,
            Payments = [new(FinancialPaymentMethod.Cash,seed.CashAccountId,6500000,EffectiveAtUtc)]
        };
        TradeInsController Authorized(AppDbContext context)
        {
            var controller = TradeApi(context,seed,"profile-paid");
            controller.User.AddIdentity(new ClaimsIdentity([new Claim("permission",Permissions.CustomersManage),
                new Claim("permission",Permissions.TradeInsManage)]));
            return controller;
        }
        var noRole = TradeApi(db,seed,"not-authorized");
        Assert.Equal(403,Assert.IsType<ObjectResult>((await noRole.Create(input,default)).Result).StatusCode);
        noRole.User.AddIdentity(new ClaimsIdentity([new Claim("permission",Permissions.TradeInsManage)]));
        Assert.Equal(403,Assert.IsType<ObjectResult>((await noRole.Create(input with {CustomerUpdate=null},default)).Result).StatusCode);
        await using (var failed = CreateContext(seed))
        {
            Assert.IsType<ConflictObjectResult>((await Authorized(failed).Create(input with {
                Payments = [input.Payments![0] with {FinancialAccountId=seed.BankAccountId}] },default)).Result);
        }
        Assert.Empty(await db.TradeInReceipts.ToListAsync());
        Assert.Single(await db.Customers.ToListAsync());
        var api = Authorized(db);
        var data = Assert.IsType<TradeInDetails>(Assert.IsType<CreatedAtActionResult>((await api.Create(input,default)).Result).Value);
        await using (var second = CreateContext(seed))
        {
            var replay=Assert.IsType<OkObjectResult>((await Authorized(second).Create(input,default)).Result);
            Assert.Equal(data.Id,Assert.IsType<TradeInDetails>(replay.Value).Id);
        }
        db.ChangeTracker.Clear();
        var before = await db.TradeInReceipts.AsNoTracking().SingleAsync();
        var customer=await db.Customers.SingleAsync(c=>c.Id==data.Customer.Id);
        Assert.Equal("Mỹ Tho",customer.Address);
        Assert.Null(customer.CitizenId);
        Assert.Equal(2,await db.Customers.CountAsync());
        var report = Assert.IsType<OkObjectResult>(await api.Discrepancies(default));
        var summary=System.Text.Json.JsonSerializer.Serialize(report.Value);
        Assert.Contains("citizenId",summary);
        Assert.DoesNotContain(input.Customer.CitizenId!, summary);
        var patch = new TradeInsController.ReconcileRequest(customer.Id,data.Revision,
            new(["citizenId"],(customer.UpdatedAtUtc.UtcTicks/10).ToString(),"storedReceipt"));
        Assert.IsType<ForbidResult>(await noRole.Reconcile(data.Id,patch,default));
        Assert.IsType<ConflictObjectResult>(await api.Reconcile(data.Id,patch with {CustomerId=seed.CustomerId},default));
        Assert.IsType<ConflictObjectResult>(await api.Reconcile(data.Id,patch with {Revision=Guid.NewGuid()},default));
        var other=await db.Customers.SingleAsync(c=>c.Id==seed.CustomerId);
        other.CitizenId=input.Customer.CitizenId;
        await db.SaveChangesAsync();
        Assert.Equal(409,Assert.IsType<ObjectResult>(await api.Reconcile(data.Id,patch,default)).StatusCode);
        other.CitizenId=null;
        await db.SaveChangesAsync();
        Assert.IsType<OkObjectResult>(await api.Reconcile(data.Id,patch,default));
        db.ChangeTracker.Clear();
        var after=await db.TradeInReceipts.SingleAsync();
        Assert.Equal(before.Revision,after.Revision);
        Assert.Equal(before.UpdatedAtUtc,after.UpdatedAtUtc);
        Assert.Equal(before.SellerCitizenId,after.SellerCitizenId);
        Assert.Equal(input.Customer.CitizenId,(await db.Customers.SingleAsync(c=>c.Id==customer.Id)).CitizenId);
        Assert.Single(await db.FinancialPayments.ToListAsync());
        Assert.Equal(-6500000,await db.FinancialLedgerEntries.SumAsync(x=>x.SignedAmount));
        Assert.Empty(await db.StockMovements.ToListAsync());
        Assert.False(await db.AuditLogs.AnyAsync(x=>x.ChangesJson!=null && x.ChangesJson.Contains(input.Customer.CitizenId!)));
    }

    private static TradeInsController TradeApi(AppDbContext db, SeedData seed, string key)
    {
        var api = new TradeInsController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            CreateCoreGateway(db, seed, CreateServices(db, seed).Payment), new FinancialPeriodGuard(db),
            new FinancialLockManager(db), TradeKeys)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", Permissions.PaymentsPost)]))
            } }
        };
        api.Request.Headers["Idempotency-Key"] = key;
        return api;
    }

    private static SaveTradeInRequest TradeInput(SeedData seed) =>
        new(new(seed.CustomerId, "Người bán thử", "+84900000000", null, "001234567890"), EffectiveAtUtc.AddDays(-1),
            TradeInReceiptStatus.InProgress, null, null, null, [new("Laptop", "Máy thử", 1, "Cái", 6500000, null)]);

    [PostgresFact]
    public async Task TradeIn_Mixed_AtomicReplayAndLock()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var cash = new FinancialDocumentPaymentDraft(FinancialPaymentMethod.Cash, seed.CashAccountId, 1500000, EffectiveAtUtc);
        var bank = new FinancialDocumentPaymentDraft(FinancialPaymentMethod.BankTransfer, seed.BankAccountId, 5000000, EffectiveAtUtc);
        var input = TradeInput(seed) with { Intent = "ConfirmPaid", ExpectedOutstanding = 0, Payments = [cash, bank] };
        await using (var bad = CreateContext(seed))
        {
            var failed = await TradeApi(bad, seed, "failed").Create(input with { Payments = [cash, bank with { FinancialAccountId = seed.CashAccountId }] }, default);
            Assert.IsType<ConflictObjectResult>(failed.Result);
        }
        Assert.Empty(await db.TradeInReceipts.ToListAsync());
        Assert.Empty(await db.FinancialLedgerEntries.ToListAsync());
        var api = TradeApi(db, seed, "mixed");
        var created = Assert.IsType<CreatedAtActionResult>((await api.Create(input, default)).Result);
        var receipt = Assert.IsType<TradeInDetails>(created.Value);
        Assert.Equal(TradeInReceiptStatus.Completed, receipt.Status);
        Assert.Equal("••••7890", receipt.Customer.CitizenId);
        Assert.Equal(0, receipt.Position.Outstanding);
        Assert.Equal(2, receipt.Position.Payments.Count);
        Assert.IsType<OkObjectResult>((await api.Create(input, default)).Result);
        Assert.Single(await db.TradeInReceipts.ToListAsync());
        Assert.Equal(2, await db.PaymentTradeInAllocations.CountAsync(a => a.TradeInReceiptId == receipt.Id));
        Assert.Equal(-1500000, await db.FinancialLedgerEntries.Where(l => l.FinancialAccountId == seed.CashAccountId).SumAsync(l => l.SignedAmount));
        Assert.Equal(-5000000, await db.FinancialLedgerEntries.Where(l => l.FinancialAccountId == seed.BankAccountId).SumAsync(l => l.SignedAmount));
        Assert.Empty(await db.StockMovements.ToListAsync());
        Assert.IsType<ConflictObjectResult>(await api.Delete(receipt.Id, default));
        Assert.IsType<ConflictObjectResult>((await TradeApi(db, seed, "tamper").Update(receipt.Id, TradeInput(seed) with { Revision = receipt.Revision }, default)).Result);
    }

    [PostgresFact]
    public async Task TradeIn_ConcurrentPayment_OneWinner()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var input = TradeInput(seed);
        var response = await TradeApi(db, seed, "pending").Create(input, default);
        var receipt = Assert.IsType<TradeInDetails>(Assert.IsType<CreatedAtActionResult>(response.Result).Value);
        Assert.Empty(await db.FinancialPayments.ToListAsync());
        async Task<IActionResult?> Pay(string key)
        {
            await using var session = CreateContext(seed);
            return (await TradeApi(session, seed, key).Update(receipt.Id, input with
            {
                Intent = "ConfirmPaid", Revision = receipt.Revision, ExpectedOutstanding = 6500000,
                Payments = [new(FinancialPaymentMethod.Cash, seed.CashAccountId, 6500000, EffectiveAtUtc)]
            }, default)).Result;
        }
        var outcomes = await Task.WhenAll(Pay("first"), Pay("second"));
        Assert.Single(outcomes.OfType<OkObjectResult>());
        Assert.Single(outcomes.OfType<ConflictObjectResult>());
        Assert.Single(await db.FinancialPayments.ToListAsync());
    }
}
