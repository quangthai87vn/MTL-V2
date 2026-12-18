using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Catalog;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    private static void GrantPerformance(ReportsController api)
    {
        foreach (var grant in new[] { Permissions.CustomersRead, Permissions.TradeInsManage, Permissions.SalesManage })
            ((ClaimsIdentity)api.User.Identity!).AddClaim(new Claim("permission", grant));
    }

    private static object MetricValue(ReportsController.Panel panel, string name) =>
        panel.Metrics.Single(m => m.Label == name).Value;

    [PostgresFact]
    public async Task PerformanceReport_UnitProof_And_Disbursement_Are_Independent()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var co = seed.CompanyId;
        var api = ReportApi(db,seed);
        var day = DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var trade = new TradeInReceipt { CompanyId=co,CustomerId=seed.CustomerId,Number="TH-1",ReceivedAtUtc=EffectiveAtUtc,
            TotalAmount=600000,Status=TradeInReceiptStatus.Completed };
        var line = new TradeInReceiptLine { CompanyId=co,TradeInReceipt=trade,ProductName="Máy mẫu",Quantity=1,UnitPrice=600000,LineTotal=600000 };
        db.TradeInReceiptLines.Add(line);
        var sold = new SalesInvoiceLine { CompanyId=co,SalesInvoiceId=seed.InvoiceId,ProductId=Guid.NewGuid(),
            Quantity=1,LineTotal=1100000,ProductName="Máy mẫu",SerialNumbersJson="""["SN-A"]""" };
        db.SalesInvoiceLines.Add(sold);
        db.ProductSerials.AddRange(new ProductSerial { CompanyId=co,ProductId=sold.ProductId.Value,
            SerialNumber="SN-A",SalesInvoiceLineId=sold.Id,Status=ProductSerialStatus.Sold,SoldAtUtc=EffectiveAtUtc.AddDays(2) },
            new ProductSerial { CompanyId=co,ProductId=sold.ProductId.Value,SerialNumber="SN-B" });
        (await db.SalesInvoices.SingleAsync()).DeliveredAtUtc=EffectiveAtUtc.AddDays(2);
        await db.SaveChangesAsync();
        await using (var tx=await db.Database.BeginTransactionAsync())
        {
            var gateway=CreateCoreGateway(db,seed,CreateServices(db,seed).Payment);
            await gateway.PostTradeInAsync(new(trade.Id,seed.CustomerId,trade.Number,
                [new(FinancialPaymentMethod.Cash,seed.CashAccountId,600000,EffectiveAtUtc.AddDays(1))],"p2-out","p2-out"));
            await tx.CommitAsync();
        }
        var panel=(await api.GetPanel("trade",day,day,default)).Value!;
        Assert.Equal(1m,MetricValue(panel,"Chưa liên kết"));
        Assert.Equal(600000m,MetricValue(panel,"Còn phải trả"));
        var next=(await api.GetPanel("trade",day.AddDays(1),day.AddDays(1),default)).Value!;
        Assert.Equal(600000m,MetricValue(next,"Thực chi thu hàng"));
        Assert.Equal(0m,MetricValue(next,"Phải trả mọi kỳ"));
        var input = new ReportsController.UnitInput("SN-A",null,null);
        Assert.IsType<ForbidResult>(await api.SetUnit(line.Id,input,default));
        GrantPerformance(api);
        Assert.IsType<BadRequestObjectResult>(await api.SetUnit(line.Id,input with {Cost=-1},default));
        Assert.IsType<NoContentResult>(await api.SetUnit(line.Id,input,default));
        Assert.IsType<ConflictObjectResult>(await api.SetUnit(line.Id,input,default));
        Assert.IsType<ConflictObjectResult>(await api.SetUnit(line.Id,input with {Serial="SN-B"},default));
        Assert.Equal("—",MetricValue((await api.GetPanel("trade",day,day,default)).Value!,"Lãi gộp máy thu"));
        var link = await db.TradeInUnitLinks.SingleAsync();
        Assert.IsType<NoContentResult>(await api.SetUnit(line.Id,input with {Revision=link.Revision,Cost=50000},default));
        panel=(await api.GetPanel("trade",day,day,default)).Value!;
        Assert.Equal(350000m,MetricValue(panel,"Lãi gộp máy thu"));
        Assert.Equal(2,panel.Sheets.Single(s=>s.Title=="Vòng đời máy thu").Rows.Single()[9]);
        Assert.IsType<NoContentResult>(await api.SetUnit(line.Id,input with {Revision=link.Revision,Remove=true},default));
        Assert.False(await db.TradeInUnitLinks.AnyAsync());
        Assert.False(await db.StockMovements.AnyAsync());
        Assert.Single(await db.Set<Payment>().ToListAsync());
    }

    [PostgresFact]
    public async Task PerformanceReport_Partial_Cost_And_Age_Exclude_Unknown_Units()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var p=new Product { CompanyId=seed.CompanyId,Name="Máy",Sku="P2",StockQuantity=2,CostPrice=999999 };
        db.Products.Add(p);
        var line=new SalesInvoiceLine { CompanyId=p.CompanyId,SalesInvoiceId=seed.InvoiceId,ProductId=p.Id,
            ProductName=p.Name,Sku=p.Sku,Quantity=2,LineTotal=1200000,SerialNumbersJson="""["B","A"]""" };
        db.SalesInvoiceLines.Add(line);
        foreach(var key in new[]{"A","B","C","D"})
        {
            var sold=key is "A" or "B";
            db.ProductSerials.Add(new ProductSerial { CompanyId=p.CompanyId,ProductId=p.Id,SerialNumber=key,
                Status=sold?ProductSerialStatus.Sold:ProductSerialStatus.Reserved,SalesInvoiceLineId=sold?line.Id:null,
                PurchasedAtUtc=DateTimeOffset.UtcNow.AddDays(-90),CostPrice=key is "A" or "C"?400000:0 });
        }
        await db.SaveChangesAsync();
        var sales=(await api.GetPanel("sales",day,day,default)).Value!;
        Assert.Equal(100000m,MetricValue(sales,"Lãi gộp phần đủ giá vốn"));
        Assert.Equal(500000m,MetricValue(sales,"Doanh thu bị loại"));
        Assert.Equal(0m,MetricValue(sales,"Hóa đơn đủ giá vốn"));
        var stock=(await api.GetPanel("inventory",day,day,default)).Value!;
        Assert.Equal(400000m,MetricValue(stock,"Vốn tồn từ 90 ngày"));
        Assert.Equal(400000m,MetricValue(stock,"Giá trị tồn đã xác định"));
        Assert.Equal(1m,MetricValue(stock,"Tồn chưa xác định vốn"));
        api.HttpContext.User=PermissionPrincipal(Permissions.ReportsRead);
        foreach(var key in new[]{"sales","inventory","staff","customers"})
        {
            var json=JsonSerializer.Serialize((await api.GetPanel(key,day,day,default,1)).Value);
            Assert.DoesNotContain("400000",json);
            Assert.DoesNotContain("100000,",json);
        }
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [PostgresFact]
    public async Task PerformanceReport_Proposal_Three_Invoices_And_Broken_Serial()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var first=await db.SalesInvoices.SingleAsync();
        first.TotalAmount=7000000;
        foreach (var (number,amount,cost) in new[] {("A",7000000m,5500000m),("B",10280000m,8200000m),("C",2350000m,0m)})
        {
            var invoice=number=="A" ? first : new SalesInvoice { CompanyId=seed.CompanyId,Number=number,
                SalesOrderStatus=SalesOrderStatus.Delivered,Status=InvoiceStatus.Paid,DeliveredAtUtc=EffectiveAtUtc,TotalAmount=amount };
            var line=new SalesInvoiceLine { CompanyId=seed.CompanyId,SalesInvoice=invoice,ProductId=Guid.NewGuid(),
                Quantity=1,LineTotal=amount,ProductName=number,Sku=number };
            db.SalesInvoiceLines.Add(line);
            db.ProductSerials.Add(new ProductSerial { CompanyId=seed.CompanyId,ProductId=line.ProductId.Value,
                SerialNumber=number,SalesInvoiceLineId=line.Id,Status=ProductSerialStatus.Sold,CostPrice=cost });
        }
        db.ProductSerials.Add(new ProductSerial {CompanyId=seed.CompanyId,ProductId=Guid.NewGuid(),SerialNumber="LOST",Status=ProductSerialStatus.Sold});
        await db.SaveChangesAsync();
        var sales=(await api.GetPanel("sales",day,day,default)).Value!;
        Assert.Equal(3580000m,MetricValue(sales,"Lãi gộp phần đủ giá vốn"));
        Assert.Equal(2350000m,MetricValue(sales,"Doanh thu bị loại"));
        Assert.Equal(66.7m,MetricValue(sales,"Hóa đơn đủ giá vốn"));
        var stock=(await api.GetPanel("inventory",day,day,default)).Value!;
        Assert.Equal(1,MetricValue(stock,"Bất thường"));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [PostgresFact]
    public async Task PerformanceReport_Assignment_Is_By_Device_Not_Status_Actor()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var person=new ApplicationUser { CompanyId=seed.CompanyId,Id=Guid.NewGuid(),FullName="Kỹ thuật A" };
        db.Users.Add(person);
        var repair=new SalesInvoice { CompanyId=seed.CompanyId,Number="SC-A",Type=SalesInvoiceType.Repair,Status=InvoiceStatus.Confirmed };
        var device=new RepairOrder { CompanyId=seed.CompanyId,SalesInvoice=repair,DeviceModel="A",
            TechnicianUserId=seed.ActorUserId,ReceivedAtUtc=EffectiveAtUtc,ExpectedReturnAtUtc=EffectiveAtUtc };
        db.RepairOrders.AddRange(device,new RepairOrder {CompanyId=seed.CompanyId,SalesInvoice=repair,DeviceModel="B",ReceivedAtUtc=EffectiveAtUtc});
        await db.SaveChangesAsync();
        var input=new ReportsController.Assignment(person.Id,device.ConcurrencyToken);
        Assert.IsType<ForbidResult>(await api.Assign(device.Id,input,default));
        GrantPerformance(api);
        Assert.IsType<BadRequestObjectResult>(await api.Assign(device.Id,input with {TechnicianId=Guid.NewGuid()},default));
        Assert.IsType<NoContentResult>(await api.Assign(device.Id,input,default));
        Assert.IsType<ConflictObjectResult>(await api.Assign(device.Id,input,default));
        Assert.Equal(seed.ActorUserId,device.TechnicianUserId);
        device.RepairStartedAtUtc=EffectiveAtUtc;
        device.CompletedAtUtc=EffectiveAtUtc.AddHours(3);
        device.Status=RepairStatus.RepairCompleted;
        await db.SaveChangesAsync();
        var panel=(await api.GetPanel("staff",day,day,default)).Value!;
        Assert.Equal(1,MetricValue(panel,"Chưa phân công"));
        var row=panel.Sheets.Single(s=>s.Title=="Hiệu suất kỹ thuật").Rows.Single(r=>Equals(r[0],person.FullName));
        Assert.Equal(3d,row[5]);
        Assert.Equal(100m,row[8]);
        await using var other=CreateContext(seed with {CompanyId=Guid.NewGuid()});
        var foreign=ReportApi(other,seed);
        GrantPerformance(foreign);
        Assert.IsType<NotFoundResult>(await foreign.Assign(device.Id,input,default));
        Assert.Equal(0,ReadResult(await foreign.Assignees(default)).GetArrayLength());
        Assert.False(await db.Set<Payment>().AnyAsync());
    }

    [PostgresFact]
    public async Task PerformanceReport_Identical_Names_And_Opt_In_Care()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var seller = new Customer { CompanyId=seed.CompanyId,Code="B",FullName="Financial Test Customer" };
        db.TradeInReceipts.Add(new TradeInReceipt { CompanyId=seed.CompanyId,Number="TH-A",Customer=seller,
            ReceivedAtUtc=EffectiveAtUtc,Status=TradeInReceiptStatus.Completed,TotalAmount=200000 });
        var repair=new SalesInvoice { CompanyId=seed.CompanyId,Number="SC-OLD",Type=SalesInvoiceType.Repair,
            CustomerId=seed.CustomerId,Status=InvoiceStatus.Paid,RepairStatus=RepairStatus.Delivered,DeliveredAtUtc=EffectiveAtUtc.AddMonths(-1) };
        db.RepairOrders.Add(new RepairOrder { CompanyId=seed.CompanyId,SalesInvoice=repair,DeviceModel="A",SerialNumber="P2",
            Status=RepairStatus.Delivered,DeliveredAtUtc=repair.DeliveredAtUtc });
        await db.SaveChangesAsync();
        var panel=(await api.GetPanel("customers",day,day,default,1)).Value!;
        Assert.DoesNotContain(panel.Sheets,s=>s.Title=="Nhắc bảo dưỡng");
        Assert.DoesNotContain("0900000000",JsonSerializer.Serialize(panel));
        GrantPerformance(api);
        panel=(await api.GetPanel("customers",day,day,default,1)).Value!;
        Assert.Equal(1,MetricValue(panel,"Đến hạn bảo dưỡng"));
        var rows=panel.Sheets.Single(s=>s.Title=="Giao dịch từng khách").Rows;
        Assert.Equal(2,rows.Count);
        Assert.Equal(200000m,rows.Single(x=>Equals(x[0],"B"))[4]);
        Assert.Equal(0m,rows.Single(x=>Equals(x[0],"KH-TEST"))[4]);
        Assert.Equal(0,MetricValue((await api.GetPanel("customers",day,day,default,3)).Value!,"Đến hạn bảo dưỡng"));
        Assert.False(db.ChangeTracker.HasChanges());
    }
}
