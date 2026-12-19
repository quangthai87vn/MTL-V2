using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using MTL.Infrastructure.Security;

namespace MTL.Api;

internal record JobUser(Guid? CompanyId, Guid? UserId) : ICurrentUser
{
    public string? Email => null;
    public bool IsAuthenticated => UserId != null;
}

// Only GET requests are replayable. Do not reuse the body or repeat any Woo write.
public sealed class WooReads : DelegatingHandler
{
    public Func<CancellationToken, Task>? Retrying { get; set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get) return await base.SendAsync(request, ct);
        for (int attempt = 0; ; attempt++)
        {
            var delay = TimeSpan.FromMilliseconds(500 * (1 << attempt) + Random.Shared.Next(300));
            try
            {
                using var copy = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
                foreach (var h in request.Headers) copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
                var res = await base.SendAsync(copy, ct);
                if (attempt >= 2 || (int)res.StatusCode is not (429 or 502 or 503 or 504)) return res;
                var after = res.Headers.RetryAfter;
                var wait = after?.Delta ?? after?.Date - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.FromMinutes(3)) return res;
                if (wait > delay) delay = wait.Value;
                res.Dispose();
            }
            catch (HttpRequestException) when (attempt < 2 && !ct.IsCancellationRequested) { }
            if (Retrying != null) await Retrying(ct);
            await Task.Delay(delay, ct);
        }
    }
}

public sealed class WooWorker(IServiceScopeFactory scopes, IHttpMessageHandlerFactory handlers,
    IHubContext<WooProgressHub> hub, ILogger<WooWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var opts = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stale = DateTimeOffset.UtcNow.AddSeconds(-45);
                var job = await db.SyncJobs.IgnoreQueryFilters().AsNoTracking()
                    .Where(j => j.Type == WooJobs.Kind && j.ExternalId == WooJobs.Key && !j.IsDeleted &&
                        (j.Status == SyncJobStatus.Queued || j.Status == SyncJobStatus.CancelRequested || j.UpdatedAtUtc < stale))
                    .OrderBy(j => j.CreatedAtUtc).FirstOrDefaultAsync(stoppingToken);
                if (job != null)
                {
                    var actor = new JobUser(job.CompanyId, job.CreatedByUserId);
                    await using var data = new AppDbContext(opts, actor);
                    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    await using var runner = new WooRunner(data, actor, job, async () =>
                    {
                        try { await hub.Clients.User(actor.UserId!.Value.ToString()).SendAsync("WooChanged", job.Id, stoppingToken); }
                        catch (Exception e) { logger.LogWarning("Woo notify {Job} {Error}", job.Id, e.GetType().Name); }
                    });
                    if (await runner.Claim(stoppingToken))
                    {
                        var pulse = Pulse(opts, actor, job, cancel);
                        try
                        {
                            using var client = new HttpClient(new WooReads
                            {
                                InnerHandler = handlers.CreateHandler("WooWorker"),
                                Retrying = runner.Retry
                            })
                            { Timeout = TimeSpan.FromMinutes(4) };
                            client.DefaultRequestHeaders.UserAgent.ParseAdd("MTL-V2/1.0");
                            var service = new WooProductSyncService(client, data, scope.ServiceProvider.GetRequiredService<ISecretProtector>(), actor);
                            await runner.Run(service, cancel.Token, stoppingToken);
                        }
                        finally { await cancel.CancelAsync(); await pulse; }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogError("Woo worker {Error}", e.GetBaseException().GetType().Name); }
            await Task.Delay(2000, stoppingToken);
        }
    }

    private static async Task Pulse(DbContextOptions<AppDbContext> opts, JobUser actor, SyncJob job, CancellationTokenSource cancel)
    {
        try
        {
            await using var db = new AppDbContext(opts, actor);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
            while (await timer.WaitForNextTickAsync(cancel.Token))
            {
                var n = await db.SyncJobs.Where(j => j.Id == job.Id && j.AttemptCount == job.AttemptCount &&
                    (j.Status == SyncJobStatus.Running || j.Status == SyncJobStatus.Retrying))
                    .ExecuteUpdateAsync(u => u.SetProperty(j => j.UpdatedAtUtc, DateTimeOffset.UtcNow), cancel.Token);
                if (n == 0) { await cancel.CancelAsync(); break; }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception) { await cancel.CancelAsync(); throw; }
    }
}

