using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MTL.Domain.Auditing;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/system-recovery")]
[Authorize(Roles = SystemRoles.Administrator)]
public sealed class SystemRecoveryController(
    IHttpClientFactory httpClientFactory,
    IOptions<RecoveryGatewayOptions> options,
    AppDbContext db,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("status")]
    public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
    {
        var configurationError = ValidateConfiguration();
        if (configurationError is not null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = configurationError });
        }

        return await ForwardAsync(HttpMethod.Get, "api/recovery/status", null, cancellationToken);
    }

    [HttpPost("rollback")]
    public async Task<IActionResult> StartRollback(
        StartSystemRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        var configurationError = ValidateConfiguration();
        if (configurationError is not null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = configurationError });
        }
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length < 20)
        {
            return BadRequest(new { message = "Lý do khôi phục phải có ít nhất 20 ký tự." });
        }

        var expectedConfirmation = $"QUAY VE {request.ReleaseId}";
        if (!string.Equals(request.Confirmation?.Trim(), expectedConfirmation, StringComparison.Ordinal))
        {
            return BadRequest(new { message = $"Chuỗi xác nhận không đúng. Hãy nhập chính xác: {expectedConfirmation}" });
        }

        var payload = new
        {
            request.ReleaseId,
            RequestedBy = currentUser.Email ?? currentUser.UserId?.ToString() ?? "unknown",
            Reason = request.Reason.Trim()
        };
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(HttpMethod.Post, "api/recovery/operations", payload, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Recovery Agent không phản hồi. Hệ thống không thực hiện bất kỳ thay đổi nào."
            });
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                message = "Recovery Agent phản hồi quá thời gian; chưa thực hiện thao tác khôi phục."
            });
        }

        var body = await ReadBodyAsync(response, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
            db.AuditLogs.Add(new AuditLog
            {
                CompanyId = companyId,
                UserId = currentUser.UserId,
                Action = "SystemRecoveryRequested",
                EntityType = "SystemRelease",
                EntityId = request.ReleaseId,
                ChangesJson = JsonSerializer.Serialize(new
                {
                    request.ReleaseId,
                    request.Reason,
                    DatabaseRestoreRequested = false
                }),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                UserAgent = Request.Headers.UserAgent.ToString(),
                OccurredAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        return StatusCode((int)response.StatusCode, body);
    }

    private async Task<IActionResult> ForwardAsync(
        HttpMethod method,
        string path,
        object? payload,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendAsync(method, path, payload, cancellationToken);
            var body = await ReadBodyAsync(response, cancellationToken);
            return StatusCode((int)response.StatusCode, body);
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Recovery Agent không phản hồi. Hệ thống không thực hiện bất kỳ thay đổi nào."
            });
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                message = "Recovery Agent phản hồi quá thời gian; chưa thực hiện thao tác khôi phục."
            });
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? payload,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var client = httpClientFactory.CreateClient("RecoveryAgent");
        var request = new HttpRequestMessage(method, new Uri(new Uri(settings.BaseUrl), path));
        request.Headers.Add("X-Recovery-Agent-Key", settings.SharedSecret);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload);
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private string? ValidateConfiguration()
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.BaseUrl) ||
            string.IsNullOrWhiteSpace(settings.SharedSecret) ||
            settings.SharedSecret.StartsWith("CHANGE_ME_", StringComparison.Ordinal))
        {
            return "Trung tâm khôi phục chưa được cấu hình trên máy chủ.";
        }

        return Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out _)
            ? null
            : "Địa chỉ Recovery Agent không hợp lệ.";
    }

    private static async Task<JsonElement> ReadBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return JsonSerializer.SerializeToElement(new { });
        }

        try
        {
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new { message = text });
        }
    }
}

public sealed class RecoveryGatewayOptions
{
    public const string SectionName = "RecoveryGateway";
    public string BaseUrl { get; init; } = string.Empty;
    public string SharedSecret { get; init; } = string.Empty;
}

public sealed record StartSystemRecoveryRequest(
    string ReleaseId,
    string Reason,
    string? Confirmation);
