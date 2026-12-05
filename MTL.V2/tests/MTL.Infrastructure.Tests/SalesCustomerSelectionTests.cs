using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Crm;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class SalesCustomerSelectionTests
{
    [Fact]
    public async Task Create_WithDuplicatePhone_UsesExplicitlySelectedCustomer()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var phone = $"09{Random.Shared.Next(10_000_000, 99_999_999)}";
        var selectedCustomer = new Customer
        {
            CompanyId = scope.CurrentUser.CompanyId!.Value,
            Code = $"S{suffix}",
            FullName = "Khách hàng được chọn",
            Phone = phone,
            TotalSpent = 1_000_000
        };
        var duplicateCustomer = new Customer
        {
            CompanyId = scope.CurrentUser.CompanyId.Value,
            Code = $"D{suffix}",
            FullName = "Hồ sơ trùng số điện thoại",
            Phone = phone
        };
        scope.Db.Customers.AddRange(selectedCustomer, duplicateCustomer);
        await scope.Db.SaveChangesAsync();
        scope.MarkCustomersForCleanup(selectedCustomer.Id, duplicateCustomer.Id);

        var customersController = new CustomersController(scope.Db, scope.CurrentUser);
        var ambiguousLookup = await customersController.LookupByPhone(phone, null, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(ambiguousLookup.Result);

        var selectedLookup = await customersController.LookupByPhone(phone, selectedCustomer.Id, CancellationToken.None);
        var lookupOk = Assert.IsType<OkObjectResult>(selectedLookup.Result);
        Assert.Equal(selectedCustomer.Id, Assert.IsType<CustomerLookupResult>(lookupOk.Value).Id);

        var salesController = new SalesController(
            scope.Db,
            scope.CurrentUser,
            new TestLegacyFinancialWriteGuard(),
            new TestFinancialDocumentPaymentGateway());
        var request = new CreateSalesInvoiceRequest(
            SalesInvoiceType.Sale,
            selectedCustomer.FullName,
            phone,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            [new CreateSalesInvoiceLineRequest(null, "Dịch vụ kiểm thử", 1, "Dịch vụ", 100_000, 0, null)],
            null,
            null,
            0,
            null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, 100_000, DateTimeOffset.UtcNow, null, null)],
            false,
            null,
            null,
            null,
            null,
            null)
        {
            CustomerId = selectedCustomer.Id
        };

        var action = await salesController.Create(request, CancellationToken.None);
        var created = Assert.IsType<CreatedAtActionResult>(action.Result);
        var invoice = Assert.IsType<SalesInvoiceDetails>(created.Value);
        scope.MarkInvoiceForCleanup(invoice.Id);

        Assert.Equal(selectedCustomer.Id, invoice.CustomerId);
        Assert.Equal(selectedCustomer.FullName, invoice.CustomerName);
        Assert.Equal(RepairStatus.Returned, invoice.RepairStatus);
        Assert.Equal(selectedCustomer.Id, await scope.Db.SalesInvoices
            .Where(item => item.Id == invoice.Id)
            .Select(item => item.CustomerId)
            .SingleAsync());
    }

    private sealed class TestCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestFixture(AppDbContext db, TestCurrentUser currentUser) : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;
        public TestCurrentUser CurrentUser { get; } = currentUser;
        private Guid? InvoiceId { get; set; }
        private IReadOnlyList<Guid> CustomerIds { get; set; } = [];

        public void MarkCustomersForCleanup(params Guid[] customerIds) => CustomerIds = customerIds;
        public void MarkInvoiceForCleanup(Guid invoiceId) => InvoiceId = invoiceId;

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
            return new TestFixture(new AppDbContext(options, currentUser), currentUser);
        }

        public async ValueTask DisposeAsync()
        {
            Db.ChangeTracker.Clear();
            if (InvoiceId.HasValue)
            {
                await Db.SalesPayments.IgnoreQueryFilters()
                    .Where(payment => payment.SalesInvoiceId == InvoiceId.Value)
                    .ExecuteDeleteAsync();
                await Db.SalesInvoiceLines.IgnoreQueryFilters()
                    .Where(line => line.SalesInvoiceId == InvoiceId.Value)
                    .ExecuteDeleteAsync();
                await Db.SalesInvoices.IgnoreQueryFilters()
                    .Where(invoice => invoice.Id == InvoiceId.Value)
                    .ExecuteDeleteAsync();
            }
            if (CustomerIds.Count > 0)
            {
                await Db.Customers.IgnoreQueryFilters()
                    .Where(customer => CustomerIds.Contains(customer.Id))
                    .ExecuteDeleteAsync();
            }
            await Db.DisposeAsync();
        }
    }
}
