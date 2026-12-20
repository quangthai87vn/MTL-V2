using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Persistence;
using Config = MTL.Domain.Integrations.StaffBot;

namespace MTL.Api.StaffBot;

public sealed class BotSender(AppDbContext db, ZaloBotApi api, IDataProtectionProvider keys)
{
    // Claim is durable before HTTP. An interrupted attempt may already have reached Zalo.
    public async Task<bool> Once(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var jobs = db.BotMessages.IgnoreQueryFilters();
        await jobs.Where(j => j.Status == "Processing" && j.Due < now)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, "Unverified")
                .SetProperty(j => j.Error, "ZALO_DELIVERY_UNVERIFIED")
                .SetProperty(j => j.Detail, "Tác vụ bị gián đoạn. Kiểm tra nhóm trước khi gửi lại."), ct);

        BotMessage? job;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            job = (await db.BotMessages.FromSqlInterpolated($"""
                SELECT m.* FROM "BotMessages" m
                WHERE m."Status" IN ('Pending','RetryScheduled') AND m."Due" <= {now}
                AND NOT EXISTS (SELECT 1 FROM "BotMessages" earlier
                  WHERE earlier."CompanyId"=m."CompanyId" AND earlier."Destination"=m."Destination"
                    AND earlier."DocumentId"=m."DocumentId" AND earlier."Id"<m."Id"
                    AND earlier."Status" NOT IN ('Sent','Cancelled'))
                ORDER BY m."Id" LIMIT 1 FOR UPDATE OF m SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct)).SingleOrDefault();
            if (job == null) return false;
            job.Status = "Processing";
            job.Due = now.AddMinutes(2);
            job.Attempts++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        var b = await db.StaffBots.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.CompanyId == job.CompanyId, ct);
        if (!CanSend(b, job) || job.Kind=="Assistant" && (job.Created < DateTimeOffset.UtcNow.AddMinutes(-5) ||
            !await db.VoiceRecords.IgnoreQueryFilters().AnyAsync(r=>r.CompanyId==job.CompanyId &&
                r.Id==job.DocumentId && r.Destination==job.Destination &&
                db.VoiceRecords.IgnoreQueryFilters().Any(l=>l.CompanyId==r.CompanyId && l.State=="Active" &&
                    l.Kind=="Link" && l.Version==r.LinkVersion && l.Actor==r.Actor && l.Destination==r.Destination),ct)))
        {
            job.Status = "Cancelled";
            job.Detail = "Cấu hình đã tắt hoặc thay đổi nhóm.";
            job.Payload = "";
            await db.SaveChangesAsync(ct);
            return true;
        }
        try
        {
            var text = Text(job, b, keys);
            var token = BotSecrets.Open(keys, b).Token;
            job.MessageId = await api.Send(token, b.Chat!, text, ct);
            job.Sent = DateTimeOffset.UtcNow;
            job.Status = "Sent";
            job.Detail = job.Error = null;
            job.ApiCode = null;
        }
        catch (BotFault e)
        {
            job.Error = e.Code;
            job.ApiCode = e.Original;
            job.Detail = e.Message;
            job.Status = e.Uncertain ? "Unverified" : e.Retry && job.Attempts < 4 ? "RetryScheduled" : "Failed";
            job.Due = DateTimeOffset.UtcNow.AddSeconds(15 * Math.Pow(2, Math.Min(job.Attempts - 1, 5)));
        }
        catch (Exception)
        {
            job.Status = "Unverified";
            job.Error = "ZALO_DELIVERY_UNVERIFIED";
            job.Detail = "Kiểm tra bộ khóa bảo vệ, nhật ký trạm và nhóm trước khi gửi lại.";
        }
        if(job.Kind=="Assistant" && job.Status!="RetryScheduled")job.Payload="";
        await using var finish = await db.Database.BeginTransactionAsync(CancellationToken.None);
        if (job.Status == "Sent" && job.Kind == "Test")
            await db.StaffBots.IgnoreQueryFilters().Where(x => x.CompanyId == b.CompanyId && x.Destination == job.Destination)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Tested, true)
                    .SetProperty(x => x.Revision, Guid.NewGuid()), CancellationToken.None);
        if (job.Error is "ZALO_INVALID_TOKEN" or "ZALO_SEND_PERMISSION_DENIED" or "ZALO_QUOTA_EXCEEDED" or "ZALO_GROUP_NOT_FOUND")
            await db.StaffBots.IgnoreQueryFilters().Where(x => x.CompanyId == b.CompanyId && x.Destination == job.Destination)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false).SetProperty(x => x.Tested, false)
                    .SetProperty(x => x.Connected, job.Error != "ZALO_INVALID_TOKEN")
                    .SetProperty(x => x.Revision, Guid.NewGuid()), CancellationToken.None);
        await db.SaveChangesAsync(CancellationToken.None);
        await finish.CommitAsync(CancellationToken.None);
        return true;
    }

    public static bool CanSend(Config b, BotMessage j) => b.CompanyId == j.CompanyId &&
        b.Destination == j.Destination && b.Connected && b.Groups && b.Chat != null &&
        (j.Kind == "Test" || b.Enabled && b.Tested && (j.Kind == "Assistant" || b.Options.Allows(j.Kind)));

    public static string Text(BotMessage job, Config b, IDataProtectionProvider keys)
    {
        if (job.Kind == "Test")
            return $"✅ KẾT NỐI THÀNH CÔNG\n\n🏢 {job.GroupName.ToUpperInvariant()}\n🤖 {b.Name}\n🔔 Hệ thống thông báo nội bộ đã sẵn sàng.";
        var raw = BotOutbox.PayloadKey(keys, b.CompanyId).Unprotect(job.Payload);
        if (job.Kind == "Assistant") return raw;
        if (job.Kind == "Daily")
            return JsonSerializer.Deserialize<DailyReport>(raw)!.Render(b.Options.Money);
        var saved = JsonSerializer.Deserialize<BotPayload>(raw)!;
        var options = b.Options;
        return saved.Data.Render(options with {
            Money = options.Money && saved.Allowed.Money, Link = options.Link && saved.Allowed.Link,
            Products = options.Products && saved.Allowed.Products, Services = options.Services && saved.Allowed.Services
        });
    }
}

public sealed class BotWorker(IServiceScopeFactory scopes, ILogger<BotWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(SendLoop(stoppingToken), DailyReport.Run(scopes, logger, stoppingToken));

    private async Task SendLoop(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool worked;
                await using (var scope = scopes.CreateAsyncScope())
                    worked = await scope.ServiceProvider.GetRequiredService<BotSender>().Once(stoppingToken);
                await Task.Delay(worked ? 350 : 4000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                logger.LogWarning("Không xử lý được hàng đợi Zalo Bot. Kiểm tra PostgreSQL và migration.");
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
    }
}
