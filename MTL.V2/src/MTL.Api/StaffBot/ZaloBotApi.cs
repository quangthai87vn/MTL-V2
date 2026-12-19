using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Config = MTL.Domain.Integrations.StaffBot;

namespace MTL.Api.StaffBot;

public sealed record BotSecrets(string Token, string Secret)
{
    static IDataProtector Protector(IDataProtectionProvider keys, Guid company) =>
        keys.CreateProtector("MTL.StaffBot.credentials.v1", company.ToString("N"));

    public string Seal(IDataProtectionProvider keys, Guid company) =>
        Protector(keys, company).Protect(JsonSerializer.Serialize(this));

    public static BotSecrets Open(IDataProtectionProvider keys, Config settings) =>
        JsonSerializer.Deserialize<BotSecrets>(Protector(keys, settings.CompanyId).Unprotect(settings.Credentials))!;
    public override string ToString() => "[protected]";
}

public sealed class BotFault(string code, string detail, int? original = null, bool retry = false, bool uncertain = false)
    : Exception(detail)
{
    public string Code => code;
    public int? Original => original;
    public bool Retry => retry;
    public bool Uncertain => uncertain;

    public static BotFault Unknown(int? original = null) => new("ZALO_DELIVERY_UNVERIFIED",
        "Chưa xác định Zalo đã nhận tin. Kiểm tra nhóm trước khi gửi lại.", original, uncertain: true);
    public static BotFault Token() => new("ZALO_INVALID_TOKEN", "Kiểm tra lại Bot Token trong Zalo Bot Creator.", 401);
    public static BotFault From(int code) => code switch
    {
        401 => Token(),
        410 => new("ZALO_GROUP_NOT_FOUND", "Chat ID không hợp lệ. Kết nối lại đúng nhóm.", code),
        422 => new("ZALO_SEND_PERMISSION_DENIED", "Bot không được gửi tới nhóm này. Kiểm tra tư cách thành viên và quyền gửi chủ động.", code),
        429 => new("ZALO_QUOTA_EXCEEDED", "Đã hết hạn mức tháng. Kiểm tra gói và chờ gia hạn trước khi gửi lại.", code),
        423 => new("ZALO_MESSAGE_FAILED", "Zalo từ chối nội dung. Kiểm tra mẫu và dữ liệu phiếu.", code),
        403 or 503 => new("ZALO_MESSAGE_FAILED", "Zalo báo lỗi hệ thống hoặc bảo trì. Thử lại sau.", code, true),
        _ => new("ZALO_MESSAGE_FAILED", "Yêu cầu bị từ chối. Kiểm tra cấu hình và mã lỗi Zalo.", code)
    };
}

// The token lives in the URL. Never log requests, raw responses or exception text.
public sealed class ZaloBotApi(HttpClient client)
{
    public static string Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value)
            && value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString().Trim() : "";

    public static bool Flag(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object &&
        node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    public const string WebhookNotFound = "ZALO_WEBHOOK_NOT_FOUND";

    public async Task<string> Send(string token, string chat, string text, CancellationToken ct)
    {
        var result = await Call(token, "sendMessage", new { chat_id = chat, text }, ct);
        var id = Field(result, "message_id");
        if (id.Length is 0 or > 200) throw BotFault.Unknown();
        return id;
    }

    public async Task<JsonElement> Call(string token, string method, object payload, CancellationToken ct)
    {
        if (token.Length > 512 || !Regex.IsMatch(token, @"\A[0-9]+:[a-zA-Z0-9_.~-]+\z")) throw BotFault.Token();
        var sending = method == "sendMessage";
        try
        {
            using var response = await client.PostAsJsonAsync(
                $"https://bot-api.zaloplatforms.com/bot{token}/{method}", payload, ct);
            using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>(ct);
            var root = doc?.RootElement ?? default;
            if (response.IsSuccessStatusCode && Flag(root, "ok") && root.TryGetProperty("result", out var data)
                && data.ValueKind == JsonValueKind.Object) return data.Clone();
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.False && int.TryParse(Field(root, "error_code"), out var code))
            {
                // Zalo can return a logical 404 in a successful HTTP response. It is
                // ambiguous, so require consent and never treat a transport 404 as absence.
                if (method == "getWebhookInfo" && response.StatusCode == System.Net.HttpStatusCode.OK &&
                    code == 404 && Field(root, "description").Equals("Not Found", StringComparison.OrdinalIgnoreCase) &&
                    (!root.TryGetProperty("result", out var result) || result.ValueKind == JsonValueKind.Null))
                    throw new BotFault(WebhookNotFound,
                        "Zalo không tìm thấy webhook (404). Chỉ đăng ký lần đầu nếu Bot này không dùng webhook của hệ thống khác.", code);
                throw BotFault.From(code);
            }
            if (sending) throw BotFault.Unknown((int)response.StatusCode);
            throw BotFault.From((int)response.StatusCode);
        }
        catch (BotFault e) when (e.Original == 404 && e.Code != WebhookNotFound &&
            method is "getWebhookInfo" or "setWebhook")
        {
            throw new BotFault("ZALO_WEBHOOK_ERROR", $"Zalo trả lỗi 404 tại {method}. Kiểm tra đường dẫn API trước khi thử lại.", 404);
        }
        catch (BotFault) { throw; }
        catch (OperationCanceledException)
        {
            throw new BotFault("ZALO_API_TIMEOUT", sending ? "Mất phản hồi. Kiểm tra nhóm trước khi gửi lại." :
                "Zalo phản hồi quá chậm. Hãy kiểm tra kết nối.", uncertain: sending);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.NameResolutionError ||
            ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            throw new BotFault("ZALO_NETWORK_ERROR", "Không kết nối được Zalo. Kiểm tra mạng và DNS máy chủ.", retry: true);
        }
        catch (Exception)
        {
            if (sending) throw BotFault.Unknown();
            throw new BotFault("ZALO_NETWORK_ERROR", "Không đọc được phản hồi. Kiểm tra mạng và cấu hình Bot.");
        }
    }
}
