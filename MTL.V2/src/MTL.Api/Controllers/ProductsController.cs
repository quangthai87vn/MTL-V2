using System.Text.Json;
using MTL.Domain.Auditing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/products")]
public sealed class ProductsController(
    AppDbContext db,
    ICurrentUser currentUser,
    IWooProductSyncService wooSync)
    : ControllerBase
{
    [Authorize(Policy = Permissions.ProductsRead)]
    [HttpGet("quick-counts")]
    public async Task<IActionResult> QuickCounts(CancellationToken ct)
    {
        var counts = await db.Products.GroupBy(_ => 1).Select(g => new
        {
            all = g.Count(), available = g.Count(x => x.Availability == ProductAvailability.InStock),
            soldOut = g.Count(x => x.Availability == ProductAvailability.OutOfStock),
            draft = g.Count(x => x.Status == ProductStatus.Draft), failed = g.Count(x => x.SyncState == ProductSyncState.Failed)
        }).FirstOrDefaultAsync(ct);
        return Ok(counts ?? new { all = 0, available = 0, soldOut = 0, draft = 0, failed = 0 });
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPut("{id:guid}/quick")]
    [WooSyncErrors]
    public async Task<IActionResult> QuickUpdate(Guid id, QuickProductRequest request, CancellationToken ct)
    {
        var product = await ProductGraph().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (product is null) return NotFound();
        if (product.ConcurrencyToken != request.ConcurrencyToken)
            return ProductConflict(product);
        if (IsWriting(product) || product.SyncState == ProductSyncState.Conflict)
            return WooSyncErrorsAttribute.Response(WriteActive);
        var previous = product.SyncState;
        var priorFields = await PreviousWriteAsync(product, ct);
        switch (request.Field)
        {
            case "stock" when request.Availability is { } stock && Enum.IsDefined(stock):
                if (product.TrackInventory) return BadRequest(new { message = "Hãy chỉnh số lượng tại Kiểm kê kho hàng." });
                if (request.PublishedAtUtc is { } published)
                {
                    if (published > DateTimeOffset.UtcNow)
                        return BadRequest(new { message = "Ngày xuất bản không được ở tương lai." });
                    product.PublishedAtUtc = published.ToUniversalTime();
                }
                product.Availability = stock;
                break;
            case "price" when request.SalePrice is > 0 and <= 999999999999m && decimal.Truncate(request.SalePrice.Value) == request.SalePrice:
                if (product.RegularPrice > product.SalePrice && request.SalePrice > product.RegularPrice)
                    return BadRequest(new { message = "Giá bán vượt giá gốc. Mở chỉnh sửa đầy đủ để đổi cả hai giá." });
                if (!(product.RegularPrice > product.SalePrice)) product.RegularPrice = request.SalePrice;
                product.SalePrice = request.SalePrice.Value;
                break;
            case "date" when request.PublishedAtUtc is { } date && date <= DateTimeOffset.UtcNow:
                product.PublishedAtUtc = date.ToUniversalTime();
                break;
            default: return BadRequest(new { message = "Kiểm tra giá, trạng thái kho hoặc ngày xuất bản." });
        }
        product.SyncState = ProductSyncState.PendingPush;
        product.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        // No Woo ID exists for a field-only write. Use the normal guarded create flow.
        if (product.WooLink is null)
        {
            var result = await PushOrMarkFailedAsync(product);
            return Ok(new { warning = result.Warning, code = result.Issue?.Code, traceId = result.TraceId });
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await wooSync.PushFieldAsync(product, request.Field, timeout.Token,
                includePublicationDate: request.Field == "stock" && request.PublishedAtUtc.HasValue);
        }
        catch (Exception ex)
        {
            var result = await RecordFailureAsync(product, WooSyncIssue.From(ex), WooSyncIssue.Trace(), priorFields);
            return Ok(new { warning = result.Warning, code = result.Issue?.Code, traceId = result.TraceId });
        }
        // A successful field-only write cannot certify a previously failed full update.
        if (previous is ProductSyncState.Failed or ProductSyncState.PendingPush)
        {
            var result = await RecordFailureAsync(product, new("WOO_PREVIOUS_FAILURE",
                "Đã cập nhật trường này. Cần kiểm tra lần đồng bộ trước.", 409), WooSyncIssue.Trace(), priorFields);
            return Ok(new { warning = result.Warning, code = result.Issue?.Code, traceId = result.TraceId });
        }
        product.SyncState = ProductSyncState.Synced;
        product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        return Ok(new { warning = (string?)null, code = (string?)null, traceId = (string?)null });
    }

    internal Guid[]? ExportIds { get; set; }

    [Authorize(Policy = Permissions.ProductsRead)]
    [HttpGet]
    public async Task<ActionResult<PagedResult<ProductListItem>>> GetAll(
        [FromQuery] string? search,
        [FromQuery] string stock = "all",
        [FromQuery] ProductStatus? status = null,
        [FromQuery] ProductSyncState? syncState = null,
        [FromQuery] long? categoryId = null,
        [FromQuery] string? category = null,
        [FromQuery] string? brand = null,
        [FromQuery] string warning = "all",
        [FromQuery] string sort = "newest",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24,
        CancellationToken cancellationToken = default,
        [FromQuery] string? exactSku = null)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var query = db.Products.AsNoTracking();
        if (ExportIds is { Length: > 0 } exportIds) query = query.Where(x => exportIds.Contains(x.Id));
        if (exactSku != null)
        {
            query = query.Where(x => x.Sku == exactSku);
        }
        else if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x =>
                EF.Functions.ILike(x.Name, $"%{term}%") ||
                EF.Functions.ILike(x.Sku, $"%{term}%") ||
                (x.Brand != null && EF.Functions.ILike(x.Brand, $"%{term}%")) ||
                (x.CategoryName != null && EF.Functions.ILike(x.CategoryName, $"%{term}%")));
        }

        query = stock.ToLowerInvariant() switch
        {
            "in_stock" => query.Where(x => x.Availability == ProductAvailability.InStock),
            "out_of_stock" => query.Where(x => x.Availability == ProductAvailability.OutOfStock),
            "on_backorder" => query.Where(x => x.Availability == ProductAvailability.OnBackorder),
            _ => query
        };

        if (status.HasValue)
        {
            query = query.Where(x => x.Status == status.Value);
        }

        if (syncState.HasValue)
        {
            query = query.Where(x => x.SyncState == syncState.Value);
        }

        if (categoryId.HasValue)
        {
            var hierarchy = await db.WooCategories.AsNoTracking()
                .Select(x => new CategoryHierarchyRow(x.WooCategoryId, x.ParentWooCategoryId))
                .ToListAsync(cancellationToken);
            var categoryIds = GetCategoryAndDescendantIds(categoryId.Value, hierarchy);
            query = query.Where(x =>
                x.CategoryAssignments.Any(assignment => categoryIds.Contains(assignment.WooCategoryId)) ||
                (x.WooCategoryId.HasValue && categoryIds.Contains(x.WooCategoryId.Value)));
        }
        else if (!string.IsNullOrWhiteSpace(category))
        {
            query = query.Where(x => x.CategoryName == category);
        }

        if (!string.IsNullOrWhiteSpace(brand))
        {
            query = query.Where(x => x.Brand == brand);
        }

        query = warning.ToLowerInvariant() switch
        {
            "missing_image" => query.Where(x => x.PrimaryImageUrl == null || x.PrimaryImageUrl == ""),
            "missing_price" => query.Where(x => x.SalePrice <= 0),
            "missing_any" => query.Where(x => x.SalePrice <= 0 || x.PrimaryImageUrl == null || x.PrimaryImageUrl == ""),
            _ => query
        };

        var total = await query.CountAsync(cancellationToken);
        var ordered = sort.ToLowerInvariant() switch
        {
            "repair" => query.OrderByDescending(x => x.Sku.ToLower() == (search ?? "").Trim().ToLower()).ThenBy(x => x.Name),
            "updated" => query.OrderByDescending(x => x.UpdatedAtUtc),
            "oldest" => query.OrderBy(x => x.PublishedAtUtc ?? (x.WooLink != null ? x.WooLink.WooCreatedAtUtc : null) ?? x.CreatedAtUtc).ThenBy(x => x.Name),
            "price_asc" => query.OrderBy(x => x.SalePrice).ThenBy(x => x.Name),
            "price_desc" => query.OrderByDescending(x => x.SalePrice).ThenBy(x => x.Name),
            "name_asc" => query.OrderBy(x => x.Name),
            "stock_desc" => query.OrderByDescending(x => x.StockQuantity).ThenBy(x => x.Name),
            _ => query.OrderByDescending(x => x.PublishedAtUtc ?? (x.WooLink != null ? x.WooLink.WooCreatedAtUtc : null) ?? x.CreatedAtUtc).ThenBy(x => x.Name)
        };

        var rows = await ordered
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id, x.Sku, x.Name, x.Slug, x.SalePrice, x.RegularPrice, x.CostPrice, x.Unit,
                x.StockQuantity, x.TrackInventory, x.Availability, x.Status, x.SyncState,
                x.PrimaryImageUrl, x.Brand, x.CategoryName, x.TagsJson, x.WooCategoryId,
                x.PublishedAtUtc, x.CreatedAtUtc, x.UpdatedAtUtc, x.ConcurrencyToken,
                CategoryNames = x.CategoryAssignments.OrderBy(category => category.Name).Select(category => category.Name).ToList(),
                WooProductId = x.WooLink != null ? (long?)x.WooLink.WooProductId : null,
                WooPermalink = x.WooLink != null ? x.WooLink.WooPermalink : null,
                WooCreatedAtUtc = x.WooLink != null ? x.WooLink.WooCreatedAtUtc : null
            })
            .ToListAsync(cancellationToken);
        // Match the repair quote check. Only the intake picker needs reservation/serial data.
        var intakeIds = rows.Select(x => x.Id).ToList();
        var intake = string.Equals(sort, "repair", StringComparison.OrdinalIgnoreCase);
        var reserved = intake ? await db.SalesInventoryReservations.AsNoTracking()
            .Where(x => intakeIds.Contains(x.ProductId) && x.Status == MTL.Domain.Sales.SalesReservationStatus.Active)
            .GroupBy(x => x.ProductId).ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.Quantity), cancellationToken)
            : new Dictionary<Guid, decimal>();
        var serialized = intake ? await db.ProductSerials.AsNoTracking().Where(x => intakeIds.Contains(x.ProductId))
            .Select(x => x.ProductId).Distinct().ToListAsync(cancellationToken) : [];
        var items = rows.Select(row => new ProductListItem(
            row.Id,
            row.Sku,
            row.Name,
            row.Slug,
            row.SalePrice,
            row.RegularPrice,
            row.CostPrice,
            row.StockQuantity,
            row.TrackInventory,
            row.Availability,
            row.Status,
            row.SyncState,
            row.PrimaryImageUrl,
            row.Brand,
            row.CategoryName,
            row.CategoryNames.Count > 0 ? row.CategoryNames : row.CategoryName is null ? [] : [row.CategoryName],
            ProductTagCollection.Deserialize(row.TagsJson),
            row.WooCategoryId,
            row.WooProductId,
            row.WooPermalink,
            row.PublishedAtUtc ?? row.WooCreatedAtUtc ?? row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.ConcurrencyToken)
        {
            Unit = row.Unit,
            AvailableQuantity = intake && row.TrackInventory ? row.StockQuantity - reserved.GetValueOrDefault(row.Id) : null,
            HasSerials = intake ? serialized.Contains(row.Id) : null
        }).ToList();

        return Ok(new PagedResult<ProductListItem>(items, total, page, pageSize));
    }

    [Authorize(Policy = Permissions.ProductsRead)]
    [HttpGet("filter-options")]
    public async Task<ActionResult<ProductFilterOptions>> GetFilterOptions(CancellationToken cancellationToken)
    {
        var wooCategories = await db.WooCategories.AsNoTracking()
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);
        List<ProductCategoryOption> categories;
        if (wooCategories.Count > 0)
        {
            categories = BuildCategoryTree(wooCategories);
        }
        else
        {
            var categoryRows = await db.Products.AsNoTracking()
                .Where(x => x.CategoryName != null && x.CategoryName != "")
                .Select(x => new { Name = x.CategoryName!, x.WooCategoryId })
                .ToListAsync(cancellationToken);
            categories = categoryRows
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new ProductCategoryOption(
                    x.Key,
                    x.Select(item => item.WooCategoryId).FirstOrDefault(id => id.HasValue),
                    null,
                    0,
                    x.Key,
                    x.Count()))
                .OrderBy(x => x.Name)
                .ToList();
        }

        var brandRows = await db.Products.AsNoTracking()
            .Where(x => x.Brand != null && x.Brand != "")
            .Select(x => x.Brand!)
            .ToListAsync(cancellationToken);
        var brands = brandRows
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => new ProductBrandOption(x.Key, x.Count()))
            .OrderBy(x => x.Name)
            .ToList();

        var tagRows = await db.Products.AsNoTracking()
            .Where(x => x.TagsJson != "[]")
            .Select(x => x.TagsJson)
            .ToListAsync(cancellationToken);
        var tags = tagRows
            .SelectMany(ProductTagCollection.Deserialize)
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ProductTagOption(group.Key, group.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Name)
            .Take(30)
            .ToList();

        return Ok(new ProductFilterOptions(categories, brands, tags));
    }

    [Authorize(Policy = Permissions.ProductsRead)]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductDetails>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var product = await db.Products.AsNoTracking()
            .Include(x => x.WooLink)
            .Include(x => x.CategoryAssignments)
            .Include(x => x.Images)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        return product is null ? NotFound() : Ok(await CurrentDetailsAsync(product, cancellationToken));
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost]
    [WooSyncErrors]
    public async Task<ActionResult<ProductDetails>> Create(
        SaveProductRequest request,
        CancellationToken cancellationToken = default)
    {
        if (ValidateRequest(request) is { } validationMessage)
        {
            return BadRequest(new { message = validationMessage });
        }

        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var productId = request.ClientRequestId is { } requestedId && requestedId != Guid.Empty
            ? requestedId
            : Guid.NewGuid();
        var existingRequest = await db.Products.AsNoTracking()
            .Include(x => x.WooLink)
            .Include(x => x.CategoryAssignments)
            .Include(x => x.Images)
            .SingleOrDefaultAsync(x => x.Id == productId, cancellationToken);
        if (existingRequest is not null)
        {
            return Ok(await CurrentDetailsAsync(existingRequest, cancellationToken));
        }

        var normalizedSku = string.IsNullOrWhiteSpace(request.Sku)
            ? $"MTL-AUTO-{productId:N}"
            : request.Sku.Trim();
        if (!normalizedSku.StartsWith("MTL-AUTO-", StringComparison.OrdinalIgnoreCase) &&
            await db.Products.AnyAsync(x => x.Sku == normalizedSku, cancellationToken))
        {
            return WooSyncErrorsAttribute.Response(new("WOO_SKU_CONFLICT", "SKU đã tồn tại.", 409));
        }

        var product = new Product
        {
            Id = productId,
            CompanyId = companyId,
            Sku = normalizedSku,
            Name = request.Name.Trim(),
            Slug = await BuildUniqueSlugAsync(request.Slug, request.Name, null, cancellationToken),
            PublishedAtUtc = request.PublishedAtUtc ?? DateTimeOffset.UtcNow,
            ShortDescription = request.ShortDescription,
            Description = request.Description,
            Brand = request.Brand,
            CategoryName = request.CategoryName,
            WooCategoryId = request.WooCategoryId,
            SalePrice = request.SalePrice,
            RegularPrice = request.RegularPrice,
            CostPrice = request.CostPrice,
            StockQuantity = request.StockQuantity,
            Unit = request.Unit,
            TrackInventory = request.TrackInventory,
            Availability = request.Availability,
            CatalogVisibility = request.CatalogVisibility,
            Status = request.Status,
            TagsJson = ProductTagCollection.Serialize(request.Tags),
            PrimaryImageUrl = request.PrimaryImageUrl,
            SyncState = ProductSyncState.PendingPush
        };

        db.Products.Add(product);
        await ApplyProductCategoriesAsync(product, request.WooCategoryIds, request.WooCategoryId, cancellationToken);
        ApplyProductImages(product, request.Images, request.PrimaryImageUrl);
        await db.SaveChangesAsync(cancellationToken);

        var syncResult = await PushOrMarkFailedAsync(product);
        if (syncResult.Product.ConcurrencyToken != product.ConcurrencyToken)
            return ProductConflict(syncResult.Product);
        return CreatedAtAction(nameof(GetById), new { id = product.Id }, syncResult.Details());
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPut("{id:guid}")]
    [WooSyncErrors]
    public async Task<ActionResult<ProductDetails>> Update(
        Guid id,
        SaveProductRequest request,
        CancellationToken cancellationToken = default)
    {
        if (ValidateRequest(request) is { } validationMessage)
        {
            return BadRequest(new { message = validationMessage });
        }

        var product = await db.Products
            .Include(x => x.WooLink)
            .Include(x => x.CategoryAssignments)
            .Include(x => x.Images)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        if (product.ConcurrencyToken != request.ConcurrencyToken)
        {
            return ProductConflict(product);
        }

        if (IsWriting(product)) return WooSyncErrorsAttribute.Response(WriteActive);
        var normalizedSku = string.IsNullOrWhiteSpace(request.Sku) ? product.Sku : request.Sku.Trim();
        if (normalizedSku != product.Sku &&
            await db.Products.AnyAsync(x => x.Id != id && x.Sku == normalizedSku, cancellationToken))
        {
            return WooSyncErrorsAttribute.Response(new("WOO_SKU_CONFLICT", "SKU đã tồn tại.", 409));
        }

        // A failed edit is already stored locally. Do not mistake it for the last
        // confirmed Woo version when the user saves the same content again.
        var retry = await PreviousWriteAsync(product, cancellationToken);
        var beforeEdit = new WooContentBeforeEdit(product.Description, product.ShortDescription,
            retry?.Description == true, retry?.ShortDescription == true);
        var syncBrand = product.Brand != request.Brand || request.SyncBrand || retry?.Brand == true;
        product.Sku = normalizedSku;
        product.Name = request.Name.Trim();
        product.Slug = await BuildUniqueSlugAsync(request.Slug, request.Name, product.Id, cancellationToken);
        product.PublishedAtUtc = request.PublishedAtUtc ?? product.PublishedAtUtc ?? product.WooLink?.WooCreatedAtUtc ?? product.CreatedAtUtc;
        product.ShortDescription = request.ShortDescription;
        product.Description = request.Description;
        product.Brand = request.Brand;
        product.CategoryName = request.CategoryName;
        product.WooCategoryId = request.WooCategoryId;
        product.SalePrice = request.SalePrice;
        product.RegularPrice = request.RegularPrice;
        product.CostPrice = request.CostPrice;
        product.StockQuantity = request.StockQuantity;
        product.Unit = request.Unit;
        product.TrackInventory = request.TrackInventory;
        product.Availability = request.Availability;
        product.CatalogVisibility = request.CatalogVisibility;
        product.Status = request.Status;
        product.TagsJson = ProductTagCollection.Serialize(request.Tags);
        product.PrimaryImageUrl = request.PrimaryImageUrl;
        product.SyncState = ProductSyncState.PendingPush;
        product.ConcurrencyToken = Guid.NewGuid();
        await ApplyProductCategoriesAsync(product, request.WooCategoryIds, request.WooCategoryId, cancellationToken);
        ApplyProductImages(product, request.Images, request.PrimaryImageUrl);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var currentProduct = await LoadProductGraphAsync(id, cancellationToken);
            return ProductConflict(currentProduct);
        }

        var syncResult = await PushOrMarkFailedAsync(product, syncBrand, beforeEdit);
        if (syncResult.Product.ConcurrencyToken != product.ConcurrencyToken)
            return ProductConflict(syncResult.Product);
        return Ok(syncResult.Details());
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpDelete("{id:guid}")]
    [WooSyncErrors]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await wooSync.DeleteAsync(id, force: false, cancellationToken: cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return NoContent();
        }
        catch (WooCommerceRequestException exception)
        {
            return WooSyncErrorsAttribute.Response(WooSyncIssue.From(exception));
        }
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpGet("{id:guid}/woo-description-check")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [WooSyncErrors]
    public async Task<ActionResult<WooDescriptionReport>> CheckDescriptions(Guid id, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().Include(p => p.WooLink)
            .SingleOrDefaultAsync(p => p.Id == id && p.CompanyId == currentUser.CompanyId, ct);
        if (product is null) return NotFound();
        if (product.WooLink is null) return WooSyncErrorsAttribute.Response(new("WOO_NOT_LINKED", "Sản phẩm chưa liên kết với Woo.", 409));
        try
        {
            return Ok(await wooSync.CheckDescriptionsAsync(product, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return WooSyncErrorsAttribute.Response(WooSyncIssue.From(ex));
        }
    }

    // This POST only updates the local verification state. Woo is never written to.
    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost("{id:guid}/verify-woocommerce")]
    [WooSyncErrors]
    public async Task<ActionResult<ProductDetails>> VerifyWoo(Guid id, VerifyWooRequest request, CancellationToken ct)
    {
        var product = await db.Products.Include(p => p.WooLink).Include(p => p.CategoryAssignments).Include(p => p.Images)
            .SingleOrDefaultAsync(p => p.Id == id && p.CompanyId == currentUser.CompanyId, ct);
        if (product is null) return NotFound();
        if (product.ConcurrencyToken != request.ConcurrencyToken || product.WooLink?.WooProductId != request.WooProductId ||
            product.SyncState != ProductSyncState.Failed)
            return ProductConflict(product);
        try
        {
            await wooSync.VerifyLinkedAsync(product, ct);
            return Ok(ToDetails(product));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return WooSyncErrorsAttribute.Response(WooSyncIssue.From(ex));
        }
    }

    [Authorize(Policy = Permissions.WooCommerceManage)]
    [HttpPost("{id:guid}/push-to-woocommerce")]
    [WooSyncErrors]
    public async Task<IActionResult> PushToWoo(Guid id, CancellationToken cancellationToken)
    {
        var result = await SendExistingAsync(id, "push", WooSyncIssue.Trace(), cancellationToken);
        return result.Issue is { } issue
            ? WooSyncErrorsAttribute.Response(issue, result.TraceId)
            : Ok(new { verified = true, message = "Đã cập nhật và xác minh sản phẩm trên WooCommerce." });
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost("bulk")]
    [WooSyncErrors]
    public async Task<IActionResult> Bulk(
        BulkProductRequest request,
        CancellationToken cancellationToken)
    {
        var ids = request.ProductIds.Distinct().ToList();
        if (ids.Count is < 1 or > 100)
        {
            return BadRequest(new { message = "Mỗi lần chỉ xử lý từ 1 đến 100 sản phẩm." });
        }

        var action = request.Action.Trim().ToLowerInvariant();
        if (action is not ("push" or "publish" or "draft" or "trash"))
        {
            return BadRequest(new { message = "Thao tác hàng loạt không hợp lệ." });
        }

        if(action!="trash"){
            var targets=await WooJobsController.Targets(db,ids,cancellationToken);
            if(targets.Count!=ids.Count)return WooSyncErrorsAttribute.Response(new("WOO_PRODUCT_NOT_FOUND","Kiểm tra lại danh sách sản phẩm.",404));
            return await WooJobs.Enqueue(db,currentUser,new WooBatch{Mode=action,Targets=targets,Total=targets.Count},cancellationToken);
        }
        var traceId = WooSyncIssue.Trace();
        var processed = 0;
        var errors = new List<string>();
        foreach (var id in ids)
        {
            db.ChangeTracker.Clear();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await wooSync.DeleteAsync(id, force: false, cancellationToken: cancellationToken);
                processed++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                errors.Add($"{id}: {WooSyncIssue.From(ex).Summary}");
            }
        }
        return Ok(new BulkProductResult(processed, errors.Count, errors, traceId));
    }

    private async Task ApplyProductCategoriesAsync(
        Product product,
        IReadOnlyList<long>? requestedIds,
        long? legacyCategoryId,
        CancellationToken cancellationToken)
    {
        var ids = (requestedIds ?? (legacyCategoryId.HasValue ? [legacyCategoryId.Value] : []))
            .Where(id => id > 0)
            .Distinct()
            .ToList();
        var categories = ids.Count == 0
            ? []
            : await db.WooCategories.Where(category => ids.Contains(category.WooCategoryId)).ToListAsync(cancellationToken);
        var categoryById = categories.ToDictionary(category => category.WooCategoryId);
        var validIds = categoryById.Keys.ToHashSet();

        foreach (var stale in product.CategoryAssignments
                     .Where(assignment => !validIds.Contains(assignment.WooCategoryId))
                     .ToList())
        {
            db.ProductCategoryAssignments.Remove(stale);
            product.CategoryAssignments.Remove(stale);
        }

        var existingIds = product.CategoryAssignments.Select(assignment => assignment.WooCategoryId).ToHashSet();
        foreach (var categoryId in ids.Where(categoryById.ContainsKey).Where(categoryId => !existingIds.Contains(categoryId)))
        {
            var category = categoryById[categoryId];
            var assignment = new ProductCategoryAssignment
            {
                CompanyId = product.CompanyId,
                Product = product,
                WooCategoryId = category.WooCategoryId,
                Name = category.Name
            };
            product.CategoryAssignments.Add(assignment);
            db.Entry(assignment).State = EntityState.Added;
        }

        var primary = ids.Select(id => categoryById.GetValueOrDefault(id)).FirstOrDefault(category => category is not null);
        product.WooCategoryId = primary?.WooCategoryId;
        product.CategoryName = primary?.Name;
    }

    private void ApplyProductImages(
        Product product,
        IReadOnlyList<SaveProductImageRequest>? requestedImages,
        string? legacyPrimaryImageUrl)
    {
        var incoming = requestedImages is null
            ? string.IsNullOrWhiteSpace(legacyPrimaryImageUrl)
                ? []
                : [new SaveProductImageRequest(null, legacyPrimaryImageUrl.Trim(), null, null, null, 0)]
            : requestedImages
                .Where(image => !string.IsNullOrWhiteSpace(image.Url))
                .GroupBy(image => image.WooMediaId.HasValue ? $"id:{image.WooMediaId}" : $"url:{image.Url.Trim()}", StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(30)
                .ToList();

        var remaining = product.Images.ToList();
        for (var position = 0; position < incoming.Count; position++)
        {
            var source = incoming[position];
            var url = source.Url.Trim();
            var existing = remaining.FirstOrDefault(image =>
                (source.WooMediaId.HasValue && image.WooMediaId == source.WooMediaId) ||
                image.Url.Equals(url, StringComparison.OrdinalIgnoreCase));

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

            existing.WooMediaId = source.WooMediaId;
            existing.Url = url;
            existing.ThumbnailUrl = source.ThumbnailUrl;
            existing.Name = source.Name;
            existing.AltText = source.AltText;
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

    private static List<long> GetCategoryAndDescendantIds(long rootId, IReadOnlyList<CategoryHierarchyRow> hierarchy)
    {
        var children = hierarchy
            .Where(item => item.ParentId.HasValue)
            .GroupBy(item => item.ParentId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Id).ToList());
        var result = new List<long>();
        var visited = new HashSet<long>();
        var pending = new Stack<long>();
        pending.Push(rootId);

        while (pending.TryPop(out var current) && visited.Add(current))
        {
            result.Add(current);
            if (!children.TryGetValue(current, out var childIds)) continue;
            foreach (var childId in childIds) pending.Push(childId);
        }

        return result;
    }

    private static List<ProductCategoryOption> BuildCategoryTree(IReadOnlyList<WooCategory> categories)
    {
        var ids = categories.Select(category => category.WooCategoryId).ToHashSet();
        var children = categories
            .GroupBy(category => category.ParentWooCategoryId is > 0 && ids.Contains(category.ParentWooCategoryId.Value)
                ? category.ParentWooCategoryId.Value
                : 0L)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase).ToList());
        var result = new List<ProductCategoryOption>();
        var visited = new HashSet<long>();

        void Append(long parentId, int depth, string? parentPath)
        {
            if (!children.TryGetValue(parentId, out var nodes)) return;
            foreach (var category in nodes)
            {
                if (!visited.Add(category.WooCategoryId)) continue;
                var path = string.IsNullOrWhiteSpace(parentPath) ? category.Name : $"{parentPath} › {category.Name}";
                result.Add(new ProductCategoryOption(
                    category.Name,
                    category.WooCategoryId,
                    category.ParentWooCategoryId,
                    depth,
                    path,
                    category.ProductCount));
                Append(category.WooCategoryId, depth + 1, path);
            }
        }

        Append(0, 0, null);
        foreach (var category in categories.OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (visited.Contains(category.WooCategoryId)) continue;
            var path = category.Name;
            result.Add(new ProductCategoryOption(
                category.Name,
                category.WooCategoryId,
                category.ParentWooCategoryId,
                0,
                path,
                category.ProductCount));
            Append(category.WooCategoryId, 1, path);
        }

        return result;
    }

    private static readonly WooSyncIssue WriteActive = new("WOO_WRITE_ACTIVE",
        "Một thay đổi đang chờ đồng bộ. Đợi hoàn tất rồi tải lại sản phẩm.", 409);

    private static bool IsWriting(Product product) =>
        product.SyncState == ProductSyncState.PendingPush && product.UpdatedAtUtc > DateTimeOffset.UtcNow.AddSeconds(-120);

    internal sealed record PushOutcome(Product Product, WooSyncIssue? Issue = null, string? TraceId = null)
    {
        public string? Warning => Issue == null ? null : $"Đã lưu tại MTL. Chưa đồng bộ WooCommerce. {Issue.Message}";
        public ProductDetails Details() => ToDetails(Product, Warning, Issue?.Code, TraceId);
    }

    private sealed record WrittenFields(bool Description, bool ShortDescription, bool Brand);
    private sealed record FailureLog(Guid Version, WooSyncIssue Issue, string TraceId, WrittenFields? Fields);

    private async Task<WrittenFields?> PreviousWriteAsync(Product product, CancellationToken ct) =>
        product.SyncState == ProductSyncState.Failed ? (await LastFailureAsync(product, ct))?.Fields : null;

    private async Task<ProductDetails> CurrentDetailsAsync(Product product, CancellationToken ct)
    {
        if (product.SyncState == ProductSyncState.PendingPush)
            return new PushOutcome(product, new("WOO_PENDING_PUSH", "Chưa nhận được xác nhận từ Woo.", 409)).Details();
        if (product.SyncState != ProductSyncState.Failed) return ToDetails(product);
        if (await LastFailureAsync(product, ct) is { } log)
            return new PushOutcome(product, log.Issue, log.TraceId).Details();
        return new PushOutcome(product, new("WOO_PREVIOUS_FAILURE", "Đối chiếu bản lưu trên Woo trước khi thử lại.", 409)).Details();
    }

    private async Task<FailureLog?> LastFailureAsync(Product product, CancellationToken ct)
    {
        var key = product.Id.ToString();
        var data = await db.AuditLogs.AsNoTracking()
            .Where(a => a.CompanyId == product.CompanyId && a.EntityType == nameof(Product) &&
                a.EntityId == key && a.Action == "WooPushFailed")
            .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.ChangesJson).FirstOrDefaultAsync(ct);
        var log = data == null ? null : JsonSerializer.Deserialize<FailureLog>(data);
        return log?.Version == product.ConcurrencyToken ? log : null;
    }

    internal async Task<PushOutcome> SendExistingAsync(Guid id, string action, string trace, CancellationToken ct, Guid? expected = null)
    {
        var product = await ProductGraph().SingleOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new WooSyncIssue("WOO_PRODUCT_NOT_FOUND", "Không tìm thấy sản phẩm tại MTL.", 404).Exception(trace);
        if (expected.HasValue && await db.SyncJobs.AnyAsync(j => j.ExternalId == "edit:" + id &&
            j.UpdatedAtUtc > DateTimeOffset.UtcNow.AddSeconds(-75),ct))
            return new(product, WriteActive, trace);
        if (expected.HasValue && product.ConcurrencyToken != expected)
            return new(product,new("WOO_CONCURRENT_UPDATE","Sản phẩm thay đổi sau khi xếp hàng. Kiểm tra lại trước khi gửi.",409),trace);
        if (IsWriting(product)) return new(product, WriteActive, trace);
        var previous = await PreviousWriteAsync(product, ct);
        if (action is "publish" or "draft")
            product.Status = action == "publish" ? ProductStatus.Active : ProductStatus.Draft;
        product.SyncState = ProductSyncState.PendingPush;
        product.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        return await PushOrMarkFailedAsync(product, syncBrand: previous?.Brand == true, trace: trace);
    }

    private async Task<PushOutcome> PushOrMarkFailedAsync(
        Product product, bool syncBrand = false, WooContentBeforeEdit? beforeEdit = null, string? trace = null)
    {
        trace ??= WooSyncIssue.Trace();
        var fields = new WrittenFields(
            beforeEdit == null || beforeEdit.RetryDescription || (beforeEdit.Description ?? "") != (product.Description ?? ""),
            beforeEdit == null || beforeEdit.RetryShortDescription || (beforeEdit.ShortDescription ?? "") != (product.ShortDescription ?? ""),
            syncBrand || (beforeEdit == null && !string.IsNullOrWhiteSpace(product.Brand)));
        // The MTL save is committed. Complete or log the outcome even if the browser disconnects.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await wooSync.PushAsync(product, timeout.Token, syncBrand, beforeEdit);
            db.ChangeTracker.Clear();
            var latest = await LoadProductGraphAsync(product.Id, CancellationToken.None);
            if (latest.ConcurrencyToken != product.ConcurrencyToken)
                return new(latest, new("WOO_CONCURRENT_UPDATE", "Sản phẩm đã thay đổi trong lúc gửi.", 409), trace);
            if (latest.SyncState != ProductSyncState.Synced || latest.WooLink == null)
                throw new WooSyncIssue("WOO_UNVERIFIED", "Chưa xác nhận được bản lưu trên Woo.").Exception(trace);
            return new(latest);
        }
        catch (Exception ex)
        {
            return await RecordFailureAsync(product, WooSyncIssue.From(ex), trace, fields);
        }
    }

    private async Task<PushOutcome> RecordFailureAsync(Product product, WooSyncIssue issue, string trace, WrittenFields? fields = null)
    {
        using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        db.ChangeTracker.Clear();
        var saved = await LoadProductGraphAsync(product.Id, recovery.Token);
        if (saved.ConcurrencyToken != product.ConcurrencyToken)
            return new(saved, new("WOO_CONCURRENT_UPDATE", "Sản phẩm đã thay đổi trong lúc gửi.", 409), trace);
        saved.SyncState = ProductSyncState.Failed;
        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = saved.CompanyId, UserId = currentUser.UserId, EntityType = nameof(Product),
            EntityId = saved.Id.ToString(), Action = "WooPushFailed",
            ChangesJson = JsonSerializer.Serialize(new FailureLog(saved.ConcurrencyToken, issue, trace, fields))
        });
        var connection = await db.WooCommerceConnections.SingleOrDefaultAsync(recovery.Token);
        if (connection != null) connection.LastError = $"{trace} · {issue.Summary}";
        await db.SaveChangesAsync(recovery.Token);
        return new(saved, issue, trace);
    }

    private IQueryable<Product> ProductGraph() => db.Products
        .Include(item => item.WooLink).Include(item => item.CategoryAssignments).Include(item => item.Images);

    private Task<Product> LoadProductGraphAsync(Guid productId, CancellationToken ct) =>
        ProductGraph().SingleAsync(item => item.Id == productId, ct);

    private ConflictObjectResult ProductConflict(Product product) => Conflict(new
    {
        message = "Sản phẩm đã được cập nhật trong lúc bạn chỉnh sửa. Hệ thống sẽ tự tải bản mới nhất nếu các trường dữ liệu không thay đổi.",
        code = "product_concurrency",
        traceId = WooSyncIssue.Trace(),
        currentProduct = ToDetails(product)
    });

    private static string? ValidateRequest(SaveProductRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) return "Tên sản phẩm không được để trống.";
        if (string.IsNullOrWhiteSpace(request.Unit)) return "Đơn vị tính không được để trống.";
        if (request.SalePrice < 0 || request.CostPrice < 0 || request.RegularPrice < 0)
            return "Giá sản phẩm không được nhỏ hơn 0.";
        if (request.RegularPrice.HasValue && request.SalePrice > request.RegularPrice.Value)
            return "Giá khuyến mãi không được lớn hơn giá thông thường.";
        if (request.StockQuantity < 0) return "Số lượng tồn không được nhỏ hơn 0.";
        return null;
    }

    private async Task<string> BuildUniqueSlugAsync(
        string? requestedSlug,
        string productName,
        Guid? productId,
        CancellationToken cancellationToken)
    {
        var baseSlug = NormalizeSlug(string.IsNullOrWhiteSpace(requestedSlug) ? productName : requestedSlug);
        if (string.IsNullOrWhiteSpace(baseSlug)) baseSlug = "san-pham";

        var slug = baseSlug;
        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var exists = await db.Products.AsNoTracking().AnyAsync(
                product => (!productId.HasValue || product.Id != productId.Value) && product.Slug == slug,
                cancellationToken);
            if (!exists) return slug;
            slug = $"{baseSlug[..Math.Min(baseSlug.Length, 110)]}-{suffix}";
        }

        var fallback = $"{baseSlug[..Math.Min(baseSlug.Length, 100)]}-{Guid.NewGuid():N}";
        return fallback[..Math.Min(fallback.Length, 120)];
    }

    private static string NormalizeSlug(string value)
    {
        var normalized = value.Trim().ToLowerInvariant()
            .Replace('đ', 'd')
            .Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        var slug = Regex.Replace(builder.ToString().Normalize(NormalizationForm.FormC), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length <= 120 ? slug : slug[..120].TrimEnd('-');
    }

    private static ProductDetails ToDetails(Product x, string? syncWarning = null, string? syncErrorCode = null, string? syncTraceId = null) => new(
        x.Id,
        x.Sku,
        x.Name,
        x.Slug,
        x.ShortDescription,
        x.Description,
        x.Brand,
        x.CategoryName,
        x.WooCategoryId,
        x.CategoryAssignments.Select(category => category.WooCategoryId).ToList(),
        x.SalePrice,
        x.RegularPrice,
        x.CostPrice,
        x.StockQuantity,
        x.Unit,
        x.TrackInventory,
        x.Availability,
        x.Status,
        x.SyncState,
        x.PrimaryImageUrl,
        x.Images.OrderBy(image => image.Position).Select(image => new ProductImageDetails(
            image.WooMediaId,
            image.Url,
            image.ThumbnailUrl,
            image.Name,
            image.AltText,
            image.Position)).ToList(),
        x.WooLink?.WooProductId,
        x.WooLink?.WooPermalink,
        x.ConcurrencyToken,
        syncWarning,
        x.CatalogVisibility,
        ProductTagCollection.Deserialize(x.TagsJson),
        x.PublishedAtUtc ?? x.WooLink?.WooCreatedAtUtc ?? x.CreatedAtUtc, syncErrorCode, syncTraceId);
}

