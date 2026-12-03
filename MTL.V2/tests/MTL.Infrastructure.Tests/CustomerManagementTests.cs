using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Crm;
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

        scope.Db.Customers.Add(new Customer
        {
            CompanyId = scope.CurrentUser.CompanyId!.Value,
            Code = $"FILTER-{suffix}",
            FullName = $"Khách doanh thu {suffix}",
            TotalSpent = 8_000_000,
            LastPurchaseAtUtc = DateTimeOffset.UtcNow.AddDays(-1)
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
