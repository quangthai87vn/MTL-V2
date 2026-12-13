using System.Text.Json;
using System.Text.Json.Serialization;

namespace MTL.Api.Controllers;

// No retries on a send or a rotating refresh token. Never surface response bodies or headers.
internal sealed class ZaloGateway(HttpClient client)
{
    internal sealed record Tokens(
        [property: JsonPropertyName("access_token")] string Access,
        [property: JsonPropertyName("refresh_token")] string Refresh,
        [property: JsonPropertyName("expires_in"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int Lifetime);
    private sealed record Receipt([property: JsonPropertyName("msg_id")] string? MessageId);
    private sealed record Result(int? Error, Receipt? Data);

    public async Task<Tokens?> Refresh(string appId, string secret, string refresh)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth.zaloapp.com/v4/oa/access_token");
        request.Headers.Add("secret_key", secret);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["app_id"] = appId, ["refresh_token"] = refresh, ["grant_type"] = "refresh_token"
        });
        var tokens = await Post<Tokens>(request);
        return tokens is { Lifetime: > 60 and < 31536000 } && ValidToken(tokens.Access) && ValidToken(tokens.Refresh)
            ? tokens : null;
    }

    public static bool ValidToken(string? token) => token is { Length: > 0 and <= 8192 }
        && token.All(c => c is >= '!' and <= '~');

    public async Task<(string State, string? MessageId, int? Error)> Send(
        string token, string phone, string templateId, Dictionary<string, string> data, Guid tracking)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://business.openapi.zalo.me/message/template");
        request.Headers.Add("access_token", token);
        request.Content = JsonContent.Create(new
        {
            phone, template_id = templateId, template_data = data, tracking_id = tracking.ToString("N")
        });
        var result = await Post<Result>(request);
        if (result is { Error: 0, Data.MessageId: { Length: > 0 } id } && !string.IsNullOrWhiteSpace(id))
            return ("Accepted", id, null);
        if (result?.Error is < 0 and not -100) return ("Rejected", null, result.Error);
        return ("Unknown", null, result?.Error);
    }

    private async Task<T?> Post<T>(HttpRequestMessage request) where T : class
    {
        try
        {
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode) return null;
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(), JsonSerializerOptions.Web);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            return null;
        }
    }
}
