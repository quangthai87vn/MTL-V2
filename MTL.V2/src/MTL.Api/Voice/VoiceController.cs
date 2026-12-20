using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Voice;

[ApiController,Route("api/voice"),Authorize(Policy=Permissions.SalesManage),Authorize(Policy=Permissions.SalesRead),
 Authorize(Policy=Permissions.CustomersRead),VoiceErrors,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class VoiceController(VoiceService voice,AppDbContext db) : ControllerBase
{
    const string Admin=SystemRoles.Administrator;
    [HttpGet]
    public async Task<IActionResult> Features(CancellationToken ct)
    {
        var o=await voice.Options(ct);
        var group=await db.StaffBots.AsNoTracking().SingleOrDefaultAsync(ct);
        var destination=group?.Destination;
        var linked=await db.VoiceRecords.Where(r=>r.Actor==voice.Actor && r.Kind=="Link" && r.Destination==destination)
            .OrderByDescending(x=>x.State=="Active").ThenByDescending(x=>x.Created).Select(x=>x.State).FirstOrDefaultAsync(ct);
        return Ok(new {o.Pwa,o.ZaloText,o.ZaloVoice,o.MaxSeconds,o.DirectPrint,linked,voice.HasKey,botName=group?.Name});
    }

    [HttpGet("settings"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage)]
    public async Task<IActionResult> Settings(CancellationToken ct)
    {
        var month=VoiceService.Month;
        var usage=await db.VoiceRecords.Where(r=>r.Kind=="Usage" && r.Created>=month)
            .Select(r=>new {r.Created,r.Channel,r.Model,r.Cost,r.Seconds,r.InputTokens,r.OutputTokens,r.State,r.ElapsedMs}).ToListAsync(ct);
        var links=await (from r in db.VoiceRecords join u in db.Users on r.Actor equals u.Id
            where r.Kind=="Link" && r.State!="Revoked" && u.CompanyId==voice.Company
            select new{r.Id,r.Version,r.State,u.FullName,r.Created,tag=r.Key.Substring(0,6)}).ToListAsync(ct);
        var now=VoiceService.Now;
        var awaiting=await db.VoiceRecords.CountAsync(r=>r.Kind=="Pair" && r.Expires>now,ct);
        var options=await voice.Options(ct);
        var spent=usage.Sum(r=>r.Cost);
        var group=await db.StaffBots.AsNoTracking().Where(b=>b.Enabled && b.Connected && b.Tested &&
            b.Groups && b.Chat!=null).Select(b=>b.GroupName??"Nhóm đã kết nối").SingleOrDefaultAsync(ct);
        return Ok(new {options,group,voice.HasKey,voice.HasSavedKey,voice.HasServerKey,voice.HasCdn,links,awaiting,spent,warning=spent>=options.Budget*0.8m,
            tests=usage.Where(u=>u.Channel=="Test").OrderByDescending(r=>r.Created).DistinctBy(r=>r.Model),
            usage=usage.GroupBy(r=>new{day=DateOnly.FromDateTime(r.Created.AddHours(7).Date),r.Channel,r.Model})
                .OrderByDescending(g=>g.Key.day).Select(g=>new{g.Key.day,g.Key.Channel,g.Key.Model,calls=g.Count(),
                    seconds=g.Sum(r=>r.Seconds),input=g.Sum(r=>r.InputTokens),output=g.Sum(r=>r.OutputTokens),
                    cost=g.Sum(r=>r.Cost),held=g.Count(r=>r.State=="Reserved")})});
    }

    [HttpPut("settings"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage)]
    public async Task<IActionResult> Configure(VoiceOptions options,CancellationToken ct)
    {
        options.Check();
        if(options.ZaloVoice && !voice.HasCdn)throw new VoiceError("Cần cấu hình VOICE_CDN_HOSTS đã xác minh trước khi bật thoại Zalo.");
        var r=await db.VoiceRecords.SingleOrDefaultAsync(x=>x.Kind=="Settings",ct);
        if(r==null){r=voice.New("Settings","defaults");db.Add(r);}
        r.Payload=JsonSerializer.Serialize(options);r.Actor=voice.Actor;r.Version=Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        return Ok(options);
    }
    public sealed class KeyInput { public string? ApiKey { get; init; } }

    [HttpPut("key"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage),RequestSizeLimit(2048)]
    public async Task<IActionResult> SetKey([FromBody] KeyInput input,CancellationToken ct)
    {
        await voice.SaveKey(input.ApiKey,ct);
        return NoContent();
    }

    [HttpDelete("key"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage)]
    public IActionResult RemoveKey()
    {
        voice.DeleteKey();
        return NoContent();
    }

    [HttpPost("check"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage)]
    public async Task<IActionResult> Check(CancellationToken ct)
    {
        var o=await voice.Options(ct);
        return Ok(new {speech=await voice.CheckModel(o.Speech,ct),extract=await voice.CheckModel(o.Extract,ct)});
    }

    [HttpPost("test"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage),RequestSizeLimit(8500000)]
    public async Task<IActionResult> Test(IFormFile file,[FromForm] bool confirmed,[FromForm] Guid requestId,CancellationToken ct)
    {
        if(!confirmed || requestId==Guid.Empty)return BadRequest();
        var timer=Stopwatch.StartNew();
        var text=await Audio(file,requestId,"Test",ct);
        var speechMs=timer.ElapsedMilliseconds;
        var d=await voice.Analyze(new(requestId,text),"Test",VoiceService.Now,ct);
        var key=requestId.ToString("N")+":";
        var cost=await db.VoiceRecords.Where(r=>r.Kind=="Usage" && r.Key.StartsWith(key)).SumAsync(r=>r.Cost,ct);
        return Ok(new {speechMs,totalMs=timer.ElapsedMilliseconds,cost,d.State,d.Devices});
    }
    private async Task<string> Audio(IFormFile file,Guid requestId,string channel,CancellationToken ct)
    {
        if(requestId==Guid.Empty||file.Length is <=0 or >VoiceAudio.Limit)throw new VoiceError("Tệp rỗng hoặc quá 8 MiB.");
        var o=await voice.Require(channel,ct);
        await using var stream=file.OpenReadStream();
        return await voice.Transcribe(await VoiceAudio.Bounded(stream,VoiceAudio.Limit,ct),o,channel,requestId,ct);
    }

    [HttpPost("speech"),RequestSizeLimit(8500000)]
    public async Task<IActionResult> Speech(IFormFile file,[FromForm] Guid requestId,CancellationToken ct) =>
        Ok(new {text=await Audio(file,requestId,"PWA",ct)});
    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze(Analysis input,CancellationToken ct) =>
        Ok(await voice.Analyze(input,"PWA",VoiceService.Now,ct));

    public sealed record ChooseCustomer(Guid Version,string Reference);
    [HttpPost("drafts/{id:guid}/customer")]
    public async Task<IActionResult> Resolve(Guid id,ChooseCustomer choice,CancellationToken ct)
    {
        await voice.Require("PWA",ct);
        var row=await voice.Owned(id,ct);
        if(row.State!="Review" || row.Channel!="PWA" || row.Version!=choice.Version || row.Expires<=VoiceService.Now)return Conflict();
        var key=VoiceParser.Mask("Nhận máy",choice.Reference).Reference;
        var code=key.StartsWith("KH",StringComparison.Ordinal);
        if(!code&&!VoiceParser.GoodPhone(key))throw new VoiceError("Kiểm tra lại số điện thoại hoặc mã KH.");
        var matches=await db.Customers.AsNoTracking().Where(x=>x.CompanyId==voice.Company &&
            (code?x.Code==key:x.Phone==key)).Select(x=>new{x.Id,x.FullName,x.Phone}).Take(2).ToListAsync(ct);
        if(matches.Count>1 || matches.Count==0 && code)throw new VoiceError("Không có hồ sơ duy nhất. Chọn khách trong phiếu 5 bước.");
        var customer=matches.SingleOrDefault();
        if(customer!=null&&!VoiceParser.GoodPhone(VoiceParser.Phone(customer.Phone??"")))
            throw new VoiceError("Hồ sơ thiếu số điện thoại hợp lệ. Vui lòng kiểm tra lại trong mục Khách hàng.");
        row.Version=Guid.NewGuid();
        var d=voice.Read<Draft>(row);
        var questions=d.Questions.Where(q=>!q.StartsWith("Chọn đúng hồ sơ")&&!q.StartsWith("Có nhiều mã")).ToList();
        if(customer==null)questions.Add("Khách mới. Kiểm tra họ tên và xác nhận trước khi lưu.");
        row.Model=await voice.Code(row.Destination,ct);
        d=d with {Version=row.Version,Name=customer?.FullName??"",Phone=customer?.Phone??key,CustomerId=customer?.Id,NewCustomer=false,PrintCode=row.Model,
            Questions=questions.ToArray(),State=d.State=="finance_review"?d.State:questions.Count==0?"review":"clarify"};
        voice.Seal(row,d);
        await db.SaveChangesAsync(ct);
        return Ok(d);
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(Approval approval,CancellationToken ct)
    {
        var principal=await VoiceSetup.Principal(HttpContext.RequestServices,voice.Company,voice.Actor,ct);
        if(principal==null)return Forbid();
        HttpContext.User=principal;
        return Ok(await voice.Confirm(approval,HttpContext,false,ct));
    }

    [HttpGet("drafts/{id:guid}")]
    public async Task<IActionResult> Get(Guid id,CancellationToken ct)
    {
        var r=await voice.Owned(id,ct);
        if(r.InvoiceId!=null)return Ok(await voice.Saved(r,ct));
        if(r.Expires<=VoiceService.Now||r.State!="Review")return NotFound();
        if(r.Channel!="PWA" && !await voice.Linked(r.Destination,ct,r.LinkVersion))return Forbid();
        return Ok(voice.Read<Draft>(r));
    }
    [HttpPost("drafts/{id:guid}/{actionName}")]
    public async Task<IActionResult> Change(Guid id,string actionName,[FromBody] Guid version,CancellationToken ct)
    {
        var r=await voice.Owned(id,ct);
        if(r.Version!=version || r.State!="Review" || r.Expires<=VoiceService.Now)return Conflict();
        r.Version=Guid.NewGuid();
        if(actionName=="take")
        {
            await voice.Require("PWA",ct);
            if(r.Channel!="PWA" && !await voice.Linked(r.Destination,ct,r.LinkVersion))return Forbid();
            r.Model=await voice.Code(Guid.Empty,ct);
            var d=voice.Read<Draft>(r) with {Version=r.Version,PrintCode=r.Model,Expires=VoiceService.Now.AddMinutes(30)};
            r.Expires=d.Expires;r.Channel="PWA";r.LinkVersion=Guid.Empty;r.Destination=Guid.Empty;voice.Seal(r,d);
            await db.SaveChangesAsync(ct);
            return Ok(d);
        }
        if(actionName!="cancel")return BadRequest();
        r.State="Cancelled";r.Payload="";
        await db.SaveChangesAsync(ct);return Ok(new {r.State});
    }

    [HttpPost("link")]
    public async Task<IActionResult> Link(CancellationToken ct)
    {
        var o=await voice.Options(ct);
        var b=await db.StaffBots.SingleOrDefaultAsync(x=>x.Enabled&&x.Connected&&x.Tested&&x.Chat!=null,ct);
        if(b==null || !(o.ZaloText||o.ZaloVoice))throw new VoiceError("Kiểm tra nhóm và kênh Zalo.");
        var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        var r=voice.New("Pair",VoiceSetup.Hash(code));
        r.Destination=b.Destination;r.Expires=VoiceService.Now.AddMinutes(5);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await db.VoiceRecords.Where(x=>x.Kind=="Pair" && x.Actor==voice.Actor).ExecuteDeleteAsync(ct);
        db.Add(r);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Ok(new {code,r.Expires});
    }
    [HttpPost("links/{id:guid}/{operation}"),Authorize(Roles=Admin,Policy=Permissions.SettingsManage)]
    public async Task<IActionResult> Approve(Guid id,string operation,[FromBody]Guid version,CancellationToken ct)
    {
        var r=await db.VoiceRecords.SingleAsync(x=>x.Kind=="Link"&&x.Id==id,ct);
        if(r.Version!=version)return Conflict();
        if(operation=="approve"&&r.State=="Pending"&&r.Created>VoiceService.Now.AddDays(-1) && await voice.Group(r.Destination,ct)!=null &&
            await VoiceSetup.Principal(HttpContext.RequestServices,voice.Company,r.Actor,ct)!=null)
        {
            if(await db.VoiceRecords.AnyAsync(x=>x.Kind=="Link" && x.Actor==r.Actor && x.State=="Active" &&
                x.Destination==r.Destination,ct))throw new VoiceError("Thu hồi liên kết cũ trước.");
            r.State="Active";
        }
        else if(operation=="revoke") r.State="Revoked";
        else return BadRequest();
        r.Version=Guid.NewGuid();await db.SaveChangesAsync(ct);return Ok(new{r.State});
    }
}