public sealed record VerifyWooRequest(Guid ConcurrencyToken, long WooProductId);

public sealed record QuickProductRequest(Guid ConcurrencyToken, string Field, ProductAvailability? Availability, decimal? SalePrice, DateTimeOffset? PublishedAtUtc);

public sealed record SaveProductRequest(
    string? Sku,
    string Name,
    string? ShortDescription,
    string? Description,
    string? Brand,
    string? CategoryName,
    long? WooCategoryId,
    IReadOnlyList<long>? WooCategoryIds,
    decimal SalePrice,
    decimal? RegularPrice,
    decimal CostPrice,
    decimal StockQuantity,
    string Unit,
    bool TrackInventory,
    ProductAvailability Availability,
    ProductStatus Status,
    string? PrimaryImageUrl,
    IReadOnlyList<SaveProductImageRequest>? Images,
    Guid? ConcurrencyToken,
    Guid? ClientRequestId,
    ProductCatalogVisibility CatalogVisibility = ProductCatalogVisibility.Visible,
    IReadOnlyList<ProductTag>? Tags = null,
    string? Slug = null,
    DateTimeOffset? PublishedAtUtc = null,
    bool SyncBrand = false);

public sealed record SaveProductImageRequest(
    long? WooMediaId,
    string Url,
    string? ThumbnailUrl,
    string? Name,
    string? AltText,
    int Position);

