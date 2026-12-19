using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using Npgsql;

namespace MTL.Api.Controllers;

[Authorize]
public sealed class WooProgressHub : Hub;

internal static class WooJobs
{
    public const string Key = "woo:catalog:active";
    public const string Kind = "WooCatalogV2";

    public static async Task<IActionResult> Enqueue(AppDbContext db, ICurrentUser user, WooBatch request, CancellationToken ct)
    {
        var company = user.CompanyId ?? throw new UnauthorizedAccessException();
        var actor = user.UserId ?? throw new UnauthorizedAccessException();
        if (!await db.WooCommerceConnections.AnyAsync(x => x.IsEnabled, ct))
            return WooSyncErrorsAttribute.Response(new("WOO_NOT_CONNECTED", "Hãy bật kết nối WooCommerce trước khi chạy.", 409));
        if (request.Mode == "quick" && request.Since == null)
        {
            var last = await LastPull(db, ct);
            if (last == null) request.Mode = "full";
            else request.Since = (WooBatch.Parse(last).Watermark ?? last.StartedAtUtc)?.AddMinutes(-5);
        }
        request.RequestedBy = await db.Users.Where(u => u.CompanyId == company && u.Id == actor)
            .Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? actor.ToString();
        var job = new SyncJob
        {
            CompanyId = company,
            CreatedByUserId = actor,
            Type = Kind,
            ExternalId = Key,
            Status = SyncJobStatus.Queued,
            DetailsJson = JsonSerializer.Serialize(request)
        };
        db.SyncJobs.Add(job);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            return WooSyncErrorsAttribute.Response(new("WOO_JOB_ACTIVE", "Công ty đang có tác vụ đồng bộ. Xem tiến trình trước khi thử lại.", 409));
        }
        return new AcceptedResult("/api/woo-jobs/" + job.Id, View(job));
    }

    public static Task<SyncJob?> LastPull(AppDbContext db, CancellationToken ct) =>
        db.SyncJobs.AsNoTracking().Where(x => x.Type == Kind && x.Status == SyncJobStatus.Succeeded &&
            (x.DetailsJson!.Contains("\"Mode\":\"full\"") || x.DetailsJson.Contains("\"Mode\":\"quick\"")))
        .OrderByDescending(x => x.CompletedAtUtc).FirstOrDefaultAsync(ct);

    public static object View(SyncJob job, bool detail = false)
    {
        var b = WooBatch.Parse(job);
        return new
        {
            jobId = job.Id,
            job.CompanyId,
            requestedByUserId = job.CreatedByUserId,
            b.RequestedBy,
            b.Mode,
            b.Direction,
            status = job.Status.ToString(),
            job.CreatedAtUtc,
            job.StartedAtUtc,
            job.CompletedAtUtc,
            lastHeartbeatUtc = job.UpdatedAtUtc,
            b.Total,
            b.Processed,
            b.Created,
            b.Updated,
            b.Skipped,
            b.BackedUp,
            failed = b.Errors.Count,
            percent = job.Status == SyncJobStatus.Succeeded ? 100 : b.Percent,
            b.Page,
            b.Pages,
            b.Current,
            b.Retries,
            b.ErrorCode,
            b.ErrorMessage,
            b.TraceId,
            b.ReadAt,
            errors = detail ? b.Errors : null
        };
    }
}

