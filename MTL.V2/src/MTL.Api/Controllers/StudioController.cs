using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using System.Text.Json;

namespace MTL.Api.Controllers;

[Authorize(Policy=Permissions.MarketingRead), ApiController, Route("api/marketing/studio")]
public sealed class StudioController(AppDbContext db, ICurrentUser user, IConfiguration config) : ControllerBase
{
    public record Cue(string Display,string Spoken);
    public record Spec(Guid Item,string Template,string Headline,Cue[] Lines,Guid? ApprovedPreview);
    private record Job(Guid Id, Guid Item, Guid? Actor, DateTimeOffset Created, string Mode,
        string Template, string Headline, Cue[] Lines, Guid? ApprovedPreview, string Social, DateTimeOffset Revision);
    private record Progress(string State,string Note);
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private string? Root => config["Studio:Directory"];
    private string Folder => Path.Combine(Root!,user.CompanyId!.Value.ToString("N"));
    private static readonly SemaphoreSlim Gate=new(1);
    private static T Read<T>(string file) => JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(file),Json)!;
    private IEnumerable<(Job job, Progress progress)> Jobs()
    {
        if(!Directory.Exists(Folder)) yield break;
        foreach(var dir in Directory.EnumerateDirectories(Folder))
        {
            var request=Path.Combine(dir,"request.json");
            if(!System.IO.File.Exists(request)) continue;
            var state=Path.Combine(dir,"status.json");
            yield return (Read<Job>(request),System.IO.File.Exists(state)? Read<Progress>(state):new Progress("queued","Đang chờ máy dựng"));
        }
    }

    [HttpGet]
    public IActionResult List()
    {
        if(!user.CompanyId.HasValue) return Forbid();
        if(string.IsNullOrWhiteSpace(Root)) return Ok(new {online=false,jobs=Array.Empty<object>(),configured=false});
        var online=System.IO.File.GetLastWriteTimeUtc(Path.Combine(Root,"heartbeat"))>DateTime.UtcNow.AddSeconds(-25);
        return Ok(new {online,configured=true,jobs=Jobs().OrderByDescending(x=>x.job.Created)
            .Select(x=>new {x.job.Id,x.job.Item,x.job.Created,x.job.Mode,x.job.Headline,x.job.Template,
                x.job.Lines,x.job.ApprovedPreview,x.progress.State,x.progress.Note})});
    }

    [HttpPost, Authorize(Policy=Permissions.MarketingManage)]
    public async Task<IActionResult> Queue(Spec spec,CancellationToken ct)
    {
        if(!user.CompanyId.HasValue || !user.UserId.HasValue) return Forbid();
        if(string.IsNullOrWhiteSpace(Root))return StatusCode(503,new {message="Chưa kết nối thư mục máy dựng."});
        if(spec.Template is not ("product" or "repair" or "education") ||
            string.IsNullOrWhiteSpace(spec.Headline) || spec.Headline.Length>78 ||
            spec.Lines.Length is <1 or >60 || spec.Lines.Any(x=>x==null || string.IsNullOrWhiteSpace(x.Display) ||
            string.IsNullOrWhiteSpace(x.Spoken) || x.Display.Length>60 || x.Spoken.Length>120 ||
            x.Display.Any(char.IsControl) || x.Spoken.Any(char.IsControl)))
            return BadRequest(new {message="Cần 1–60 câu. Mỗi câu tối đa 60 ký tự phụ đề và 120 ký tự lời đọc."});

        await Gate.WaitAsync(ct);
        try
        {
            var item=await db.MarketingEntries.SingleOrDefaultAsync(e=>e.Id==spec.Item && e.Kind=="item" && e.State!="archived"
                && db.MarketingEntries.Any(g=>g.Id==e.CampaignId && g.State=="active"),ct);
            if(item==null)return BadRequest(new {message="Hãy chọn nội dung trong chiến dịch đang hoạt động."});
            var jobs=Jobs().Where(x=>x.job.Item==item.Id).ToList();
            if(jobs.Any(x=>x.progress.State is not ("review" or "failed")))
                return Conflict(new {message="Nội dung này đã có trong hàng đợi."});
            if(spec.ApprovedPreview.HasValue && !jobs.Any(x=>x.job.Id==spec.ApprovedPreview && x.job.Mode=="preview" &&
                x.progress.State=="review" && x.job.Revision==item.UpdatedAtUtc && x.job.Headline==spec.Headline &&
                x.job.Template==spec.Template && x.job.Lines.SequenceEqual(spec.Lines)))
                return Conflict(new {message="Nội dung đã thay đổi. Hãy dựng và kiểm tra lại bản thử."});

            var id=Guid.NewGuid();
            var dir=Path.Combine(Folder,id.ToString("N"));
            Directory.CreateDirectory(dir);
            var job=new Job(id,item.Id,user.UserId,DateTimeOffset.UtcNow,spec.ApprovedPreview.HasValue?"master":"preview",
                spec.Template,spec.Headline,spec.Lines,spec.ApprovedPreview,item.Social,item.UpdatedAtUtc);
            var target=Path.Combine(dir,"request.json");
            await System.IO.File.WriteAllTextAsync(target+".tmp",JsonSerializer.Serialize(job,Json),ct);
            System.IO.File.Move(target+".tmp",target);
            return Ok(new {id});
        }
        finally { Gate.Release(); }
    }

    [HttpGet("{id:guid}/{name}")]
    public IActionResult Download(Guid id,string name)
    {
        if(!user.CompanyId.HasValue || string.IsNullOrWhiteSpace(Root))return NotFound();
        var mime=name switch {
            "video.mp4"=>"video/mp4","thumbnail.jpg"=>"image/jpeg","report.json"=>"application/json",
            "video.srt"=>"application/x-subrip","social.txt"=>"text/plain; charset=utf-8",_=>null};
        var dir=Path.Combine(Folder,id.ToString("N"));
        var status=Path.Combine(dir,"status.json");
        if(mime==null||!System.IO.File.Exists(status)||Read<Progress>(status).State!="review")return NotFound();
        Response.Headers.CacheControl="private, no-store";
        return PhysicalFile(Path.Combine(dir,name),mime,enableRangeProcessing:true);
    }
}