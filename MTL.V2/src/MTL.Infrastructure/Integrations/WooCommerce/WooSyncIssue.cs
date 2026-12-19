using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MTL.Infrastructure.Integrations.WooCommerce;

// A small public error vocabulary. Never expose database details, Woo response bodies,
// bearer tokens, credentials or exception.ToString() in UI messages or job summaries.
public sealed record WooSyncIssue(string Code, string Message, int Status = 502, string? WooCode = null)
{
    public static string Trace() => Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
    public string Summary => $"[{Code}] {Message}" + (WooCode is null ? "" : $" ({WooCode})");

    public WooCommerceRequestException Exception(string trace, Exception? cause = null) =>
        new(Message, (HttpStatusCode)Status, Code, cause) { SyncIssue = this, TraceId = trace };

    public static WooSyncIssue From(Exception ex, bool pull = false)
    {
        if (ex is WooCommerceRequestException { SyncIssue: { } issue }) return issue;
        if (ex is WooCommerceRequestException remote)
        {
            var code = remote.ErrorCode;
            if (!remote.IsRemoteResponse && code is "woo_fields_mismatch" or "woo_description_conflict" or "woo_concurrent_update"
                or "woo_remote_newer" or "woo_recovery_conflict" or "woo_invalid_response"
                or "woo_verify_failed" or "woocommerce_not_configured" or "woocommerce_invalid_url"
                or "woocommerce_credentials_unreadable")
            {
                var problem = new WooSyncIssue(code.ToUpperInvariant(), remote.Message, (int)remote.StatusCode);
                if (code == "woo_verify_failed" && remote.InnerException is HttpRequestException or OperationCanceledException or WooCommerceRequestException or JsonException)
                {
                    var cause = From(remote.InnerException);
                    return cause with { Message = "Woo đã nhận yêu cầu, chưa xác minh được. " + cause.Message };
                }
                return problem;
            }
            var safe = code is { Length: > 0 and <= 96 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? code : null;
            var status = (int)remote.StatusCode;
            var message = status switch
            {
                401 or 403 => "Woo từ chối truy cập. Kiểm tra khóa kết nối và quyền đọc, ghi sản phẩm.",
                404 => "Không tìm thấy đường dẫn API hoặc sản phẩm trên Woo.",
                429 => "Woo giới hạn lượt gọi. Chờ trước khi thử lại.",
                408 or 504 => "Woo chưa phản hồi kịp. Kiểm tra kết quả trước khi thử lại.",
                >= 500 => "Máy chủ Woo gặp lỗi. Kiểm tra nhật ký WordPress.",
                _ => "Woo từ chối dữ liệu. Kiểm tra SKU, giá và thông tin sản phẩm."
            };
            return new($"WOO_HTTP_{status}", message, status is >=400 and <=599 ? status : 502, safe);
        }
        if (ex is WooProductRecoveryRequiredException)
            return new("WOO_RECOVERY_REQUIRED", "Cần đối chiếu sản phẩm có thể đã tạo trên Woo để tránh tạo trùng.", 409);
        if (ex is DbUpdateConcurrencyException)
            return new("WOO_CONCURRENT_UPDATE", "Sản phẩm vừa được sửa. Tải lại rồi đối chiếu.", 409);
        if (ex.GetBaseException() is PostgresException pg)
        {
            if (pg.SqlState == PostgresErrorCodes.UniqueViolation)
                return new("WOO_DUPLICATE", "Trùng SKU hoặc liên kết Woo. Kiểm tra sản phẩm hiện có.", 409);
            if (pg.SqlState is PostgresErrorCodes.StringDataRightTruncation or PostgresErrorCodes.NumericValueOutOfRange)
                return new("WOO_FIELD_LIMIT", "Một trường dữ liệu vượt giới hạn lưu tại MTL.", 422);
        }
        return ex switch
        {
            OperationCanceledException or TimeoutException => new("WOO_TIMEOUT", "Quá thời gian chờ. Kiểm tra kết quả trước khi gửi lại.", 504),
            HttpRequestException => new("WOO_NETWORK", "Mất kết nối đến Woo. Đối chiếu trước khi gửi lại."),
            JsonException or FormatException => new("WOO_INVALID_RESPONSE", "Phản hồi Woo không đúng định dạng. Kiểm tra API và các trường sản phẩm."),
            DbUpdateException or NpgsqlException => new(pull ? "WOO_PULL_DB" : "WOO_SAVE_DB", "MTL không lưu được dữ liệu. Tra nhật ký theo mã lần xử lý.", 500),
            _ => new(pull ? "WOO_PULL_FAILED" : "WOO_PUSH_FAILED",
                pull ? "Chưa lấy được dữ liệu từ Woo. Tra nhật ký theo mã lần xử lý." :
                    "Chưa xác nhận được bản cập nhật trên Woo. Kiểm tra trước khi gửi lại.", 500)
        };
    }
}
