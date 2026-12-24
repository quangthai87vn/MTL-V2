using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Api.StaffBot;
using MTL.Application.Financial;
using MTL.Infrastructure.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Integrations;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    private sealed class FakeZalo : HttpMessageHandler
    {
        public int Sends;
        public bool Groups = true;
        public string Hook = "";
        public string? WebhookInfo;
        public string? SetResult;
        public HttpStatusCode InfoStatus = HttpStatusCode.OK;
        public int Registrations;
        public int Reads;
        public string Response = """{"ok":true,"result":{"message_id":"accepted"}}""";
        public Exception? Fault;
        public string? LastChat;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Fault != null) throw Fault;
            var content = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var status = HttpStatusCode.OK;
            string reply;
            switch (request.RequestUri!.Segments.Last())
            {
                case "getMe":
                    reply = JsonSerializer.Serialize(new { ok=true, result=new { id="900", account_name="bot.test", display_name="Bot Mỹ Tho", account_type="BASIC", can_join_groups=Groups } });
                    break;
                case "getWebhookInfo":
                    Reads++;
                    status = InfoStatus;
                    reply = WebhookInfo ?? JsonSerializer.Serialize(new { ok=true, result=new {url=Hook} });
                    break;
                case "setWebhook":
                    Registrations++;
                    Hook = content.GetProperty("url").GetString()!;
                    reply = SetResult ?? JsonSerializer.Serialize(new { ok=true, result=new {url=Hook, verification=new {ok=true}} });
                    break;
                case "sendMessage":
                    Interlocked.Increment(ref Sends);
                    LastChat = content.GetProperty("chat_id").GetString();
                    reply = Response;
                    break;
                default: throw new InvalidOperationException();
            }
            return new HttpResponseMessage(status) { Content = new StringContent(reply,System.Text.Encoding.UTF8,"application/json") };
        }
    }

    static string MockToken() => "900:" + Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData(401,"ZALO_INVALID_TOKEN",false)]
    [InlineData(410,"ZALO_GROUP_NOT_FOUND",false)]
    [InlineData(422,"ZALO_SEND_PERMISSION_DENIED",false)]
    [InlineData(429,"ZALO_QUOTA_EXCEEDED",false)]
    [InlineData(503,"ZALO_MESSAGE_FAILED",true)]
    public async Task StaffBot_ApiError(int code,string expected,bool retry)
    {
        var fake = new FakeZalo {Response=JsonSerializer.Serialize(new {ok=false,error_code=code})};
        var api = new ZaloBotApi(new HttpClient(fake));
        var error=await Assert.ThrowsAsync<BotFault>(()=>api.Send(MockToken(),"group","demo",default));
        Assert.Equal(expected,error.Code);
        Assert.Equal(code,error.Original);
        Assert.Equal(retry,error.Retry);
    }

    [Fact]
    public async Task StaffBot_MissingConfirmationAndNetwork()
    {
        var fake = new FakeZalo {Response="""{"ok":true,"result":{}}"""};
        var api = new ZaloBotApi(new HttpClient(fake));
        Task<string> Send()=>api.Send(MockToken(),"group","demo",default);
        Assert.True((await Assert.ThrowsAsync<BotFault>(Send)).Uncertain);
        fake.Fault = new TaskCanceledException();
        Assert.True((await Assert.ThrowsAsync<BotFault>(Send)).Uncertain);
        fake.Fault = new HttpRequestException(HttpRequestError.NameResolutionError);
        Assert.True((await Assert.ThrowsAsync<BotFault>(Send)).Retry);
        Assert.Equal("ZALO_INVALID_TOKEN",(await Assert.ThrowsAsync<BotFault>(()=>api.Send("invalid","group","demo",default))).Code);
    }

    [Fact]
    public void StaffBot_TemplatesAndPrivacy()
    {
        var t = DateTimeOffset.UtcNow;
        var doc = new BotSnapshot(Guid.NewGuid(),"Pickup","SC-01","Staff","Private","0900000000",t.AddDays(-1),t,null,
            950000,0,950000,200000,[new("MB",500000,t),new("Cash",250000,t)],[],
            [new("Dell","Mật khẩu 123","CCCD 000000000000",["SSD"],"A")],1,0,200000);
        var text = doc.Render(new());
        foreach (var s in new[]{"500.000","250.000","750.000","950.000","200.000","Còn giữ: 1","MB","Cash","SSD"})
            Assert.Contains(s,text);
        foreach (var s in new[]{"Private","0900","Mật khẩu","CCCD"}) Assert.DoesNotContain(s,text);
        Assert.Contains("0900***000",doc.Render(new(Phone:true)));
        foreach (var kind in new[]{"Sale","Intake","Ready","Pickup","Payment","Cancel","Trade","Edit"})
        {
            var message = (doc with {Kind=kind, Products=Enumerable.Repeat("Device",500).ToArray()}).Render(new(Money:false));
            Assert.InRange(message.Length,1,2000);
            Assert.DoesNotContain("950.000",message);
            Assert.Contains("?detail=",message);
        }
    }

    [Fact]
    public void StaffBot_EditOnlyShowsSafeSummaryAndRespectsOptions()
    {
        var options = JsonSerializer.Deserialize<BotOptions>("""{"Sale":true}""")!;
        Assert.True(options.Allows("Edit"));
        Assert.False((options with { Edit = false }).Allows("Edit"));
        var now = DateTimeOffset.UtcNow;
        var edit = new BotSnapshot(Guid.NewGuid(), "Edit", "SC-TEST", "Operator", "Private customer", "0900000000",
            now, now, null, 2530000m, 0, 500000m, 300000m, [new("Private source", 500000m, now)],
            ["Private product"], [new("Private machine", "Private notes", null, [], null)], 0, Edit: EditCategory.Payment);
        var text = edit.Render(new(Customer:true, Phone:true, Mask:false));
        Assert.Contains("ĐÃ CHỈNH SỬA PHIẾU", text);
        Assert.Contains("300.000 đ → 500.000 đ", text);
        Assert.DoesNotContain("Thu lần này", text);
        Assert.DoesNotContain("Private", text);
        Assert.DoesNotContain("0900", text);
        var limited = edit.Render(new(Money:false, Staff:false, Link:false));
        Assert.DoesNotContain("Operator", limited);
        Assert.DoesNotContain("500.000", limited);
        Assert.DoesNotContain("https:", limited);
    }

    private const string AbsentHook = """{"ok":false,"error_code":404,"description":"Not Found"}""";

    [Theory]
    [InlineData("getWebhookInfo", HttpStatusCode.NotFound, AbsentHook)]
    [InlineData("setWebhook", HttpStatusCode.OK, AbsentHook)]
    [InlineData("getWebhookInfo", HttpStatusCode.OK, """{"ok":false,"error_code":404,"description":"Unknown API"}""")]
    [InlineData("getWebhookInfo", HttpStatusCode.OK, """{"ok":false,"error_code":404,"description":"Not Found","result":{"url":"https://example.test"}}""")]
    public async Task StaffBot_Unexpected404CannotAuthorizeRegistration(string method, HttpStatusCode status, string body)
    {
        var fake = new FakeZalo { InfoStatus=status, WebhookInfo=body, SetResult=body };
        var api = new ZaloBotApi(new HttpClient(fake));
        var fault = await Assert.ThrowsAsync<BotFault>(() =>
            api.Call(MockToken(), method, new { url="https://example.test" }, default));
        Assert.Equal("ZALO_WEBHOOK_ERROR", fault.Code);
        Assert.Equal(404, fault.Original);
        Assert.Contains(method, fault.Message);
    }

    [PostgresFact]
    public async Task StaffBot_FirstRegistrationRequiresConfirmationAndRechecks()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var fake = new FakeZalo { WebhookInfo=AbsentHook };
        var ctl = new StaffBotController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new EphemeralDataProtectionProvider(), new ZaloBotApi(new HttpClient(fake)));
        Assert.IsType<OkObjectResult>(await ctl.Action("check", new(Token:MockToken()), default));
        var rev = (await db.StaffBots.SingleAsync()).Revision;
        async Task<IActionResult> Pair(bool confirmed)
        {
            db.ChangeTracker.Clear();
            return await ctl.Action("pair", new(Revision:rev, ConfirmFirstWebhook:confirmed), default);
        }

        var prompt = Assert.IsType<ConflictObjectResult>(await Pair(false));
        Assert.Equal("ZALO_WEBHOOK_NOT_FOUND", JsonSerializer.SerializeToElement(prompt.Value).GetProperty("code").GetString());
        Assert.Null((await db.StaffBots.SingleAsync()).Code);
        Assert.Equal(0, fake.Registrations);
        fake.Groups = false;
        Assert.IsType<ConflictObjectResult>(await Pair(true));
        fake.Groups = true;
        fake.WebhookInfo = null;
        fake.Hook = "https://another.example.test";
        Assert.IsType<BadRequestObjectResult>(await Pair(true));
        Assert.Equal(0, fake.Registrations);
        Assert.Equal("https://another.example.test", fake.Hook);
        fake.WebhookInfo = AbsentHook;
        fake.SetResult = AbsentHook;
        Assert.IsType<BadRequestObjectResult>(await Pair(true));
        var hook = fake.Hook;
        fake.SetResult = JsonSerializer.Serialize(new {ok=true,result=new {url=hook, verification=new {ok=false}}});
        Assert.IsType<BadRequestObjectResult>(await Pair(true));
        fake.SetResult = JsonSerializer.Serialize(new {ok=true,result=new {url=hook}});
        Assert.IsType<BadRequestObjectResult>(await Pair(true));
        Assert.Null((await db.StaffBots.SingleAsync()).Code);
        fake.SetResult = null;
        var registered = Assert.IsType<OkObjectResult>(await Pair(true));
        Assert.Matches("^MTL-[0-9]{6}$", JsonSerializer.SerializeToElement(registered.Value).GetProperty("pairing").GetString());
        Assert.Equal(6, fake.Reads);
        Assert.Equal(4, fake.Registrations);
        Assert.IsType<ConflictObjectResult>(await Pair(true));
        Assert.Equal(4, fake.Registrations);
        Assert.False((await db.StaffBots.SingleAsync()).Enabled);
        Assert.Equal(0, fake.Sends);
    }

    [PostgresFact]
    public async Task StaffBot_ConnectionQueueAndRecovery()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var user = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var keys = new EphemeralDataProtectionProvider();
        var fake = new FakeZalo { Groups=false };
        var api = new ZaloBotApi(new HttpClient(fake));
        var ctl = new StaffBotController(db,user,keys,api) {
            ControllerContext = new ControllerContext {HttpContext=new DefaultHttpContext()} };
        async Task<IActionResult> Act(string command, StaffBotController.Input input)
        {
            db.ChangeTracker.Clear();
            var rev = await db.StaffBots.Select(x=>(Guid?)x.Revision).SingleOrDefaultAsync();
            return await ctl.Action(command,input with { Revision=rev },default);
        }
        var token = MockToken();
        Assert.IsType<OkObjectResult>(await Act("check",new(Token:token)));
        Assert.IsType<BadRequestObjectResult>(await Act("pair",new()));
        fake.Groups=true;
        await Act("check",new());
        fake.Hook="https://another.example.test";
        Assert.IsType<BadRequestObjectResult>(await Act("pair",new()));
        Assert.Equal("https://another.example.test",fake.Hook);
        fake.Hook="";
        async Task<string> Pair()=>JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(
            await Act("pair",new())).Value).GetProperty("pairing").GetString()!;
        var code=await Pair();
        var config=await db.StaffBots.SingleAsync();
        Assert.Equal("Bot Mỹ Tho",config.Name);
        Assert.DoesNotContain(token,config.Credentials);
        var secret=BotSecrets.Open(keys,config).Secret;
        async Task<IActionResult> Hook(string value,string type="GROUP",string id="chat")
        {
            db.ChangeTracker.Clear();
            return await ctl.Webhook(config.Hook,JsonSerializer.SerializeToElement(new {
                event_name="message.text.received",message=new {chat=new {id,chat_type=type},from=new {id="sender"},text="@Demo "+value}
            }),default);
        }
        Assert.IsType<UnauthorizedResult>(await Hook(code));
        ctl.Request.Headers["X-Bot-Api-Secret-Token"]=secret;
        await Hook(code,"PRIVATE");
        await Hook(code+"0");
        Assert.Null((await db.StaffBots.SingleAsync()).Candidate);
        await db.StaffBots.ExecuteUpdateAsync(u=>u.SetProperty(b=>b.Expires,DateTimeOffset.UtcNow.AddMinutes(-1)));
        await Hook(code);
        Assert.Null((await db.StaffBots.SingleAsync()).Candidate);
        code=await Pair();
        await Hook(code);
        await Hook(code,"GROUP","second");
        Assert.Equal("chat",(await db.StaffBots.SingleAsync()).Candidate);
        Assert.IsType<OkObjectResult>(await Act("confirm",new(Candidate:"chat",Name:"Demo")));
        Assert.IsType<BadRequestObjectResult>(await Act("save",new(Enabled:true)));
        Assert.IsType<OkObjectResult>(await Act("test",new()));
        async Task<bool> Work()
        {
            await using var worker = CreateContext(seed);
            return await new BotSender(worker,api,keys).Once(default);
        }
        await Task.WhenAll(Work(),Work());
        Assert.Equal(1,fake.Sends);
        Assert.Equal("chat",fake.LastChat);
        Assert.IsType<OkObjectResult>(await Act("save",new(Enabled:true)));
        Assert.IsType<BadRequestObjectResult>(await Act("save",new(Enabled:true, Options:new(Daily:true,DailyTime:"24:60"))));
        var view=JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await ctl.Settings(default)).Value);
        Assert.DoesNotContain(token,view);
        Assert.DoesNotContain(secret,view);
        var dest=(await db.StaffBots.SingleAsync()).Destination;
        var id=Guid.NewGuid();
        BotMessage Pending()=>new(){CompanyId=seed.CompanyId,Destination=dest,DocumentId=id,Kind="Sale",
            EventKey=Guid.NewGuid().ToString(), Payload=BotOutbox.PayloadKey(keys,seed.CompanyId).Protect(
                JsonSerializer.Serialize(new BotPayload(new(id,"Sale","HD","A",null,null,EffectiveAtUtc,
                    EffectiveAtUtc,null,10,0,0,0,[],[],[],0),new())))};
        var first=Pending();
        db.BotMessages.Add(first);
        await db.SaveChangesAsync();
        db.BotMessages.Add(Pending());
        await db.SaveChangesAsync();
        fake.Response="""{"ok":false,"error_code":503}""";
        Assert.True(await Work());
        Assert.False(await Work());
        await db.Entry(first).ReloadAsync();
        Assert.Equal("RetryScheduled",first.Status);
        first.Due=DateTimeOffset.UtcNow.AddSeconds(-2);
        await db.SaveChangesAsync();
        fake.Fault=new TaskCanceledException();
        await Work();
        await db.Entry(first).ReloadAsync();
        Assert.Equal("Unverified",first.Status);
        Assert.False(await Work());
        Assert.IsType<OkObjectResult>(await ctl.Retry(first.Id,"cancel",default));
        await db.BotMessages.Where(m=>m.Status=="Pending").ExecuteUpdateAsync(s=>s
            .SetProperty(m=>m.Status,"Processing").SetProperty(m=>m.Due,DateTimeOffset.UtcNow.AddMinutes(-4)));
        Assert.False(await Work());
        Assert.True(await db.BotMessages.AnyAsync(m=>m.Status=="Unverified"));
        db.BotMessages.Add(Pending());
        await db.SaveChangesAsync();
        await Act("disconnect",new());
        Assert.False(await Work());
        Assert.False(await db.BotMessages.AnyAsync(m=>m.Status=="Pending"));
        Assert.Equal(2,fake.Sends);
    }

    [PostgresFact]
    public async Task StaffBot_Correction_ReplayKeepsRevenueAndSendsOnlySafeTotals()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var keys=new EphemeralDataProtectionProvider();
        var user=new TestCurrentUser(seed.CompanyId,seed.ActorUserId);
        var services=CreateServices(db,seed);
        var gateway=CreateCoreGateway(db,seed,services.Payment);
        var bot=new BotOutbox(db,user,gateway,keys);
        var config=new StaffBot {CompanyId=seed.CompanyId,Tested=true,Enabled=true,Groups=true,Connected=true,Chat="chat",GroupName="Test"};
        db.StaffBots.Add(config);
        await db.SaveChangesAsync();
        var controller=new SalesController(db,user,new TestLegacyFinancialWriteGuard(),gateway,services.Revenue,bot:bot)
        {
            ControllerContext=new ControllerContext {HttpContext=new DefaultHttpContext {User=AdministratorPrincipal()}}
        };
        controller.Request.Headers["Idempotency-Key"]=Guid.NewGuid().ToString("N");
        var sale=new CreateSalesInvoiceRequest(SalesInvoiceType.Sale,"Financial Test Customer","0900000000",null,null,null,
            EffectiveAtUtc,[new CreateSalesInvoiceLineRequest(null,"Service",1,"Unit",500000,0,null)],null,null,0,null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash,null,500000,EffectiveAtUtc,null,null)],
            false,null,null,null,null,null){CustomerId=seed.CustomerId};
        var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(sale,default)).Result).Value);
        var cash = await db.FinancialPayments.SingleAsync(x => x.Amount == 500000);
        var change = new SalesController.SourceChange(cash.Id, seed.CashAccountId, "private-0900000000", Guid.NewGuid(), 300000);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            db.ChangeTracker.Clear();
            Assert.IsType<OkObjectResult>(await controller.ChangeSource(saved.Id, change, services.Adjustment, services.Payment, default));
        }
        var edit = await db.BotMessages.SingleAsync(x => x.Kind == "Edit");
        var text = BotSender.Text(edit,config,keys);
        Assert.Contains("500.000 đ → 300.000 đ", text);
        Assert.DoesNotContain("private", text);
        Assert.DoesNotContain("0900000000", text);
        Assert.Equal(500000m, await db.RevenueEvents.Where(x=>x.SalesInvoiceId==saved.Id).SumAsync(x=>x.Amount));
        Assert.Equal(300000m, await db.FinancialLedgerEntries.SumAsync(x=>x.SignedAmount));
        var corrected = await db.FinancialPayments.SingleAsync(x => x.Number == $"DC-P-{cash.Id:N}");
        db.ChangeTracker.Clear();
        var transfer = new SalesController.SourceChange(corrected.Id, seed.BankAccountId, "Đổi nguồn", Guid.NewGuid());
        Assert.IsType<OkObjectResult>(await controller.ChangeSource(saved.Id, transfer, services.Adjustment, services.Payment, default));
        Assert.Equal(2, await db.BotMessages.CountAsync(x => x.Kind == "Edit"));
        Assert.Equal(300000m, await db.FinancialLedgerEntries.Where(x=>x.FinancialAccountId==seed.BankAccountId).SumAsync(x=>x.SignedAmount));
        Assert.Equal(0m, await db.FinancialLedgerEntries.Where(x=>x.FinancialAccountId==seed.CashAccountId).SumAsync(x=>x.SignedAmount));
    }

    [PostgresFact]
    public async Task StaffBot_RealSaleAndPartialRepairWithOutbox()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var keys=new EphemeralDataProtectionProvider();
        var user=new TestCurrentUser(seed.CompanyId,seed.ActorUserId);
        var services=CreateServices(db,seed);
        var gateway=CreateCoreGateway(db,seed,services.Payment);
        var bot=new BotOutbox(db,user,gateway,keys);
        var config=new StaffBot {CompanyId=seed.CompanyId,Tested=true,Enabled=true,Groups=true,Connected=true,Chat="chat",GroupName="Test"};
        db.StaffBots.Add(config);
        var type=new ServiceType {CompanyId=seed.CompanyId, Name="Sửa nguồn",Code="TEST-BOT",IsActive=true};
        db.ServiceTypes.Add(type);
        await db.SaveChangesAsync();
        var controller=new SalesController(db,user,new TestLegacyFinancialWriteGuard(),gateway,services.Revenue,bot:bot)
        {
            ControllerContext=new ControllerContext {HttpContext=new DefaultHttpContext {User=AdministratorPrincipal()}}
        };
        void Next()
        {
            db.ChangeTracker.Clear();
            controller.Request.Headers["Idempotency-Key"]=Guid.NewGuid().ToString("N");
            controller.HttpContext.TraceIdentifier=Guid.NewGuid().ToString("N");
        }
        Next();
        var sale=new CreateSalesInvoiceRequest(SalesInvoiceType.Sale,"Financial Test Customer","0900000000",null,null,null,
            EffectiveAtUtc,[new CreateSalesInvoiceLineRequest(null,"Service",1,"Unit",100000,0,null)],null,null,0,null,
            [new CreateSalesPaymentRequest(PaymentMethod.Cash,null,100000,EffectiveAtUtc,null,null)],
            false,null,null,null,null,null){CustomerId=seed.CustomerId};
        var saved = Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>((await controller.Create(sale,default)).Result).Value);
        await controller.Create(sale,default);
        var row=await db.SalesInvoices.SingleAsync(r=>r.Id==saved.Id);
        await bot.Invoice(row,"Sale",default);
        Assert.Single(await db.BotMessages.ToListAsync());
        await using(var tx=await db.Database.BeginTransactionAsync())
        {
            await bot.Invoice(row,"Cancel",default);
            await bot.Edited(row, "rollback", EditCategory.Admin, default);
            await tx.RollbackAsync();
        }
        Assert.False(await db.BotMessages.AnyAsync(m=>m.Kind=="Cancel"));
        Assert.False(await db.BotMessages.AnyAsync(m=>m.Kind=="Edit"));
        Next();
        var device=new CreateRepairOrderRequest("Dell",null,null,"Mất nguồn",null,null,500000,null,null) {
            Services=[new CreateRepairServiceRequest(type.Id,500000,null,"3 tháng")] };
        var request=sale with { Type=SalesInvoiceType.Repair, Lines=[], RepairStatus=RepairStatus.InProgress,
            Repairs=[device,device with {DeviceModel="Lenovo"}],
            Payments=[new CreateSalesPaymentRequest(PaymentMethod.BankTransfer,seed.BankAccountId,100000,EffectiveAtUtc,null,null)] };
        var created=Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(request,default)).Result).Value);
        foreach(var machine in created.Repairs)
        {
            Next();
            Assert.IsType<OkObjectResult>((await controller.CompleteRepair(created.Id,
                new RepairWorkflowRequest([machine.Id],EffectiveAtUtc.AddHours(1),null,null),default)).Result);
            Next();
            var last=machine.Id==created.Repairs.Last().Id;
            var pickup=new DeliverRepairRequest(EffectiveAtUtc.AddHours(2),[],last?DateTimeOffset.UtcNow.AddDays(7):null,
                last?"Duyệt công nợ":null,null,[machine.Id]);
            Assert.IsType<OkObjectResult>((await controller.DeliverRepair(created.Id,pickup,default)).Result);
            await controller.DeliverRepair(created.Id,pickup,default);
        }
        var rows=await db.BotMessages.OrderBy(x=>x.Id).ToListAsync();
        Assert.Equal(["Sale","Intake","Ready","Pickup","Ready","Pickup"],rows.Select(m=>m.Kind));
        Assert.Contains("Còn giữ: 1",BotSender.Text(rows[3],config,keys));
        Assert.Contains("Còn giữ: 0",BotSender.Text(rows[5],config,keys));
        Assert.Contains("900.000",BotSender.Text(rows[5],config,keys));
        Assert.Contains("đã đặt cọc: 100.000",BotSender.Text(rows[5],config,keys));
        Next();
        var payment = new AddSalesPaymentRequest(PaymentMethod.Cash,null,200000,EffectiveAtUtc.AddDays(1),null,null);
        Assert.IsType<OkObjectResult>((await controller.AddPayment(created.Id,payment,default)).Result);
        await controller.AddPayment(created.Id,payment,default);
        var paid = await db.BotMessages.SingleAsync(m=>m.Kind=="Payment");
        Assert.Contains("Thu lần này: 200.000",BotSender.Text(paid,config,keys));
        Next();
        config = await db.StaffBots.SingleAsync();
        config.Options = new(Daily:true);
        await db.SaveChangesAsync();
        var cutoff = new DateTimeOffset(2026,12,2,14,0,0,TimeSpan.Zero);
        Assert.True(await DailyReport.Queue(db,gateway,keys,cutoff,default));
        var digest = BotSender.Text(await db.BotMessages.SingleAsync(m=>m.Kind=="Daily"),config,keys);
        Assert.Contains("Tiếp nhận: 2 máy",digest);
        Assert.Contains("Sửa xong: 2 máy",digest);
        Assert.Contains("Đã trả khách: 2 máy",digest);
        Assert.Contains("Doanh thu trong ngày: 1.100.000",digest);
        // The seeded HD-TEST still owes 1,000,000. The later collection is outside the cutoff.
        Assert.Contains("Công nợ phải thu sau giao: 1.900.000",digest);
        Assert.Contains("Thực thu trong ngày: 200.000",digest);
        Assert.DoesNotContain("Financial Test Customer",digest);
        Assert.DoesNotContain("0900000000",digest);
        Assert.True(await DailyReport.Queue(db,gateway,keys,cutoff.AddDays(1),default));
        var tomorrow = BotSender.Text(await db.BotMessages.SingleAsync(m=>m.EventKey=="Daily:20261203"),config,keys);
        Assert.Contains("Thực thu trong ngày: 200.000",tomorrow);
        Assert.Contains("Doanh thu trong ngày: 0 đ",tomorrow);
        Assert.Contains("Công nợ phải thu sau giao: 1.700.000",tomorrow);
        Assert.Contains("Tiếp nhận: 0 máy",tomorrow);
        var draft=sale with {Payments=[], SalesOrderStatus=SalesOrderStatus.Draft};
        var savedDraft=Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(draft,default)).Result).Value);
        await bot.Edited(await db.SalesInvoices.SingleAsync(x=>x.Id==savedDraft.Id), "draft", EditCategory.Document, default);
        Assert.False(await db.BotMessages.AnyAsync(m=>m.DocumentId==savedDraft.Id));
        Next();
        var order=sale with {Payments=[], SalesOrderStatus=SalesOrderStatus.Confirmed};
        var waiting=Assert.IsType<SalesInvoiceDetails>(Assert.IsType<CreatedAtActionResult>(
            (await controller.Create(order,default)).Result).Value);
        Next();
        Assert.IsType<OkObjectResult>((await controller.Cancel(waiting.Id,new(null,"Khách hủy"),default)).Result);
        Assert.Single(await db.BotMessages.Where(m=>m.Kind=="Cancel").ToListAsync());
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await bot.Edited(row, "first", EditCategory.Document, default);
            await bot.Edited(row, "first", EditCategory.Document, default);
            await bot.Edited(row, "second", EditCategory.Payment, default, 50000m);
            await tx.CommitAsync();
        }
        var edits = await db.BotMessages.Where(m=>m.Kind=="Edit").OrderBy(m=>m.Id).ToListAsync();
        Assert.Equal(2, edits.Count);
        Assert.Contains("Cập nhật nội dung phiếu", BotSender.Text(edits[0],config,keys));
        Assert.Contains("50.000 đ → 100.000 đ", BotSender.Text(edits[1],config,keys));
        Assert.False(BotSender.CanSend(new StaffBot {
            CompanyId=seed.CompanyId, Destination=edits[1].Destination, Connected=true, Groups=true, Tested=true,
            Enabled=true, Chat="chat", Options=new(Edit:false) }, edits[1]));
        await db.StaffBots.ExecuteUpdateAsync(s=>s.SetProperty(b=>b.Enabled,false));
        await bot.Edited(row, "off", EditCategory.Document, default);
        Assert.Equal(2, await db.BotMessages.CountAsync(x=>x.Kind=="Edit"));
        await bot.Invoice(row,"Cancel",default);
        Assert.Single(await db.BotMessages.Where(m=>m.Kind=="Cancel").ToListAsync());
    }

    [PostgresFact]
    public async Task StaffBot_DailyScheduleAndDelivery()
    {
        var prior = JsonSerializer.Deserialize<BotOptions>("""{"Sale":true}""")!;
        Assert.False(prior.Daily);
        Assert.Equal("21:00", prior.DailyTime);
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var keys = new EphemeralDataProtectionProvider();
        var gateway = CreateCoreGateway(db,seed,CreateServices(db,seed).Payment);
        var bot = new StaffBot { CompanyId=seed.CompanyId, Enabled=true, Tested=true, Connected=true,
            Groups=true, Chat="demo", GroupName="Test", Credentials=new BotSecrets(MockToken(),"demo").Seal(keys,seed.CompanyId) };
        var now = new DateTimeOffset(2026,12,2,14,0,0,TimeSpan.Zero); // 21:00 in Vietnam
        var enabled = prior with { Daily=true };
        Assert.Equal(new DateOnly(2026,12,3), DailyReport.Schedule(bot,true,enabled,now.AddSeconds(1)).DailyFrom);
        db.StaffBots.Add(bot);
        await db.SaveChangesAsync();
        Task<bool> Queue(DateTimeOffset at) => DailyReport.Queue(db,gateway,keys,at,default);
        Assert.False(await Queue(now));
        bot.Options = DailyReport.Schedule(bot,true,enabled,now.AddMinutes(-1));
        await db.SaveChangesAsync();
        Assert.False(await Queue(now.AddSeconds(-1)));
        Assert.True(await Queue(now));
        Assert.False(await Queue(now.AddHours(1)));
        Assert.False(await Queue(now.AddHours(3)));
        var job = await db.BotMessages.SingleAsync();
        Assert.Equal("Daily:20261202",job.EventKey);
        Assert.DoesNotContain("TỔNG KẾT",job.Payload);
        Assert.Contains("TỔNG KẾT NGÀY 02/12/2026",BotSender.Text(job,bot,keys));
        var fake = new FakeZalo();
        await using var worker = CreateContext(seed);
        Assert.True(await new BotSender(worker,new ZaloBotApi(new HttpClient(fake)),keys).Once(default));
        Assert.Equal("demo",fake.LastChat);
        Assert.Equal(1,fake.Sends);
        await db.Entry(job).ReloadAsync();
        Assert.Equal("Sent",job.Status);
        bot.Options = bot.Options with { DailyTime="22:30", Money=false };
        await db.SaveChangesAsync();
        Assert.False(await Queue(now.AddHours(2)));
        Assert.False(await Queue(now.AddDays(1)));
        Assert.True(await Queue(now.AddDays(1).AddMinutes(91)));
        var next = await db.BotMessages.OrderBy(m=>m.Id).LastAsync();
        Assert.Contains("22:30",BotSender.Text(next,bot,keys));
        bot.Options = enabled;
        Assert.DoesNotContain("Doanh thu",BotSender.Text(next,bot,keys));
        bot.Enabled = false;
        await db.SaveChangesAsync();
        Assert.False(BotSender.CanSend(bot,next));
        Assert.False(await Queue(now.AddDays(2)));
    }

    [PostgresFact]
    public async Task StaffBot_TradeMixedSources()
    {
        var seed=await ResetDatabaseAsync();
        await using var db=CreateContext(seed);
        var user=new TestCurrentUser(seed.CompanyId,seed.ActorUserId);
        var gateway=CreateCoreGateway(db,seed,CreateServices(db,seed).Payment);
        var config=new StaffBot {CompanyId=seed.CompanyId,Tested=true,Enabled=true,Groups=true,Connected=true,Chat="chat",GroupName="Test"};
        db.StaffBots.Add(config);
        await db.SaveChangesAsync();
        var ctl=new TradeInsController(db,user,gateway,new FinancialPeriodGuard(db),new FinancialLockManager(db),
            TradeKeys,new BotOutbox(db,user,gateway,TradeKeys)){ControllerContext=TradeApi(db,seed,"bot").ControllerContext};
        var cash=new FinancialDocumentPaymentDraft(FinancialPaymentMethod.Cash,seed.CashAccountId,1500000,EffectiveAtUtc);
        var bank=new FinancialDocumentPaymentDraft(FinancialPaymentMethod.BankTransfer,seed.BankAccountId,5000000,EffectiveAtUtc);
        var input=TradeInput(seed) with {Intent="ConfirmPaid",ExpectedOutstanding=0,Payments=[cash,bank]};
        Assert.IsType<CreatedAtActionResult>((await ctl.Create(input,default)).Result);
        var text=BotSender.Text(await db.BotMessages.SingleAsync(),config,TradeKeys);
        Assert.Contains("1.500.000",text);
        Assert.Contains("5.000.000",text);
        Assert.DoesNotContain("001234567890",text);
    }
}
