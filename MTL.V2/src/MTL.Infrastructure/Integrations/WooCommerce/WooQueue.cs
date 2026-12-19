using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Integrations;

namespace MTL.Infrastructure.Integrations.WooCommerce;

public sealed record WooFault(long? WooId, Guid? ProductId, string? Sku, string Code, string Message, DateTimeOffset At);
public sealed record WooTarget(Guid Id, Guid Token, string Sku, long? WooId);
public sealed class WooBatch
{
    public string Mode { get; set; } = "full";
    public string Direction => Mode is "push" or "publish" or "draft" ? "push" : "pull";
    public string TraceId { get; set; } = WooSyncIssue.Trace();
    public string RequestedBy { get; set; } = "";
    public DateTimeOffset? Since { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public int? Total { get; set; }
    public int? Pages { get; set; }
    public long? LastPageFirstId { get; set; }
    public DateTimeOffset? Watermark { get; set; }
    public int Page { get; set; }
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int BackedUp { get; set; }
    public int Retries { get; set; }
    public string? Current { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public List<WooFault> Errors { get; set; } = [];
    public List<WooTarget> Targets { get; set; } = [];
    public List<long> Include { get; set; } = [];
    public Dictionary<long, string> ProductSkus { get; set; } = [];
    public Dictionary<long, long> Seen { get; set; } = [];
    public int Processed => Created + Updated + Skipped + Errors.Count;
    public decimal? Percent => Total > 0 ? Math.Min(100m, decimal.Round(100m * Processed / Total.Value, 1)) : null;
    public static WooBatch Parse(SyncJob job) => JsonSerializer.Deserialize<WooBatch>(job.DetailsJson!)!;
}

public sealed partial class WooProductSyncService
{
    // The worker commits a page together with its cursor. No network call is made inside that transaction.
    public async Task<bool> PullBatchAsync(WooBatch batch, DateTimeOffset started,
        Func<bool, CancellationToken, Task> checkpoint, CancellationToken ct)
    {
        batch.Watermark ??= started;
        var company = RequireCompanyId();
        ConfigureClient(await GetConnectionAsync(ct));
        int page = batch.Page + 1;
        if (page == 1 && batch.Include.Count == 0) await PullCategoriesAsync(company, ct);
        const int size = 100;
        var wanted = batch.Include.Skip(batch.Page * size).Take(size).ToArray();
        var query = wanted.Length > 0 ? "&include=" + string.Join(",", wanted) : "";
        if (batch.Since is { } since)
            query += "&dates_are_gmt=true&modified_after=" + Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"wp-json/wc/v3/products?context=edit&per_page={size}&page={(wanted.Length > 0 ? 1 : page)}&orderby=id&order=asc&_mtl={Guid.NewGuid():N}{query}");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await httpClient.SendAsync(request, ct);
        if (page == 1 && batch.Since != null && response.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            // Older Woo endpoints may reject modified_after. Restart a read-only full scan once.
            batch.Since = null;
            batch.Mode = "full";
            return await PullBatchAsync(batch, started, checkpoint, ct);
        }
        await EnsureWooSuccessAsync(response, $"Lấy sản phẩm trang {page}", ct);
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, ct);
        if (doc?.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
        int? Header(string name) => response.Headers.TryGetValues(name, out var values) &&
            int.TryParse(values.FirstOrDefault(), out var n) && n >= 0 ? n : null;
        int count = doc.RootElement.GetArrayLength();
        batch.Pages = wanted.Length > 0 ? (batch.Include.Count + size - 1) / size : Header("X-WP-TotalPages");
        batch.Total = wanted.Length > 0 ? batch.Include.Count : Header("X-WP-Total");
        if (batch.Pages == null && batch.Total > 0 && count > 0 && wanted.Length == 0)
            batch.Pages = (batch.Total + size - 1) / size;
        var done = wanted.Length > 0 ? page >= batch.Pages : EndOfPage(response, count, size, page);
        if (wanted.Length == 0 && batch.Total > 0 && count > 0 && !response.Headers.Contains("X-WP-TotalPages"))
            done = (page - 1) * size + count >= batch.Total;
        if (page > 1 && wanted.Length == 0 && count > 0 && doc.RootElement[0].ValueKind == JsonValueKind.Object &&
            doc.RootElement[0].TryGetProperty("id", out var first) && first.ValueKind == JsonValueKind.Number &&
            first.TryGetInt64(out var firstId) && firstId == batch.LastPageFirstId)
            throw new WooSyncIssue("WOO_PAGE_REPEATED", "Woo trả lặp trang. Kiểm tra cache.").Exception(batch.TraceId);
        var run = new PullRun(company, started, batch.TraceId);
        var rows = new List<WooProductDto>();
        var skus = new Dictionary<long, string>();
        var versions = new Dictionary<long, long>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            long id = 0;
            try
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("id", out var key) ||
                    key.ValueKind != JsonValueKind.Number || !key.TryGetInt64(out id) || id <= 0) throw new JsonException();
                if (wanted.Length > 0 && !wanted.Contains(id)) continue;
                if (!run.Seen.Add(id))
                {
                    run.Error(id, new("WOO_DUPLICATE_ID", "Woo trả trùng mã sản phẩm. Kiểm tra phân trang và cache."));
                    continue;
                }
                batch.LastPageFirstId = run.Seen.Count == 1 ? id : batch.LastPageFirstId;
                if (batch.Errors.Any(e => e.WooId == id)) continue;
                var row = element.Deserialize<WooProductDto>(JsonOptions) ?? throw new JsonException();
                row.HasBrandField = element.TryGetProperty("brands", out _);
                skus[id] = row.Sku;
                if (!string.IsNullOrEmpty(row.Sku) && row.Sku.Length <= 100) batch.ProductSkus[id] = row.Sku;
                if (ValidateIncoming(row, element) is { } error) { run.Error(id, error); continue; }
                var version = row.DateModifiedGmt!.Value.UtcTicks;
                if (batch.Seen.TryGetValue(id, out var last) && version <= last) continue;
                if (last > 0 || batch.Since is { } cutoff && row.DateModifiedGmt < cutoff)
                {
                    // Already committed in this run, or a server which ignored modified_after.
                    // Changed versions are reconciled in a fresh run without double-counting.
                    if (last > 0) throw new WooSyncIssue("WOO_PAGE_CHANGED", "Sản phẩm đã thay đổi trong khi khôi phục. Hãy đối chiếu lại.").Exception(batch.TraceId);
                    batch.Seen[id] = version;
                    run.Skipped++;
                    continue;
                }
                versions.Add(id, version);
                rows.Add(row);
            }
            catch (JsonException ex) { run.Error(id, WooSyncIssue.From(ex, true)); }
        }
        foreach (var missing in wanted.Except(run.Seen))
            run.Error(missing, new("WOO_PRODUCT_NOT_FOUND", "Không nhận được sản phẩm đã chọn từ Woo."));
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (rows.Count > 0) await SaveIncomingAsync(rows, run, ct);
        var failed = new HashSet<long>();
        foreach (var (id, issue) in run.Issues)
        {
            failed.Add(id);
            var sku = skus.GetValueOrDefault(id);
            batch.Errors.Add(new(id > 0 ? id : null, null, sku?.Length > 100 ? sku[..100] : sku, issue.Code, issue.Message, DateTimeOffset.UtcNow));
        }
        foreach (var pair in versions)
            if (!failed.Contains(pair.Key)) batch.Seen[pair.Key] = pair.Value;
        batch.Page = page;
        batch.Created += run.Created;
        batch.Updated += run.Updated;
        batch.Skipped += run.Skipped;
        batch.BackedUp += run.BackedUp;
        batch.Current = rows.Count == 0 ? null : $"Woo #{rows[^1].Id}";
        if (done && batch.Total is { } total && total != batch.Processed && batch.Include.Count == 0)
        {
            // Commit valid rows on the final page without advancing the success watermark.
            batch.ErrorCode = "WOO_PAGE_CHANGED";
            batch.ErrorMessage = "Số lượng trên Woo thay đổi. Hãy chạy lại đồng bộ toàn bộ.";
        }
        await checkpoint(done, ct);
        if (tx != null) await tx.CommitAsync(ct);
        return done;
    }
}
