using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Config = MTL.Domain.Integrations.StaffBot;
using static MTL.Api.StaffBot.ZaloBotApi;

namespace MTL.Api.StaffBot;

[ApiController, Route("api/staff-bot"), Authorize(Roles = SystemRoles.Administrator, Policy = Permissions.SettingsManage)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class StaffBotController(AppDbContext db, ICurrentUser user,
    IDataProtectionProvider keys, ZaloBotApi api) : ControllerBase
{
    Guid Company => user.CompanyId ?? throw new UnauthorizedAccessException();
    IQueryable<BotMessage> Messages => db.BotMessages.Where(m => m.CompanyId == Company);
    static string HookUrl(Config b) => $"https://admin.mtl.vn/api/staff-bot/webhook/{b.Hook:N}";
    static DateTimeOffset LocalDay(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue),
        TimeSpan.FromHours(7)).ToUniversalTime();
    static string? Short(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var clean = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean[..Math.Min(100, clean.Length)];
    }

    [HttpGet]
    public async Task<IActionResult> Settings(CancellationToken ct)
    {
        var b = await db.StaffBots.AsNoTracking().SingleOrDefaultAsync(ct);
        var day = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date);
        var today = LocalDay(day);
        var month = LocalDay(day.AddDays(1 - day.Day));
        var stats = await Messages.GroupBy(m => m.CompanyId).Select(g => new
        {
            today = g.Count(m => m.Sent >= today), month = g.Count(m => m.Sent >= month),
            pending = g.Count(m => m.Status == "Pending" || m.Status == "Processing" || m.Status == "RetryScheduled"),
            failed = g.Count(m => m.Status == "Failed"), uncertain = g.Count(m => m.Status == "Unverified"),
            last = g.Max(m => m.Sent)
        }).SingleOrDefaultAsync(ct);
        var test = b == null ? null : await Messages.Where(j => j.Kind == "Test" && j.Destination == b.Destination)
            .OrderByDescending(j => j.Id).Select(j => new { j.Status, j.Error, j.ApiCode, j.Detail }).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            revision = b?.Revision, botId = b?.BotId, name = b?.Name, plan = b?.Plan, groups = b?.Groups,
            connected = b?.Connected, checkedAt = b?.Checked, candidate = b?.Candidate, candidateName = b?.CandidateName,
            expires = b?.Expires, chat = b?.Chat, groupName = b?.GroupName, tested = b?.Tested ?? false,
            enabled = b?.Enabled ?? false, options = b?.Options ?? new BotOptions(), stats, test
        });
    }

    public sealed record Input(Guid? Revision = null, string? Token = null, string? Candidate = null,
        string? Name = null, bool Enabled = false, BotOptions? Options = null, bool ConfirmFirstWebhook = false);

    [HttpPost("actions/{command}")]
    public async Task<IActionResult> Action(string command, Input input, CancellationToken ct)
    {
        var b = await db.StaffBots.SingleOrDefaultAsync(ct);
        if (b?.Revision != input.Revision) return Conflict(new { message = "Cấu hình đã thay đổi. Tải lại trước khi tiếp tục." });
        if (b == null && command != "check") return BadRequest(new { message = "Hãy kiểm tra Bot Token trước." });
        var fresh = b == null;
        b ??= new Config { CompanyId = Company };
        var oldDestination = b.Destination;
        string? pairing = null;
        try
        {
            switch (command)
            {
                case "check":
                    var token = input.Token?.Trim();
                    if (string.IsNullOrEmpty(token))
                    {
                        if (fresh) throw BotFault.Token();
                        token = BotSecrets.Open(keys, b).Token;
                    }
                    var me = await api.Call(token, "getMe", new { }, ct);
                    var id = Field(me, "id");
                    if (id.Length == 0 || Field(me, "account_name").Length == 0) throw BotFault.Token();
                    if (await db.StaffBots.IgnoreQueryFilters().AnyAsync(x => x.CompanyId != Company && x.BotId == id, ct))
                        return Conflict(new { message = "Bot này đã được cấu hình tại đơn vị khác." });
                    if (!fresh && b.BotId != id && b.Chat != null)
                        return Conflict(new { message = "Ngắt kết nối nhóm trước khi đổi Bot." });
                    if (b.BotId != id) b.Hook = Guid.NewGuid();
                    var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    if (!fresh && b.BotId == id)
                    {
                        try { secret = BotSecrets.Open(keys, b).Secret; } catch (CryptographicException) { }
                    }
                    b.Credentials = new BotSecrets(token, secret).Seal(keys, Company);
                    b.BotId = id;
                    // Group mentions contain the display name, which can have multiple words.
                    b.Name = Short(Field(me, "display_name")) ?? Field(me, "account_name");
                    b.Plan = Field(me, "account_type");
                    b.Groups = Flag(me, "can_join_groups");
                    b.Connected = true;
                    b.Checked = DateTimeOffset.UtcNow;
                    if (!b.Groups || !string.IsNullOrWhiteSpace(input.Token))
                    {
                        b.Enabled = b.Tested = false;
                        b.Destination = Guid.NewGuid();
                        ClearCode(b);
                    }
                    if (fresh) db.StaffBots.Add(b);
                    break;
                case "pair":
                    if (!b.Connected || !b.Groups)
                        throw new BotFault("ZALO_GROUP_PERMISSION_DENIED", "Bot chưa có quyền tham gia nhóm. Kiểm tra Bot Creator và kết nối lại.");
                    if (b.Chat != null) return Conflict(new { message = "Hãy ngắt nhóm hiện tại trước." });
                    var credentials = BotSecrets.Open(keys, b);
                    if (input.ConfirmFirstWebhook)
                    {
                        var current = await api.Call(credentials.Token, "getMe", new { }, ct);
                        if (Field(current, "id") != b.BotId || !Flag(current, "can_join_groups"))
                            return Conflict(new { message = "Bot hoặc quyền tham gia nhóm đã thay đổi. Kiểm tra kết nối lại." });
                    }
                    try
                    {
                        // Always re-read after confirmation. A different webhook may now exist.
                        var info = await api.Call(credentials.Token, "getWebhookInfo", new { }, ct);
                        if (!info.TryGetProperty("url", out var url) || url.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                            throw new BotFault("ZALO_WEBHOOK_ERROR", "Không xác minh được webhook hiện tại. Cấu hình được giữ nguyên.");
                        if (Field(info, "url") is { Length: > 0 } existing && existing != HookUrl(b))
                            throw new BotFault("ZALO_WEBHOOK_ERROR", "Bot đang dùng webhook khác. MTL không ghi đè. Hãy kiểm tra hệ thống đang sử dụng Bot.");
                    }
                    catch (BotFault e) when (e.Code == WebhookNotFound)
                    {
                        if (!input.ConfirmFirstWebhook)
                            return Conflict(new { message = e.Message, code = e.Code, original = e.Original });
                    }
                    var result = await api.Call(credentials.Token, "setWebhook", new { url = HookUrl(b), secret_token = credentials.Secret }, ct);
                    if (Field(result, "url") != HookUrl(b) || !result.TryGetProperty("verification", out var verification) || !Flag(verification, "ok"))
                        throw new BotFault("ZALO_WEBHOOK_ERROR", "Chưa xác minh được webhook. Kiểm tra HTTPS và chuyển tiếp header qua Nginx.");
                    ClearCode(b);
                    pairing = $"MTL-{RandomNumberGenerator.GetInt32(100000, 1000000)}";
                    b.Code = keys.CreateProtector("MTL.StaffBot.pair.v1", Company.ToString("N")).Protect(pairing);
                    b.Expires = DateTimeOffset.UtcNow.AddMinutes(5);
                    break;
                case "confirm":
                    if (b.Candidate == null || b.Candidate != input.Candidate || b.Expires <= DateTimeOffset.UtcNow ||
                        string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new { message = "Kiểm tra tên nhóm và thời hạn mã ghép." });
                    b.Chat = b.Candidate;
                    b.Options = b.Options with { Daily = false, DailyFrom = null };
                    b.GroupName = Short(input.Name);
                    b.Enabled = b.Tested = false;
                    b.Destination = Guid.NewGuid();
                    ClearCode(b);
                    break;
                case "disconnect":
                    ClearCode(b);
                    b.Chat = b.GroupName = null;
                    b.Enabled = b.Tested = false;
                    b.Destination = Guid.NewGuid();
                    break;
                case "test":
                    if (!b.Connected || !b.Groups || b.Chat == null) return BadRequest(new { message = "Xác nhận nhóm trước khi gửi thử." });
                    if (await Messages.AnyAsync(m => m.Destination == b.Destination && m.Kind == "Test" &&
                        (m.Created > DateTimeOffset.UtcNow.AddSeconds(-30) || m.Status == "Processing" ||
                         m.Status == "Pending" || m.Status == "RetryScheduled"), ct))
                        return Conflict(new { message = "Vừa có yêu cầu gửi thử. Kiểm tra nhật ký và chờ 30 giây." });
                    var testId = Guid.NewGuid();
                    db.BotMessages.Add(new BotMessage { CompanyId = Company, Destination = b.Destination,
                        DocumentId = testId, EventKey = $"Test:{testId:N}", Kind = "Test", GroupName = b.GroupName!,
                        Actor = await db.Users.Where(u => u.Id == user.UserId && u.CompanyId == Company)
                            .Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "" });
                    break;
                case "save":
                    if (input.Enabled && (!b.Connected || b.Chat == null || !b.Tested || !b.Groups))
                        return BadRequest(new { message = "Chỉ bật sau khi xác nhận nhóm và gửi thử thành công." });
                    var options = input.Options ?? b.Options;
                    if (!DailyReport.ValidTime(options.DailyTime))
                        return BadRequest(new { message = "Chọn giờ báo cáo hợp lệ từ 00:00 đến 23:59." });
                    b.Options = DailyReport.Schedule(b, input.Enabled, options, DateTimeOffset.UtcNow);
                    if (b.Enabled && !input.Enabled) b.Destination = Guid.NewGuid();
                    b.Enabled = input.Enabled;
                    break;
                default: return NotFound();
            }
            b.Revision = Guid.NewGuid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            if (!fresh && (b.Destination != oldDestination || command == "save"))
            {
                var off = Kinds.Where(k => !b.Options.Allows(k)).ToArray();
                await Messages.Where(j => j.Destination == oldDestination &&
                    (j.Status == "Pending" || j.Status == "RetryScheduled") &&
                    (b.Destination != oldDestination || off.Contains(j.Kind)))
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, "Cancelled").SetProperty(j => j.Payload, ""), ct);
            }
            await tx.CommitAsync(ct);
            return Ok(new { pairing, revision = b.Revision });
        }
        catch (BotFault error)
        {
            if (command == "check" && !fresh && string.IsNullOrEmpty(input.Token) && error.Code == "ZALO_INVALID_TOKEN")
                await db.StaffBots.Where(x => x.Revision == input.Revision).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Enabled, false).SetProperty(x => x.Connected, false)
                    .SetProperty(x => x.Tested, false).SetProperty(x => x.Revision, Guid.NewGuid()), ct);
            return BadRequest(new { message = $"{error.Message} ({error.Code} {error.Original})", error.Code, error.Original });
        }
        catch (DbUpdateException) { return Conflict(new { message = "Cấu hình vừa thay đổi. Tải lại và kiểm tra nhật ký." }); }
        catch (CryptographicException) { return BadRequest(new { message = "Không mở được khóa bảo vệ. Kiểm tra bộ khóa trên máy chủ." }); }
    }

    static void ClearCode(Config b)
    {
        b.Code = b.Candidate = b.CandidateName = null;
        b.Expires = null;
    }

    [AllowAnonymous, IgnoreAntiforgeryToken, HttpPost("webhook/{hook:guid}"), RequestSizeLimit(65536)]
    public async Task<IActionResult> Webhook(Guid hook, [FromBody] JsonElement body, CancellationToken ct)
    {
        if (!Request.Headers.TryGetValue("X-Bot-Api-Secret-Token", out var header) || header.Count != 1)
            return Unauthorized();
        var b = await db.StaffBots.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Hook == hook, ct);
        if (b == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header.ToString()),
            Encoding.UTF8.GetBytes(BotSecrets.Open(keys, b).Secret))) return Unauthorized();
        if (b.Chat != null && b.Code == null && b.Enabled && HttpContext.RequestServices?.GetService<MTL.Api.Voice.Wake>() is {} signal)
        {
            await MTL.Api.Voice.VoiceService.Accept(db, keys, b, body, HttpContext.RequestServices, signal, ct);
            return Ok();
        }
        if (b.Code == null || b.Expires is null || b.Expires <= DateTimeOffset.UtcNow ||
            Field(body,"event_name") != "message.text.received" || !body.TryGetProperty("message", out var m) ||
            m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("chat", out var chat) ||
            Field(chat,"chat_type") != "GROUP" || Field(chat,"id").Length is 0 or > 200 ||
            m.TryGetProperty("from",out var from) && Flag(from,"is_bot")) return Ok();
        var code = keys.CreateProtector("MTL.StaffBot.pair.v1", b.CompanyId.ToString("N")).Unprotect(b.Code);
        if (!Regex.IsMatch(Field(m,"text"), @"(?<![\w-])" + Regex.Escape(code) + @"(?![\w-])")) return Ok();
        b.Code = null;
        b.Candidate = Field(chat,"id");
        b.CandidateName = Short(Field(chat,"title")) ?? Short(Field(chat,"name"));
        b.Revision = Guid.NewGuid();
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { }
        return Ok();
    }
}
