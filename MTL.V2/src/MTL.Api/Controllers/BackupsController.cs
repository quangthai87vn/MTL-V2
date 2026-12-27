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
    SignInManager<ApplicationUser> signIn, ICurrentUser current) : ControllerBase
{
    public sealed record Schedule(bool Enabled, string Frequency, string Hour, string Zone, int Keep);
    public sealed record ActionRequest(string Password, Schedule? Schedule = null);

    [HttpGet]
    public Task<IActionResult> History() => Send("history");

    [HttpPost("run")]
    public Task<IActionResult> Start(ActionRequest body) => Send("run", body.Password);

    [HttpPost("schedule")]
    public Task<IActionResult> Configure(ActionRequest body) => Send("schedule", body.Password, body.Schedule);

    [HttpPost("{id:guid}/download")]
    public Task<IActionResult> Download(Guid id, [FromForm] string password) => Send($"download/{id:N}", password, null, id);

    private async Task<IActionResult> Send(string action, string? password = null, Schedule? schedule = null, Guid? id = null)
    {
        var ct = HttpContext.RequestAborted;
        var person = await signIn.UserManager.GetUserAsync(User);
        if (person is not { IsActive: true, MustChangePassword: false } || person.CompanyId != current.CompanyId ||
            await signIn.UserManager.IsLockedOutAsync(person)) return Forbid();
        var fresh = await signIn.CreateUserPrincipalAsync(person);
        if (!fresh.IsInRole(SystemRoles.Administrator) || !fresh.HasClaim("permission", Permissions.SettingsManage) ||
            (await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id != person.CompanyId, ct) &&
             config.GetValue<Guid?>("Backup:OperatorId") != person.Id)) return Forbid();
        if (action != "history" && (string.IsNullOrEmpty(password) ||
            !(await signIn.CheckPasswordSignInAsync(person, password, true)).Succeeded))
            return StatusCode(403, new { message = "BACKUP_AUTH · Kiểm tra mật khẩu và quyền quản trị." });
        if (!Uri.TryCreate(config["Backup:Url"], UriKind.Absolute, out var url) ||
            config["Backup:Secret"] is not { Length: >= 32 } secret)
            return StatusCode(503, new { message = "BACKUP_CONFIG · Chưa cấu hình máy chủ sao lưu." });
        using var client = clients.CreateClient("Backup");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, action));
        request.Headers.Add("X-Backup", secret);
        request.Headers.Add("X-Actor", person.Id.ToString());
        request.Content = new StringContent(schedule == null ? "{}" : JsonSerializer.Serialize(schedule, JsonSerializerOptions.Web), Encoding.UTF8, "application/json");
        try
        {
            using var result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!result.IsSuccessStatusCode) return StatusCode((int)result.StatusCode, new { message = "BACKUP_CHECK · Kiểm tra lịch, khóa và tệp sao lưu." });
            if (id == null) return Content(await result.Content.ReadAsStringAsync(ct), "application/json");
            Response.ContentType = "application/octet-stream";
            Response.Headers.ContentDisposition = $"attachment; filename=\"MTL_{id:N}.mtlb\"";
            Response.Headers.CacheControl = "no-store, private";
            Response.ContentLength = result.Content.Headers.ContentLength;
            await result.Content.CopyToAsync(Response.Body, ct);
            return new EmptyResult();
        }
        catch (Exception e) when (!Response.HasStarted && (e is HttpRequestException or OperationCanceledException))
        { return StatusCode(503, new { message = "BACKUP_OFFLINE · Kiểm tra kết nối dịch vụ sao lưu." }); }
    }
}
