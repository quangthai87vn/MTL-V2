using System.Security.Claims;
using System.Text.Json;

namespace MTL.Api.Exports;

internal sealed class Job(Access access, ExportRequest request, string root)
{
    internal readonly Guid Id = Guid.NewGuid();
    internal readonly Access Access = access;
    internal readonly ExportRequest Request = request;
    internal readonly DateTimeOffset Created = DateTimeOffset.UtcNow;
    internal DateTimeOffset? Finished;
    internal string Path => System.IO.Path.Combine(root, "job-" + Id.ToString("N") + ".xlsx");
    internal string Name => $"MTL_{Request.Label}_{Created.ToOffset(TimeSpan.FromHours(7)):yyyyMMdd_HHmmss}.xlsx";
    internal volatile string State = "queued";
    internal int Count;
    internal object Info => new { id = Id, state = State, name = Name, count = Count };
}

public sealed class ExcelJobs(IServiceScopeFactory factory, IHttpContextAccessor accessor, ILogger<ExcelJobs> logger) : BackgroundService
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "mtl-excel-" + Guid.NewGuid().ToString("N"));
    private readonly List<Job> jobs = [];
    internal Job? Add(Access access, ExportRequest request)
    {
        lock (jobs)
        {
            var same = jobs.FirstOrDefault(x => x.Access == access && x.State is "queued" or "running" &&
                JsonSerializer.Serialize(x.Request) == JsonSerializer.Serialize(request));
            if (same != null) return same;
            if (jobs.Count >= 80 || jobs.Count(x => x.Access.User == access.User && x.State is "queued" or "running") >= 3) return null;
            var job = new Job(access, request, root);
            jobs.Add(job);
            return job;
        }
    }
    internal Job? Get(Guid id)
    {
        lock (jobs) return jobs.FirstOrDefault(x => x.Id == id);
    }

    private void ExpireFiles()
    {
        // Each process owns its random directory. Do not delete another running instance's scratch data.
        foreach (var job in jobs.Where(x => x.Finished < DateTimeOffset.UtcNow.AddMinutes(-20)).ToList())
        {
            try { File.Delete(job.Path); jobs.Remove(job); }
            catch (IOException) { /* retry next tick */ }
        }
    }
    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        lock (jobs)
        {
            foreach (var job in jobs)
                try { File.Delete(job.Path); } catch (IOException) { }
        }
        try { Directory.Delete(root); } catch (IOException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        while (!stoppingToken.IsCancellationRequested)
        {
            Job? job;
            lock (jobs)
            {
                ExpireFiles();
                job = jobs.FirstOrDefault(x => x.State == "queued");
            }
            if (job == null) { await Task.Delay(750, stoppingToken); continue; }
            job.State = "running";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(6));
                await using var scope = factory.CreateAsyncScope();
                var sp = scope.ServiceProvider;
                var a = job.Access;
                accessor.HttpContext = new DefaultHttpContext
                {
                    RequestServices = sp,
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("company_id", a.Company.ToString()), new Claim(ClaimTypes.NameIdentifier, a.User.ToString())], "Export"))
                };
                if (a != await Access.Read(sp, a.User, a.Company, job.Request.Kind)) throw new UnauthorizedAccessException();
                using var book = new Workbook(root);
                job.Count = await sp.GetRequiredService<Lists>().Run(job.Request, a, book, timeout.Token);
                if (job.Count > 0) book.Save(job.Path);
                job.State = job.Count > 0 ? "ready" : "EXCEL_EMPTY";
            }
            catch (Exception e)
            {
                job.State = e switch { UnauthorizedAccessException => "EXCEL_DENIED", OperationCanceledException => "EXCEL_TIMEOUT", _ => "EXCEL_FAILED" };
                logger.LogWarning("Excel {Job} {Error} {Type} {Stack}", job.Id, job.State, e.GetType().Name, e.StackTrace);
            }
            finally { accessor.HttpContext = null; lock (jobs) job.Finished = DateTimeOffset.UtcNow; }
        }
    }
}
