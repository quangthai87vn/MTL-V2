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
    public async Task RepairHistory_SeparatesDevicesAndCustomersAndIncludesLegacyWork()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        await using var transaction = await scope.Db.Database.BeginTransactionAsync();
        var company = scope.CurrentUser.CompanyId!.Value;
        var key = Guid.NewGuid().ToString("N")[..8];
        var customer = new Customer { CompanyId = company, Code = $"A{key}", FullName = "Khách A", Phone = "0900000000" };
        var other = new Customer { CompanyId = company, Code = $"B{key}", FullName = "Khách B", Phone = customer.Phone };
        scope.Db.Customers.AddRange(customer, other);
        var service = new ServiceType { CompanyId = company, Code = key, Name = "Vệ sinh" };
        scope.Db.ServiceTypes.Add(service);
        await scope.Db.SaveChangesAsync();

        SalesInvoice Repair(int day, string model)
        {
            var invoice = new SalesInvoice
            {
                CompanyId = company, Number = $"SC{key}-{day}", CustomerId = customer.Id, CustomerName = customer.FullName,
                Type = SalesInvoiceType.Repair, Status = InvoiceStatus.Paid, RepairStatus = RepairStatus.Delivered,
                InvoiceDateUtc = new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero),
                Repairs = [new RepairOrder { CompanyId = company, DeviceModel = model, Status = RepairStatus.Delivered }]
            };
            invoice.Repairs.Single().ReceivedAtUtc = invoice.InvoiceDateUtc.AddHours(2);
            scope.Db.SalesInvoices.Add(invoice);
            return invoice;
        }
        var legacy = Repair(1, "DELL 5467");
        legacy.LegacySource = "APP.MTL";
        legacy.Notes = "Thay bàn phím";
        var multi = Repair(2, "Dell 5467");
        multi.Notes = "Nội dung chung của hai máy";
        multi.Repairs.Single().ServiceTypes.Add(new RepairOrderServiceType
            { CompanyId = company, ServiceTypeId = service.Id, Notes = "Thay keo tản nhiệt" });
        multi.Repairs.Add(new RepairOrder { CompanyId = company, DeviceModel = "HP", Status = RepairStatus.Returned,
            CustomerRequest = "Kiểm tra quạt", ReceivedAtUtc = multi.InvoiceDateUtc.AddDays(1) });
        Repair(3, "Khác hồ sơ").CustomerId = other.Id;
        Repair(4, "Đã hủy").Status = InvoiceStatus.Cancelled;
        Repair(5, "Máy bị hủy").Repairs.Single().Status = RepairStatus.Cancelled;
        var current = Repair(6, "Phiếu đang nhập");
        Repair(7, "Thiết bị sửa chữa");
        await scope.Db.SaveChangesAsync();
        await scope.Db.RepairOrders.Where(r => r.SalesInvoiceId == legacy.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ReceivedAtUtc, r => r.CreatedAtUtc));
        scope.Db.ChangeTracker.Clear();

        var controller = new CustomersController(scope.Db, scope.CurrentUser);
        var result = await controller.GetRepairHistory(customer.Id, CancellationToken.None, current.Id);
        var visits = Assert.IsAssignableFrom<IReadOnlyList<CustomerRepairVisit>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(3, visits.Count);
        Assert.Equal("Thay bàn phím", visits[^1].InvoiceNotes);
        Assert.Equal(legacy.Id, visits[^1].InvoiceId);
        Assert.Equal(legacy.InvoiceDateUtc, visits[^1].ReceivedAtUtc);
        Assert.Equal("HP", visits[0].DeviceModel);
        Assert.Equal(multi.Id, visits[0].InvoiceId);
        Assert.Equal(multi.InvoiceDateUtc.AddDays(1), visits[0].ReceivedAtUtc);
        var dell = Assert.Single(visits, visit => visit.DeviceModel == "Dell 5467");
        Assert.Equal(new CustomerRepairService("Vệ sinh", "Thay keo tản nhiệt"), Assert.Single(dell.Services));
        var hp = Assert.Single(visits, visit => visit.DeviceModel == "HP");
        Assert.Empty(hp.Services);
        Assert.Null(hp.InvoiceNotes);
        Assert.Equal("Kiểm tra quạt", hp.CustomerRequest);
        var nextVisit = await controller.GetRepairHistory(customer.Id, CancellationToken.None);
        var updated = Assert.IsAssignableFrom<IReadOnlyList<CustomerRepairVisit>>(Assert.IsType<OkObjectResult>(nextVisit.Result).Value);
        Assert.Equal(4, updated.Count);
        Assert.Equal("Phiếu đang nhập", updated[0].DeviceModel);
        Assert.IsType<NotFoundResult>((await controller.GetRepairHistory(Guid.NewGuid(), CancellationToken.None)).Result);
    }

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
        Assert.Null(invoice.RepairStatus);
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
