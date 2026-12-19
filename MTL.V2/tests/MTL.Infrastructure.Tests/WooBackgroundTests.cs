using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MTL.Api;
using MTL.Api.Controllers;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class WooProductCreationTests
{
    private sealed class CommandCount : DbCommandInterceptor
    {
        public int Count;
        public override System.Data.Common.DbCommand CommandInitialized(CommandEndEventData data, System.Data.Common.DbCommand cmd)
        {
            Count++;
            return cmd;
        }
    }

    private static WooJobsController Jobs(AppDbContext db, MTL.Infrastructure.Identity.ICurrentUser user)
    {
        var controller = new WooJobsController(db, user);
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("permission", "woocommerce.manage")], "Test"));
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal } };
        return controller;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CatalogJob_ResumeAndRead(bool stop)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture == null) return;
        await using var scope = fixture;
        var db = scope.Db;
        var user = scope.CurrentUser;
        var jobs = Jobs(db, user);
        var service = scope.CreateService(new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/categories")) return Json(HttpStatusCode.OK, Array.Empty<object>());
            var page = int.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(r.RequestUri.Query)["page"].ToString());
            var result = Json(HttpStatusCode.OK, new[] { PullRow(88000 + page, "resume-" + page) });
            result.Headers.Add("X-WP-Total", "2");
            result.Headers.Add("X-WP-TotalPages", "2");
            return result;
        }));
        var controller = new WooCommerceController(db, user, new PlaintextProtector(), service);
        Assert.IsType<AcceptedResult>(await controller.PullProducts(default, "quick"));
        async Task<SyncJob> Active() => await db.SyncJobs.AsNoTracking().SingleAsync(x => x.ExternalId == "woo:catalog:active");
        var job = await Active();
        Assert.Equal("full", WooBatch.Parse(job).Mode);
        var otherUser = new TestCurrentUser(user.CompanyId!.Value);
        var second = new WooCommerceController(db, otherUser, new PlaintextProtector(), service);
        Assert.IsType<ConflictObjectResult>(await second.PullProducts(default));
        db.ChangeTracker.Clear();
        Assert.IsType<NotFoundResult>(await Jobs(db, otherUser).Stop(job.Id, default));
        using var shutdown = new CancellationTokenSource();
        var hits = 0;
        await using (var runner = new WooRunner(db, user, job, async () =>
        {
            if (++hits != 2) return;
            var saved = await Active();
            Assert.Equal(50m, WooBatch.Parse(saved).Percent);
            if (stop) Assert.IsType<NoContentResult>(await jobs.Stop(job.Id, default));
            else shutdown.Cancel();
        }))
        {
            Assert.True(await runner.Claim(default));
            if (stop) await runner.Run(service, default);
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.Run(service, shutdown.Token, shutdown.Token));
        }
        Assert.Equal(1, await db.Products.CountAsync(x => x.Sku.StartsWith("resume-")));
        if (stop)
        {
            Assert.Equal(SyncJobStatus.Cancelled, (await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id)).Status);
            Assert.IsType<AcceptedResult>(await jobs.Retry(job.Id, new([]), default));
        }
        else
        {
            await db.SyncJobs.Where(x => x.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAtUtc, DateTimeOffset.UtcNow.AddMinutes(-2)));
        }
        var next = await Active();
        await using var resumed = new WooRunner(db, user, next, () => Task.CompletedTask);
        Assert.True(await resumed.Claim(default));
        await resumed.Run(service, default);
        var final = await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == next.Id);
        Assert.Equal(SyncJobStatus.Succeeded, final.Status);
        Assert.Equal(2, final.ProcessedCount);
        Assert.Equal(2, await db.Products.CountAsync(x => x.Sku.StartsWith("resume-")));
        Assert.IsType<OkObjectResult>(await jobs.Index(default, true, direction: "pull", search: "88001"));
        Assert.IsType<OkObjectResult>(await jobs.Detail(next.Id, default));
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
        var foreign = new TestCurrentUser(Guid.NewGuid());
        await using var tenant = new AppDbContext(options, foreign);
        await tenant.Database.UseTransactionAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(db.Database.CurrentTransaction!));
        Assert.IsType<NotFoundResult>(await Jobs(tenant, foreign).Detail(next.Id, default));
        await Jobs(db, otherUser).Read(default, next.Id);
        Assert.Null(WooBatch.Parse(await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == next.Id)).ReadAt);
        await jobs.Read(default, next.Id);
        Assert.NotNull(WooBatch.Parse(await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == next.Id)).ReadAt);
        Assert.IsType<AcceptedResult>(await controller.PullProducts(default, "quick"));
        Assert.Equal(WooBatch.Parse(final).Watermark?.AddMinutes(-5), WooBatch.Parse(await Active()).Since);
    }

    [Theory]
    [InlineData(2104)]
    [InlineData(5000)]
    [InlineData(10000)]
    public async Task CatalogJob_Load(int size)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture == null) return;
        await using var scope = fixture;
        var counter = new CommandCount();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(scope.Db.Database.GetDbConnection()).AddInterceptors(counter).Options;
        await using var db = new AppDbContext(options, scope.CurrentUser);
        await db.Database.UseTransactionAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(scope.Db.Database.CurrentTransaction!));
        var calls = 0;
        using var http = new HttpClient(new StubHandler(r =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, r.Method);
            if (r.RequestUri!.AbsolutePath.EndsWith("/categories")) return Json(HttpStatusCode.OK, Array.Empty<object>());
            int page = int.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(r.RequestUri.Query)["page"].ToString());
            int start = 100 * (page - 1);
            var rows = Enumerable.Range(start + 1, Math.Min(size - start, 100)).Select(i =>
            {
                var row = PullRow(900000 + i, "test-" + i);
                if (size == 2104 && i == 7) row.Remove("description");
                if (size == 2104 && i == 202) row["price"] = "-10";
                return row;
            }).ToArray();
            var result = Json(HttpStatusCode.OK, rows);
            result.Headers.Add("X-WP-Total", size.ToString());
            result.Headers.Add("X-WP-TotalPages", ((size + 99) / 100).ToString());
            return result;
        }));
        var service = new WooProductSyncService(http, db, new PlaintextProtector(), scope.CurrentUser);
        var controller = new WooCommerceController(db, scope.CurrentUser, new PlaintextProtector(), service);
        using var process = Process.GetCurrentProcess();
        var startCpu = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        Assert.IsType<AcceptedResult>(await controller.PullProducts(default));
        var job = await db.SyncJobs.AsNoTracking().SingleAsync(x => x.ExternalId == "woo:catalog:active");
        var runner = new WooRunner(db, scope.CurrentUser, job, () => Task.CompletedTask);
        Assert.True(await runner.Claim(default));
        Assert.False(await new WooRunner(db, scope.CurrentUser, job, () => Task.CompletedTask).Claim(default));
        await runner.Run(service, default);
        var saved = await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id);
        var report = WooBatch.Parse(saved);
        watch.Stop();
        process.Refresh();
        var line = $"items={size} saved={report.Created} errors={report.Errors.Count} status={saved.Status} wall_ms={watch.ElapsedMilliseconds} cpu_ms={(process.TotalProcessorTime - startCpu).TotalMilliseconds:F0} peak_rss_MiB={process.PeakWorkingSet64 / 1048576} db_commands={counter.Count} http={calls}";
        if (Environment.GetEnvironmentVariable("MTL_WOO_METRICS") is { } path) await File.AppendAllTextAsync(path, line + Environment.NewLine);
        Assert.True(report.Processed == size, line + " " + report.ErrorMessage);
        Assert.Equal(size == 2104 ? 2 : 0, report.Errors.Count);
        Assert.Equal(size - report.Errors.Count, report.Created);
        Assert.Equal(100m, report.Percent);
        Assert.Equal(size == 2104 ? SyncJobStatus.PartiallySucceeded : SyncJobStatus.Succeeded, saved.Status);
        Assert.Equal((size + 99) / 100 + 1, calls);
        if (size == 2104)
        {
            var jobs = Jobs(db, scope.CurrentUser);
            Assert.IsType<AcceptedResult>(await jobs.Retry(saved.Id, new([1]), default));
            var selected = await db.SyncJobs.AsNoTracking().SingleAsync(x => x.ExternalId == "woo:catalog:active");
            var selectedId = Assert.Single(WooBatch.Parse(selected).Include);
            Assert.Equal(report.Errors[1].WooId, selectedId);
            var retryService = scope.CreateService(new StubHandler(r =>
            {
                Assert.Contains("include=" + selectedId, r.RequestUri!.Query);
                return Json(HttpStatusCode.OK, new[] { PullRow((int)selectedId, "only-one") });
            }));
            await using var retryRunner = new WooRunner(scope.Db, scope.CurrentUser, selected, () => Task.CompletedTask);
            Assert.True(await retryRunner.Claim(default));
            await retryRunner.Run(retryService, default);
            Assert.Equal(SyncJobStatus.Succeeded, (await db.SyncJobs.AsNoTracking().SingleAsync(x => x.Id == selected.Id)).Status);
        }
    }

    [Theory]
    [InlineData(400, 1)]
    [InlineData(401, 1)]
    [InlineData(403, 1)]
    [InlineData(429, 3)]
    [InlineData(500, 1)]
    [InlineData(502, 3)]
    [InlineData(503, 3)]
    [InlineData(504, 3)]
    [InlineData(0, 3)]
    public async Task Reads_RetryOnlySafeFailures(int status, int expected)
    {
        int calls = 0;
        using var http = new HttpClient(new WooReads
        {
            InnerHandler = new StubHandler(r =>
            {
                calls++;
                if (status == 0 && calls < 3) throw new HttpRequestException();
                return Json(status == 0 ? HttpStatusCode.OK : (HttpStatusCode)status, new { });
            })
        });
        using var read = await http.GetAsync("https://example.test");
        Assert.Equal(expected, calls);
        if (status != 0)
        {
            using var post = await http.PostAsync("https://example.test", null);
            Assert.Equal(expected + 1, calls);
        }
    }
}
