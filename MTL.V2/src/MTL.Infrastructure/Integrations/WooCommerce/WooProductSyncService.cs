using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using MTL.Infrastructure.Security;

namespace MTL.Infrastructure.Integrations.WooCommerce;

public sealed record WooSyncResult(int Processed, int Created, int Updated, IReadOnlyList<string> Errors,
    int BackedUp = 0, int Skipped = 0, string? TraceId = null);

public sealed class WooProductRecoveryRequiredException(string message) : InvalidOperationException(message);

public sealed class WooCommerceRequestException(
    string message,
    HttpStatusCode statusCode,
    string? errorCode = null,
    Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? ErrorCode { get; } = errorCode;
    internal bool IsRemoteResponse { get; init; }
    public WooSyncIssue? SyncIssue { get; init; }
    public string? TraceId { get; init; }
}

public sealed record WooContentBeforeEdit(string? Description, string? ShortDescription,
    bool RetryDescription = false, bool RetryShortDescription = false);
public sealed record WooDescriptionReport(long WooProductId, Guid ConcurrencyToken,
    WooDescriptionCheck Description, WooDescriptionCheck ShortDescription);

public interface IWooProductSyncService
{
    Task<WooSyncResult> PullAllAsync(CancellationToken cancellationToken = default);
    Task PushFieldAsync(Product product, string field, CancellationToken cancellationToken, bool includePublicationDate = false);
    Task PushAsync(Guid productId, CancellationToken cancellationToken = default);
    Task PushAsync(Product product, CancellationToken cancellationToken = default, bool syncBrand = false,
        WooContentBeforeEdit? beforeEdit = null);
    Task VerifyLinkedAsync(Product product, CancellationToken cancellationToken);
    Task<WooDescriptionReport> CheckDescriptionsAsync(Product product, CancellationToken cancellationToken);
    Task DeleteAsync(Guid productId, bool force = false, CancellationToken cancellationToken = default);
    Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default);
}

