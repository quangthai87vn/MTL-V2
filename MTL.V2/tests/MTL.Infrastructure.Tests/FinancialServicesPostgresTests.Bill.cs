using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Api.Voice;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    [Fact]
    public void PhoneOcr_candidates_require_complete_numbers_and_keep_leading_zero()
    {
        Assert.Equal(new[] {"0900001029","0360001022"},
            PhoneOcrController.Candidates(["+84 900.001.029", "0900001029", "036-000-1022", "400k",
                "HP450G5", "900001029", "S/N 0900001029", "090000102", "090O001029", "09000010299", null]));
    }

    [PostgresFact]
    public async Task Bill_deferred_sale_links_once_without_reposting_stock_or_money()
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
        var customers = await db.Customers.CountAsync();
        var request = NewSaleRequest(seed, product.Id, SalesOrderStatus.Delivered, SalesSettlementMode.FullPayment,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, product.SalePrice, EffectiveAtUtc, null, null)]) with {
            CustomerId = null, CustomerPhone = "", CustomerName = "", DeferContact = true, SaleWizard = true };
        controller.Request.Headers["Idempotency-Key"] = "bill-sale";
        Assert.IsType<BadRequestObjectResult>((await controller.Create(request with { DeferContact = false }, default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.Create(request with { CustomerId = seed.CustomerId }, default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.Create(request with { IsInstallment = true }, default)).Result);
        var sale = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, default)).Result).Value);
        Assert.Null(sale.CustomerId);
        Assert.Equal(customers, await db.Customers.CountAsync());
        Assert.Equal("Khách lẻ", sale.CustomerName);
        Assert.IsType<OkObjectResult>((await controller.Create(request, default)).Result);
        var contact = new SalesController.AddContact(sale.ConcurrencyToken,"+84 900 000 000",seed.CustomerId,null,false);
        var linked = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.AttachContact(sale.Id,contact,default)).Result).Value);
        Assert.Equal(sale.Number, linked.Number);
        Assert.Equal(seed.CustomerId, linked.CustomerId);
        Assert.Equal(sale.PaidAmount, linked.PaidAmount);
        Assert.Equal(0, linked.OutstandingAmount);
        Assert.IsType<ConflictObjectResult>((await controller.AttachContact(sale.Id,contact,default)).Result);
        Assert.Equal(4, (await db.Products.AsNoTracking().SingleAsync(x=>x.Id==product.Id)).StockQuantity);
        Assert.Equal(1_000_000, await db.FinancialLedgerEntries.SumAsync(x=>x.SignedAmount));
        Assert.Single(await db.RevenueEvents.Where(x=>x.SalesInvoiceId==sale.Id).ToListAsync());
    }

    [PostgresFact]
    public async Task Bill_unpriced_intake_partial_handover_and_filter()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var controller = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), CreateCoreGateway(db, seed, services.Payment), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
        };
        void Next()
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"] = "intake-" + Guid.NewGuid();
        }
        async Task<int> Missing() => Assert.IsType<Dictionary<string, int>>(
            Assert.IsType<OkObjectResult>(await controller.QuickCounts(default)).Value)["missing-phone"];
        var before = await Missing();
        Next();
        var first = new CreateRepairOrderRequest("Laptop", "ONE", "Sạc", "Lỗi nguồn", "Báo giá", null, 0, null, null)
            { Id = Guid.NewGuid() };
        var second = first with { Id = Guid.NewGuid(), SerialNumber = "TWO" };
        var request = new CreateSalesInvoiceRequest(SalesInvoiceType.Repair, "Áo xanh", "", null, null,
            null, EffectiveAtUtc, [], null, null, 0, null, [], false, null, null, null, null, null)
            { DeferContact = true, SettlementMode = SalesSettlementMode.PayLater, Repairs = [first, second] };
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request, default)).Result).Value);
        Assert.Equal(0, created.TotalAmount);
        Assert.Equal(before + 1, await Missing());
        Next();
        Assert.IsType<OkObjectResult>((await controller.StartRepair(created.Id,
            new RepairWorkflowRequest([first.Id!.Value],null,null,null),default)).Result);
        Next();
        var ready = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>((await controller.CompleteRepair(
            created.Id, new RepairWorkflowRequest([first.Id!.Value],null,null,null),default)).Result).Value);
        Next();
        var deliver = new DeliverRepairRequest(null, [], null, null, null, [first.Id.Value], ready.ConcurrencyToken)
            { RecipientVerified = true };
        var one = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.DeliverRepair(created.Id,deliver,default)).Result).Value);
        Assert.Equal(RepairStatus.Delivered, one.Repairs.Single(x=>x.Id==first.Id).Status);
        Assert.Equal(RepairStatus.Received, one.Repairs.Single(x=>x.Id==second.Id).Status);
        Next();
        var contact = new SalesController.AddContact(ready.ConcurrencyToken, "0900000000", seed.CustomerId, null, false);
        Assert.IsType<ConflictObjectResult>((await controller.AttachContact(created.Id,contact,default)).Result);
        Next();
        async Task<IActionResult?> LinkOnTerminal()
        {
            await using var terminal = CreateContext(seed);
            var api = CreateServices(terminal, seed);
            var sales = new SalesController(terminal, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
                new TestLegacyFinancialWriteGuard(), CreateCoreGateway(terminal, seed, api.Payment), api.Revenue)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdministratorPrincipal() } }
            };
            return (await sales.AttachContact(created.Id, contact with { Token=one.ConcurrencyToken },default)).Result;
        }
        var results = await Task.WhenAll(LinkOnTerminal(), LinkOnTerminal());
        Assert.Single(results.OfType<OkObjectResult>());
        Assert.Single(results.OfType<ConflictObjectResult>());
        Assert.Equal(before, await Missing());
        Assert.Empty(await db.FinancialLedgerEntries.ToListAsync());
        Assert.Empty(await db.StockMovements.Where(x=>x.ReferenceId==created.Id).ToListAsync());
    }

    [PostgresFact]
    public Task Bill_deferred_repair_attach_and_deliver() => BillRepair(true);
    [PostgresFact]
    public Task Bill_deferred_repair_verified_exception() => BillRepair(false);

    private async Task BillRepair(bool link)
    {
        const decimal deposit = 150_000;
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
        controller.Request.Headers["Idempotency-Key"] = "intake-" + Guid.NewGuid();
        var createRequest = new CreateSalesInvoiceRequest(SalesInvoiceType.Repair, "", "", null, null,
            null, EffectiveAtUtc, [], null, null, 0, null, [], false, null, null, null, null, "Tiếp nhận sửa chữa")
        {
            DeferContact = true, SettlementMode = SalesSettlementMode.Deposit,
            Payments = [new CreateSalesPaymentRequest(PaymentMethod.Cash, null, deposit, EffectiveAtUtc, null, "Cọc khi nhận máy")],
            Repairs = [new CreateRepairOrderRequest("Laptop P1 repair", "SERIAL-P1", "Sạc", "Không lên nguồn",
                "Kiểm tra và báo giá", null, 600_000m, EffectiveAtUtc.AddDays(3), null)
                {
                    Id = Guid.NewGuid(),
                    Services = [new CreateRepairServiceRequest(serviceType.Id, 600_000m, "Sửa nguồn", "3 tháng")]
                }]
        };

        var customerCount = await db.Customers.CountAsync();
        var created = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(createRequest, default)).Result).Value);
        Assert.Null(created.CustomerId);
        Assert.Equal(createRequest.Repairs[0].Id, created.Repairs[0].Id);
        Assert.IsType<OkObjectResult>((await controller.IntakeResult(default)).Result);
        Assert.Equal(customerCount, await db.Customers.CountAsync());
        Assert.Equal(450_000, created.OutstandingAmount);
        Assert.Equal(deposit, await db.FinancialLedgerEntries.SumAsync(x=>x.SignedAmount));
        if (link)
        {
            var contact = new SalesController.AddContact(created.ConcurrencyToken,"0900001111",null,"Khách thử",true);
            Assert.IsType<ForbidResult>((await controller.AttachContact(created.Id,contact,default)).Result);
            controller.HttpContext.User = PermissionPrincipal(Permissions.CustomersManage,Permissions.SalesManage);
            Assert.IsType<ConflictObjectResult>((await controller.AttachContact(created.Id,contact with { Phone="0900000000" },default)).Result);
            var linked = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
                (await controller.AttachContact(created.Id,contact,default)).Result).Value);
            Assert.Equal(created.Number, linked.Number);
            Assert.Equal(created.Repairs[0].Id, linked.Repairs[0].Id);
            Assert.Equal(deposit, linked.PaidAmount);
            controller.HttpContext.User = AdministratorPrincipal();
        }
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-diagnose";
        await controller.DiagnoseRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(1), "Hỏng khối nguồn", "Đã kiểm tra"), CancellationToken.None);
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-quote";
        await controller.QuoteRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(2), "Sửa khối nguồn", "Đã gửi báo giá"), CancellationToken.None);
        controller.Request.Headers["Idempotency-Key"] = "p12-repair-approve";
        await controller.ApproveRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddHours(3), null, "Khách đồng ý"), CancellationToken.None);

        controller.Request.Headers["Idempotency-Key"] = "p12-repair-complete";
        var completedAction = await controller.CompleteRepair(created.Id, new RepairWorkflowRequest(null, EffectiveAtUtc.AddDays(1), null, "Sửa xong"), CancellationToken.None);
        var completed = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(completedAction.Result).Value);

        Assert.Equal(RepairStatus.AwaitingPickup, completed.RepairStatus);
        var pay = new DeliverRepairRequest(EffectiveAtUtc.AddDays(2),
            [new CreateSalesPaymentRequest(PaymentMethod.Cash,null,450_000,EffectiveAtUtc.AddDays(2),null,null)],
            null,null,null,[created.Repairs[0].Id],completed.ConcurrencyToken);
        if (!link)
        {
            controller.Request.Headers["Idempotency-Key"] = "bill-unverified";
            Assert.IsType<BadRequestObjectResult>((await controller.DeliverRepair(created.Id,pay,default)).Result);
            pay = pay with { RecipientVerified = true };
        }
        controller.Request.Headers["Idempotency-Key"] = "bill-pickup";
        var delivered = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<OkObjectResult>(
            (await controller.DeliverRepair(created.Id,pay,default)).Result).Value);
        Assert.Equal(created.Number, delivered.Number);
        Assert.Equal(0, delivered.OutstandingAmount);
        Assert.IsType<OkObjectResult>((await controller.DeliverRepair(created.Id,pay,default)).Result);
        controller.Request.Headers["Idempotency-Key"] = "bill-other-terminal";
        Assert.IsType<ConflictObjectResult>((await controller.DeliverRepair(created.Id,pay,default)).Result);
        Assert.Equal(600_000,await db.FinancialLedgerEntries.SumAsync(x=>x.SignedAmount));
        Assert.Equal(!link, await db.AuditLogs.AnyAsync(x=>x.Action=="PickupWithoutPhone" && x.EntityId==created.Id.ToString()));
    }
}