[ApiController, Authorize, Route("api/woo-jobs")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WooJobsController(AppDbContext db, ICurrentUser user) : ControllerBase
{
    private IQueryable<SyncJob> Mine => db.SyncJobs.Where(x => x.Type == WooJobs.Kind && x.CreatedByUserId == user.UserId);
    private bool Manage => User.HasClaim("permission", Permissions.WooCommerceManage);
    private bool Edit => User.HasClaim("permission", Permissions.ProductsManage);

    [HttpGet, WooSyncErrors]
    public async Task<IActionResult> Index(CancellationToken ct, bool history = false, int offset = 0, bool onlyErrors = false,
        DateTimeOffset? from = null, DateTimeOffset? until = null, string? status = null, string? person = null,
        string? direction = null, string? code = null, string? search = null)
    {
        if (!Manage && !Edit) return Forbid();
        var q = history && Manage ? db.SyncJobs.Where(x => x.Type == WooJobs.Kind) : Mine;
        if (onlyErrors) q = q.Where(x => x.FailedCount > 0 || x.Status == SyncJobStatus.Failed || x.Status == SyncJobStatus.PartiallySucceeded);
        if (from != null) q = q.Where(x => x.CreatedAtUtc >= from);
        if (until != null) q = q.Where(x => x.CreatedAtUtc < until);
        if (Enum.TryParse<SyncJobStatus>(status, out var filter)) q = q.Where(x => x.Status == filter);
        if (direction is "push" or "pull") q = q.Where(x => x.DetailsJson!.Contains("\"Direction\":\"" + direction + "\""));
        if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.DetailsJson!.Contains(code.ToUpper()));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().TrimStart('#').ToLowerInvariant();
            q = q.Where(x => x.DetailsJson!.ToLower().Contains(":\"" + term) || x.DetailsJson!.ToLower().Contains("\"sku\":\"" + term) ||
                x.DetailsJson.Contains("\"WooId\":" + term) || x.DetailsJson.Contains("\"" + term + "\":"));
        }
        if (!string.IsNullOrWhiteSpace(person))
            q = q.Where(x => db.Users.Any(u => u.CompanyId == x.CompanyId && u.Id == x.CreatedByUserId && u.FullName.ToLower().Contains(person.ToLower())));
        var ordered = q.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id);
        var list = await ordered.Skip(Math.Max(0, offset)).Take(history ? 50 : 12).ToListAsync(ct);
        var active = await db.SyncJobs.AsNoTracking().SingleOrDefaultAsync(x => x.ExternalId == WooJobs.Key, ct);
        var last = await WooJobs.LastPull(db, ct);
        var unread = await Mine.CountAsync(x => x.CompletedAtUtc != null && x.DetailsJson!.Contains("\"ReadAt\":null"), ct);
        if (!history && unread > 0 && list.Count >= 12)
        {
            var unreadRows = await Mine.AsNoTracking().Where(x => x.CompletedAtUtc != null && x.DetailsJson!.Contains("\"ReadAt\":null"))
                .OrderByDescending(x => x.CreatedAtUtc).Take(12).ToListAsync(ct);
            list = list.Concat(unreadRows).DistinctBy(j => j.Id).ToList();
        }
        var remaining = await db.Products.CountAsync(p => p.SyncState == MTL.Domain.Catalog.ProductSyncState.Failed || p.SyncState == MTL.Domain.Catalog.ProductSyncState.Conflict, ct);
        return Ok(new
        {
            remaining,
            items = list.Select(x => WooJobs.View(x)),
            unread,
            active = active == null ? null : WooJobs.View(active),
            last = last == null ? null : WooJobs.View(last)
        });
    }

    [HttpGet("{id:guid}"), WooSyncErrors]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        if (!Manage && !Edit) return Forbid();
        var job = await db.SyncJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Type == WooJobs.Kind && x.Id == id, ct);
        if (job == null || (!Manage && job.CreatedByUserId != user.UserId)) return NotFound();
        var b = WooBatch.Parse(job);
        var ids = b.Errors.Select(x => x.WooId).OfType<long>().ToArray();
        var links = await db.WooProductLinks.AsNoTracking().Where(x => ids.Contains(x.WooProductId))
            .Select(x => new { x.WooProductId, ProductId = (Guid?)x.ProductId, x.WooPermalink }).ToListAsync(ct);
        var store = await db.WooCommerceConnections.Select(x => x.BaseUrl).FirstOrDefaultAsync(ct);
        if (Uri.TryCreate(store, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0)
        {
            var site = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            foreach (var remoteId in ids.Distinct().Except(links.Select(l => l.WooProductId)).ToArray())
                links.Add(new { WooProductId = remoteId, ProductId = (Guid?)null, WooPermalink = (string?)$"{site}/wp-admin/post.php?post={remoteId}&action=edit" });
        }
        return Ok(new { job = WooJobs.View(job, true), links });
    }

    [HttpPost("read"), WooSyncErrors]
    public async Task<IActionResult> Read(CancellationToken ct, Guid? id = null)
    {
        var rows = await Mine.Where(x => (id == null || x.Id == id) && x.CompletedAtUtc != null && x.DetailsJson!.Contains("\"ReadAt\":null")).ToListAsync(ct);
        foreach (var row in rows)
        {
            var data = WooBatch.Parse(row);
            data.ReadAt = DateTimeOffset.UtcNow;
            row.DetailsJson = JsonSerializer.Serialize(data);
        }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/cancel"), WooSyncErrors]
    public async Task<IActionResult> Stop(Guid id, CancellationToken ct)
    {
        var rows = await Mine.Where(x => x.Id == id && x.ExternalId == WooJobs.Key)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SyncJobStatus.CancelRequested), ct);
        return rows == 1 ? NoContent() : NotFound();
    }

    public sealed record Selection(int[] Indices);
    [HttpPost("{id:guid}/retry"), WooSyncErrors]
    public async Task<IActionResult> Retry(Guid id, Selection input, CancellationToken ct)
    {
        var job = await db.SyncJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Type == WooJobs.Kind && x.Id == id && x.CompletedAtUtc != null, ct);
        if (job == null || (!Manage && job.CreatedByUserId != user.UserId)) return NotFound();
        var old = WooBatch.Parse(job);
        if (old.Direction == "pull" ? !Manage : !Edit) return Forbid();
        var errors = input.Indices.Distinct().Where(i => i >= 0 && i < old.Errors.Count).Select(i => old.Errors[i]).ToArray();
        if (errors.Length == 0 && (input.Indices.Length != 0 || job.Status == SyncJobStatus.Succeeded || job.Status != SyncJobStatus.Cancelled && old.Errors.Count > 0))
            return BadRequest(new { message = "Hãy chọn sản phẩm cần thử lại." });
        if (errors.Length == 0 && old.ErrorCode == "WOO_PAGE_CHANGED")
            return await WooJobs.Enqueue(db, user, new WooBatch(), ct);
        if (errors.Length == 0)
        {
            old.ErrorCode = old.ErrorMessage = null;
            old.ReadAt = null;
            old.TraceId = WooSyncIssue.Trace();
            if (old.Direction == "pull") { old.Page = 0; old.LastPageFirstId = null; }
            return await WooJobs.Enqueue(db, user, old, ct);
        }
        var b = new WooBatch { Mode = old.Direction == "push" ? old.Mode : "selected" };
        if (old.Direction == "pull")
        {
            b.Include = errors.Select(e => e.WooId).OfType<long>().Where(x => x > 0).Distinct().ToList();
            if (b.Include.Count == 0) return BadRequest(new { message = "Không có Woo ID hợp lệ để thử lại." });
            b.Total = b.Include.Count;
        }
        else
        {
            var ids = errors.Select(e => e.ProductId).OfType<Guid>().ToList();
            b.Targets = await Targets(db, ids, ct);
            b.Total = b.Targets.Count;
            if (b.Total == 0) return NotFound();
        }
        return await WooJobs.Enqueue(db, user, b, ct);
    }

    internal static Task<List<WooTarget>> Targets(AppDbContext db, List<Guid> ids, CancellationToken ct) =>
        db.Products.Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id)
            .Select(p => new WooTarget(p.Id, p.ConcurrencyToken, p.Sku, p.WooLink == null ? null : p.WooLink.WooProductId)).ToListAsync(ct);

    public sealed record EditGroup(Guid[] Ids);
    [Authorize(Policy = Permissions.ProductsManage), HttpPost("editing")]
    public async Task<IActionResult> Editing(EditGroup group, CancellationToken ct)
    {
        if (group.Ids.Length is 0 or > 500) return BadRequest();
        var ids = await db.Products.Where(x => group.Ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
        var keys = ids.Select(id => "edit:" + id).ToArray();
        var now = DateTimeOffset.UtcNow;
        var existing = await db.SyncJobs.Where(j => keys.Contains(j.ExternalId!)).Select(j => j.ExternalId).ToListAsync(ct);
        if (existing.Count > 0) await db.SyncJobs.Where(j => keys.Contains(j.ExternalId!)).ExecuteUpdateAsync(u => u.SetProperty(j => j.UpdatedAtUtc, now), ct);
        foreach (var key in keys.Except(existing))
            db.SyncJobs.Add(new SyncJob { CompanyId = user.CompanyId!.Value, ExternalId = key, Type = "WooEdit", Status = SyncJobStatus.Succeeded, CompletedAtUtc = now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" }) { db.ChangeTracker.Clear(); return Conflict(); }
        return NoContent();
    }
}
