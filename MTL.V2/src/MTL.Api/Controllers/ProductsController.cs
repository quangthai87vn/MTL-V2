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
    public async Task<IActionResult> QuickUpdate(Guid id, QuickProductRequest request, CancellationToken ct)
    {
        var product = await db.Products.Include(x => x.WooLink).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (product is null) return NotFound();
        if (product.ConcurrencyToken != request.ConcurrencyToken)
            return Conflict(new { message = "Sản phẩm vừa thay đổi. Tải lại danh sách rồi thử lại." });
        if (product.SyncState == ProductSyncState.PendingPush || product.SyncState == ProductSyncState.Conflict)
            return Conflict(new { message = "Cần xử lý đồng bộ đang chờ trước khi sửa nhanh." });
        var previous = product.SyncState;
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
        var linked = product.WooLink != null;
        if (linked) product.SyncState = ProductSyncState.PendingPush;
        product.ConcurrencyToken = Guid.NewGuid();
        string? warning = null;
        try
        {
            await db.SaveChangesAsync(ct);
            if (linked)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try
                {
                    await wooSync.PushFieldAsync(product, request.Field, timeout.Token,
                        includePublicationDate: request.Field == "stock" && request.PublishedAtUtc.HasValue);
                    product.SyncState = previous == ProductSyncState.Failed ? previous : ProductSyncState.Synced;
                    if (previous == ProductSyncState.Failed) warning = "Đã cập nhật trường này. Cần kiểm tra lỗi đồng bộ trước đó.";
                    else product.LastSyncedAtUtc = DateTimeOffset.UtcNow;
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
                {
                    product.SyncState = ProductSyncState.Failed;
                    warning = "Đã lưu tại MTL. " + (ex is InvalidOperationException ? ex.Message : "Chưa xác nhận được dữ liệu WooCommerce.");
                }
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "Dữ liệu đã thay đổi. Kiểm tra lại sản phẩm." });
        }
        return Ok(new { warning });
    }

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

        return product is null ? NotFound() : Ok(ToDetails(product));
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost]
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
            return Ok(ToDetails(existingRequest));
        }

        var normalizedSku = string.IsNullOrWhiteSpace(request.Sku)
            ? $"MTL-AUTO-{productId:N}"
            : request.Sku.Trim();
        if (!normalizedSku.StartsWith("MTL-AUTO-", StringComparison.OrdinalIgnoreCase) &&
            await db.Products.AnyAsync(x => x.Sku == normalizedSku, cancellationToken))
        {
            return Conflict(new { message = "SKU đã tồn tại." });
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
        return CreatedAtAction(nameof(GetById), new { id = product.Id }, ToDetails(syncResult.Product, syncResult.Warning));
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPut("{id:guid}")]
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

        var normalizedSku = string.IsNullOrWhiteSpace(request.Sku) ? product.Sku : request.Sku.Trim();
        if (normalizedSku != product.Sku &&
            await db.Products.AnyAsync(x => x.Id != id && x.Sku == normalizedSku, cancellationToken))
        {
            return Conflict(new { message = "SKU đã tồn tại." });
        }

        var beforeEdit = new WooContentBeforeEdit(product.Description, product.ShortDescription);
        var syncBrand = product.Brand != request.Brand || request.SyncBrand;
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
        return Ok(ToDetails(syncResult.Product, syncResult.Warning));
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpDelete("{id:guid}")]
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
            return StatusCode((int)exception.StatusCode, new { message = exception.Message, code = exception.ErrorCode });
        }
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpGet("{id:guid}/woo-description-check")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<WooDescriptionReport>> CheckDescriptions(Guid id, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().Include(p => p.WooLink)
            .SingleOrDefaultAsync(p => p.Id == id && p.CompanyId == currentUser.CompanyId, ct);
        if (product is null) return NotFound();
        if (product.WooLink is null) return Conflict(new { message = "Sản phẩm chưa liên kết với Woo." });
        try
        {
            return Ok(await wooSync.CheckDescriptionsAsync(product, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is InvalidOperationException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "Chưa đọc được đủ hai mô tả trên Woo. Kiểm tra kết nối và quyền đọc bản chỉnh sửa." });
        }
    }

    // This POST only updates the local verification state. Woo is never written to.
    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost("{id:guid}/verify-woocommerce")]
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
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "Sản phẩm vừa thay đổi. Mở lại để kiểm tra bản mới." });
        }
        catch (WooCommerceRequestException ex) when (ex.ErrorCode == "woo_fields_mismatch")
        {
            return Conflict(new { message = ex.Message, code = ex.ErrorCode });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is InvalidOperationException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "Chưa xác minh được đầy đủ thông tin trên Woo. Giữ trạng thái cần kiểm tra." });
        }
    }

    [Authorize(Policy = Permissions.WooCommerceManage)]
    [HttpPost("{id:guid}/push-to-woocommerce")]
    public async Task<IActionResult> PushToWoo(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await wooSync.PushAsync(id, cancellationToken);
            return Accepted(new { message = "Đã cập nhật sản phẩm lên WooCommerce." });
        }
        catch (WooCommerceRequestException exception)
        {
            return StatusCode((int)exception.StatusCode, new { message = exception.Message, code = exception.ErrorCode });
        }
    }

    [Authorize(Policy = Permissions.ProductsManage)]
    [HttpPost("bulk")]
    public async Task<ActionResult<BulkProductResult>> Bulk(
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

        var processed = 0;
        var errors = new List<string>();
        foreach (var id in ids)
        {
            try
            {
                if (action == "trash")
                {
                    await wooSync.DeleteAsync(id, force: false, cancellationToken: cancellationToken);
                }
                else
                {
                    if (action is "publish" or "draft")
                    {
                        var product = await db.Products.SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
                            ?? throw new InvalidOperationException("Không tìm thấy sản phẩm.");
                        product.Status = action == "publish" ? ProductStatus.Active : ProductStatus.Draft;
                        product.SyncState = ProductSyncState.PendingPush;
                        await db.SaveChangesAsync(cancellationToken);
                    }

                    await wooSync.PushAsync(id, cancellationToken);
                }

                processed++;
            }
            catch (Exception ex)
            {
                errors.Add($"{id}: {ex.Message}");
            }
        }

        return Ok(new BulkProductResult(processed, errors.Count, errors.Take(20).ToList()));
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

    private async Task<(Product Product, string? Warning)> PushOrMarkFailedAsync(
        Product product,
        bool syncBrand = false,
        WooContentBeforeEdit? beforeEdit = null)
    {
        // Saving to MTL has committed. Finishing or recording the outcome must survive
        // a disconnected browser. A timeout is an unknown result, not a reason to replay a POST.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await wooSync.PushAsync(product, timeout.Token, syncBrand, beforeEdit);
            db.ChangeTracker.Clear();
            return (await LoadProductGraphAsync(product.Id, CancellationToken.None), null);
        }
        catch (Exception exception)
        {
            using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var cancellationToken = recovery.Token;
            var reason = exception is OperationCanceledException or HttpRequestException
                ? "Chưa nhận đủ phản hồi từ Woo. Kiểm tra bản đã lưu trước khi thử lại."
                : exception.Message;
            db.ChangeTracker.Clear();

            var persistedProduct = await LoadProductGraphAsync(product.Id, cancellationToken);
            if (persistedProduct.ConcurrencyToken == product.ConcurrencyToken)
                persistedProduct.SyncState = ProductSyncState.Failed;

            var connection = await db.WooCommerceConnections.SingleOrDefaultAsync(cancellationToken);
            if (connection is not null)
            {
                connection.LastError = reason;
            }

            await db.SaveChangesAsync(cancellationToken);
            return (
                persistedProduct,
                $"Chưa đồng bộ WooCommerce: {reason}");
        }
    }

    private Task<Product> LoadProductGraphAsync(Guid productId, CancellationToken cancellationToken) =>
        db.Products
            .Include(item => item.WooLink)
            .Include(item => item.CategoryAssignments)
            .Include(item => item.Images)
            .SingleAsync(item => item.Id == productId, cancellationToken);

    private ConflictObjectResult ProductConflict(Product product) => Conflict(new
    {
        message = "Sản phẩm đã được cập nhật trong lúc bạn chỉnh sửa. Hệ thống sẽ tự tải bản mới nhất nếu các trường dữ liệu không thay đổi.",
        code = "product_concurrency",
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

    private static ProductDetails ToDetails(Product x, string? syncWarning = null) => new(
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
        x.PublishedAtUtc ?? x.WooLink?.WooCreatedAtUtc ?? x.CreatedAtUtc);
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
    DateTimeOffset? PublishedAtUtc = null);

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
public sealed record BulkProductResult(int Processed, int Failed, IReadOnlyList<string> Errors);
public sealed record CategoryHierarchyRow(long Id, long? ParentId);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? Totals { get; init; }
}

