using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Auditing;
using MTL.Domain.Catalog;
using MTL.Domain.Common;
using MTL.Domain.Integrations;

namespace MTL.Infrastructure.Integrations.WooCommerce;

// Woo's *_gmt values can omit a zone. Do not use the web host's local offset.
internal sealed class WooGmtConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.String && DateTimeOffset.TryParse(reader.GetString(),
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value))
            return value;
        throw new JsonException("Ngày giờ Woo không hợp lệ.");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteStringValue(value.Value.UtcDateTime);
        else writer.WriteNullValue();
    }
}

public sealed partial class WooProductSyncService
{
    private sealed class PullRun(Guid companyId, DateTimeOffset? start = null, string? trace = null)
    {
        public Guid CompanyId { get; } = companyId;
        public string Trace { get; } = trace ?? WooSyncIssue.Trace();
        public DateTimeOffset Start { get; } = start ?? DateTimeOffset.UtcNow;
        public int Created, Updated, BackedUp, Skipped;
        public int Processed => Created + Updated;
        public readonly HashSet<long> Seen = [];
        public readonly List<string> Errors = [];
        public readonly List<(long Id, WooSyncIssue Issue)> Issues = [];
        public void Error(long id, WooSyncIssue issue)
        {
            Issues.Add((id,issue));
            Errors.Add($"Woo #{id}: {issue.Summary}");
        }
    }