public sealed record ProductListItem(
    Guid Id,
    string Sku,
    string Name,
    string? Slug,
    decimal SalePrice,
    decimal? RegularPrice,
    decimal CostPrice,
    decimal StockQuantity,
    bool TrackInventory,
    ProductAvailability Availability,
    ProductStatus Status,
    ProductSyncState SyncState,
    string? PrimaryImageUrl,
    string? Brand,
    string? CategoryName,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<ProductTag> Tags,
    long? WooCategoryId,
    long? WooProductId,
    string? WooPermalink,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    Guid ConcurrencyToken)
{
    public string? Unit { get; init; }
    public decimal? AvailableQuantity { get; init; }
    public bool? HasSerials { get; init; }
}

public sealed record ProductDetails(
    Guid Id,
    string Sku,
    string Name,
    string? Slug,
    string? ShortDescription,
    string? Description,
    string? Brand,
    string? CategoryName,
    long? WooCategoryId,
    IReadOnlyList<long> WooCategoryIds,
    decimal SalePrice,
    decimal? RegularPrice,
    decimal CostPrice,
    decimal StockQuantity,
    string Unit,
    bool TrackInventory,
    ProductAvailability Availability,
    ProductStatus Status,
    ProductSyncState SyncState,
    string? PrimaryImageUrl,
    IReadOnlyList<ProductImageDetails> Images,
    long? WooProductId,
    string? WooPermalink,
    Guid ConcurrencyToken,
    string? SyncWarning = null,
    ProductCatalogVisibility CatalogVisibility = ProductCatalogVisibility.Visible,
    IReadOnlyList<ProductTag>? Tags = null,
    DateTimeOffset? PublishedAtUtc = null,
    string? SyncErrorCode = null,
    string? SyncTraceId = null);

public sealed record ProductImageDetails(
    long? WooMediaId,
    string Url,
    string? ThumbnailUrl,
    string? Name,
    string? AltText,
    int Position);

public sealed record ProductCategoryOption(
    string Name,
    long? WooCategoryId,
    long? ParentWooCategoryId,
    int Depth,
    string Path,
    int Count);
public sealed record ProductBrandOption(string Name, int Count);
public sealed record ProductTagOption(string Name, int Count);
public sealed record ProductFilterOptions(
    IReadOnlyList<ProductCategoryOption> Categories,
    IReadOnlyList<ProductBrandOption> Brands,
    IReadOnlyList<ProductTagOption> Tags);
public sealed record BulkProductRequest(IReadOnlyList<Guid> ProductIds, string Action);
public sealed record BulkProductResult(int Processed, int Failed, IReadOnlyList<string> Errors, string? TraceId = null);
public sealed record CategoryHierarchyRow(long Id, long? ParentId);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? Totals { get; init; }
}

