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
    [Fact]
    public async Task Update_ReplacesLinesAndUpdatesCustomerWithoutRelationshipFailure()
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

        var ok = Assert.IsType<OkObjectResult>(action.Result);
        var updated = Assert.IsType<TradeInDetails>(ok.Value);
        Assert.Equal("Địa chỉ đã chỉnh sửa", updated.Customer.Address);
        Assert.Collection(updated.Lines, line => Assert.Equal("Tên hàng đã chỉnh sửa", line.ProductName));

        scope.Db.ChangeTracker.Clear();
        var persisted = await scope.Db.TradeInReceipts.AsNoTracking()
            .Include(item => item.Customer)
            .Include(item => item.Lines)
            .SingleAsync(item => item.Id == receipt.Id);
        Assert.Equal("Địa chỉ đã chỉnh sửa", persisted.Customer.Address);
        Assert.Collection(persisted.Lines, line => Assert.Equal("Tên hàng đã chỉnh sửa", line.ProductName));

        var allLines = await scope.Db.TradeInReceiptLines.IgnoreQueryFilters()
            .Where(line => line.TradeInReceiptId == receipt.Id)
            .ToListAsync();
        Assert.Equal(2, allLines.Count);
        Assert.Single(allLines, line => line.IsDeleted);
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