    public async Task<WooSyncResult> PullAllAsync(CancellationToken cancellationToken = default)
    {
        var run = new PullRun(RequireCompanyId());
        var job = new SyncJob
        {
            CompanyId = run.CompanyId, Type = "WooProductsPull", Status = SyncJobStatus.Running,
            StartedAtUtc = run.Start, AttemptCount = 1
        };
        string stage = "Khởi tạo";
        try
        {
            db.SyncJobs.Add(job);
            await db.SaveChangesAsync(cancellationToken);
            stage = "Kết nối Woo";
            ConfigureClient(await GetConnectionAsync(cancellationToken));
            stage = "Lấy danh mục";
            await PullCategoriesAsync(run.CompanyId, cancellationToken);

            const int pageSize = 100;
            for (var page = 1; ; page++)
            {
                stage = $"Lấy sản phẩm trang {page}";
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"wp-json/wc/v3/products?context=edit&per_page={pageSize}&page={page}&orderby=id&order=asc&_mtl={run.Trace}");
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                using var response = await httpClient.SendAsync(request, cancellationToken);
                await EnsureWooSuccessAsync(response, stage, cancellationToken);
                using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, cancellationToken);
                if (document?.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                var rows = new List<WooProductDto>();
                var startCount = run.Seen.Count;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    var id = 0L;
                    try
                    {
                        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var key) ||
                            key.ValueKind != JsonValueKind.Number || !key.TryGetInt64(out id) || id <= 0) throw new JsonException();
                        if (!run.Seen.Add(id))
                        {
                            run.Error(id, new("WOO_DUPLICATE_ID", "Woo trả trùng mã sản phẩm trong cùng lượt lấy."));
                            continue;
                        }
                        var woo = item.Deserialize<WooProductDto>(JsonOptions) ?? throw new JsonException();
                        woo.HasBrandField = item.TryGetProperty("brands", out _);
                        if (ValidateIncoming(woo, item) is { } error) run.Error(id, error);
                        else rows.Add(woo);
                    }
                    catch (JsonException ex) { run.Error(id, WooSyncIssue.From(ex, true)); }
                }
                stage = $"Lưu sản phẩm trang {page}";
                if (rows.Count > 0) await SaveIncomingAsync(rows, run, cancellationToken);
                if (EndOfPage(response, document.RootElement.GetArrayLength(), pageSize, page)) break;
                if (startCount == run.Seen.Count)
                    throw new WooSyncIssue("WOO_PAGE_REPEATED", "Woo trả lặp trang. Kiểm tra bộ nhớ đệm của website.").Exception(run.Trace);
            }

            stage = "Lưu kết quả";
            await FinishPullAsync(job.Id, run, null, cancellationToken);
            return new(run.Processed, run.Created, run.Updated, run.Errors, run.BackedUp, run.Skipped, run.Trace);
        }
        catch (Exception ex)
        {
            var fault = WooSyncIssue.From(ex, true);
            fault = fault with { Message = $"{stage}. {fault.Message} Đã lưu {run.Processed} sản phẩm." };
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await FinishPullAsync(job.Id, run, fault, limit.Token); }
            catch (Exception logError)
            {
                // A secondary database outage must not replace the original public error code.
                throw fault.Exception(run.Trace, new AggregateException(ex, logError));
            }
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            throw fault.Exception(run.Trace, ex);
        }
    }

    private static bool EndOfPage(HttpResponseMessage response, int count, int size, int page)
    {
        // Respect a lower page-size cap set by a WordPress extension.
        if (response.Headers.TryGetValues("X-WP-TotalPages", out var pages) &&
            int.TryParse(pages.FirstOrDefault(), out var totalPages) && totalPages > 0)
        {
            if (count == 0 && page <= totalPages)
                throw new WooSyncIssue("WOO_PAGE_EMPTY", "Woo trả trang trống trái với số trang đã công bố.").Exception(WooSyncIssue.Trace());
            return page >= totalPages;
        }
        return count < size;
    }

    private async Task FinishPullAsync(Guid id, PullRun run, WooSyncIssue? failure, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var job = await db.SyncJobs.SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return;
        var connection = await db.WooCommerceConnections.SingleOrDefaultAsync(ct);
        job.ProcessedCount = run.Processed;
        job.FailedCount = run.Errors.Count + (failure == null ? 0 : 1);
        job.Status = job.FailedCount == 0 ? SyncJobStatus.Succeeded : SyncJobStatus.Failed;
        job.CompletedAtUtc = DateTimeOffset.UtcNow;
        job.Error = job.FailedCount == 0 ? null : $"{run.Trace} · " +
            (failure?.Summary ?? string.Join(Environment.NewLine, run.Errors.Take(20)));
        job.DetailsJson = JsonSerializer.Serialize(new { traceId = run.Trace, run.Created, run.Updated, run.Skipped,
            run.BackedUp, run.Errors, error = failure?.Code });
        if (connection != null)
        {
            if (job.FailedCount == 0) connection.LastSuccessfulSyncAtUtc = job.CompletedAtUtc;
            connection.LastError = job.Error;
        }
        await db.SaveChangesAsync(ct);
    }

    private static WooSyncIssue? ValidateIncoming(WooProductDto w, JsonElement row)
    {
        // A missing attribute must never turn into a mass clear or a zero price.
        string[] required = ["sku","slug","price","regular_price","sale_price","manage_stock","images","categories","tags","attributes"];
        if (required.Any(key => !row.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) ||
            string.IsNullOrWhiteSpace(w.Name) || w.Description == null || w.ShortDescription == null ||
            w.DateModifiedGmt == null || string.IsNullOrWhiteSpace(w.Status) ||
            w.CatalogVisibility is not ("visible" or "catalog" or "search" or "hidden") ||
            w.StockStatus is not ("instock" or "outofstock" or "onbackorder") ||
            (w.ManageStock && w.StockQuantity is null) || w.Brands == null ||
            w.Images.Any(x => x == null || string.IsNullOrWhiteSpace(x.Src)) ||
            w.Categories.Any(x => x == null || x.Id <= 0) || w.Tags.Any(x => x == null || string.IsNullOrWhiteSpace(x.Name)) ||
            w.Attributes.Any(x => x == null || x.Name == null || x.Options == null) || w.Brands.Any(x => x == null))
            return new("WOO_INCOMPLETE_PRODUCT", "Woo trả thiếu trường hoặc giá trị không hợp lệ. Giữ bản MTL.");
        if (w.Sku.Length > 100 || w.Name.Length > 500 || w.Categories.Any(c => c.Name?.Length > 300) ||
            w.Images.Any(i => i.Src?.Length > 2000 || i.Alt?.Length > 1000 || i.Name?.Length > 500))
            return new("WOO_FIELD_LIMIT", "SKU, tên, danh mục hoặc thông tin ảnh dài hơn giới hạn lưu tại MTL.");
        foreach (var price in new[] { w.Price, w.RegularPrice, w.SalePrice })
            if (!string.IsNullOrEmpty(price) && (!decimal.TryParse(price, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) || amount >= 10000000000000000m || decimal.Round(amount, 2) != amount))
                return new("WOO_PRICE_INVALID", "Giá bán không hợp lệ. Giữ bản MTL.");
        return null;
    }

    private static Guid[] LocalMarkers(WooProductDto row) =>
        (row.MetaData ?? []).Where(m => m?.Key == MtlProductIdMetaKey && m.Value.ValueKind == JsonValueKind.String)
            .Select(m => Guid.TryParse(m.Value.GetString(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().ToArray();

    private static string PullSku(WooProductDto row, Product? current)
    {
        if (!string.IsNullOrWhiteSpace(row.Sku)) return row.Sku.Trim();
        var fallback = $"WOO-{row.Id}";
        if (current == null || string.IsNullOrWhiteSpace(current.Sku)) return fallback;
        return IsGeneratedSku(current) && fallback.Length <= 12 ? fallback : current.Sku;
    }

    // Each SaveChanges is atomic (including the backup). Split only bad data batches,
    // so one malformed row cannot poison the tracker or roll back its healthy neighbours.
    private async Task SaveIncomingAsync(List<WooProductDto> rows, PullRun run, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var company = run.CompanyId;
        var ids = rows.Select(w => w.Id).ToArray();
        var skus = rows.Select(w => PullSku(w, null)).ToArray();
        var fallbackSkus = rows.Where(w => string.IsNullOrWhiteSpace(w.Sku)).Select(w => PullSku(w, null)).ToArray();
        var links = await db.WooProductLinks.IgnoreQueryFilters()
            .Where(l => l.CompanyId == company && ids.Contains(l.WooProductId)).ToDictionaryAsync(l => l.WooProductId, ct);
        // A POST can succeed while the response never reaches MTL. Recover the original
        // local product (including its printed SKU) even if the web SKU is empty.
        var editing = await db.SyncJobs.AsNoTracking().Where(j => j.Type == "WooEdit" &&
            j.UpdatedAtUtc > DateTimeOffset.UtcNow.AddSeconds(-75)).Select(j => j.ExternalId).ToListAsync(ct);
        var markers = rows.ToDictionary(row => row.Id, LocalMarkers);
        var productIds = links.Values.Select(l => l.ProductId).Concat(markers.Values.SelectMany(x => x)).Distinct().ToArray();
        var products = await db.Products.IgnoreQueryFilters()
            .Where(p => p.CompanyId == company && (productIds.Contains(p.Id) || !p.IsDeleted &&
                (skus.Contains(p.Sku) || fallbackSkus.Contains(p.Sku.ToUpper()))))
            .Include(p => p.CategoryAssignments.Where(a => a.CompanyId == company && !a.IsDeleted))
            .Include(p => p.Images.Where(i => i.CompanyId == company && !i.IsDeleted))
            .AsSplitQuery().ToDictionaryAsync(p => p.Id, ct);
        var localIds = products.Keys.ToArray();
        var owners = await db.WooProductLinks.IgnoreQueryFilters()
            .Where(l => l.CompanyId == company && localIds.Contains(l.ProductId))
            .ToDictionaryAsync(l => l.ProductId, l => l.WooProductId, ct);
        var bySku = products.Values.Where(p => !p.IsDeleted).ToDictionary(p => p.Sku, StringComparer.Ordinal);
        int created = 0, updated = 0, archived = 0, skipped = 0;
        var rejected = new List<(long Id, WooSyncIssue Issue)>();
        try
        {
            foreach (var row in rows)
            {
                links.TryGetValue(row.Id, out var link);
                var product = link != null ? products.GetValueOrDefault(link.ProductId) : null;
                var marker = markers[row.Id];
                var marked = marker.Length == 1 ? products.GetValueOrDefault(marker[0]) : null;
                if (marker.Length > 1 || (marker.Length == 1 && product != null && marker[0] != product.Id) ||
                    (marked != null && owners.TryGetValue(marked.Id, out var knownId) && knownId != row.Id))
                {
                    rejected.Add((row.Id, new("WOO_RECOVERY_CONFLICT", "Mã MTL trên Woo trùng hoặc khác liên kết. Cần đối chiếu.")));
                    continue;
                }
                product ??= marked;
                var sku = PullSku(row, product);
                // A synthetic code is not evidence that two products are the same.
                if (string.IsNullOrWhiteSpace(row.Sku) && sku == $"WOO-{row.Id}" &&
                    bySku.Any(entry => entry.Value.Id != product?.Id && string.Equals(entry.Key, sku, StringComparison.OrdinalIgnoreCase)))
                {
                    rejected.Add((row.Id, new("WOO_SKU_CONFLICT", "Mã tem tự động trùng với sản phẩm khác. Kiểm tra SKU.")));
                    continue;
                }
                bySku.TryGetValue(sku, out var skuOwner);
                product ??= skuOwner;
                if ((link != null && product?.Id != link.ProductId) || (marker.Length == 1 && product != null && marker[0] != product.Id) || (skuOwner != null && skuOwner.Id != product?.Id) ||
                    (product != null && owners.TryGetValue(product.Id, out var owner) && owner != row.Id))
                {
                    rejected.Add((row.Id, new("WOO_SKU_CONFLICT", "SKU hoặc liên kết thuộc một sản phẩm khác. Kiểm tra Woo ID.")));
                    continue;
                }
                if (product != null)
                {
                    // A pull may finish after another browser saved a newer local edit.
                    // Never use a stale remote snapshot against a live or newly changed record.
                    if (editing.Contains("edit:" + product.Id) || product.UpdatedAtUtc > run.Start ||
                        (product.SyncState == ProductSyncState.PendingPush && product.UpdatedAtUtc > run.Start.AddSeconds(-120)))
                    {
                        rejected.Add((row.Id, new("WOO_WRITE_ACTIVE", "MTL đang gửi hoặc vừa sửa sản phẩm. Lấy lại khi thao tác hoàn tất.")));
                        continue;
                    }
                    if (row.DateModifiedGmt < product.WooModifiedAtUtc) { skipped++; continue; }
                    if (product.SyncState is ProductSyncState.NotLinked or ProductSyncState.PendingPush or ProductSyncState.Failed or ProductSyncState.Conflict)
                    {
                        BackupBeforePull(product, row.Id, run);
                        archived++;
                    }
                    if (bySku.GetValueOrDefault(product.Sku) == product) bySku.Remove(product.Sku);
                    Restore(product);
                    updated++;
                }
                else
                {
                    product = new Product { CompanyId = company };
                    db.Products.Add(product);
                    created++;
                }
                MapFromWoo(product, row);
                bySku[product.Sku] = product;
                owners[product.Id] = row.Id;
                if (link == null)
                {
                    link = new WooProductLink { CompanyId = company, Product = product, WooProductId = row.Id };
                    db.WooProductLinks.Add(link);
                }
                Restore(link);
                link.WooPermalink = row.Permalink;
                link.WooCreatedAtUtc = row.DateCreatedGmt?.ToUniversalTime();
                link.LastPulledAtUtc = DateTimeOffset.UtcNow;
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsRowFailure(ex))
        {
            db.ChangeTracker.Clear();
            if (rows.Count == 1) run.Error(rows[0].Id, WooSyncIssue.From(ex, true));
            else
            {
                var split = rows.Count / 2;
                await SaveIncomingAsync(rows[..split], run, ct);
                await SaveIncomingAsync(rows[split..], run, ct);
            }
            return;
        }
        run.Created += created;
        run.Updated += updated;
        run.BackedUp += archived;
        run.Skipped += skipped;
        foreach (var item in rejected) run.Error(item.Id, item.Issue);
    }

    private static bool IsRowFailure(Exception error) => error is DbUpdateConcurrencyException or ArgumentException or JsonException ||
        error.GetBaseException() is Npgsql.PostgresException pg &&
        (pg.SqlState.StartsWith("22", StringComparison.Ordinal) || pg.SqlState.StartsWith("23", StringComparison.Ordinal));

    private static void Restore(AuditableEntity entity)
    {
        entity.IsDeleted = false;
        entity.DeletedAtUtc = null;
    }

    private void BackupBeforePull(Product product, long wooId, PullRun run)
    {
        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = run.CompanyId, UserId = currentUser.UserId, EntityId = product.Id.ToString(),
            EntityType = nameof(Product), Action = "WooPullBackup",
            ChangesJson = JsonSerializer.Serialize(new
            {
                traceId = run.Trace, wooId, product.ConcurrencyToken, product.SyncState, product.WooModifiedAtUtc,
                product.Sku, product.Name, product.Slug, product.Brand, product.PublishedAtUtc, product.Description,
                product.ShortDescription, product.RegularPrice, product.SalePrice, product.TrackInventory, product.StockQuantity,
                product.Availability, product.Status, product.CatalogVisibility, product.WooCategoryId, product.CategoryName,
                product.TagsJson, product.PrimaryImageUrl,
                categories = product.CategoryAssignments.Select(x => new { x.WooCategoryId, x.Name }),
                images = product.Images.Select(x => new { x.WooMediaId, x.Url, x.ThumbnailUrl, x.Position, x.Name, x.AltText })
            })
        });
    }
}