public sealed partial class WooProductSyncService(
    HttpClient httpClient,
    AppDbContext db,
    ISecretProtector secretProtector,
    ICurrentUser currentUser)
    : IWooProductSyncService
{
    private const string MtlProductIdMetaKey = "_mtl_v2_product_id";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task PushAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products
            .Include(x => x.WooLink)
            .Include(x => x.CategoryAssignments)
            .Include(x => x.Images)
            .SingleOrDefaultAsync(x => x.Id == productId, cancellationToken)
            ?? throw new InvalidOperationException("Không tìm thấy sản phẩm.");

        await PushAsync(product, cancellationToken);
    }

    public async Task<WooDescriptionReport> CheckDescriptionsAsync(Product product, CancellationToken cancellationToken)
    {
        if (product.CompanyId != RequireCompanyId() || product.WooLink is not { } link)
            throw new InvalidOperationException("Không tìm thấy liên kết Woo.");
        ConfigureClient(await GetConnectionAsync(cancellationToken));
        var remote = await ReadBackAsync(link.WooProductId, cancellationToken, full: true);
        return new(link.WooProductId, product.ConcurrencyToken,
            WooProductHtml.CompareForReview(product.Description, remote.Description!),
            WooProductHtml.CompareForReview(product.ShortDescription, remote.ShortDescription!));
    }

    public Task PushAsync(Product product, CancellationToken cancellationToken = default, bool syncBrand = false,
        WooContentBeforeEdit? beforeEdit = null) =>
        ProcessAsync(product, cancellationToken, syncBrand, beforeEdit, verifyOnly: false);

    public Task VerifyLinkedAsync(Product product, CancellationToken cancellationToken) =>
        ProcessAsync(product, cancellationToken, syncBrand: true, beforeEdit: null, verifyOnly: true);

    private async Task ProcessAsync(Product product, CancellationToken cancellationToken, bool syncBrand,
        WooContentBeforeEdit? beforeEdit, bool verifyOnly)
    {
        if (product.CompanyId != RequireCompanyId()) throw ConcurrentUpdate();
        var connection = await GetConnectionAsync(cancellationToken);
        ConfigureClient(connection);

        // SalePrice is the effective price in MTL. Woo uses an empty string to end a sale.
        var discounted = product.RegularPrice > product.SalePrice;
        var regular = discounted ? product.RegularPrice!.Value : product.SalePrice;
        var brandIds = syncBrand || (beforeEdit is null && !string.IsNullOrWhiteSpace(product.Brand))
            ? await ResolveBrandAsync(product.Brand, cancellationToken) : null;
        var payload = new
        {
            name = product.Name,
            slug = product.Slug,
            date_created_gmt = product.PublishedAtUtc?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
            sku = IsGeneratedSku(product) || product.Sku == $"WOO-{product.WooLink?.WooProductId}" ? null : product.Sku,
            brands = brandIds?.Select(id => new { id }).ToArray(),
            status = product.Status == ProductStatus.Active ? "publish" : "draft",
            catalog_visibility = product.CatalogVisibility switch
            {
                ProductCatalogVisibility.Catalog => "catalog",
                ProductCatalogVisibility.Search => "search",
                ProductCatalogVisibility.Hidden => "hidden",
                _ => "visible"
            },
            regular_price = regular.ToString("0.##", CultureInfo.InvariantCulture),
            sale_price = discounted ? product.SalePrice.ToString("0.##", CultureInfo.InvariantCulture) : "",
            manage_stock = product.TrackInventory,
            stock_quantity = product.TrackInventory ? (int?)product.StockQuantity : null,
            stock_status = product.Availability switch
            {
                ProductAvailability.InStock => "instock",
                ProductAvailability.OnBackorder => "onbackorder",
                _ => "outofstock"
            },
            short_description = WooProductHtml.Prepare(product.ShortDescription),
            description = WooProductHtml.Prepare(product.Description),
            categories = product.CategoryAssignments.Count > 0
                ? product.CategoryAssignments.Select(category => new { id = category.WooCategoryId }).ToArray()
                : product.WooCategoryId.HasValue ? new[] { new { id = product.WooCategoryId.Value } } : [],
            tags = ProductTagCollection.Deserialize(product.TagsJson)
                .Select(tag => new { id = tag.WooTagId, name = tag.Name })
                .ToArray(),
            images = BuildWooImagePayload(product) ?? [],
            meta_data = new[]
            {
                new { key = MtlProductIdMetaKey, value = product.Id.ToString("D") }
            }
        };

        List<string> Differences(WooProductDto woo, bool sendDescription, bool sendShort)
        {
            var differences = new List<string>();
            if (NormalizeText(woo.Name) != NormalizeText(payload.name)) differences.Add("tên sản phẩm");
            if (payload.slug != null && woo.Slug != payload.slug) differences.Add("đường dẫn");
            if (payload.sku != null && woo.Sku != payload.sku) differences.Add("SKU");
            if (woo.Status != payload.status) differences.Add("trạng thái xuất bản");
            if (woo.CatalogVisibility != payload.catalog_visibility) differences.Add("hiển thị");
            if (ParseMoney(woo.RegularPrice) != regular) differences.Add("giá thông thường");
            if (discounted ? ParseMoney(woo.SalePrice) != product.SalePrice : !string.IsNullOrEmpty(woo.SalePrice))
                differences.Add("giá khuyến mãi");
            if (ParseMoney(woo.Price) != product.SalePrice) differences.Add("giá bán hiện tại");
            if (woo.ManageStock != payload.manage_stock) differences.Add("quản lý tồn kho");
            if (payload.manage_stock && woo.StockQuantity != payload.stock_quantity) differences.Add("số lượng tồn");
            // Omission suppresses writes, never verification. An untouched field can already
            // be stored as raw HTML or as the prepared Flatsome representation.
            if (!(sendDescription ? WooProductHtml.MatchesWrite(woo.Description, payload.description)
                : WooProductHtml.MatchesSaved(woo.Description, product.Description))) differences.Add("mô tả sản phẩm");
            if (!(sendShort ? WooProductHtml.MatchesWrite(woo.ShortDescription, payload.short_description)
                : WooProductHtml.MatchesSaved(woo.ShortDescription, product.ShortDescription))) differences.Add("mô tả ngắn");
            if (!woo.Categories.Select(x => x.Id).ToHashSet().SetEquals(payload.categories.Select(x => x.id)))
                differences.Add("danh mục");
            if (brandIds != null && !woo.Brands.Select(x => x.Id).ToHashSet().SetEquals(brandIds))
                differences.Add("thương hiệu");
            if (!woo.Tags.Select(x => NormalizeText(x.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(payload.tags.Select(x => NormalizeText(x.name)))) differences.Add("thẻ sản phẩm");
            if (woo.Images.Count != payload.images.Length || payload.images.Where((image, i) =>
                (image.Id.HasValue ? image.Id != woo.Images[i].Id : image.Src != woo.Images[i].Src) ||
                string.IsNullOrWhiteSpace(woo.Images[i].Src) ||
                (image.Alt != null && image.Alt != woo.Images[i].Alt) ||
                (image.Name != null && image.Name != woo.Images[i].Name)).Any())
                differences.Add("ảnh sản phẩm hoặc thứ tự ảnh");
            if (woo.StockStatus != payload.stock_status)
                differences.Add($"trạng thái kho yêu cầu {payload.stock_status}, Woo trả về {woo.StockStatus ?? "trống"}");
            if (product.PublishedAtUtc is { } expected && expected.ToUnixTimeSeconds() != woo.DateCreatedGmt?.ToUnixTimeSeconds())
                differences.Add($"ngày xuất bản yêu cầu {expected.ToOffset(TimeSpan.FromHours(7)):dd/MM/yyyy HH:mm:ss}, Woo trả về {woo.DateCreatedGmt?.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss") ?? "trống"} (giờ Việt Nam)");
            return differences;
        }

        // Resolve an old failure using GETs only. Exit before recovery, create, PUT or correction.
        if (verifyOnly)
        {
            if (product.CompanyId != RequireCompanyId() || product.WooLink is not { } link ||
                product.SyncState != ProductSyncState.Failed)
                throw new InvalidOperationException("Cần một sản phẩm lỗi đã liên kết với Woo.");
            var snapshot = await ReadBackAsync(link.WooProductId, cancellationToken, full: true, strict: true, requireBrand: !string.IsNullOrWhiteSpace(product.Brand));
            if (snapshot.DateModifiedGmt < product.WooModifiedAtUtc)
                throw new WooCommerceRequestException("Bản Woo đọc lại cũ hơn bản đã biết. Kiểm tra bộ nhớ đệm rồi xác minh lại.",
                    HttpStatusCode.Conflict, "woo_remote_newer");
            var remaining = Differences(snapshot, sendDescription: false, sendShort: false);
            if (remaining.Count != 0)
                throw new WooCommerceRequestException(
                    $"Woo #{link.WooProductId} còn khác ở {string.Join(", ", remaining)}. Chưa đổi trạng thái.",
                    HttpStatusCode.Conflict, "woo_fields_mismatch");
            // Only a temporary local SKU can change. Keep images and LastPushedAtUtc intact. Rotate the token
            // so a late result cannot be mistaken for verification of a newer local edit.
            await ResolveTemporarySkuAsync(product, snapshot, cancellationToken);
            product.WooModifiedAtUtc = snapshot.DateModifiedGmt ?? product.WooModifiedAtUtc;
            product.SyncState = ProductSyncState.Synced;
            product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
            product.ConcurrencyToken = Guid.NewGuid();
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var wooProductId = product.WooLink?.WooProductId;
        var linked = wooProductId.HasValue;
        // A title/price edit must not feed historical rendered HTML back into WordPress.
        // Compare against the database snapshot, never a "changed" flag supplied by the browser.
        var editing = product.WooLink is not null && beforeEdit is not null;
        var sendDescription = !editing || beforeEdit!.RetryDescription || (beforeEdit.Description ?? "") != (product.Description ?? "");
        var sendShort = !editing || beforeEdit!.RetryShortDescription || (beforeEdit.ShortDescription ?? "") != (product.ShortDescription ?? "");
        var update = JsonSerializer.SerializeToNode(payload, JsonOptions)!.AsObject();
        if (!sendDescription) update.Remove("description");
        if (!sendShort) update.Remove("short_description");

        if (linked && product.WooModifiedAtUtc is { } lastKnown)
        {
            var current = await ReadBackAsync(wooProductId!.Value, cancellationToken, full: true, strict: true, requireBrand: brandIds != null);
            if (editing && current.DateModifiedGmt > lastKnown &&
                ((sendDescription && !WooProductHtml.MatchesSaved(current.Description, beforeEdit!.Description)
                    && !WooProductHtml.Equivalent(current.Description, payload.description)) ||
                 (sendShort && !WooProductHtml.MatchesSaved(current.ShortDescription, beforeEdit!.ShortDescription)
                    && !WooProductHtml.Equivalent(current.ShortDescription, payload.short_description))))
                throw new WooCommerceRequestException(
                    $"Woo #{current.Id} có mô tả mới hơn. Hãy đối chiếu trước khi gửi lại.",
                    HttpStatusCode.Conflict, "woo_description_conflict");
            if (current.DateModifiedGmt < lastKnown ||
                (current.DateModifiedGmt > lastKnown && Differences(current, false, false).Count > 0))
                throw new WooCommerceRequestException(
                    $"Woo #{current.Id} có phiên bản khác. Hãy lấy dữ liệu mới từ Woo trước khi chỉnh sửa.",
                    HttpStatusCode.Conflict, "woo_remote_newer");
        }

        WooProductDto woo;
        if (linked)
        {
            await CheckLocalVersionAsync(product, cancellationToken);
            using var response = await httpClient.PutAsJsonAsync(
                $"wp-json/wc/v3/products/{wooProductId}", update, JsonOptions, cancellationToken);
            await EnsureWooSuccessAsync(response, $"Cập nhật sản phẩm Woo #{wooProductId}", cancellationToken);
            woo = await ReadAcknowledgementAsync(response, wooProductId, cancellationToken);
        }
        else
        {
            woo = await CreateOrRecoverAsync(product, payload, cancellationToken);
            wooProductId = woo.Id;
        }

        // Even a successful POST may only echo the input. Verify persisted data separately.
        try
        {
            var stored = await ReadBackAsync(woo.Id, cancellationToken, full: true, strict: true, requireBrand: brandIds != null);
            Dictionary<string, string> ContentChanges(WooProductDto current)
            {
                var changes = new Dictionary<string, string>();
                if (NormalizeText(current.Name) != NormalizeText(payload.name)) changes["name"] = payload.name;
                if (sendDescription && !WooProductHtml.MatchesWrite(current.Description, payload.description)) changes["description"] = payload.description;
                if (sendShort && !WooProductHtml.MatchesWrite(current.ShortDescription, payload.short_description)) changes["short_description"] = payload.short_description;
                return changes;
            }

            var correction = new Dictionary<string, string>();
            if (stored.DateModifiedGmt < woo.DateModifiedGmt ||
                (ContentChanges(stored).Count > 0 && !(stored.DateModifiedGmt > woo.DateModifiedGmt)))
            {
                // A cache or a replica may still serve the previous revision just after a PUT.
                var first = stored;
                await Task.Delay(500, cancellationToken);
                stored = await ReadBackAsync(woo.Id, cancellationToken, full: true, strict: true, requireBrand: brandIds != null);
                // Only repair stable mismatches on the acknowledged revision. Never replay
                // media, product creation, or content from an unknown/newer revision.
                if (woo.DateModifiedGmt.HasValue &&
                    (product.WooModifiedAtUtc == null || woo.DateModifiedGmt > product.WooModifiedAtUtc) &&
                    first.DateModifiedGmt == woo.DateModifiedGmt &&
                    stored.DateModifiedGmt == woo.DateModifiedGmt && first.Name == stored.Name &&
                    first.Description == stored.Description && first.ShortDescription == stored.ShortDescription)
                    correction = ContentChanges(stored);
            }
            if (stored.StockStatus != payload.stock_status)
                correction["stock_status"] = payload.stock_status;
            if (product.PublishedAtUtc is { } requested && stored.DateCreatedGmt?.ToUnixTimeSeconds() != requested.ToUnixTimeSeconds())
                correction["date_created_gmt"] = payload.date_created_gmt!;

            // At most one targeted update, followed by independent verification.
            if (linked && correction.Count > 0 && woo.DateModifiedGmt.HasValue && stored.DateModifiedGmt == woo.DateModifiedGmt)
            {
                if (!correction.Keys.Any(k => k is "name" or "description" or "short_description"))
                    await Task.Delay(400, cancellationToken);
                await CheckLocalVersionAsync(product, cancellationToken);
                using var retry = await httpClient.PostAsJsonAsync(
                    $"wp-json/wc/v3/products/{woo.Id}?_mtl={Guid.NewGuid():N}", correction, JsonOptions, cancellationToken);
                await EnsureWooSuccessAsync(retry, $"Cập nhật lại Woo #{woo.Id}", cancellationToken);
                var corrected = await ReadAcknowledgementAsync(retry, woo.Id, cancellationToken);
                woo.DateModifiedGmt = corrected.DateModifiedGmt ?? woo.DateModifiedGmt;
                stored = await ReadBackAsync(woo.Id, cancellationToken, full: true, strict: true, requireBrand: brandIds != null);
            }
            if (stored.DateModifiedGmt < woo.DateModifiedGmt || stored.DateModifiedGmt < product.WooModifiedAtUtc)
                throw new InvalidOperationException("Phản hồi xác minh cũ hơn phiên bản đã ghi.");
            woo = stored;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            product.SyncState = ProductSyncState.Failed;
            await db.SaveChangesAsync(cancellationToken);
            if (ex is WooCommerceRequestException { ErrorCode: "woo_concurrent_update" }) throw;
            throw new WooCommerceRequestException($"Woo #{wooProductId} đã nhận yêu cầu nhưng chưa xác minh được dữ liệu. Hãy kiểm tra lại trên WordPress.",
                HttpStatusCode.BadGateway, "woo_verify_failed", ex);
        }

        var differences = Differences(woo, sendDescription, sendShort);
        await SavePushResultAsync(product, woo, differences.Count == 0, cancellationToken);
        if (differences.Count > 0)
            throw new WooCommerceRequestException($"Woo #{woo.Id} chưa khớp: {string.Join(", ", differences)}. Đối chiếu bản trên Woo trước khi đồng bộ lại.",
                HttpStatusCode.Conflict, "woo_fields_mismatch");
    }

    private static WooCommerceRequestException ConcurrentUpdate() =>
        new("Sản phẩm đã thay đổi trong lúc đồng bộ. Hãy tải lại sản phẩm.",
            HttpStatusCode.Conflict, "woo_concurrent_update");

    private async Task CheckLocalVersionAsync(Product product, CancellationToken ct)
    {
        if (db.Entry(product).State is EntityState.Added or EntityState.Detached) return;
        var id = product.WooLink?.WooProductId;
        if (!await db.Products.AsNoTracking().AnyAsync(p => p.Id == product.Id &&
            p.ConcurrencyToken == product.ConcurrencyToken &&
            (p.WooLink == null ? (long?)null : p.WooLink.WooProductId) == id, ct))
            throw ConcurrentUpdate();
    }

    private static async Task<WooProductDto> ReadAcknowledgementAsync(HttpResponseMessage response, long? expectedId, CancellationToken ct)
    {
        // Parse only the identifier and revision. A malformed optional field in a POST echo
        // must not prevent saving the new ID and cause a duplicate creation on retry.
        using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, ct);
        if (document?.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("id", out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var id) ||
            id <= 0 || (expectedId.HasValue && id != expectedId))
            throw new WooCommerceRequestException("Woo không trả về đúng mã sản phẩm. Hãy đối chiếu trước khi thử lại.",
                HttpStatusCode.BadGateway, "woo_invalid_response");
        var result = new WooProductDto { Id = id };
        if (document.RootElement.TryGetProperty("date_modified_gmt", out var modified) &&
            modified.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(modified.GetString(),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var revision))
            result.DateModifiedGmt = revision;
        return result;
    }

    private async Task<WooProductDto> CreateOrRecoverAsync(Product product, object payload, CancellationToken ct)
    {
        // Serialize create attempts for this tenant/product across application instances.
        // A second caller must re-load the link, never repeat a timed-out POST blindly.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var key = $"woo-create:{RequireCompanyId():N}:{product.Id:N}";
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(ct))
            throw ConcurrentUpdate();
        await CheckLocalVersionAsync(product, ct);
        var original = db.Entry(product).State == EntityState.Added ? null : await db.Entry(product).GetDatabaseValuesAsync(ct);
        var localId = product.Id.ToString("D");
        var last = await db.AuditLogs.AsNoTracking()
            .Where(x => x.CompanyId == product.CompanyId && x.EntityType == nameof(Product) && x.EntityId == localId &&
                (x.Action == "WooCreateAttempt" || x.Action == "WooCreateRejected"))
            .OrderByDescending(x => x.OccurredAtUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        var unresolved = last?.Action == "WooCreateAttempt";
        var search = unresolved ? JsonSerializer.Deserialize<string>(last!.ChangesJson!) : product.Name;
        var woo = await FindExistingWooProductAsync(product, search, ct);
        var recovered = woo != null;
        if (woo is null)
        {
            if (unresolved)
                throw new WooCommerceRequestException(
                    "Chưa xác định được kết quả tạo sản phẩm lần trước. Lấy lại dữ liệu từ Woo và đối chiếu để tránh tạo trùng.",
                    HttpStatusCode.Conflict, "woo_recovery_conflict");

            // Persist intent BEFORE POST. A timeout, process restart or invalid HTTP 200
            // leaves an unresolved attempt, even if the user changes the title on retry.
            void Record(string action) => db.AuditLogs.Add(new()
            {
                CompanyId = product.CompanyId, UserId = currentUser.UserId, EntityType = nameof(Product),
                EntityId = localId, Action = action, ChangesJson = JsonSerializer.Serialize(product.Name)
            });
            await CheckLocalVersionAsync(product, ct);
            Record("WooCreateAttempt");
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);

            using var response = await httpClient.PostAsJsonAsync("wp-json/wc/v3/products", payload, JsonOptions, ct);
            // Only explicit client-side rejections may unlock another attempt. A server
            // error can occur after the WordPress insert, so it remains ambiguous.
            if ((int)response.StatusCode is 400 or 401 or 403 or 404 or 405 or 422)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                Record("WooCreateRejected");
                await db.SaveChangesAsync(limit.Token);
            }
            await EnsureWooSuccessAsync(response, "Tạo sản phẩm trên WooCommerce", ct);
            woo = await ReadAcknowledgementAsync(response, null, ct);
        }

        // Checkpoint the link even if the subsequent verification times out or conflicts.
        // Do not replay PUT over an existing remote product found via its creation marker.
        using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (woo.Id <= 0 || await db.WooProductLinks.AnyAsync(l => l.WooProductId == woo.Id || l.ProductId == product.Id, recovery.Token))
            throw new WooCommerceRequestException("Liên kết Woo không hợp lệ hoặc đã tồn tại. Hãy đối chiếu trước khi thử lại.",
                HttpStatusCode.Conflict, "woo_recovery_conflict");
        product.WooLink = new WooProductLink
        {
            CompanyId = product.CompanyId, ProductId = product.Id, Product = product, WooProductId = woo.Id
        };
        db.WooProductLinks.Add(product.WooLink);
        await db.SaveChangesAsync(recovery.Token);
        if (recovered && tx != null) await tx.CommitAsync(recovery.Token);
        if (original != null)
        {
            var current = await db.Entry(product).GetDatabaseValuesAsync(recovery.Token);
            if (current == null || original.Properties.Any(p => !p.IsConcurrencyToken && !Equals(original[p], current[p])))
                throw ConcurrentUpdate();
            // A token-only rotation is safe when all persisted product fields are unchanged.
            var token = db.Entry(product).Property(p => p.ConcurrencyToken);
            token.OriginalValue = token.CurrentValue = current.GetValue<Guid>(nameof(Product.ConcurrencyToken));
        }
        return woo;
    }

    public async Task PushFieldAsync(Product product, string field, CancellationToken cancellationToken, bool includePublicationDate = false)
    {
        var id = product.WooLink!.WooProductId;
        ConfigureClient(await GetConnectionAsync(cancellationToken));
        var changes = new Dictionary<string, string>();
        switch (field)
        {
            case "stock":
                changes["stock_status"] = product.Availability switch
                {
                    ProductAvailability.InStock => "instock",
                    ProductAvailability.OnBackorder => "onbackorder",
                    _ => "outofstock"
                };
                break;
            case "price":
                if (product.RegularPrice > product.SalePrice)
                    changes["sale_price"] = product.SalePrice.ToString("0", CultureInfo.InvariantCulture);
                else
                {
                    changes["regular_price"] = product.SalePrice.ToString("0", CultureInfo.InvariantCulture);
                    changes["sale_price"] = "";
                }
                break;
            case "date":
                break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
        var syncDate = field == "date" || (field == "stock" && includePublicationDate);
        if (syncDate)
        {
            var published = product.PublishedAtUtc ?? throw new InvalidOperationException("Thiếu ngày xuất bản.");
            changes["date_created_gmt"] = published.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }
        bool Matches(WooProductDto stored) =>
            (!syncDate || stored.DateCreatedGmt?.ToUnixTimeSeconds() == product.PublishedAtUtc?.ToUnixTimeSeconds()) &&
            (field switch
            {
                "stock" => stored.StockStatus == changes["stock_status"],
                "price" => ParseMoney(stored.Price) == product.SalePrice &&
                    (changes["sale_price"] == "" ? stored.SalePrice == "" && ParseMoney(stored.RegularPrice) == product.SalePrice
                        : ParseMoney(stored.SalePrice) == product.SalePrice),
                _ => true
            });

        if (product.WooModifiedAtUtc is { } lastKnown)
        {
            var current = await ReadBackAsync(id, cancellationToken, strict: true);
            if (current.DateModifiedGmt != lastKnown)
                throw new WooCommerceRequestException(
                    $"Woo #{id} có phiên bản khác. Hãy lấy dữ liệu mới từ Woo trước khi chỉnh sửa.",
                    HttpStatusCode.Conflict, "woo_remote_newer");
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await CheckLocalVersionAsync(product, cancellationToken);
            using var response = await httpClient.PostAsJsonAsync($"wp-json/wc/v3/products/{id}?_mtl={Guid.NewGuid():N}", changes, JsonOptions, cancellationToken);
            await EnsureWooSuccessAsync(response, $"Cập nhật Woo #{id}", cancellationToken);
            var ack = await ReadAcknowledgementAsync(response, id, cancellationToken);
            var stored = await ReadBackAsync(id, cancellationToken, strict: true);
            if (attempt == 0 && (stored.DateModifiedGmt < ack.DateModifiedGmt ||
                (!Matches(stored) && stored.DateModifiedGmt == ack.DateModifiedGmt)))
            {
                await Task.Delay(400, cancellationToken);
                stored = await ReadBackAsync(id, cancellationToken, strict: true);
            }
            if (stored.DateModifiedGmt < ack.DateModifiedGmt || stored.DateModifiedGmt < product.WooModifiedAtUtc)
                throw new WooCommerceRequestException($"Woo #{id} trả về phiên bản cũ. Hãy kiểm tra lại.",
                    HttpStatusCode.BadGateway, "woo_verify_failed");
            if (!Matches(stored))
            {
                if (ack.DateModifiedGmt == stored.DateModifiedGmt) continue;
                break;
            }
            if (syncDate) product.WooLink.WooCreatedAtUtc = stored.DateCreatedGmt;
            if (stored.DateModifiedGmt == ack.DateModifiedGmt) product.WooModifiedAtUtc = stored.DateModifiedGmt;
            product.WooLink.LastPushedAtUtc = DateTimeOffset.UtcNow;
            return;
        }
        throw new WooCommerceRequestException($"Woo #{id} chưa xác nhận giá trị mới. Kiểm tra lại trên website.",
            HttpStatusCode.Conflict, "woo_fields_mismatch");
    }

    private static string NormalizeText(string? text) =>
        WebUtility.HtmlDecode(text ?? "").ReplaceLineEndings("\n").Trim().Normalize();

    private async Task<long[]> ResolveBrandAsync(string? brand, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(brand)) return [];
        using var response = await httpClient.GetAsync(
            $"wp-json/wc/v3/products/brands?search={Uri.EscapeDataString(brand.Trim())}&per_page=100", cancellationToken);
        await EnsureWooSuccessAsync(response, "Tra cứu thương hiệu trên WooCommerce", cancellationToken);
        var brands = await response.Content.ReadFromJsonAsync<List<WooBrandDto>>(JsonOptions, cancellationToken);
        var matches = brands?.Where(x => x.Id > 0 && string.Equals(NormalizeText(x.Name), NormalizeText(brand),
            StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches is not { Length: 1 })
            throw new WooCommerceRequestException("Không xác định được thương hiệu trên WooCommerce. Kiểm tra lại tên thương hiệu.",
                HttpStatusCode.Conflict, "woo_fields_mismatch");
        return [matches[0].Id];
    }

    private async Task<WooProductDto> ReadBackAsync(long id, CancellationToken cancellationToken, bool full = false, bool strict = false, bool requireBrand = false)
    {
        var fields = "id,stock_status,date_created_gmt,date_modified_gmt,price,regular_price,sale_price";
        if (full) fields += ",name,slug,sku,status,catalog_visibility,permalink,manage_stock,stock_quantity,description,short_description,categories,brands,tags,images";
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"wp-json/wc/v3/products/{id}?context=edit&_fields={fields}&_mtl={Guid.NewGuid():N}");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureWooSuccessAsync(response, "Kiểm tra sau khi cập nhật", cancellationToken);
        WooProductDto? stored;
        if (strict)
        {
            using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, cancellationToken);
            if (document?.RootElement.ValueKind != JsonValueKind.Object ||
                fields.Split(',').Any(field => field is not ("stock_quantity" or "permalink") && (field != "brands" || requireBrand) &&
                    (!document.RootElement.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)))
                throw new WooCommerceRequestException("Woo trả thiếu trường dữ liệu để xác minh.",
                    HttpStatusCode.BadGateway, "woo_verify_failed");
            stored = document.RootElement.Deserialize<WooProductDto>(JsonOptions);
        }
        else stored = await response.Content.ReadFromJsonAsync<WooProductDto>(JsonOptions, cancellationToken);
        if (stored is null || stored.Id != id || stored.StockStatus is not ("instock" or "outofstock" or "onbackorder") ||
            (strict && (stored.DateModifiedGmt == null || (full && (stored.Categories.Any(x => x == null || x.Id <= 0) ||
                stored.Brands == null || stored.Brands.Any(x => x == null || x.Id <= 0) || stored.Tags.Any(x => x == null || string.IsNullOrWhiteSpace(x.Name)) ||
                stored.Images.Any(x => x == null))))))
            throw new WooCommerceRequestException("WooCommerce trả về sản phẩm không hợp lệ.",
                HttpStatusCode.BadGateway, "woo_invalid_response");
        // An omitted property is not an instruction to clear the field. In particular,
        // do not send a targeted correction when WordPress returned a partial document.
        if (full && (stored.Description is null || stored.ShortDescription is null))
            throw new InvalidOperationException("Thiếu trường mô tả trong phản hồi WooCommerce.");
        return stored;
    }

    private async Task SavePushResultAsync(
        Product product,
        WooProductDto woo,
        bool verified,
        CancellationToken cancellationToken)
    {
        // The link has already been committed. Never reapply a stale remote result
        // to the latest local graph after a concurrent edit.
        if (product.WooLink?.WooProductId != woo.Id) throw ConcurrentUpdate();
        try
        {
            if (verified)
            {
                var originalSku = product.Sku;
                await ResolveTemporarySkuAsync(product, woo, cancellationToken);
                if (product.Sku != originalSku) product.ConcurrencyToken = Guid.NewGuid();
            }
            ApplyPushResult(product, woo, verified);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            db.ChangeTracker.Clear();
            throw new WooCommerceRequestException("Sản phẩm đã thay đổi trong lúc đồng bộ. Hãy tải lại sản phẩm.",
                HttpStatusCode.Conflict, "woo_concurrent_update", ex);
        }
    }

    private void ApplyPushResult(Product product, WooProductDto woo, bool verified)
    {
        if (!verified)
        {
            product.SyncState = ProductSyncState.Failed;
            return;
        }
        product.WooLink!.WooPermalink = woo.Permalink ?? product.WooLink.WooPermalink;
        product.WooLink.WooCreatedAtUtc = woo.DateCreatedGmt;
        product.Slug = woo.Slug ?? product.Slug;
        product.WooModifiedAtUtc = woo.DateModifiedGmt ?? product.WooModifiedAtUtc;
        product.PublishedAtUtc ??= woo.DateCreatedGmt;
        product.WooLink.LastPushedAtUtc = DateTimeOffset.UtcNow;
        SyncProductCategories(product, woo.Categories);
        SyncProductImages(product, woo.Images);
        product.TagsJson = ProductTagCollection.Serialize(
            woo.Tags.Select(tag => new ProductTag(tag.Id is > 0 ? tag.Id : null, tag.Name ?? string.Empty)));
        product.SyncState = ProductSyncState.Synced;
        product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
    }

    private async Task<WooProductDto?> FindExistingWooProductAsync(
        Product product, string? originalName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(originalName)) return null;

        var search = Uri.EscapeDataString(originalName.Trim());
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"wp-json/wc/v3/products?context=edit&per_page=100&status=any&orderby=id&order=desc&search={search}&_mtl={Guid.NewGuid():N}");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureWooSuccessAsync(response, "Tìm sản phẩm trên WooCommerce", cancellationToken);

        var candidates = await response.Content.ReadFromJsonAsync<List<WooProductDto>>(JsonOptions, cancellationToken)
            ?? throw new WooCommerceRequestException("Không xác minh được sản phẩm hiện có trên Woo.",
                HttpStatusCode.BadGateway, "woo_invalid_response");
        if (candidates.Any(c => c == null || c.Id <= 0 || c.MetaData == null || c.MetaData.Any(m => m == null) ||
            string.IsNullOrWhiteSpace(c.Name)))
            throw new WooCommerceRequestException("Danh sách đối chiếu Woo không đầy đủ.",
                HttpStatusCode.BadGateway, "woo_invalid_response");
        var marker = product.Id.ToString("D");
        var recovered = candidates.Where(candidate => candidate.MetaData.Any(meta =>
            meta.Key == MtlProductIdMetaKey && MetaValueEquals(meta.Value, marker))).ToArray();
        if (recovered.Length > 1)
            throw new WooCommerceRequestException("Nhiều sản phẩm trên Woo có cùng mã MTL. Hãy kiểm tra liên kết.",
                HttpStatusCode.Conflict, "woo_recovery_conflict");
        if (recovered.Length == 1) return recovered[0];

        var recentExactMatches = candidates
            .Where(candidate => NormalizeText(candidate.Name).Equals(NormalizeText(originalName), StringComparison.OrdinalIgnoreCase))
            .Where(candidate => candidate.DateCreatedGmt == null || candidate.DateCreatedGmt >= DateTimeOffset.UtcNow.AddDays(-1))
            .ToList();
        if (recentExactMatches.Count == 0) return null;

        var candidateIds = recentExactMatches.Select(candidate => candidate.Id).ToArray();
        var linkedIds = await db.WooProductLinks
            .Where(link => candidateIds.Contains(link.WooProductId))
            .Select(link => link.WooProductId)
            .ToListAsync(cancellationToken);
        var unlinked = recentExactMatches
            .Where(candidate => !linkedIds.Contains(candidate.Id))
            .Select(candidate => candidate.Id)
            .ToArray();
        if (unlinked.Length > 0)
        {
            throw new WooProductRecoveryRequiredException(
                $"WooCommerce đã có sản phẩm cùng tên chưa liên kết (ID: {string.Join(", ", unlinked)}). " +
                "Hệ thống đã dừng để tránh tạo thêm bản trùng. Hãy xử lý các bản nháp trùng rồi đồng bộ lại từ WooCommerce.");
        }

        return null;
    }

    private static bool MetaValueEquals(JsonElement value, string expected) =>
        value.ValueKind == JsonValueKind.String
            ? string.Equals(value.GetString(), expected, StringComparison.OrdinalIgnoreCase)
            : string.Equals(value.ToString(), expected, StringComparison.OrdinalIgnoreCase);

    public async Task DeleteAsync(Guid productId, bool force = false, CancellationToken cancellationToken = default)
    {
        var product = await db.Products
            .Include(x => x.WooLink)
            .Include(x => x.Images)
            .SingleOrDefaultAsync(x => x.Id == productId, cancellationToken)
            ?? throw new InvalidOperationException("Không tìm thấy sản phẩm.");

        if (product.WooLink is not null)
        {
            var connection = await GetConnectionAsync(cancellationToken);
            ConfigureClient(connection);
            var response = await httpClient.DeleteAsync(
                $"wp-json/wc/v3/products/{product.WooLink.WooProductId}?force={force.ToString().ToLowerInvariant()}",
                cancellationToken);
            await EnsureWooSuccessAsync(response, $"Xóa sản phẩm Woo #{product.WooLink.WooProductId}", cancellationToken);
        }

        db.ProductImages.RemoveRange(product.Images);
        db.Products.Remove(product);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        ConfigureClient(connection);
        var response = await httpClient.GetAsync("wp-json/wc/v3/products?per_page=1", cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private async Task<WooCommerceConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = await db.WooCommerceConnections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null || !connection.IsEnabled)
        {
            throw new WooCommerceRequestException(
                "WooCommerce chưa được cấu hình hoặc chưa bật.",
                HttpStatusCode.ServiceUnavailable,
                "woocommerce_not_configured");
        }

        return connection;
    }

    private void ConfigureClient(WooCommerceConnection connection)
    {
        if (!Uri.TryCreate(connection.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Host != "localhost"))
        {
            throw new WooCommerceRequestException(
                "WooCommerce URL phải dùng HTTPS.",
                HttpStatusCode.ServiceUnavailable,
                "woocommerce_invalid_url");
        }

        string key;
        string secret;
        try
        {
            key = secretProtector.Unprotect(connection.ConsumerKeyCiphertext);
            secret = secretProtector.Unprotect(connection.ConsumerSecretCiphertext);
        }
        catch (SecretProtectionException exception)
        {
            throw new WooCommerceRequestException(
                "Không thể đọc thông tin đăng nhập WooCommerce vì bộ khóa bảo mật không khớp với database. " +
                "Hãy khôi phục bộ khóa Data Protection hoặc nhập lại Consumer Key và Consumer Secret tại Cấu hình > WooCommerce.",
                HttpStatusCode.ServiceUnavailable,
                "woocommerce_credentials_unreadable",
                exception);
        }
        if (httpClient.BaseAddress != baseUri) httpClient.BaseAddress = baseUri;
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:{secret}")));
    }

    private Guid RequireCompanyId() => currentUser.CompanyId
        ?? throw new UnauthorizedAccessException("Không xác định được công ty của người dùng.");

    private async Task PullCategoriesAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var existing = await db.WooCategories.Where(c => c.CompanyId == companyId)
            .ToDictionaryAsync(x => x.WooCategoryId, cancellationToken);
        var seen = new HashSet<long>();
        const int pageSize = 100;

        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"wp-json/wc/v3/products/categories?context=edit&per_page={pageSize}&page={page}&orderby=id&order=asc&_mtl={Guid.NewGuid():N}");
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using var response = await httpClient.SendAsync(request, cancellationToken);
            await EnsureWooSuccessAsync(response, "Lấy danh mục WooCommerce", cancellationToken);
            var categories = await response.Content.ReadFromJsonAsync<List<WooCategoryDto>>(JsonOptions, cancellationToken)
                ?? throw new JsonException("Thiếu danh sách danh mục.");

            foreach (var woo in categories)
            {
                if (woo == null || woo.Id <= 0) throw new JsonException();
                if (woo.Name?.Length > 300 || woo.Slug?.Length > 300)
                    throw new WooSyncIssue("WOO_FIELD_LIMIT", $"Danh mục #{woo.Id} có tên hoặc đường dẫn quá dài.", 422)
                        .Exception(WooSyncIssue.Trace());
                if (!seen.Add(woo.Id)) throw new WooSyncIssue("WOO_PAGE_REPEATED",
                    "Woo trả lặp danh mục. Kiểm tra bộ nhớ đệm của website.").Exception(WooSyncIssue.Trace());
                if (!existing.TryGetValue(woo.Id, out var category))
                {
                    category = new WooCategory
                    {
                        CompanyId = companyId,
                        WooCategoryId = woo.Id
                    };
                    existing.Add(woo.Id, category);
                    db.WooCategories.Add(category);
                }

                category.Name = woo.Name ?? $"Danh mục #{woo.Id}";
                category.Slug = woo.Slug;
                category.ParentWooCategoryId = woo.Parent > 0 ? woo.Parent : null;
                category.ProductCount = woo.Count;
                category.LastSyncedAtUtc = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(cancellationToken);
            if (EndOfPage(response, categories.Count, pageSize, page)) break;
        }
    }

    private void MapFromWoo(Product product, WooProductDto woo)
    {
        // A blank web SKU must not invalidate a printed internal label.
        product.Sku = PullSku(woo, product);
        product.Name = woo.Name;
        product.Slug = woo.Slug;
        product.PublishedAtUtc = woo.DateCreatedGmt ?? product.PublishedAtUtc;
        product.ShortDescription = woo.ShortDescription;
        product.Description = woo.Description;
        product.RegularPrice = ParseMoney(woo.RegularPrice);
        product.SalePrice = ParseMoney(woo.Price) ?? ParseMoney(woo.SalePrice) ?? product.RegularPrice ?? 0;
        if (woo.ManageStock && woo.StockQuantity.HasValue) product.StockQuantity = woo.StockQuantity.Value;
        product.TrackInventory = woo.ManageStock;
        product.Availability = woo.StockStatus switch
        {
            "instock" => ProductAvailability.InStock,
            "onbackorder" => ProductAvailability.OnBackorder,
            _ => ProductAvailability.OutOfStock
        };
        product.CatalogVisibility = woo.CatalogVisibility switch
        {
            "catalog" => ProductCatalogVisibility.Catalog,
            "search" => ProductCatalogVisibility.Search,
            "hidden" => ProductCatalogVisibility.Hidden,
            _ => ProductCatalogVisibility.Visible
        };
        product.TagsJson = ProductTagCollection.Serialize(
            woo.Tags.Select(tag => new ProductTag(tag.Id is > 0 ? tag.Id : null, tag.Name ?? string.Empty)));
        SyncProductImages(product, woo.Images);
        product.CategoryName = woo.Categories.FirstOrDefault()?.Name;
        product.WooCategoryId = woo.Categories.FirstOrDefault()?.Id;
        SyncProductCategories(product, woo.Categories);
        product.Brand = woo.Brands.FirstOrDefault()?.Name ?? woo.Attributes
            .FirstOrDefault(attribute =>
                attribute.Name.Equals("Brand", StringComparison.OrdinalIgnoreCase) ||
                attribute.Name.Equals("Thương hiệu", StringComparison.OrdinalIgnoreCase) ||
                attribute.Name.Equals("Hãng", StringComparison.OrdinalIgnoreCase))
            ?.Options.FirstOrDefault() ?? (woo.HasBrandField ? null : product.Brand);
        product.Status = woo.Status == "publish" ? ProductStatus.Active : ProductStatus.Draft;
        product.SyncState = ProductSyncState.Synced;
        product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
        product.WooModifiedAtUtc = woo.DateModifiedGmt;
        product.ConcurrencyToken = Guid.NewGuid();
    }

    private void SyncProductCategories(Product product, IReadOnlyList<WooCategoryDto> categories)
    {
        var incoming = categories
            .Where(category => category.Id > 0)
            .GroupBy(category => category.Id)
            .Select(group => group.First())
            .ToList();
        var incomingIds = incoming.Select(category => category.Id).ToHashSet();

        foreach (var stale in product.CategoryAssignments
                     .Where(category => !incomingIds.Contains(category.WooCategoryId))
                     .ToList())
        {
            var assignmentState = db.Entry(stale).State;
            var wasAddedInCurrentBatch = assignmentState is EntityState.Added or EntityState.Detached;
            product.CategoryAssignments.Remove(stale);

            // A Woo catalogue can contain duplicate SKUs that map more than one remote item
            // to the same local product during a page import. An assignment added and then
            // replaced before the batch is saved has no database row to soft-delete.
            if (wasAddedInCurrentBatch)
            {
                stale.Product = null!;
                stale.ProductId = Guid.Empty;
                db.Entry(stale).State = EntityState.Detached;
            }
            else
            {
                db.ProductCategoryAssignments.Remove(stale);
            }
        }

        foreach (var existing in product.CategoryAssignments)
        {
            var category = incoming.FirstOrDefault(c => c.Id == existing.WooCategoryId);
            if (category is not null) existing.Name = category.Name ?? $"Danh mục #{category.Id}";
        }
        var existingIds = product.CategoryAssignments.Select(category => category.WooCategoryId).ToHashSet();
        foreach (var woo in incoming.Where(category => !existingIds.Contains(category.Id)))
        {
            var assignment = new ProductCategoryAssignment
            {
                CompanyId = product.CompanyId,
                Product = product,
                WooCategoryId = woo.Id,
                Name = woo.Name ?? $"Danh mục #{woo.Id}"
            };
            product.CategoryAssignments.Add(assignment);
            db.Entry(assignment).State = EntityState.Added;
        }

        if (incoming.Count > 0)
        {
            product.WooCategoryId = incoming[0].Id;
            product.CategoryName = incoming[0].Name;
        }
        else
        {
            product.WooCategoryId = null;
            product.CategoryName = null;
        }
    }

    private void SyncProductImages(Product product, IReadOnlyList<WooImageDto> images)
    {
        var incoming = images
            .Where(image => image.Id > 0 || !string.IsNullOrWhiteSpace(image.Src))
            .GroupBy(image => image.Id > 0 ? $"id:{image.Id}" : $"url:{image.Src}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        var remaining = product.Images.ToList();

        for (var position = 0; position < incoming.Count; position++)
        {
            var woo = incoming[position];
            var existing = remaining.FirstOrDefault(image =>
                (woo.Id > 0 && image.WooMediaId == woo.Id) ||
                (!string.IsNullOrWhiteSpace(woo.Src) && image.Url.Equals(woo.Src, StringComparison.OrdinalIgnoreCase)));

            if (existing is null)
            {
                existing = new ProductImage
                {
                    CompanyId = product.CompanyId,
                    Product = product
                };
                product.Images.Add(existing);
                db.Entry(existing).State = EntityState.Added;
            }
            else
            {
                remaining.Remove(existing);
            }

            existing.WooMediaId = woo.Id > 0 ? woo.Id : null;
            existing.Url = woo.Src ?? existing.Url;
            existing.ThumbnailUrl = woo.Src ?? existing.ThumbnailUrl;
            existing.Name = woo.Name;
            existing.AltText = woo.Alt;
            existing.Position = position;
        }

        foreach (var stale in remaining)
        {
            var state = db.Entry(stale).State;
            product.Images.Remove(stale);
            if (state is EntityState.Added or EntityState.Detached)
            {
                stale.Product = null!;
                stale.ProductId = Guid.Empty;
                db.Entry(stale).State = EntityState.Detached;
            }
            else
            {
                db.ProductImages.Remove(stale);
            }
        }

        product.PrimaryImageUrl = product.Images
            .OrderBy(image => image.Position)
            .Select(image => image.Url)
            .FirstOrDefault();
    }

    private static WooImageWriteDto[]? BuildWooImagePayload(Product product)
    {
        var images = product.Images
            .OrderBy(image => image.Position)
            .Select(image => new WooImageWriteDto
            {
                Id = image.WooMediaId,
                Src = image.WooMediaId.HasValue ? null : image.Url,
                Name = image.Name,
                Alt = image.AltText
            })
            .ToArray();

        if (images.Length > 0) return images;
        return string.IsNullOrWhiteSpace(product.PrimaryImageUrl)
            ? null
            : [new WooImageWriteDto { Src = product.PrimaryImageUrl }];
    }

    // The prefix alone is not reserved. Only replace the placeholder created for this exact product.
    private static bool IsGeneratedSku(Product product) =>
        string.Equals(product.Sku, $"MTL-AUTO-{product.Id:N}", StringComparison.OrdinalIgnoreCase);

    private async Task ResolveTemporarySkuAsync(Product product, WooProductDto woo, CancellationToken ct)
    {
        if (!IsGeneratedSku(product) || woo.Id <= 0 || product.WooLink?.WooProductId != woo.Id) return;
        var sku = PullSku(woo, product);
        // A label conflict must never reassign another product or cause a second Woo POST.
        // Keep the placeholder and let the editor warn about the unprintable SKU.
        if (sku.Length > 12 || sku.Any(c => c < ' ' || c > '~')) return;
        var normalized = sku.ToUpperInvariant();
        if (await db.Products.AnyAsync(p => p.CompanyId == product.CompanyId && p.Id != product.Id &&
            p.Sku.ToUpper() == normalized, ct)) return;
        product.Sku = sku;
    }

    private static decimal? ParseMoney(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result)
            ? result
            : null;

    private static async Task EnsureWooSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        string? errorCode = null;
        string? remoteMessage = null;
        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            try
            {
                using var document = JsonDocument.Parse(responseBody);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
                {
                    errorCode = codeElement.GetString();
                }
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                {
                    remoteMessage = messageElement.GetString();
                }
            }
            catch (JsonException)
            {
                // WooCommerce or a reverse proxy can return HTML. Use the HTTP status instead of
                // exposing an arbitrary response body to users or logs.
            }
        }

        var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim();
        var code = string.IsNullOrWhiteSpace(errorCode) ? null : $" [{errorCode}]";
        var detail = string.IsNullOrWhiteSpace(remoteMessage) ? status : remoteMessage.Trim();
        throw new WooCommerceRequestException(
            $"{operation} không thành công{code}: {detail}",
            response.StatusCode,
            errorCode) { IsRemoteResponse = true };
    }
}

