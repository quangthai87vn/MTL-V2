using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Voice;

public sealed class VoiceWorker(IServiceScopeFactory scopes,Wake wake,ILogger<VoiceWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.WhenAll(Loop(true,ct),Loop(false,ct),Cleanup(ct));

    async Task Cleanup(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            try
            {
                using var scope=scopes.CreateScope();
                var rows=scope.ServiceProvider.GetRequiredService<AppDbContext>().VoiceRecords.IgnoreQueryFilters();
                var now=VoiceService.Now;
                await rows.Where(x=>x.InvoiceId==null && x.Expires<=now && (x.Kind=="Pair"||x.Kind=="Session"||x.Kind=="Draft"||x.Kind=="Event"))
                    .ExecuteDeleteAsync(ct);
                await rows.Where(x=>x.Kind=="Link"&&x.State=="Pending"&&x.Created<now.AddDays(-1)).ExecuteDeleteAsync(ct);
            }
            catch(Exception e) when(!ct.IsCancellationRequested){log.LogWarning("Voice cleanup {Type}",e.GetType().Name);}
            await Task.Delay(TimeSpan.FromSeconds(30),ct);
        }
    }
    async Task Loop(bool print,CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            try{if(await Run(print,ct))continue;}
            catch(Exception e) when(!ct.IsCancellationRequested){log.LogWarning("Voice processing {Type}",e.GetType().Name);}
            if(print)await wake.WaitPrint(ct);else await wake.Wait(ct);
        }
    }
    async Task<bool> Run(bool print,CancellationToken ct)
    {
        using var scope=scopes.CreateScope();
        var sp=scope.ServiceProvider;
        var db=sp.GetRequiredService<AppDbContext>();
        var rows=db.VoiceRecords.IgnoreQueryFilters();
        var now=VoiceService.Now;
        var query=print?rows.Where(r=>r.Kind=="Draft" && (r.State=="PrintPending"||r.State=="Printing"&&r.Expires<now)):
            rows.Where(r=>r.Kind=="Event" && r.State=="Ready" && r.Expires>now);
        var r=await query.OrderBy(r=>r.Created).FirstOrDefaultAsync(ct);
        if(r==null)return false;
        var recover=r.State=="Printing";
        var timer=System.Diagnostics.Stopwatch.StartNew();
        var lease=Guid.NewGuid();
        if(await query.Where(x=>x.Id==r.Id && x.Version==r.Version).ExecuteUpdateAsync(s=>s
            .SetProperty(x=>x.Version,lease).SetProperty(x=>x.State,print?"Printing":"Busy")
            .SetProperty(x=>x.Expires,print?now.AddSeconds(45):r.Expires),ct)!=1)return false;
        await db.Entry(r).ReloadAsync(ct);
        if(!print)r.ElapsedMs=(long)(now-r.Created).TotalMilliseconds;
        var principal=await VoiceSetup.Principal(sp,r.CompanyId,r.Actor,ct);
        if(principal==null)
        {
            r.State=print?"failed":"Denied"; r.Payload="";
            if(print)r.Expires=null;
            await db.SaveChangesAsync(ct);return true;
        }
        var accessor=sp.GetRequiredService<IHttpContextAccessor>();
        var http=new DefaultHttpContext { RequestServices=sp,User=principal };
        accessor.HttpContext=http;
        try
        {
            var service=sp.GetRequiredService<VoiceService>();
            if(!print)await service.Dispatch(r,http,ct);
            else
            {
                var printer=ActivatorUtilities.CreateInstance<PrintController>(sp);
                printer.ControllerContext=new(){HttpContext=http};
                var id=r.PrintId!.Value;
                IActionResult response=printer.Job(id);
                if(response is NotFoundResult && !recover && (await service.Options(ct)).DirectPrint &&
                    (r.Channel=="PWA" || await service.Linked(r.Destination,ct,r.LinkVersion)))
                    response=await printer.Submit(new(id,"bill",r.InvoiceId,null),ct);
                var status=response is OkObjectResult ok ? JsonSerializer.SerializeToElement(ok.Value)
                    .GetProperty("Status").GetString() : recover?"unknown":"failed";
                r.State=status??"unknown";r.Expires=null;
                r.ElapsedMs=timer.ElapsedMilliseconds;
                if(r.Channel!="PWA")
                {
                    var result=await service.Saved(r,ct);
                    await service.Reply(r,"Đã lưu "+result.Number+" · "+(status switch {
                        "queued"=>"Đã xếp hàng in", "claimed"=>"Trạm đã nhận", "spooled"=>"Đã chuyển tới hàng đợi Windows",
                        "unknown"=>"Chưa rõ kết quả, kiểm tra máy in", _=>"Chưa in"}),ct);
                }
                await db.SaveChangesAsync(ct);
            }
        }
        finally{accessor.HttpContext=null;}
        return true;
    }
}
