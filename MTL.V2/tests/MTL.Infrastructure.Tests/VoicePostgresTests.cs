using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MTL.Api.Voice;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    sealed class VoiceProvider : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls;
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("Voice.OpenAI",name);
            return new(this,false){BaseAddress=new Uri("https://example.invalid/v1/")};
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var body=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.False(body.GetProperty("store").GetBoolean());
            Assert.True(body.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
            Assert.Equal("/v1/responses",request.RequestUri!.AbsolutePath);
            Assert.Equal(JsonValueKind.String,body.GetProperty("input").ValueKind);
            Assert.DoesNotContain("0900000000",body.GetProperty("input").GetString());
            var file=Path.Combine(AppContext.BaseDirectory,"../../../../../src/MTL.Api/Voice/Contract/cases.vi.json");
            using var cases=JsonDocument.Parse(await File.ReadAllTextAsync(file,ct));
            var sample=cases.RootElement.GetProperty("cases")[15].GetProperty("exampleExtraction");
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new{
                status="completed",usage=new{input_tokens=390,output_tokens=256},
                output=new[]{new{type="message",role="assistant",content=new[]{new{type="output_text",text=sample.GetRawText()}}}}
            })};
        }
    }

    [PostgresFact]
    public async Task VoiceDraft_BindsTenantActorVersion_AndChargesOnce()
    {
        var seed=await ResetDatabaseAsync();
        using var provider=new VoiceProvider();
        var keys=new EphemeralDataProtectionProvider();
        using var container=new ServiceCollection().BuildServiceProvider();
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["OPENAI_API_KEY"]=Guid.NewGuid().ToString();
        VoiceService Service(AppDbContext db,SeedData actor)=>new(db,new TestCurrentUser(actor.CompanyId,actor.ActorUserId),
            keys,provider,config,new Wake(),container);
        await using var writer=CreateContext(seed);
        var voice=Service(writer,seed);
        var settings=voice.New("Settings","defaults");
        settings.Payload="""{"PhoneOcr":true,"ZaloVoice":true,"Pwa":true,"ZaloText":true,"DirectPrint":true}""";
        writer.Add(settings);
        await writer.SaveChangesAsync();
        var count=await writer.SalesInvoices.CountAsync();
        var customers=await writer.Customers.CountAsync();
        var request=new Analysis(Guid.NewGuid(),"Nhận Asus A540L và Lenovo G40-70, máy chậm","0900000000");
        var noAudio=await Assert.ThrowsAsync<VoiceError>(()=>voice.Analyze(request,"ZaloVoice",VoiceService.Now,default));
        Assert.Equal(403,noAudio.Status);
        Assert.Equal(0,provider.Calls);
        Assert.False(await writer.VoiceRecords.AnyAsync(r=>r.Kind=="Draft" || r.Kind=="Usage"));
        var draft=await voice.Analyze(request,"PWA",VoiceService.Now,default);
        Assert.Equal(draft.Id,(await voice.Analyze(request,"PWA",VoiceService.Now,default)).Id);
        Assert.Equal(1,provider.Calls);
        var entity=await voice.Owned(draft.Id,default);
        var spoken=new Approval(draft.Id,draft.Version,true,Spoken:true);
        await Assert.ThrowsAsync<VoiceError>(()=>voice.Confirm(spoken,new Microsoft.AspNetCore.Http.DefaultHttpContext(),false,default));
        Assert.Null(entity.InvoiceId);
        Assert.DoesNotContain("0900000000",entity.Payload);
        Assert.DoesNotContain("Asus",entity.Payload);
        Assert.Equal(2,draft.Devices.Length);
        foreach(var other in new[]{seed with{CompanyId=Guid.NewGuid()},seed with{ActorUserId=Guid.NewGuid()}})
        {
            await using var outsider=CreateContext(other);
            var denied=await Assert.ThrowsAsync<VoiceError>(()=>Service(outsider,other).Owned(draft.Id,default));
            Assert.Equal(404,denied.Status);
        }
        await using var competing=CreateContext(seed);
        var stale=await Service(competing,seed).Owned(draft.Id,default);
        entity.Version=Guid.NewGuid();
        entity.State="Cancelled";
        entity.Payload="";
        await writer.SaveChangesAsync();
        stale.State="Saved";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(()=>competing.SaveChangesAsync());
        settings.Payload=JsonSerializer.Serialize(new VoiceOptions(Pwa:true,Budget:0));
        await writer.SaveChangesAsync();
        var limit=await Assert.ThrowsAsync<VoiceError>(()=>voice.Analyze(request with{RequestId=Guid.NewGuid()},"PWA",VoiceService.Now,default));
        Assert.Equal(429,limit.Status);
        Assert.Equal(1,provider.Calls);
        Assert.Equal(count,await writer.SalesInvoices.CountAsync());
        Assert.Equal(customers,await writer.Customers.CountAsync());
        Assert.Single(await writer.VoiceRecords.Where(r=>r.Kind=="Usage").ToListAsync());
    }
}