internal sealed class WooProductDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    [JsonPropertyName("sku")]
    public string Sku { get; set; } = string.Empty;
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
    [JsonPropertyName("status")]
    public string? Status { get; set; }
    [JsonPropertyName("catalog_visibility")]
    public string? CatalogVisibility { get; set; }
    [JsonPropertyName("permalink")]
    public string? Permalink { get; set; }
    [JsonPropertyName("price")]
    public string? Price { get; set; }
    [JsonPropertyName("regular_price")]
    public string? RegularPrice { get; set; }
    [JsonPropertyName("sale_price")]
    public string? SalePrice { get; set; }
    [JsonPropertyName("short_description")]
    public string? ShortDescription { get; set; }
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    [JsonPropertyName("manage_stock")]
    public bool ManageStock { get; set; }
    [JsonPropertyName("stock_quantity")]
    public decimal? StockQuantity { get; set; }
    [JsonPropertyName("stock_status")]
    public string? StockStatus { get; set; }
    [JsonPropertyName("date_modified_gmt")]
    [JsonConverter(typeof(WooGmtConverter))]
    public DateTimeOffset? DateModifiedGmt { get; set; }
    [JsonPropertyName("meta_data")]
    public List<WooMetaDataDto> MetaData { get; set; } = [];
    [JsonPropertyName("date_created_gmt")]
    [JsonConverter(typeof(WooGmtConverter))]
    public DateTimeOffset? DateCreatedGmt { get; set; }
    [JsonPropertyName("images")]
    public List<WooImageDto> Images { get; set; } = [];
    [JsonPropertyName("categories")]
    public List<WooCategoryDto> Categories { get; set; } = [];
    [JsonPropertyName("tags")]
    public List<WooTagDto> Tags { get; set; } = [];
    [JsonPropertyName("attributes")]
    public List<WooAttributeDto> Attributes { get; set; } = [];
    [JsonIgnore]
    public bool HasBrandField { get; set; }
    [JsonPropertyName("brands")]
    public List<WooBrandDto> Brands { get; set; } = [];
}

internal sealed class WooMetaDataDto
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;
    [JsonPropertyName("value")]
    public JsonElement Value { get; set; }
}

internal sealed class WooImageDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    [JsonPropertyName("src")]
    public string? Src { get; set; }
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    [JsonPropertyName("alt")]
    public string? Alt { get; set; }
}

internal sealed class WooImageWriteDto
{
    [JsonPropertyName("id")]
    public long? Id { get; set; }
    [JsonPropertyName("src")]
    public string? Src { get; set; }
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    [JsonPropertyName("alt")]
    public string? Alt { get; set; }
}

internal sealed class WooCategoryDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
    [JsonPropertyName("parent")]
    public long Parent { get; set; }
    [JsonPropertyName("count")]
    public int Count { get; set; }
}

internal sealed class WooTagDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

internal sealed class WooAttributeDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";
    [JsonPropertyName("options")]
    public List<string> Options { get; set; } = [];
}

internal sealed class WooBrandDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

