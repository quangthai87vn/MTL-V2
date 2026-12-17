using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Crm;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Domain.Identity;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class CustomerManagementTests
{
    [Fact]
    public async Task Create_Update_List_And_Delete_PersistExpectedCustomerData()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var controller = new CustomersController(scope.Db, scope.CurrentUser);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var phone = $"08{Random.Shared.Next(10_000_000, 99_999_999)}";

        var buyer = new Customer
        {
            CompanyId = scope.CurrentUser.CompanyId!.Value,
            Code = $"FILTER-{suffix}",
            FullName = $"Khách doanh thu {suffix}",
            TotalSpent = 1_000_000 // deliberately stale cache
        };
        scope.Db.Customers.Add(buyer);
        await scope.Db.SaveChangesAsync();
        scope.Db.SalesInvoices.Add(new SalesInvoice
        {
            CompanyId = buyer.CompanyId, CustomerId = buyer.Id, Number = $"HD-{suffix}",
            Status = InvoiceStatus.Paid, SalesOrderStatus = SalesOrderStatus.Delivered,
            TotalAmount = 8_000_000, DeliveredAtUtc = DateTimeOffset.UtcNow.AddDays(-1)
        });
        await scope.Db.SaveChangesAsync();

        var createAction = await controller.Create(new SaveCustomerRequest(
            $"Khách kiểm thử {suffix}",
            phone,
            $"{suffix}@example.test",
            "Mỹ Tho, Tiền Giang",
            null,
            null,
            null,
            "Tạo từ kiểm thử tự động"), CancellationToken.None);
        var createdResult = Assert.IsType<OkObjectResult>(createAction.Result);
        var created = Assert.IsType<CustomerDetailsItem>(createdResult.Value);

        Assert.Equal(phone, created.Phone);
        Assert.Equal("Mỹ Tho, Tiền Giang", created.Address);

        var listAction = await controller.GetAll(search: suffix, page: 1, pageSize: 25, cancellationToken: CancellationToken.None);
        var listResult = Assert.IsType<OkObjectResult>(listAction.Result);
        var list = Assert.IsType<PagedResult<CustomerListItem>>(listResult.Value);
        Assert.Equal(created.Id, list.Items.First().Id);
        var listedCustomer = Assert.Single(list.Items, customer => customer.Id == created.Id);
        Assert.Equal(created.Id, listedCustomer.Id);
        Assert.Equal("Mỹ Tho, Tiền Giang", listedCustomer.Address);
        Assert.Equal("Nhân viên kiểm thử", listedCustomer.UpdatedByName);
        Assert.Equal(0, listedCustomer.InvoiceCount);

        var revenueAction = await controller.GetAll(
            search: suffix,
            page: 1,
            pageSize: 25,
            sort: "revenue-desc",
            minRevenue: 5_000_000,
            cancellationToken: CancellationToken.None);
        var revenueResult = Assert.IsType<OkObjectResult>(revenueAction.Result);
        var revenueCustomers = Assert.IsType<PagedResult<CustomerListItem>>(revenueResult.Value);
        var highValueCustomer = Assert.Single(revenueCustomers.Items);
        Assert.Equal(8_000_000, highValueCustomer.TotalSpent);

        var updateAction = await controller.Update(created.Id, new SaveCustomerRequest(
            $"Khách đã sửa {suffix}",
            phone,
            $"{suffix}@example.test",
            "Cai Lậy, Tiền Giang",
            "082198012345",
            null,
            null,
            "Đã cập nhật"), CancellationToken.None);
        var updateResult = Assert.IsType<OkObjectResult>(updateAction.Result);
        var updated = Assert.IsType<CustomerDetailsItem>(updateResult.Value);
        Assert.Equal($"Khách đã sửa {suffix}", updated.FullName);
        Assert.Equal("Cai Lậy, Tiền Giang", updated.Address);

        scope.Db.ChangeTracker.Clear();
        var persistedAction = await controller.GetById(created.Id, CancellationToken.None);
        var persistedResult = Assert.IsType<OkObjectResult>(persistedAction.Result);
        var persisted = Assert.IsType<CustomerDetailsItem>(persistedResult.Value);
        Assert.Equal(updated.FullName, persisted.FullName);
        Assert.Equal(updated.Address, persisted.Address);

        var deleteResult = await controller.Delete(created.Id, CancellationToken.None);
        Assert.IsType<NoContentResult>(deleteResult);
        Assert.True(await scope.Db.Customers.IgnoreQueryFilters()
            .Where(customer => customer.Id == created.Id)
            .Select(customer => customer.IsDeleted)
            .SingleAsync());
        Assert.IsType<NotFoundResult>((await controller.GetById(created.Id, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task CustomerActivities_MatchFilters_ContactsAndHistory_WithoutCountingCancelledReceipts()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var db = scope.Db;
        var companyId = scope.CurrentUser.CompanyId!.Value;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var customers = Enumerable.Range(0, 4).Select(n => new Customer
        {
            CompanyId = companyId, FullName = $"Khách {suffix} {n}", Code = $"{suffix}-{n}", Phone = $"090000000{n}"
        }).ToArray();
        db.Customers.AddRange(customers);
        await db.SaveChangesAsync();
        db.SalesInvoices.AddRange(
            new SalesInvoice { CompanyId = companyId, CustomerId = customers[0].Id, Number = suffix+"S", Status = InvoiceStatus.Paid },
            new SalesInvoice { CompanyId = companyId, CustomerId = customers[1].Id, Number = suffix+"R", Type = SalesInvoiceType.Repair, Status = InvoiceStatus.Confirmed },
            new SalesInvoice { CompanyId = companyId, CustomerId = customers[3].Id, Number = suffix+"X", Status = InvoiceStatus.Cancelled });
        foreach (var n in new[] { 0, 2, 3 })
            db.TradeInReceipts.Add(new TradeInReceipt
            {
                CompanyId = companyId, CustomerId = customers[n].Id, Number = suffix+"T"+n, TotalAmount = 500000,
                Status = n == 3 ? TradeInReceiptStatus.Cancelled : TradeInReceiptStatus.Completed,
                Lines = [new TradeInReceiptLine { CompanyId = companyId, ProductName = "Laptop", Quantity = 1, LineTotal = 500000 }]
            });
        await db.SaveChangesAsync();
        var http = new DefaultHttpContext();
        var controller = new CustomersController(db, scope.CurrentUser) { ControllerContext = new ControllerContext { HttpContext = http } };
        async Task<IReadOnlyList<CustomerListItem>> List(string? filter = null)
        {
            var action = await controller.GetAll(suffix, purchaseStatus: filter);
            return Assert.IsType<PagedResult<CustomerListItem>>(Assert.IsType<OkObjectResult>(action.Result).Value).Items;
        }
        Assert.All(await List(), c => Assert.Null(c.TradeInCount));
        Assert.Empty(await List("trade-in"));
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", Permissions.TradeInsRead)]));
        var both = Assert.Single(await List("both"));
        Assert.Equal(1, both.SaleCount);
        Assert.Equal(1, both.TradeInCount);
        Assert.Equal(0, both.RepairCount);
        Assert.Equal(customers[1].Id, Assert.Single(await List("repair")).Id);
        Assert.Equal(customers[3].Id, Assert.Single(await List("none")).Id);
        Assert.Equal(2, (await List("trade-in")).Count);
        Assert.Single(await List("purchased"));
        var history = Assert.IsType<OkObjectResult>((await controller.GetTradeIns(customers[2].Id, default)).Result);
        var receipt = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<CustomerTradeIn>>(history.Value));
        Assert.Equal("Laptop", Assert.Single(receipt.Lines).ProductName);
        var contacts = Assert.IsType<OkObjectResult>((await controller.GetContacts(search: suffix, purchaseStatus: "both")).Result);
        Assert.Equal(both.FullName, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<CustomerContact>>(contacts.Value)).FullName);
        var settings = new SettingsController(db, scope.CurrentUser);
        Assert.IsType<BadRequestObjectResult>((await settings.UpdateGoogleContacts(new("wrong"), default)).Result);
        const string clientId = "123-test.apps.googleusercontent.com";
        Assert.IsType<OkObjectResult>((await settings.UpdateGoogleContacts(new(clientId), default)).Result);
        var options = Assert.IsType<OkObjectResult>((await controller.GetFilterOptions(default)).Result);
        Assert.Equal(clientId, Assert.IsType<CustomerFilterOptions>(options.Value).GoogleContactsClientId);
    }

    [Fact]
    public async Task Branding_OnlyReturnsTheCurrentCompanyLogo()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var company = await scope.Db.Companies.SingleAsync(c => c.Id == scope.CurrentUser.CompanyId);
        company.LogoDataUrl = "data:image/png;base64,dGVzdA==";
        await scope.Db.SaveChangesAsync();

        var settings = new SettingsController(scope.Db, scope.CurrentUser);
        var result = Assert.IsType<OkObjectResult>(await settings.GetBranding(default));
        var field = Assert.Single(System.Text.Json.JsonSerializer.SerializeToElement(result.Value).EnumerateObject());
        Assert.Equal("LogoDataUrl", field.Name);
        Assert.Equal(company.LogoDataUrl, field.Value.GetString());

        var other = new SettingsController(scope.Db, new TestCurrentUser(Guid.NewGuid(), Guid.NewGuid()));
        Assert.IsType<NotFoundResult>(await other.GetBranding(default));
    }

    private sealed class TestCurrentUser(Guid companyId, Guid userId) : ICurrentUser
    {
        public Guid? UserId { get; } = userId;
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "customer-test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestFixture(
        AppDbContext db,
        TestCurrentUser currentUser,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
        : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;
        public TestCurrentUser CurrentUser { get; } = currentUser;

        public static async Task<TestFixture?> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("MTL_TEST_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString)) return null;

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            await using var discovery = new AppDbContext(options, new TestCurrentUser(Guid.Empty, Guid.Empty));
            var companyId = await discovery.Companies.Select(company => company.Id).FirstAsync();
            var userId = Guid.NewGuid();
            var currentUser = new TestCurrentUser(companyId, userId);
            var db = new AppDbContext(options, currentUser);
            var transaction = await db.Database.BeginTransactionAsync();
            db.Users.Add(new ApplicationUser
            {
                Id = userId,
                CompanyId = companyId,
                FullName = "Nhân viên kiểm thử",
                UserName = $"customer-test-{userId:N}@localhost",
                NormalizedUserName = $"CUSTOMER-TEST-{userId:N}@LOCALHOST",
                Email = $"customer-test-{userId:N}@localhost",
                NormalizedEmail = $"CUSTOMER-TEST-{userId:N}@LOCALHOST",
                IsActive = true
            });
            await db.SaveChangesAsync();
            return new TestFixture(db, currentUser, transaction);
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await Db.DisposeAsync();
        }
    }
}
