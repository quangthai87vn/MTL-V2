using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Config = MTL.Domain.Integrations.StaffBot;

namespace MTL.Api.StaffBot;

public sealed record DailyReport(DateOnly Date, string Time, decimal? Revenue, decimal? Collected,
    decimal? Outstanding, int Received, int Completed, int Delivered)
{
    private static readonly TimeSpan Vietnam = TimeSpan.FromHours(7);
    internal static DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(Vietnam).Date);
    internal static bool ValidTime(string? time) =>
        TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static DateTimeOffset Cutoff(DateOnly day, string time) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture)), Vietnam)
            .ToUniversalTime();

    // This date belongs to the server. Enabling after the cutoff must not send a surprise report.
    public static BotOptions Schedule(Config bot, bool enabled, BotOptions next, DateTimeOffset now)
    {
        if (!enabled || !next.Daily) return next with { DailyFrom = null };
        if (bot.Enabled && bot.Options.Daily && next.DailyTime == bot.Options.DailyTime)
            return next with { DailyFrom = bot.Options.DailyFrom };
        var day = Day(now);
        return next with { DailyFrom = now > Cutoff(day, next.DailyTime) ? day.AddDays(1) : day };
    }

    internal string Render(bool money)
    {
        var lines = new List<string> { $"📊 TỔNG KẾT NGÀY {Date:dd/MM/yyyy}", $"Tính đến {Time} · Giờ Việt Nam" };
        if (money && Revenue is decimal revenue && Collected is decimal collected && Outstanding is decimal debt)
        {
            lines.AddRange(["", $"Doanh thu trong ngày: {BotSnapshot.Vnd(revenue)}",
                $"Thực thu trong ngày: {BotSnapshot.Vnd(collected)}", $"Công nợ phải thu sau giao: {BotSnapshot.Vnd(debt)}"]);
        }
        lines.AddRange(["", "🔧 SỬA CHỮA TRONG NGÀY", $"Tiếp nhận: {Received} máy",
            $"Sửa xong: {Completed} máy", $"Đã trả khách: {Delivered} máy"]);
        return string.Join("\n", lines);
    }

    private sealed class CompanyScope(Guid company) : ICurrentUser
    {
        public Guid? CompanyId => company;
        public Guid? UserId => null;
        public string? Email => null;
        public bool IsAuthenticated => false;
    }

    // Separate loop so a report query never holds up delivery of invoice notifications.
    internal static async Task Run(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var db = services.GetRequiredService<AppDbContext>();
                var now = DateTimeOffset.UtcNow;
                var key = Key(Day(now));
                var bots = await db.StaffBots.IgnoreQueryFilters().AsNoTracking()
                    .Where(b => b.Enabled && b.Tested && b.Connected && b.Groups && b.Chat != null &&
                        !db.BotMessages.Any(m => m.CompanyId == b.CompanyId && m.EventKey == key))
                    .Select(b => new { b.CompanyId, b.Options }).ToListAsync(ct);
                foreach (var bot in bots)
                {
                    if (!Due(bot.Options, now)) continue;
                    try
                    {
                        // Preserve EF company filters for every financial and device query.
                        await using var tenant = new AppDbContext(services.GetRequiredService<DbContextOptions<AppDbContext>>(),
                            new CompanyScope(bot.CompanyId));
                        await Queue(tenant, services.GetRequiredService<IFinancialDocumentPaymentGateway>(),
                            services.GetRequiredService<IDataProtectionProvider>(), now, ct);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        logger.LogWarning("Không lập được báo cáo ngày Zalo cho công ty {CompanyId}. Sẽ thử lại.", bot.CompanyId);
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Không kiểm tra được lịch báo cáo ngày Zalo. Sẽ thử lại.");
            }
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
        }
    }

    private static string Key(DateOnly day) => $"Daily:{day:yyyyMMdd}";
    private static bool Due(BotOptions options, DateTimeOffset now) =>
        options.Daily && ValidTime(options.DailyTime) && !(options.DailyFrom > Day(now)) &&
        now >= Cutoff(Day(now), options.DailyTime);

    public static async Task<bool> Queue(AppDbContext db, IFinancialDocumentPaymentGateway gateway,
        IDataProtectionProvider keys, DateTimeOffset now, CancellationToken ct)
    {
        var date = Day(now);
        var key = Key(date);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var bot = await db.StaffBots.AsNoTracking().SingleOrDefaultAsync(ct);
        if (bot == null || !Due(bot.Options, now) || await db.BotMessages.AnyAsync(m => m.EventKey == key, ct))
            return false;
        var job = new BotMessage {
            CompanyId = bot.CompanyId, Destination = bot.Destination, DocumentId = Guid.NewGuid(),
            EventKey = key, Number = $"Tổng kết {date:dd/MM/yyyy}", Kind = "Daily", Actor = "Hệ thống",
            GroupName = bot.GroupName ?? "", Created = now, Due = now
        };
        if (!BotSender.CanSend(bot, job)) return false;
        var report = await new ReportsController(db, gateway).DailyBotReport(date, bot.Options.DailyTime,
            Cutoff(date, "00:00"), Cutoff(date, bot.Options.DailyTime), bot.Options.Money, ct);
        job.Payload = BotOutbox.PayloadKey(keys, bot.CompanyId).Protect(JsonSerializer.Serialize(report));
        // The company/event unique index also guards concurrent workers and restarts.
        db.BotMessages.Add(job);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
