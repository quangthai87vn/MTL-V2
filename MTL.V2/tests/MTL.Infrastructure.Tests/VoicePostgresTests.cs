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
            if(body.GetProperty("input").ValueKind==JsonValueKind.Array)
            {
                Assert.Equal("/v1/responses",request.RequestUri!.AbsolutePath);
                var crop=body.GetProperty("input")[0].GetProperty("content")[0];
                Assert.Equal("input_image",crop.GetProperty("type").GetString());
                Assert.StartsWith("data:image/jpeg;base64,",crop.GetProperty("image_url").GetString());
                var phones=JsonSerializer.Serialize(new{phones=new[]{"+84 900 001 029","400k","0900001029"}});
                return new(HttpStatusCode.OK){Content=JsonContent.Create(new{
                    status="completed",usage=new{input_tokens=501,output_tokens=24},
                    output=new[]{new{type="message",role="assistant",content=new[]{new{type="output_text",text=phones}}}}
                })};
            }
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
    public async Task PhoneOcr_off_by_default_metered_and_never_stores_a_draft()
    {
        var seed=await ResetDatabaseAsync();
        using var provider=new VoiceProvider();
        using var container=new ServiceCollection().BuildServiceProvider();
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["OPENAI_API_KEY"]=Guid.NewGuid().ToString();
        await using var db=CreateContext(seed);
        var service=new VoiceService(db,new TestCurrentUser(seed.CompanyId,seed.ActorUserId),
            new EphemeralDataProtectionProvider(),provider,config,new Wake(),container);
        var crop=new byte[]{255,216,255,217};
        var denied=await Assert.ThrowsAsync<VoiceError>(()=>service.ReadPhones(crop,default));
        Assert.Equal(403,denied.Status);
        Assert.Equal(0,provider.Calls);
        var settings=service.New("Settings","defaults");
        settings.Payload=JsonSerializer.Serialize(new VoiceOptions(PhoneOcr:true));
        db.Add(settings);
        await db.SaveChangesAsync();
        Assert.Equal(new[]{"0900001029"},await service.ReadPhones(crop,default));
        var usage=Assert.Single(await db.VoiceRecords.Where(r=>r.Kind!="Settings").ToListAsync());
        Assert.Equal("Usage",usage.Kind);
        Assert.Equal("PhoneOCR",usage.Channel);
        Assert.True(usage.Cost>0);
        Assert.True(string.IsNullOrEmpty(usage.Payload));
        settings.Payload=JsonSerializer.Serialize(new VoiceOptions(PhoneOcr:true,Budget:0));
        await db.SaveChangesAsync();
        var limit=await Assert.ThrowsAsync<VoiceError>(()=>service.ReadPhones(crop,default));
        Assert.Equal(429,limit.Status);
        Assert.Equal(1,provider.Calls);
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
        settings.Payload=JsonSerializer.Serialize(new VoiceOptions(Pwa:true));
        writer.Add(settings);
        await writer.SaveChangesAsync();
        var count=await writer.SalesInvoices.CountAsync();
        var customers=await writer.Customers.CountAsync();
        var request=new Analysis(Guid.NewGuid(),"Nhận Asus A540L và Lenovo G40-70, máy chậm","0900000000");
        var draft=await voice.Analyze(request,"PWA",VoiceService.Now,default);
        Assert.Equal(draft.Id,(await voice.Analyze(request,"PWA",VoiceService.Now,default)).Id);
        Assert.Equal(1,provider.Calls);
        var entity=await voice.Owned(draft.Id,default);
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
