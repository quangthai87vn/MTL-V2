using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    private static ReportsController ReportApi(AppDbContext db, SeedData seed)
    {
        var user = AdministratorPrincipal();
        ((ClaimsIdentity)user.Identity!).AddClaim(new Claim("permission", Permissions.SalesRead));
        ((ClaimsIdentity)user.Identity!).AddClaim(new Claim("permission", Permissions.ProductsRead));
        return new ReportsController(db,CreateCoreGateway(db, seed, CreateServices(db,seed).Payment)) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User=user } }
        };
    }

    private static JsonElement ReadResult(IActionResult action) =>
        JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(action).Value,JsonSerializerOptions.Web);

    [PostgresFact]
    public async Task ExecutiveReport_ReceiptDate_Allocation_And_Company()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var invoice = await db.SalesInvoices.SingleAsync();
        var first = EffectiveAtUtc;
        var later = first.AddDays(1);
        invoice.TotalAmount=9_790_000m;
        invoice.DeliveredAtUtc=later;
        await db.SaveChangesAsync();
        var gateway = CreateCoreGateway(db,seed,CreateServices(db,seed).Payment);
        await gateway.PostSalesAsync(new FinancialSalesPaymentRequest(seed.InvoiceId,seed.CustomerId,"Test","HD-TEST",
            FinancialBusinessSource.Sale,FinancialPaymentPurpose.Deposit,
            [new FinancialDocumentPaymentDraft(FinancialPaymentMethod.BankTransfer,seed.BankAccountId,8_000_000m,first)],
            "report-deposit","report-deposit"));
        await gateway.PostSalesAsync(new FinancialSalesPaymentRequest(seed.InvoiceId,seed.CustomerId,"Test","HD-TEST",
            FinancialBusinessSource.Sale,FinancialPaymentPurpose.ImmediatePayment,
            [new FinancialDocumentPaymentDraft(FinancialPaymentMethod.Cash,null,1_790_000m,later)],
            "report-balance","report-balance"));

        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(first.UtcDateTime);
        var next=day.AddDays(1);
        var report=ReadResult(await api.Executive(next,next,default));
        Assert.Equal(9_790_000m,report.GetProperty("value").GetDecimal());
        var finance=report.GetProperty("finance");
        Assert.Equal(1_790_000m,finance.GetProperty("received").GetDecimal());
        Assert.Equal(8_000_000m,finance.GetProperty("prior").GetDecimal());
        var bankReport=Assert.IsType<RevenueReportResponse>(Assert.IsType<OkObjectResult>((await api.GetRevenue(
            day.ToString("yyyy-MM-dd"),day.ToString("yyyy-MM-dd"),"day",null,"bank",seed.BankAccountId,null,default)).Result).Value);
        Assert.Equal(8_000_000m,bankReport.Summary.CollectedAmount);
        Assert.Equal(0m,bankReport.Summary.InvoiceRevenue);
        var source=ReadResult(await api.Executive(day,day,default,"in",seed.BankAccountId.ToString()));
        Assert.Equal(8_000_000m,source.GetProperty("total").GetDecimal());
        var history=ReadResult(await api.Executive(next,next,default,"history",invoice:seed.InvoiceId));
        Assert.Equal(2,history.GetProperty("count").GetInt32());
        decimal total=0;
        for(int p=1;p<=2;p++)
            total+=ReadResult(await api.Executive(day,next,default,"in",page:p,size:1)).GetProperty("items")[0].GetProperty("amount").GetDecimal();
        Assert.Equal(ReadResult(await api.Executive(day,next,default)).GetProperty("finance").GetProperty("received").GetDecimal(),total);
        foreach (var key in new[]{"debt","trade","finance","closing","repairs"})
            Assert.NotNull((await api.GetPanel(key,day,next,default)).Value);
        api.HttpContext.User=PermissionPrincipal(Permissions.ReportsRead);
        Assert.Equal(JsonValueKind.Null,ReadResult(await api.Executive(day,next,default)).GetProperty("finance").ValueKind);
        foreach(var key in new[]{"history","in","out","net","due","stock","delivered"})
            Assert.IsType<ForbidResult>(await api.Executive(day,next,default,key,invoice:seed.InvoiceId));
        foreach(var key in new[]{"debt","trade","finance","closing"})
            Assert.IsType<ForbidResult>((await api.GetPanel(key,day,next,default)).Result);
        var tenant=seed with {CompanyId=Guid.NewGuid()};
        await using var other=CreateContext(tenant);
        var hidden=ReadResult(await ReportApi(other,tenant).Executive(day,next,default,"history",invoice:seed.InvoiceId));
        Assert.Equal(0,hidden.GetProperty("count").GetInt32());
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [PostgresFact]
    public async Task ExecutiveReport_Reversal_And_EndDebt()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services=CreateServices(db,seed);
        var posted=await services.Payment.PostAsync(CommandContext(seed,"payment-post","source",EffectiveAtUtc,'2'),
            Receipt(seed,"PT-SOURCE",1_000_000m,[new SalesPaymentAllocationRequest(seed.InvoiceId,1_000_000m,FinancialAllocationPurpose.Settlement)]));
        var later=EffectiveAtUtc.AddDays(1);
        await services.Adjustment.ReverseAsync(CommandContext(seed,"payment-reverse","reverse",later,'3'),
            new ReversePaymentCommand(posted.Value.PaymentId,"DP-TEST",later,"Operator correction"));
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var next=day.AddDays(1);
        var both=ReadResult(await api.Executive(day,next,default)).GetProperty("finance");
        Assert.Equal(0m,both.GetProperty("received").GetDecimal());
        Assert.Equal(0m,both.GetProperty("spent").GetDecimal());
        Assert.Equal(-1_000_000m,ReadResult(await api.Executive(next,next,default,"in")).GetProperty("total").GetDecimal());
        var debt=(await api.GetPanel("debt",day,day,default)).Value!;
        Assert.Equal(0m,debt.Metrics.Single(x=>x.Label=="Phải thu cuối kỳ").Value);
        Assert.Equal(1_000_000m,debt.Metrics.Single(x=>x.Label=="Nợ sau giao hiện tại").Value);
    }

    [PostgresFact]
    public async Task ExecutiveReport_Delivery_Per_Device_And_Per_Invoice()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var invoice = await db.SalesInvoices.SingleAsync();
        invoice.Type = SalesInvoiceType.Repair;
        invoice.RepairStatus = RepairStatus.Delivered;
        invoice.SalesOrderStatus = null;
        invoice.DeliveredAtUtc = EffectiveAtUtc.AddDays(1);
        foreach (var i in new[]{0,1})
            db.RepairOrders.Add(new RepairOrder { SalesInvoiceId=invoice.Id,
                CompanyId=seed.CompanyId, DeviceModel="Test "+i, Status=RepairStatus.Delivered,
                ReceivedAtUtc=EffectiveAtUtc.AddMonths(-1), CompletedAtUtc=EffectiveAtUtc.AddDays(-1),
                DeliveredAtUtc=EffectiveAtUtc.AddDays(i)
            });
        await db.SaveChangesAsync();
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        foreach(var i in new[]{0,1})
        {
            var target=day.AddDays(i);
            var repair=(await api.GetPanel("repairs",target,target,default)).Value!;
            Assert.Equal(1,repair.Metrics.Single(x=>x.Label=="Đã trả khách").Value);
            Assert.Equal(0,repair.Metrics.Single(x=>x.Label=="Máy nhận trong kỳ").Value);
            Assert.Equal(i,ReadResult(await api.Executive(target,target,default)).GetProperty("count").GetInt32());
        }
    }

    [PostgresFact]
    public async Task ExecutiveReport_Transfer_Affects_Only_Individual_Funds()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services=CreateServices(db,seed);
        await services.Transfer.PostAsync(CommandContext(seed,"internal-transfer","transfer-post",EffectiveAtUtc,'4'),
            new PostInternalTransferCommand("CK-TEST",seed.CashAccountId,seed.BankAccountId,500_000m,"VND",EffectiveAtUtc,"Test"));
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var finance=ReadResult(await api.Executive(day,day,default)).GetProperty("finance");
        Assert.Equal(0,finance.GetProperty("received").GetDecimal());
        Assert.Equal(0,finance.GetProperty("spent").GetDecimal());
        var funds=finance.GetProperty("funds").EnumerateArray().ToDictionary(x=>x.GetProperty("id").GetGuid(),x=>x.GetProperty("change").GetDecimal());
        Assert.Equal(-500_000m,funds[seed.CashAccountId]);
        Assert.Equal(500_000m,funds[seed.BankAccountId]);
        foreach (var key in new[]{"trade","finance","closing"})
            Assert.NotNull((await api.GetPanel(key,day,day,default)).Value);
    }

    [PostgresFact]
    public async Task ExecutiveReport_Vietnam_Month_Cutoff_And_Reversal()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var invoice=await db.SalesInvoices.SingleAsync();
        invoice.TotalAmount=10_000_000m;
        await db.SaveChangesAsync();
        var services=CreateServices(db,seed);
        var first=new DateTimeOffset(2026,11,30,16,59,0,TimeSpan.Zero);
        var later=first.AddMinutes(1);
        var original=await services.Revenue.RecognizeAsync(
            CommandContext(seed,"revenue-recognition","report-original",EffectiveAtUtc,'2'),
            new RecognizeRevenueCommand(seed.InvoiceId,null,10_000_000m,EffectiveAtUtc));
        await services.Revenue.ReverseAsync(CommandContext(seed,"revenue-reversal","report-reverse",EffectiveAtUtc,'3'),
            new ReverseRevenueCommand(original.Value.RevenueEventId,EffectiveAtUtc,"Test reversal"));
        var api=ReportApi(db,seed);
        var dec=new DateOnly(2026,12,1);
        async Task<decimal> Revenue(DateOnly day) =>
            ReadResult(await api.Executive(day,day,default)).GetProperty("finance").GetProperty("revenue").GetDecimal();
        Assert.Equal(0,await Revenue(dec.AddDays(1)));
        async Task<Guid> Record(DateTimeOffset at, string key, char hash)
        {
            var result=await services.Revenue.RecognizeAsync(
                CommandContext(seed,"revenue-recognition",key,at,hash),
                new RecognizeRevenueCommand(seed.InvoiceId,null,10_000_000m,at));
            return result.Value.RevenueEventId;
        }
        var old=await Record(first,"november",'4');
        await services.Revenue.ReverseAsync(CommandContext(seed,"revenue-reversal","december",later,'5'),
            new ReverseRevenueCommand(old,later,"Test reversal"));
        Assert.Equal(10_000_000m,await Revenue(dec.AddDays(-1)));
        Assert.Equal(-10_000_000m,await Revenue(dec));
        await Record(later.AddHours(6).AddMinutes(59),"morning",'6');
        Assert.Equal(0,await Revenue(dec));
        await Record(DateTimeOffset.UtcNow.AddMinutes(30),"future",'7');
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var dashboard=ReadResult(await new DashboardController(db).GetSummary(default));
        var month=new DateOnly(today.Year,today.Month,1);
        Assert.Equal(ReadResult(await api.Executive(month,today,default)).GetProperty("finance").GetProperty("revenue").GetDecimal(),
            dashboard.GetProperty("monthlyRevenue").GetDecimal());
        Assert.Equal(0m,await Revenue(today));
    }

    [PostgresFact]
    public async Task ExecutiveReport_Prior_Debt_Preserves_Later_Collections_And_Agrees_With_Core()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var later=EffectiveAtUtc.AddDays(1);
        var services=CreateServices(db,seed,later);
        await services.Payment.PostAsync(CommandContext(seed,"payment-post","debt-test",later,'2'),
            Receipt(seed,"PT-DEBT",300_000m,[new SalesPaymentAllocationRequest(seed.InvoiceId,300_000m,FinancialAllocationPurpose.DebtCollection)])
                with { PaidAtUtc=later });
        var trade=new TradeInReceipt { CompanyId=seed.CompanyId,Number="TH-REPORT",CustomerId=seed.CustomerId,
            Status=TradeInReceiptStatus.Completed,ReceivedAtUtc=EffectiveAtUtc,TotalAmount=200_000m };
        db.TradeInReceipts.Add(trade);
        db.CreditNotes.Add(new CreditNote {CompanyId=seed.CompanyId,SalesInvoiceId=seed.InvoiceId,
            Number="CN-REPORT",Amount=100_000m,EffectiveAtUtc=EffectiveAtUtc,Reason="Fixture",ApprovedByUserId=seed.ActorUserId});
        db.WriteOffs.Add(new WriteOff {CompanyId=seed.CompanyId,SalesInvoiceId=seed.InvoiceId,
            Number="WO-REPORT",Amount=50_000m,EffectiveAtUtc=EffectiveAtUtc,Reason="Fixture",ApprovedByUserId=seed.ActorUserId});
        db.DocumentOffsets.Add(new DocumentOffset {CompanyId=seed.CompanyId,SalesInvoiceId=seed.InvoiceId,
            TradeInReceipt=trade,Number="OFF-REPORT",Amount=150_000m,EffectiveAtUtc=EffectiveAtUtc,Reason="Fixture",ApprovedByUserId=seed.ActorUserId});
        await db.SaveChangesAsync();
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var debt=(await api.GetPanel("debt",day,day,default)).Value!;
        var core=await new FinancialPositionReader(db).GetSalesOutstandingAsync(seed.InvoiceId,default);
        Assert.Equal(400_000m,core);
        Assert.Equal(700_000m,debt.Metrics.Single(m=>m.Label=="Phải thu cuối kỳ").Value);
        Assert.Equal(core,debt.Metrics.Single(m=>m.Label=="Nợ sau giao hiện tại").Value);
        var tradeReport=(await api.GetPanel("trade",day,day,default)).Value!;
        Assert.Equal(50_000m,tradeReport.Metrics.Single(m=>m.Label=="Còn phải trả").Value);
    }

    [PostgresFact]
    public async Task ExecutiveReport_Refund_And_Totals_Across_Pages()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var services=CreateServices(db,seed);
        var posted=await services.Payment.PostAsync(CommandContext(seed,"payment-post","receipt",EffectiveAtUtc,'d'),
            Receipt(seed,"PT-REFUND",1_000_000m));
        await services.Adjustment.RefundAsync(CommandContext(seed,"payment-refund","refund",EffectiveAtUtc,'e'),
            new RefundPaymentCommand(posted.Value.PaymentId,"HT-300",seed.CashAccountId,300_000m,FinancialPaymentMethod.Cash,
                RefundSource.UnallocatedPayment,EffectiveAtUtc,"Partial refund"));
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var summary=ReadResult(await api.Executive(day,day,default));
        var finance=summary.GetProperty("finance");
        Assert.Equal(1_000_000m,finance.GetProperty("received").GetDecimal());
        Assert.Equal(300_000m,finance.GetProperty("spent").GetDecimal());
        foreach(var (key,expected) in new[]{("delivered",1_000_000m),("in",1_000_000m),("out",300_000m),("net",700_000m)})
        {
            decimal sum=0;
            for(var page=1;;page++){
                var part=ReadResult(await api.Executive(day,day,default,key,page:page,size:1,asOf:summary.GetProperty("now").GetDateTimeOffset()));
                Assert.Equal(expected,part.GetProperty("total").GetDecimal());
                sum+=part.GetProperty("items")[0].GetProperty("amount").GetDecimal();
                if(page==part.GetProperty("count").GetInt32())break;
            }
            Assert.Equal(expected,sum);
        }
    }

    [PostgresFact]
    public async Task ExecutiveReport_Overlapping_Live_Alerts_Count_Machines_Once()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var invoice=await db.SalesInvoices.SingleAsync();
        invoice.Type=SalesInvoiceType.Repair;
        invoice.RepairStatus=RepairStatus.Repairing;
        invoice.SalesOrderStatus=null;
        invoice.DeliveredAtUtc=null;
        var now=DateTimeOffset.UtcNow;
        foreach(var ready in new[]{false,true})
            db.RepairOrders.Add(new RepairOrder { CompanyId=seed.CompanyId,SalesInvoiceId=invoice.Id,
                DeviceModel="Fixture", ReceivedAtUtc=now.AddDays(-5),ExpectedReturnAtUtc=now.AddDays(-1),
                CompletedAtUtc=ready?now.AddHours(-49):null,Status=ready?RepairStatus.AwaitingPickup:RepairStatus.Repairing });
        await db.SaveChangesAsync();
        var api=ReportApi(db,seed);
        var day=DateOnly.FromDateTime(EffectiveAtUtc.UtcDateTime);
        var report=ReadResult(await api.Executive(day,day,default));
        Assert.Equal(2,report.GetProperty("devices").GetInt32());
        foreach(var (key,expected) in new[]{("late",2),("long",1),("pickup",1)})
            Assert.Equal(expected,ReadResult(await api.Executive(day,day,default,key)).GetProperty("count").GetInt32());
    }
}
