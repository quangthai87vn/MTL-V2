using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController, Route("api/backups"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(Roles = SystemRoles.Administrator, Policy = Permissions.SettingsManage)]
public sealed class BackupsController(IHttpClientFactory clients, IConfiguration config, AppDbContext db,
    SignInManager<ApplicationUser> signIn, ICurrentUser current, BackupTickets tickets) : ControllerBase
{
    public sealed record Schedule(bool Enabled, string Frequency, string Hour, string Zone, int Keep);
    public sealed record ActionRequest(string? Password, Schedule? Schedule = null);

    [HttpGet]
    public Task<IActionResult> History() => Send("history");

    [HttpPost("run")]
    public Task<IActionResult> Start(ActionRequest body) => Send("run", body.Password);

    [HttpPost("schedule")]
    public Task<IActionResult> Configure(ActionRequest body) => Send("schedule", body.Password, body.Schedule);

    [HttpPost("{id:guid}/authorize-download")]
    public Task<IActionResult> AuthorizeDownload(Guid id, ActionRequest body) => Send("history", body.Password, id: id);

    [HttpPost("{id:guid}/download")]
    public Task<IActionResult> Download(Guid id, [FromForm] string? ticket) => Send($"download/{id:N}", id: id, ticket: ticket);

    private ObjectResult Failure(int status, string code, string text) =>
        StatusCode(status, new { code, message = $"{code} · {text}" });

    private ObjectResult Denied() => Failure(403, "BACKUP_FORBIDDEN", "Tài khoản không đủ quyền hoặc đang bị khóa.");
    private ObjectResult Missing() => Failure(404, "BACKUP_NOT_FOUND", "Không tìm thấy bản sao lưu. Hãy làm mới lịch sử.");
    private ObjectResult Pending() => Failure(409, "BACKUP_NOT_READY", "Tệp chưa sẵn sàng hoặc không qua kiểm tra toàn vẹn.");
    private ObjectResult ConfigurationError() => Failure(503, "BACKUP_CONFIG", "Kiểm tra cấu hình, lịch và khóa sao lưu trên máy chủ.");

    private async Task<IActionResult> Send(string action, string? password = null, Schedule? schedule = null,
        Guid? id = null, string? ticket = null)
    {
        var ct = HttpContext.RequestAborted;
        var person = await signIn.UserManager.GetUserAsync(User);
        if (person == null || await signIn.ValidateSecurityStampAsync(User) == null)
            return Failure(401, "BACKUP_SESSION_EXPIRED", "Phiên đã hết hạn. Hãy đăng nhập lại.");
        if (!person.IsActive || person.MustChangePassword || person.CompanyId != current.CompanyId ||
            await signIn.UserManager.IsLockedOutAsync(person)) return Denied();
        var fresh = await signIn.CreateUserPrincipalAsync(person);
        if (!fresh.IsInRole(SystemRoles.Administrator) || !fresh.HasClaim("permission", Permissions.SettingsManage) ||
            (await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id != person.CompanyId, ct) &&
             config.GetValue<Guid?>("Backup:OperatorId") != person.Id)) return Denied();

        var download = id.HasValue && action != "history";
        if (!download && (action != "history" || id.HasValue))
        {
            if (string.IsNullOrEmpty(password)) return Failure(403, "BACKUP_AUTH", "Nhập mật khẩu tài khoản quản trị.");
            var check = await signIn.CheckPasswordSignInAsync(person, password, lockoutOnFailure: true);
            if (check.IsLockedOut || check.IsNotAllowed) return Denied();
            if (!check.Succeeded) return Failure(403, "BACKUP_AUTH", "Không xác nhận được mật khẩu tài khoản quản trị. Kiểm tra trước khi thử lại.");
        }
        if (!Uri.TryCreate(config["Backup:Url"], UriKind.Absolute, out var url) ||
            config["Backup:Secret"] is not { Length: >= 32 } secret || (action == "schedule" && schedule == null))
            return ConfigurationError();

        BackupTickets.Scope? scope = null;
        string? receipt = null;
        if (id is Guid file)
        {
            var properties = (await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Properties;
            // Bind pre-upgrade cookies as well. Never keep the cookie itself in the grant.
            if (properties == null) return Denied();
            if (!properties.Items.TryGetValue("mtl.session", out var session) || string.IsNullOrEmpty(session))
            {
                var cookie = new ChunkingCookieManager().GetRequestCookie(HttpContext, "mtl.v2.auth");
                if (string.IsNullOrEmpty(cookie)) return Denied();
                session = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));
            }
            scope = new(person.Id, person.CompanyId, file, session, person.SecurityStamp);
            if (download && (receipt = tickets.Consume(ticket, scope)) == null)
                return Failure(403, "BACKUP_TICKET_EXPIRED", "Lượt tải đã hết hạn hoặc đã dùng. Hãy xác nhận lại.");
        }
        using var client = clients.CreateClient("Backup");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, action));
        request.Headers.Add("X-Backup", secret);
        request.Headers.Add("X-Actor", person.Id.ToString());
        request.Content = new StringContent(schedule == null ? "{}" : JsonSerializer.Serialize(schedule, JsonSerializerOptions.Web), Encoding.UTF8, "application/json");
        try
        {
            using var result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!result.IsSuccessStatusCode)
                return (int)result.StatusCode switch
                {
                    404 when download => Missing(),
                    409 when download => Pending(),
                    400 or 403 or 409 => ConfigurationError(),
                    _ => Failure(502, "BACKUP_DOWNLOAD_FAILED", "Dịch vụ sao lưu không hoàn tất yêu cầu.")
                };
            if (id == null) return Content(await result.Content.ReadAsStringAsync(ct), "application/json");
            if (!download)
            {
                using var history = JsonDocument.Parse(await result.Content.ReadAsStringAsync(ct));
                var item = history.RootElement.GetProperty("items").EnumerateArray()
                    .FirstOrDefault(x => x.TryGetProperty("id", out var key) && key.GetString() == id.Value.ToString("N"));
                if (item.ValueKind == JsonValueKind.Undefined) return Missing();
                if (item.GetProperty("status").GetString() != "ready" || item.GetProperty("bytes").GetInt64() <= 0)
                    return Pending();
                var grant = tickets.Issue(scope!);
                if (grant == null) return Failure(429, "BACKUP_DOWNLOAD_FAILED", "Đang có nhiều lượt tải. Hãy thử lại sau.");
                return Ok(new { grant.Value.Ticket, grant.Value.Receipt });
            }
            if (result.Content.Headers.ContentLength is not > 0) return Pending();
            // Non-authorizing acknowledgement for the hidden attachment frame.
            Response.Cookies.Append("mtl-dl-" + receipt, "1", new CookieOptions
            {
                Secure = Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromMinutes(2)
            });
            Response.Headers["X-Accel-Buffering"] = "no";
            Response.ContentType = "application/octet-stream";
            Response.Headers.ContentDisposition = $"attachment; filename=\"MTL_{id:N}.mtlb\"";
            Response.Headers.CacheControl = "no-store, private";
            Response.ContentLength = result.Content.Headers.ContentLength;
            await result.Content.CopyToAsync(Response.Body, ct);
            return new EmptyResult();
        }
        catch (Exception e) when (!Response.HasStarted && (e is HttpRequestException or OperationCanceledException or IOException or JsonException))
        { return Failure(503, "BACKUP_OFFLINE", "Không kết nối được dịch vụ sao lưu. Hãy thử lại sau."); }
    }
}
