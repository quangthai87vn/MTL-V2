using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using MTL.Application.Financial;
using MTL.Infrastructure.Financial;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Crm;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class TradeInUpdateTests
{
    [Theory]
    [InlineData("legacy")]
    [InlineData("all")]
    [InlineData("address")]
    [InlineData("receipt")]
    [InlineData("stale")]
    [InlineData("forbidden")]
    [InlineData("unconfirmed")]
    [InlineData("rollback")]
    [InlineData("masked")]
    [InlineData("phone")]
    public async Task Update_ReplacesLinesAndUpdatesCustomerWithoutRelationshipFailure(string scenario)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var phone = $"09{Random.Shared.Next(10_000_000, 99_999_999)}";
        var customer = new Customer
        {
            CompanyId = scope.CurrentUser.CompanyId!.Value,
            Code = $"T{suffix}",
            FullName = "Khách kiểm thử thu hàng",
            Email = "a@example.test", Notes = "CRM", TaxCode = "TEST", Birthday = new DateOnly(1990,1,1),
            Phone = phone
        };
        var receipt = new TradeInReceipt
        {
            CompanyId = scope.CurrentUser.CompanyId.Value,
            Number = $"TEST-{suffix}",
            Customer = customer,
            CustomerId = customer.Id,
            ReceivedAtUtc = DateTimeOffset.UtcNow,
            Lines =
            [
                new TradeInReceiptLine
                {
                    CompanyId = scope.CurrentUser.CompanyId.Value,
                    Category = "Laptop",
                    ProductName = "Tên hàng ban đầu",
                    Quantity = 1,
                    UnitName = "Cái",
                    UnitPrice = 9_000_000,
                    LineTotal = 9_000_000
                }
            ]
        };
        scope.Db.TradeInReceipts.Add(receipt);
        await scope.Db.SaveChangesAsync();
        scope.MarkForCleanup(receipt.Id, customer.Id);

        var controller = new TradeInsController(scope.Db, scope.CurrentUser,
            new FinancialDocumentPaymentGateway(scope.Db, scope.CurrentUser, null!, Options.Create(new FinancialCoreOptions())),
            new FinancialPeriodGuard(scope.Db), new FinancialLockManager(scope.Db), new EphemeralDataProtectionProvider())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission","tradeins.manage"),new Claim("permission","customers.manage")]))
            } }
        };
        controller.Request.Headers["Idempotency-Key"] = suffix;
        var request = new SaveTradeInRequest(
            new SaveTradeInCustomerRequest(customer.Id, customer.FullName, customer.Phone, "Địa chỉ đã chỉnh sửa", null),
            receipt.ReceivedAtUtc,
            TradeInReceiptStatus.InProgress,
            null,
            null,
            null,
            [new SaveTradeInLineRequest("Laptop", "Tên hàng đã chỉnh sửa", 1, "Cái", 9_000_000, null)], Revision: Guid.Empty, UpdateCustomer: true);

        var number = "00" + phone;
        var token = (customer.UpdatedAtUtc.UtcTicks / 10).ToString();
        if (scenario != "legacy")
        {
            string[] fields = scenario switch {
                "phone" => ["phone","address"], "receipt" => [], "address" => ["address"],
                _ => ["fullName","address","citizenId"] };
            request = request with {
                Customer = request.Customer with { FullName="Tên mới", CitizenId=scenario=="masked" ? "••••1234" : number,
                    Phone=scenario=="phone" ? "07"+phone[2..] : "+84 "+phone[1..] },
                CustomerUpdate = new CustomerUpdate(fields,scenario=="stale" ? "0" : token,"typed",scenario!="unconfirmed")
            };
            if (scenario=="rollback") request = request with { Lines=[request.Lines[0] with { Quantity=0 }] };
            if (scenario=="forbidden") controller.HttpContext.User = new ClaimsPrincipal();
        }
        ActionResult<TradeInDetails> action;
        try
        {
            action = await controller.Update(receipt.Id, request, CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            var entries = string.Join(", ", exception.Entries.Select(entry => $"{entry.Metadata.ClrType.Name}:{entry.State}"));
            throw new InvalidOperationException($"Concurrency entries: {entries}", exception);
        }

        if (scenario is "stale" or "forbidden" or "unconfirmed" or "rollback" or "masked")
        {
            Assert.Equal(scenario switch { "stale"=>409,"forbidden"=>403,_=>400 },
                Assert.IsAssignableFrom<ObjectResult>(action.Result).StatusCode);
            scope.Db.ChangeTracker.Clear();
            var original=await scope.Db.Customers.SingleAsync(x=>x.Id==customer.Id);
            Assert.Null(original.Address);
            Assert.Null(original.CitizenId);
            Assert.Null((await scope.Db.TradeInReceipts.SingleAsync(x=>x.Id==receipt.Id)).SellerName);
            return;
        }
        var ok = Assert.IsType<OkObjectResult>(action.Result);
        var updated = Assert.IsType<TradeInDetails>(ok.Value);
        Assert.Equal("Địa chỉ đã chỉnh sửa", updated.Customer.Address);
        Assert.Collection(updated.Lines, line => Assert.Equal("Tên hàng đã chỉnh sửa", line.ProductName));

        scope.Db.ChangeTracker.Clear();
        var persisted = await scope.Db.TradeInReceipts.AsNoTracking()
            .Include(item => item.Customer)
            .Include(item => item.Lines)
            .SingleAsync(item => item.Id == receipt.Id);
        Assert.Equal(scenario=="receipt" ? null : "Địa chỉ đã chỉnh sửa", persisted.Customer.Address);
        Assert.Equal(scenario=="all" ? "Tên mới" : "Khách kiểm thử thu hàng",persisted.Customer.FullName);
        Assert.Equal(scenario=="all" ? number : null,persisted.Customer.CitizenId);
        Assert.Equal(scenario=="phone" ? "07"+phone[2..] : phone,persisted.Customer.Phone);
        Assert.Equal(customer.Id,persisted.CustomerId);
        Assert.Equal("a@example.test",persisted.Customer.Email);
        Assert.Equal("TEST",persisted.Customer.TaxCode);
        Assert.Equal("CRM",persisted.Customer.Notes);
        Assert.Equal(new DateOnly(1990,1,1),persisted.Customer.Birthday);
        if (scenario=="receipt")
        {
            var patch = new TradeInsController.ReconcileRequest(customer.Id,persisted.Revision!.Value,
                new CustomerUpdate(["citizenId"],token,"storedReceipt"));
            Assert.IsType<OkObjectResult>(await controller.Reconcile(receipt.Id,patch,CancellationToken.None));
            scope.Db.ChangeTracker.Clear();
            var read=await scope.Db.TradeInReceipts.Include(x=>x.Customer).SingleAsync(x=>x.Id==receipt.Id);
            Assert.Equal(number,read.Customer.CitizenId);
            Assert.Null(read.Customer.Address);
            Assert.Equal(persisted.Revision,read.Revision);
            Assert.Equal(persisted.TotalAmount,read.TotalAmount);
            Assert.Equal(persisted.SellerCitizenId,read.SellerCitizenId);
            Assert.Equal(409,Assert.IsType<ObjectResult>(await controller.Reconcile(receipt.Id,patch,CancellationToken.None)).StatusCode);
        }
        Assert.Collection(persisted.Lines, line => Assert.Equal("Tên hàng đã chỉnh sửa", line.ProductName));

        var allLines = await scope.Db.TradeInReceiptLines.IgnoreQueryFilters()
            .Where(line => line.TradeInReceiptId == receipt.Id)
            .ToListAsync();
        Assert.Equal(2, allLines.Count);
        Assert.Single(allLines, line => line.IsDeleted);
    }

    [PostgresFact]
    public async Task CustomerProfile_ConcurrentCreatesAndEdits_AreSerialized()
    {
        await using var f = (await TestFixture.CreateAsync())!;
        var phone = $"09{Random.Shared.Next(10_000_000,99_999_999)}";
        var data = new SaveCustomerRequest("QA",phone,null,null,null,null,null,null);
        async Task<ActionResult<CustomerDetailsItem>> Send(Guid? id, SaveCustomerRequest payload)
        {
            await using var scope = (await TestFixture.CreateAsync())!;
            var controller = new CustomersController(scope.Db,scope.CurrentUser);
            return id.HasValue ? await controller.Update(id.Value,payload,default) : await controller.Create(payload,default);
        }
        var results = await Task.WhenAll(Send(null,data),Send(null,data with {Phone="+84 "+phone[1..]}));
        var created = Assert.IsType<CustomerDetailsItem>(Assert.Single(results.Select(x=>x.Result).OfType<OkObjectResult>()).Value);
        f.MarkForCleanup(Guid.NewGuid(),created.Id);
        Assert.Single(results,x=>x.Result is ObjectResult { StatusCode:409 });
        var c = await f.Db.Customers.AsNoTracking().SingleAsync(x=>x.Phone==phone);
        var patch = data with { Fields=["address"],ExpectedVersion=(c.UpdatedAtUtc.UtcTicks/10).ToString() };
        var writes = await Task.WhenAll(Send(c.Id,patch with { Address="A" }),Send(c.Id,patch with { Address="B" }));
        Assert.Single(writes,x=>x.Result is OkObjectResult);
        Assert.Single(writes,x=>x.Result is ObjectResult { StatusCode:409 });
        var fresh = await f.Db.Customers.AsNoTracking().SingleAsync(x=>x.Id==c.Id);
        var missing = patch with {ExpectedVersion=(fresh.UpdatedAtUtc.UtcTicks/10).ToString()};
        Assert.IsType<BadRequestObjectResult>((await Send(c.Id,missing)).Result);
        Assert.IsType<OkObjectResult>((await Send(c.Id,missing with { ClearFields=["address"] })).Result);
        Assert.Null((await f.Db.Customers.AsNoTracking().SingleAsync(x=>x.Id==c.Id)).Address);
    }

    private sealed class TestCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestFixture(
        AppDbContext db,
        TestCurrentUser currentUser)
        : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;
        public TestCurrentUser CurrentUser { get; } = currentUser;
        private Guid? ReceiptId { get; set; }
        private Guid? CustomerId { get; set; }

        public void MarkForCleanup(Guid receiptId, Guid customerId)
        {
            ReceiptId = receiptId;
            CustomerId = customerId;
        }

        public static async Task<TestFixture?> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("MTL_TEST_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString)) return null;

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            await using var discovery = new AppDbContext(options, new TestCurrentUser(Guid.Empty));
            var companyId = await discovery.Companies.Select(company => company.Id).FirstAsync();
            var currentUser = new TestCurrentUser(companyId);
            var db = new AppDbContext(options, currentUser);
            return new TestFixture(db, currentUser);
        }

        public async ValueTask DisposeAsync()
        {
            Db.ChangeTracker.Clear();
            if (ReceiptId.HasValue && CustomerId.HasValue)
            {
                var lineIds = await Db.TradeInReceiptLines.IgnoreQueryFilters()
                    .Where(line => line.TradeInReceiptId == ReceiptId.Value)
                    .Select(line => line.Id.ToString())
                    .ToListAsync();
                var entityIds = lineIds.Append(ReceiptId.Value.ToString()).Append(CustomerId.Value.ToString()).ToList();
                await Db.AuditLogs.Where(log => log.EntityId != null && entityIds.Contains(log.EntityId!)).ExecuteDeleteAsync();
                await Db.TradeInReceiptLines.IgnoreQueryFilters()
                    .Where(line => line.TradeInReceiptId == ReceiptId.Value)
                    .ExecuteDeleteAsync();
                await Db.TradeInReceipts.IgnoreQueryFilters()
                    .Where(receipt => receipt.Id == ReceiptId.Value)
                    .ExecuteDeleteAsync();
                await Db.Customers.IgnoreQueryFilters()
                    .Where(customer => customer.Id == CustomerId.Value)
                    .ExecuteDeleteAsync();
            }
            await Db.DisposeAsync();
        }
    }
}
