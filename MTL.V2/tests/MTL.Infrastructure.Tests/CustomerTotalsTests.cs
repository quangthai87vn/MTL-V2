using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    [PostgresFact]
    public async Task CustomerTotals_SeparateOpenDocumentsAndTradeIns_RespectVisibilityAndHistoryPages()
    {
        var seed = await ResetDatabaseAsync(); // includes a delivered 1,000,000 sale
        await using var db = CreateContext(seed);
        var staff = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var http = new DefaultHttpContext { User = PermissionPrincipal(Permissions.CustomersRead) };
        var api = new CustomersController(db, staff) { ControllerContext = new ControllerContext { HttpContext = http } };
        var customer = await db.Customers.SingleAsync();
        customer.TotalSpent = 99_000_000m;
        db.Customers.Add(new Customer { CompanyId = seed.CompanyId, Code = "KH-TWIN", FullName = customer.FullName });
        SalesInvoice Repair(string code, decimal value, RepairStatus status) => new()
        {
            CompanyId = seed.CompanyId, CustomerId = seed.CustomerId, Number = code, Type = SalesInvoiceType.Repair,
            InvoiceDateUtc = EffectiveAtUtc, Status = InvoiceStatus.Confirmed, TotalAmount = value, RepairStatus = status
        };
        var pending = Repair("SC-OPEN", 950_000m, RepairStatus.AwaitingPickup);
        pending.PaidAmount = 100_000m;
        pending.Repairs = [
            new RepairOrder { CompanyId = seed.CompanyId, DeviceModel = "A", Status = RepairStatus.Delivered },
            new RepairOrder { CompanyId = seed.CompanyId, DeviceModel = "B", Status = RepairStatus.AwaitingPickup }
        ];
        var stopped = Repair("SC-FEE", 800_000m, RepairStatus.Returned);
        db.SalesInvoices.AddRange(pending, stopped, Repair("SC-CANCEL", 900_000m, RepairStatus.Cancelled));
        db.CreditNotes.Add(new CreditNote
        {
            CompanyId = seed.CompanyId, SalesInvoice = stopped, Number = "CN-FEE",
            Amount = 750_000m, Reason = "Inspection fee only"
        });
        foreach (var state in new[] { InvoiceStatus.Refunded, InvoiceStatus.Cancelled, InvoiceStatus.Draft })
            db.SalesInvoices.Add(new SalesInvoice { CompanyId = seed.CompanyId, CustomerId = seed.CustomerId,
                Number = $"HD-{state}", TotalAmount = 10_000_000m, Status = state });
        db.SalesInvoices.Add(new SalesInvoice { CompanyId = seed.CompanyId, CustomerId = seed.CustomerId,
            Number = "HD-RETURN", TotalAmount = 700_000m, Status = InvoiceStatus.Paid, SalesOrderStatus = SalesOrderStatus.Returned });
        db.SalesInvoices.Add(new SalesInvoice { CompanyId = seed.CompanyId, CustomerId = seed.CustomerId,
            Number = "HD-PENDING", TotalAmount = 2_000_000m, Status = InvoiceStatus.Paid, SalesOrderStatus = SalesOrderStatus.AwaitingDelivery });
        for (var i = 0; i < 31; i++)
            db.SalesInvoices.Add(Repair($"SC-{i}", 10_000m, RepairStatus.Delivered));
        foreach (var state in new[] { TradeInReceiptStatus.Completed, TradeInReceiptStatus.InProgress, TradeInReceiptStatus.Cancelled })
            db.TradeInReceipts.Add(new TradeInReceipt { CompanyId = seed.CompanyId, CustomerId = seed.CustomerId,
                Number = $"TH-{state}", TotalAmount = 2_500_000m, Status = state });
        await db.SaveChangesAsync();

        async Task<IReadOnlyList<CustomerListItem>> Rows(string? filter = null)
        {
            var result = await api.GetAll(null, sort: "revenue-desc", purchaseStatus: filter);
            return Assert.IsType<PagedResult<CustomerListItem>>(Assert.IsType<OkObjectResult>(result.Result).Value).Items;
        }
        var restricted = await Rows();
        Assert.Equal(2, restricted.Count);
        Assert.Equal(seed.CustomerId, restricted[0].Id);
        Assert.Null(restricted[0].TradeInCount);
        Assert.Null(restricted[0].TradeIns);
        Assert.Equal(0m, restricted[1].TotalSpent);
        Assert.Null(restricted[1].LastPurchaseAtUtc);
        Assert.Empty(await Rows("both"));
        http.User = PermissionPrincipal(Permissions.CustomersRead, Permissions.TradeInsRead);
        var buyer = Assert.Single(await Rows("both"));
        Assert.Equal(2, buyer.TradeInCount);
        Assert.Equal(2, buyer.SaleCount);
        Assert.Equal(33, buyer.RepairCount);
        Assert.Equal(new CustomerValues(1_000_000m, 1, 2_000_000m), buyer.Sales);
        Assert.Equal(new CustomerValues(360_000m, 1, 950_000m), buyer.Repairs);
        Assert.Equal(new CustomerValues(2_500_000m, 1, 2_500_000m), buyer.TradeIns);
        Assert.Equal(1_360_000m, buyer.TotalSpent);
        var history = await api.GetHistory(seed.CustomerId, default, 30, SalesInvoiceType.Repair);
        var details = Assert.IsType<CustomerLookupResult>(Assert.IsType<OkObjectResult>(history.Result).Value);
        Assert.Equal(3, details.Invoices.Count);
        Assert.Equal(buyer.Repairs, details.Repairs);
        Assert.Equal(buyer.TotalSpent, details.TotalSpent);
        Assert.Equal(99_000_000m, (await db.Customers.AsNoTracking().SingleAsync(x => x.Id == seed.CustomerId)).TotalSpent);
    }
}