public sealed class WooRunner(AppDbContext db, ICurrentUser actor, SyncJob job, Func<Task> notify) : IAsyncDisposable
{
    private readonly long key = BitConverter.ToInt64(job.Id.ToByteArray());
    private bool locked;
    public async ValueTask DisposeAsync()
    {
        if (!locked) return;
        try { await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({key})"); }
        finally { locked = false; await db.Database.CloseConnectionAsync(); }
    }
    private WooBatch batch = WooBatch.Parse(job);
    private IQueryable<SyncJob> Owned => db.SyncJobs.Where(j => j.Id == job.Id && j.ExternalId == WooJobs.Key && j.AttemptCount == job.AttemptCount);
    private string committed = job.DetailsJson!;
    public async Task<bool> Claim(CancellationToken ct)
    {
        // A session lock also excludes a paused worker whose lease has expired.
        await db.Database.OpenConnectionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({key}) AS \"Value\"").SingleAsync(ct))
        {
            await db.Database.CloseConnectionAsync();
            return false;
        }
        locked = true;
        var stale = DateTimeOffset.UtcNow.AddSeconds(-45);
        var now = DateTimeOffset.UtcNow;
        var n = await Owned.Where(j => j.Status == SyncJobStatus.Queued || j.Status == SyncJobStatus.CancelRequested || j.UpdatedAtUtc < stale)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.AttemptCount, j => j.AttemptCount + 1)
                .SetProperty(j => j.StartedAtUtc, j => j.StartedAtUtc ?? now)
                .SetProperty(j => j.UpdatedAtUtc, now)
                .SetProperty(j => j.Status, j => j.Status == SyncJobStatus.CancelRequested ? j.Status : SyncJobStatus.Running), ct);
        if (n != 1) { await DisposeAsync(); return false; }
        job.AttemptCount++;
        job.StartedAtUtc ??= now;
        return true;
    }

    public async Task Retry(CancellationToken ct)
    {
        batch.Retries++;
        await Save(SyncJobStatus.Retrying, ct);
        await notify();
    }

    private Task Checkpoint(bool done, CancellationToken ct) => Save(!done ? SyncJobStatus.Running :
        batch.Errors.Count == 0 && batch.ErrorCode == null ? SyncJobStatus.Succeeded : batch.Updated + batch.Created + batch.Skipped > 0 ?
        SyncJobStatus.PartiallySucceeded : SyncJobStatus.Failed, ct);

    private async Task Save(SyncJobStatus status, CancellationToken ct)
    {
        var end = status is SyncJobStatus.Succeeded or SyncJobStatus.Failed or SyncJobStatus.PartiallySucceeded or SyncJobStatus.Cancelled;
        var now = DateTimeOffset.UtcNow;
        if (end && batch.Errors.Count > 0)
        {
            batch.ErrorCode ??= batch.Errors[0].Code;
            batch.ErrorMessage ??= batch.Errors[0].Message;
        }
        var json = JsonSerializer.Serialize(batch);
        var n = await Owned.Where(j => status == SyncJobStatus.Cancelled || j.Status != SyncJobStatus.CancelRequested)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, status).SetProperty(j => j.DetailsJson, json)
                .SetProperty(j => j.ProcessedCount, batch.Processed).SetProperty(j => j.FailedCount, batch.Errors.Count)
                .SetProperty(j => j.Error, batch.ErrorMessage).SetProperty(j => j.UpdatedAtUtc, now)
                .SetProperty(j => j.CompletedAtUtc, end ? now : null).SetProperty(j => j.ExternalId, end ? null : WooJobs.Key), ct);
        if (n == 0) throw new OperationCanceledException();
        if (status == SyncJobStatus.Succeeded && batch.Mode is "full" or "quick")
            await db.WooCommerceConnections.ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSuccessfulSyncAtUtc, now).SetProperty(c => c.LastError, (string?)null), ct);
    }

    public async Task Run(WooProductSyncService service, CancellationToken ct, CancellationToken shutdown = default)
    {
        try
        {
            if (job.AttemptCount > 1 && batch.Direction == "pull") { batch.Page = 0; batch.LastPageFirstId = null; }
            await Save(SyncJobStatus.Running, ct);
            await notify();
            bool done;
            do
            {
                ct.ThrowIfCancellationRequested();
                if (await Owned.AnyAsync(j => j.Status == SyncJobStatus.CancelRequested, ct)) throw new OperationCanceledException();
                db.ChangeTracker.Clear();
                if (batch.Direction == "pull")
                    done = await service.PullBatchAsync(batch, job.StartedAtUtc!.Value, Checkpoint, ct);
                else
                {
                    var target = batch.Targets[batch.Processed];
                    batch.Current = target.Sku;
                    WooSyncIssue? issue;
                    try
                    {
                        var controller = new ProductsController(db, actor, service);
                        var result = await controller.SendExistingAsync(target.Id, batch.Mode, batch.TraceId, ct, target.Token);
                        issue = result.Issue;
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) { issue = WooSyncIssue.From(e); }
                    if (issue != null) batch.Errors.Add(new(target.WooId, target.Id, target.Sku, issue.Code, issue.Message, DateTimeOffset.UtcNow));
                    else if (target.WooId == null) batch.Created++;
                    else batch.Updated++;
                    done = batch.Processed == batch.Targets.Count;
                    // A remote write cannot be rolled back. Keep its confirmed outcome on a concurrent stop.
                    committed = JsonSerializer.Serialize(batch);
                    await Checkpoint(done, ct);
                }
                committed = JsonSerializer.Serialize(batch);
                await notify();
            } while (!done);
        }
        catch (Exception e) when (!shutdown.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            batch = JsonSerializer.Deserialize<WooBatch>(committed)!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (await Owned.AnyAsync(j => j.Status == SyncJobStatus.CancelRequested, limit.Token))
                await Save(SyncJobStatus.Cancelled, limit.Token);
            else if (!ct.IsCancellationRequested)
            {
                var issue = WooSyncIssue.From(e, batch.Direction == "pull");
                batch.ErrorCode = issue.Code;
                batch.ErrorMessage = issue.Message;
                await Save(batch.Processed > 0 ? SyncJobStatus.PartiallySucceeded : SyncJobStatus.Failed, limit.Token);
            }
            await notify();
        }
    }
}
