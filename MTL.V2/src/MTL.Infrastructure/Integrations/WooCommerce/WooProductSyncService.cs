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

public sealed record WooSyncResult(int Processed, int Created, int Updated, IReadOnlyList<string> Errors);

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
}

public sealed record WooContentBeforeEdit(string? Description, string? ShortDescription);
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

public sealed class WooProductSyncService(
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

    public async Task<WooSyncResult> PullAllAsync(CancellationToken cancellationToken = default)
    {
        var companyId = RequireCompanyId();
        var connection = await GetConnectionAsync(cancellationToken);
        ConfigureClient(connection);
        await PullCategoriesAsync(companyId, cancellationToken);

        var job = new SyncJob
        {
            CompanyId = companyId,
            Type = "WooProductsPull",
            Status = SyncJobStatus.Running,
            StartedAtUtc = DateTimeOffset.UtcNow
        };
        db.SyncJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);

        var created = 0;
        var updated = 0;
        var processed = 0;
        var errors = new List<string>();

        try
        {
            const int pageSize = 100;
            for (var page = 1; ; page++)
            {
                // Store editable source, not the storefront rendering of shortcodes and paragraphs.
                using var response = await httpClient.GetAsync(
                    $"wp-json/wc/v3/products?context=edit&per_page={pageSize}&page={page}&orderby=id&order=asc",
                    cancellationToken);
                await EnsureWooSuccessAsync(response, "Lấy danh sách sản phẩm", cancellationToken);

                var products = await response.Content.ReadFromJsonAsync<List<WooProductDto>>(JsonOptions, cancellationToken)
                    ?? [];

                foreach (var woo in products)
                {
                    try
                    {
                        if (woo.Description is null || woo.ShortDescription is null)
                        {
                            errors.Add($"Woo #{woo.Id}: thiếu trường mô tả ở chế độ chỉnh sửa. Đã bỏ qua để giữ dữ liệu.");
                            continue;
                        }
                        var link = await db.WooProductLinks
                            .Include(x => x.Product)
                            .ThenInclude(x => x.CategoryAssignments)
                            .Include(x => x.Product)
                            .ThenInclude(x => x.Images)
                            .SingleOrDefaultAsync(x => x.WooProductId == woo.Id, cancellationToken);

                        var product = link?.Product;
                        if (product is null && !string.IsNullOrWhiteSpace(woo.Sku))
                        {
                            product = await db.Products
                                .Include(x => x.CategoryAssignments)
                                .Include(x => x.Images)
                                .SingleOrDefaultAsync(x => x.Sku == woo.Sku, cancellationToken);
                        }

                        if (product?.SyncState is ProductSyncState.PendingPush or ProductSyncState.Failed or ProductSyncState.Conflict)
                        {
                            errors.Add($"Woo #{woo.Id}: giữ thay đổi tại MTL đang chờ đồng bộ.");
                            continue;
                        }

                        if (product is null)
                        {
                            product = new Product { CompanyId = companyId };
                            db.Products.Add(product);
                            created++;
                        }
                        else
                        {
                            updated++;
                        }

                        MapFromWoo(product, woo);

                        if (link is null)
                        {
                            link = new WooProductLink
                            {
                                CompanyId = companyId,
                                Product = product,
                                WooProductId = woo.Id
                            };
                            db.WooProductLinks.Add(link);
                        }

                        link.WooPermalink = woo.Permalink;
                        link.WooCreatedAtUtc = woo.DateCreatedGmt;
                        link.LastPulledAtUtc = DateTimeOffset.UtcNow;
                        processed++;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        errors.Add($"Woo product {woo.Id}: {ex.Message}");
                    }
                }

                await db.SaveChangesAsync(cancellationToken);
                if (products.Count < pageSize)
                {
                    break;
                }
            }

            job.ProcessedCount = processed;
            job.FailedCount = errors.Count;
            job.Status = errors.Count == 0 ? SyncJobStatus.Succeeded : SyncJobStatus.Failed;
            job.Error = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors.Take(20));
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            connection.LastSuccessfulSyncAtUtc = errors.Count == 0 ? DateTimeOffset.UtcNow : connection.LastSuccessfulSyncAtUtc;
            connection.LastError = job.Error;
            await db.SaveChangesAsync(cancellationToken);

            return new WooSyncResult(processed, created, updated, errors);
        }
        catch (Exception ex)
        {
            var failedEntries = ex is DbUpdateConcurrencyException concurrencyException
                ? string.Join("; ", concurrencyException.Entries.Select(entry =>
                    $"{entry.Metadata.ClrType.Name}[State={entry.State}; {string.Join(", ", entry.Properties
                        .Where(property => property.Metadata.Name is nameof(ProductCategoryAssignment.Id)
                            or nameof(ProductCategoryAssignment.ProductId)
                            or nameof(ProductCategoryAssignment.WooCategoryId)
                            or nameof(ProductCategoryAssignment.IsDeleted))
                        .Select(property => $"{property.Metadata.Name}: {property.OriginalValue} -> {property.CurrentValue}"))}]"))
                : null;
            var failureMessage = string.IsNullOrWhiteSpace(failedEntries)
                ? ex.Message
                : $"{ex.Message} Thực thể xung đột: {failedEntries}.";

            // A failed SaveChanges leaves the tracked graph in an invalid state. Detach it before
            // recording the failed job so the original exception is not hidden by a second failure.
            db.ChangeTracker.Clear();
            var failedJob = await db.SyncJobs
                .SingleAsync(x => x.Id == job.Id, CancellationToken.None);
            var failedConnection = await db.WooCommerceConnections
                .SingleAsync(x => x.Id == connection.Id, CancellationToken.None);

            failedJob.Status = SyncJobStatus.Failed;
            failedJob.Error = failureMessage;
            failedJob.CompletedAtUtc = DateTimeOffset.UtcNow;
            failedConnection.LastError = failureMessage;
            await db.SaveChangesAsync(CancellationToken.None);
            throw new InvalidOperationException(failureMessage, ex);
        }
    }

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
        var connection = await GetConnectionAsync(cancellationToken);
        ConfigureClient(connection);

        // SalePrice is the effective price in MTL. Woo uses an empty string to end a sale.
        var discounted = product.RegularPrice > product.SalePrice;
        var regular = discounted ? product.RegularPrice!.Value : product.SalePrice;
        var brandIds = syncBrand ? await ResolveBrandAsync(product.Brand, cancellationToken) : null;
        var payload = new
        {
            name = product.Name,
            slug = product.Slug,
            date_created_gmt = product.PublishedAtUtc?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
            sku = IsGeneratedSku(product.Sku) || product.Sku == $"WOO-{product.WooLink?.WooProductId}" ? null : product.Sku,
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
            if (product.WooLink is not null)
            {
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
                if (!(sendDescription ? WooProductHtml.Equivalent(woo.Description, payload.description)
                    : WooProductHtml.MatchesSaved(woo.Description, product.Description))) differences.Add("mô tả sản phẩm");
                if (!(sendShort ? WooProductHtml.Equivalent(woo.ShortDescription, payload.short_description)
                    : WooProductHtml.MatchesSaved(woo.ShortDescription, product.ShortDescription))) differences.Add("mô tả ngắn");
                if (!woo.Categories.Select(x => x.Id).ToHashSet().SetEquals(payload.categories.Select(x => x.id)))
                    differences.Add("danh mục");
                if (brandIds != null && !woo.Brands.Select(x => x.Id).ToHashSet().SetEquals(brandIds))
                    differences.Add("thương hiệu");
                if (!woo.Tags.Select(x => NormalizeText(x.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(payload.tags.Select(x => NormalizeText(x.name)))) differences.Add("thẻ sản phẩm");
                if (woo.Images.Count != payload.images.Length || payload.images.Where((image, i) =>
                    (image.Id.HasValue ? image.Id != woo.Images[i].Id : image.Src != woo.Images[i].Src) ||
                    (verifyOnly && (string.IsNullOrWhiteSpace(woo.Images[i].Src) ||
                        (image.Alt != null && image.Alt != woo.Images[i].Alt)))).Any())
                    differences.Add("ảnh sản phẩm hoặc thứ tự ảnh");
            }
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
            var snapshot = await ReadBackAsync(link.WooProductId, cancellationToken, full: true, strict: true);
            var remaining = Differences(snapshot, sendDescription: false, sendShort: false);
            if (remaining.Count != 0)
                throw new WooCommerceRequestException(
                    $"Woo #{link.WooProductId} còn khác ở {string.Join(", ", remaining)}. Chưa đổi trạng thái.",
                    HttpStatusCode.Conflict, "woo_fields_mismatch");
            // Keep all product fields, images and LastPushedAtUtc intact. Rotate the token
            // so a late result cannot be mistaken for verification of a newer local edit.
            product.WooModifiedAtUtc = snapshot.DateModifiedGmt ?? product.WooModifiedAtUtc;
            product.SyncState = ProductSyncState.Synced;
            product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
            product.ConcurrencyToken = Guid.NewGuid();
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var recoveredWoo = product.WooLink is null
            ? await FindExistingWooProductAsync(product, cancellationToken)
            : null;
        var wooProductId = product.WooLink?.WooProductId ?? recoveredWoo?.Id;

        // A title/price edit must not feed historical rendered HTML back into WordPress.
        // Compare against the database snapshot, never a "changed" flag supplied by the browser.
        var editing = product.WooLink is not null && beforeEdit is not null;
        var sendDescription = !editing || (beforeEdit!.Description ?? "") != (product.Description ?? "");
        var sendShort = !editing || (beforeEdit!.ShortDescription ?? "") != (product.ShortDescription ?? "");
        var update = JsonSerializer.SerializeToNode(payload, JsonOptions)!.AsObject();
        if (!sendDescription) update.Remove("description");
        if (!sendShort) update.Remove("short_description");

        if (editing && (sendDescription || sendShort) && product.WooModifiedAtUtc is { } lastKnown)
        {
            var current = await ReadBackAsync(wooProductId!.Value, cancellationToken, full: true);
            if (current.DateModifiedGmt > lastKnown &&
                ((sendDescription && !WooProductHtml.MatchesSaved(current.Description, beforeEdit!.Description)
                    && !WooProductHtml.Equivalent(current.Description, payload.description)) ||
                 (sendShort && !WooProductHtml.MatchesSaved(current.ShortDescription, beforeEdit!.ShortDescription)
                    && !WooProductHtml.Equivalent(current.ShortDescription, payload.short_description))))
                throw new WooCommerceRequestException(
                    $"Woo #{current.Id} có mô tả mới hơn. Hãy đối chiếu trước khi gửi lại.",
                    HttpStatusCode.Conflict, "woo_description_conflict");
        }

        using var response = wooProductId.HasValue
            ? await httpClient.PutAsJsonAsync(
                $"wp-json/wc/v3/products/{wooProductId.Value}",
                update,
                JsonOptions,
                cancellationToken)
            : await httpClient.PostAsJsonAsync(
                "wp-json/wc/v3/products",
                payload,
                JsonOptions,
                cancellationToken);

        var operation = wooProductId.HasValue
            ? $"Cập nhật sản phẩm Woo #{wooProductId.Value}"
            : "Tạo sản phẩm trên WooCommerce";
        await EnsureWooSuccessAsync(response, operation, cancellationToken);
        var woo = await response.Content.ReadFromJsonAsync<WooProductDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("WooCommerce trả về dữ liệu không hợp lệ.");

        // A successful PUT can echo values that were not persisted by a WordPress hook.
        if (product.WooLink is not null)
        {
            try
            {
                if (woo.Id != wooProductId)
                    throw new InvalidOperationException("Mã sản phẩm trả về không khớp.");
                var stored = await ReadBackAsync(woo.Id, cancellationToken, full: true);
                Dictionary<string, string> ContentChanges(WooProductDto current)
                {
                    var changes = new Dictionary<string, string>();
                    if (NormalizeText(current.Name) != NormalizeText(payload.name)) changes["name"] = payload.name;
                    if (sendDescription && !WooProductHtml.Equivalent(current.Description, payload.description)) changes["description"] = payload.description;
                    if (sendShort && !WooProductHtml.Equivalent(current.ShortDescription, payload.short_description)) changes["short_description"] = payload.short_description;
                    return changes;
                }

                var correction = new Dictionary<string, string>();
                if (ContentChanges(stored).Count > 0 && !(stored.DateModifiedGmt > woo.DateModifiedGmt))
                {
                    // A cache or a replica may still serve the previous revision just after a PUT.
                    var first = stored;
                    await Task.Delay(500, cancellationToken);
                    stored = await ReadBackAsync(woo.Id, cancellationToken, full: true);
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
                if (correction.Count > 0 && !(stored.DateModifiedGmt > woo.DateModifiedGmt))
                {
                    if (!correction.Keys.Any(k => k is "name" or "description" or "short_description"))
                        await Task.Delay(400, cancellationToken);
                    var version = await db.Products.AsNoTracking().Where(x => x.Id == product.Id)
                        .Select(x => x.ConcurrencyToken).SingleAsync(cancellationToken);
                    if (version != product.ConcurrencyToken)
                        throw new InvalidOperationException("Sản phẩm đã được sửa trong lúc đồng bộ.");
                    using var retry = await httpClient.PostAsJsonAsync(
                        $"wp-json/wc/v3/products/{woo.Id}?_mtl={Guid.NewGuid():N}", correction, JsonOptions, cancellationToken);
                    await EnsureWooSuccessAsync(retry, $"Cập nhật lại Woo #{woo.Id}", cancellationToken);
                    stored = await ReadBackAsync(woo.Id, cancellationToken, full: true);
                }
                woo = stored;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                product.SyncState = ProductSyncState.Failed;
                await db.SaveChangesAsync(cancellationToken);
                throw new WooCommerceRequestException($"Woo #{wooProductId} đã nhận yêu cầu nhưng chưa xác minh được dữ liệu. Hãy kiểm tra lại trên WordPress.",
                    HttpStatusCode.BadGateway, "woo_verify_failed", ex);
            }
        }

        var differences = Differences(woo, sendDescription, sendShort);
        await SavePushResultAsync(product, woo, differences.Count == 0, cancellationToken);
        if (differences.Count > 0)
            throw new WooCommerceRequestException($"Woo #{woo.Id} chưa khớp: {string.Join(", ", differences)}. Đối chiếu bản trên Woo trước khi đồng bộ lại.",
                HttpStatusCode.Conflict, "woo_fields_mismatch");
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
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) await Task.Delay(400, cancellationToken);
            using var response = await httpClient.PostAsJsonAsync($"wp-json/wc/v3/products/{id}?_mtl={Guid.NewGuid():N}", changes, JsonOptions, cancellationToken);
            await EnsureWooSuccessAsync(response, $"Cập nhật Woo #{id}", cancellationToken);
            var stored = await ReadBackAsync(id, cancellationToken);
            if (syncDate && stored.DateCreatedGmt?.ToUnixTimeSeconds() != product.PublishedAtUtc?.ToUnixTimeSeconds())
                continue;
            var matches = field switch
            {
                "stock" => stored.StockStatus == changes["stock_status"],
                "price" => ParseMoney(stored.Price) == product.SalePrice &&
                    (changes["sale_price"] == "" ? string.IsNullOrEmpty(stored.SalePrice) && ParseMoney(stored.RegularPrice) == product.SalePrice
                        : ParseMoney(stored.SalePrice) == product.SalePrice),
                _ => true
            };
            if (!matches) continue;
            if (syncDate) product.WooLink.WooCreatedAtUtc = stored.DateCreatedGmt;
            product.WooLink.LastPushedAtUtc = DateTimeOffset.UtcNow;
            return;
        }
        throw new InvalidOperationException($"Woo #{id} chưa xác nhận giá trị mới. Kiểm tra lại trên website.");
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
            throw new InvalidOperationException($"Không xác định được thương hiệu “{brand}” trên WooCommerce. Kiểm tra lại tên thương hiệu.");
        return [matches[0].Id];
    }

    private async Task<WooProductDto> ReadBackAsync(long id, CancellationToken cancellationToken, bool full = false, bool strict = false)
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
                fields.Split(',').Any(field => field is not ("stock_quantity" or "permalink") &&
                    (!document.RootElement.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)))
                throw new InvalidOperationException("Woo trả thiếu trường dữ liệu để xác minh.");
            stored = document.RootElement.Deserialize<WooProductDto>(JsonOptions);
        }
        else stored = await response.Content.ReadFromJsonAsync<WooProductDto>(JsonOptions, cancellationToken);
        if (stored is null || stored.Id != id || string.IsNullOrWhiteSpace(stored.StockStatus))
            throw new InvalidOperationException("WooCommerce trả về sản phẩm không hợp lệ.");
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
        var wasLinked = product.WooLink != null;
        var requestedDate = product.PublishedAtUtc;
        ApplyPushResult(product, woo, verified);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // WooCommerce has already accepted the POST/PUT. Reload the latest local graph and
            // persist the returned Woo ID instead of repeating the remote request and creating a
            // duplicate product.
            db.ChangeTracker.Clear();
            var current = await db.Products
                .Include(item => item.WooLink)
                .Include(item => item.CategoryAssignments)
                .Include(item => item.Images)
                .SingleAsync(item => item.Id == product.Id, cancellationToken);
            if (wasLinked && (current.ConcurrencyToken != product.ConcurrencyToken || current.WooLink?.WooProductId != woo.Id))
                throw new WooCommerceRequestException("Sản phẩm đã thay đổi trong lúc đồng bộ. Hãy tải lại sản phẩm.",
                    HttpStatusCode.Conflict, "woo_concurrent_update");
            var changed = current.Availability != product.Availability || current.PublishedAtUtc != requestedDate;
            ApplyPushResult(current, woo, verified && !changed);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException retryException)
            {
                var conflicts = string.Join("; ", retryException.Entries.Select(entry =>
                    $"{entry.Metadata.ClrType.Name}[{entry.State}] " +
                    string.Join(", ", entry.Properties
                        .Where(property => property.Metadata.IsConcurrencyToken)
                        .Select(property =>
                            $"{property.Metadata.Name}: {property.OriginalValue} -> {property.CurrentValue}"))));
                throw new InvalidOperationException(
                    $"Không thể lưu kết quả đồng bộ WooCommerce sau khi tải lại dữ liệu. Xung đột: {conflicts}.",
                    retryException);
            }
            if (changed)
                throw new WooCommerceRequestException("Sản phẩm đã thay đổi trong lúc đồng bộ. Hãy tải lại sản phẩm.",
                    HttpStatusCode.Conflict, "woo_concurrent_update");
        }
    }

    private void ApplyPushResult(Product product, WooProductDto woo, bool verified)
    {
        if (product.WooLink is null)
        {
            product.WooLink = new WooProductLink
            {
                CompanyId = product.CompanyId,
                ProductId = product.Id,
                Product = product,
                WooProductId = woo.Id
            };
            db.WooProductLinks.Add(product.WooLink);
        }
        else
        {
            product.WooLink.WooProductId = woo.Id;
        }

        product.WooLink.WooPermalink = woo.Permalink ?? product.WooLink.WooPermalink;
        product.WooLink.WooCreatedAtUtc = woo.DateCreatedGmt;
        if (!verified)
        {
            product.SyncState = ProductSyncState.Failed;
            return;
        }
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
        Product product,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(product.Name)) return null;

        var search = Uri.EscapeDataString(product.Name.Trim());
        using var response = await httpClient.GetAsync(
            $"wp-json/wc/v3/products?per_page=100&status=any&orderby=id&order=desc&search={search}",
            cancellationToken);
        await EnsureWooSuccessAsync(response, "Tìm sản phẩm trên WooCommerce", cancellationToken);

        var candidates = await response.Content.ReadFromJsonAsync<List<WooProductDto>>(JsonOptions, cancellationToken)
            ?? [];
        var marker = product.Id.ToString("D");
        var recovered = candidates.FirstOrDefault(candidate => candidate.MetaData.Any(meta =>
            meta.Key.Equals(MtlProductIdMetaKey, StringComparison.Ordinal) &&
            MetaValueEquals(meta.Value, marker)));
        if (recovered is not null) return recovered;

        var recentExactMatches = candidates
            .Where(candidate => candidate.Name.Equals(product.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(candidate => candidate.DateCreatedGmt >= DateTimeOffset.UtcNow.AddDays(-1))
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
        var existing = await db.WooCategories.ToDictionaryAsync(x => x.WooCategoryId, cancellationToken);
        const int pageSize = 100;

        for (var page = 1; ; page++)
        {
            var response = await httpClient.GetAsync(
                $"wp-json/wc/v3/products/categories?per_page={pageSize}&page={page}&orderby=id&order=asc",
                cancellationToken);
            await EnsureWooSuccessAsync(response, "Lấy danh mục WooCommerce", cancellationToken);
            var categories = await response.Content.ReadFromJsonAsync<List<WooCategoryDto>>(JsonOptions, cancellationToken)
                ?? [];

            foreach (var woo in categories)
            {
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
            if (categories.Count < pageSize)
            {
                break;
            }
        }
    }

    private void MapFromWoo(Product product, WooProductDto woo)
    {
        product.Sku = string.IsNullOrWhiteSpace(woo.Sku) ? $"WOO-{woo.Id}" : woo.Sku;
        product.Name = woo.Name;
        product.Slug = woo.Slug;
        product.PublishedAtUtc = woo.DateCreatedGmt ?? product.PublishedAtUtc;
        product.ShortDescription = woo.ShortDescription;
        product.Description = woo.Description;
        product.RegularPrice = ParseMoney(woo.RegularPrice);
        product.SalePrice = ParseMoney(woo.SalePrice) ?? ParseMoney(woo.Price) ?? 0;
        product.StockQuantity = woo.StockQuantity ?? 0;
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
            ?.Options.FirstOrDefault() ?? product.Brand;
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

    private static bool IsGeneratedSku(string sku) => sku.StartsWith("MTL-AUTO-", StringComparison.OrdinalIgnoreCase);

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
                if (root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
                {
                    errorCode = codeElement.GetString();
                }
                if (root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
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
            errorCode);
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
    public DateTimeOffset? DateModifiedGmt { get; set; }
    [JsonPropertyName("meta_data")]
    public List<WooMetaDataDto> MetaData { get; set; } = [];
    [JsonPropertyName("date_created_gmt")]
    public DateTimeOffset? DateCreatedGmt { get; set; }
    [JsonPropertyName("images")]
    public List<WooImageDto> Images { get; set; } = [];
    [JsonPropertyName("categories")]
    public List<WooCategoryDto> Categories { get; set; } = [];
    [JsonPropertyName("tags")]
    public List<WooTagDto> Tags { get; set; } = [];
    [JsonPropertyName("attributes")]
    public List<WooAttributeDto> Attributes { get; set; } = [];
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

