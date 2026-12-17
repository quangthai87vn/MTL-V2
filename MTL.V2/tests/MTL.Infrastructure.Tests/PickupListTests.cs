using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    [PostgresFact]
    public async Task PickupList_ShowsOnlyEligibleDevices_AndKeepsPendingConfirmationSeparate()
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
        invoice.RepairStatus = RepairStatus.RepairCompleted;
        invoice.DeliveredAtUtc = null;
        db.Set<RepairOrder>().Add(new RepairOrder { SalesInvoiceId = invoice.Id, CompanyId = seed.CompanyId, DeviceModel = "A", Status = RepairStatus.RepairCompleted });
        await db.SaveChangesAsync();

        async Task<IReadOnlyList<SalesInvoiceListItem>> List(string quick, string view = "active")
        {
            var result = await controller.GetAll(null, null, null, null, null, null, null, null, null, quick: quick, recordView: view);
            return Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(result.Result).Value).Items;
        }
        Assert.Empty(await List("pickup"));
        Assert.Single(await List("working"));
        invoice.RepairStatus = RepairStatus.AwaitingPickup;
        db.Set<RepairOrder>().Add(new RepairOrder { SalesInvoiceId = invoice.Id, CompanyId = seed.CompanyId, DeviceModel = "B", Status = RepairStatus.AwaitingPickup });
        await db.SaveChangesAsync();

        var row = Assert.Single(await List("pickup", "all"));
        Assert.False(row.Archived);
        Assert.True(row.RepairWorkflowEnabled);
        Assert.Equal(1, row.RepairReadyCount);
        Assert.Equal(1, row.RepairPendingCount);
        Assert.Equal(RepairStatus.AwaitingPickup, row.Machines.Single(m => m.Model == "B").Status);
        Assert.Null(invoice.DeliveredAtUtc);
    }
}
