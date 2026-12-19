using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Catalog;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class ProductUpdateTests
{
    [Fact]
    public async Task Catalog_ReturnsLargePagesAndLooksUpSoldOutLabelsByExactSku()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var prefix = Guid.NewGuid().ToString("N")[..8];
        scope.Db.Products.AddRange(Enumerable.Range(0, 201).Select(i => new Product
        {
            CompanyId = scope.CompanyId, Sku = $"{prefix}-{i:D3}", Name = "Laptop",
            Availability = ProductAvailability.OutOfStock, TrackInventory = true, SalePrice = 5490000
        }));
        await scope.Db.SaveChangesAsync();
        var controller = new ProductsController(scope.Db, scope.CurrentUser, new FailingWooSyncService());
        async Task<PagedResult<ProductListItem>> List(int size, int page = 1, string? sku = null)
        {
            var result = await controller.GetAll(prefix, sort: "name_asc", page: page, pageSize: size, exactSku: sku);
            return Assert.IsType<PagedResult<ProductListItem>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        }

        var first = await List(200);
        Assert.Equal(200, first.Items.Count);
        var last = Assert.Single((await List(200, 2)).Items);
        Assert.DoesNotContain(first.Items, item => item.Id == last.Id);
        Assert.Equal(201, (await List(500)).Items.Count);
        Assert.Equal(500, (await List(501)).PageSize);
        var scanned = Assert.Single((await List(100, sku: $"{prefix}-001")).Items);
        Assert.Equal(ProductAvailability.OutOfStock, scanned.Availability);
        Assert.Equal(5490000m, scanned.SalePrice);
    }

    [Fact]
    public async Task QuickStock_RejectsFutureDateAndPreservesDateForOldClients()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var original = DateTimeOffset.Parse("2020-04-15T09:00:00Z");
        var product = new Product
        {
            CompanyId = scope.CompanyId, Sku = $"TEST-{Guid.NewGuid():N}", Name = "Stock test",
            Availability = ProductAvailability.InStock, TrackInventory = false, PublishedAtUtc = original
        };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var controller = new ProductsController(scope.Db, scope.CurrentUser, new FailingWooSyncService());
        var request = new QuickProductRequest(product.ConcurrencyToken, "stock",
            ProductAvailability.OutOfStock, null, DateTimeOffset.UtcNow.AddDays(1));
        Assert.IsType<BadRequestObjectResult>(await controller.QuickUpdate(product.Id, request, default));
        Assert.Equal(ProductAvailability.InStock, product.Availability);
        Assert.Equal(original, product.PublishedAtUtc);
        var result = Assert.IsType<OkObjectResult>(await controller.QuickUpdate(product.Id, request with { PublishedAtUtc = null }, default));
        var json = JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal("WOO_HTTP_400", json.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("traceId").GetString()));
        var saved = await scope.Db.Products.AsNoTracking().SingleAsync(p => p.Id == product.Id);
        Assert.Equal(ProductSyncState.Failed, saved.SyncState);
        Assert.Equal(ProductAvailability.OutOfStock, saved.Availability);
        Assert.Equal(original, saved.PublishedAtUtc);
    }

    [Fact]
    public async Task Update_StaleToken_ReturnsCurrentProductForSafeClientRetry()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = new Product
        {
            CompanyId = scope.CompanyId,
            Sku = $"REGRESSION-{Guid.NewGuid():N}",
            Name = "Sản phẩm hiện tại",
            SalePrice = 100,
            CostPrice = 80,
            StockQuantity = 0,
            Unit = "Cái",
            TrackInventory = false,
            Availability = ProductAvailability.InStock,
            Status = ProductStatus.Active,
            ConcurrencyToken = Guid.NewGuid()
        };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();

        var request = new SaveProductRequest(
            Sku: product.Sku,
            Name: product.Name,
            ShortDescription: null,
            Description: null,
            Brand: null,
            CategoryName: null,
            WooCategoryId: null,
            WooCategoryIds: [],
            SalePrice: product.SalePrice,
            RegularPrice: null,
            CostPrice: product.CostPrice,
            StockQuantity: product.StockQuantity,
            Unit: product.Unit,
            TrackInventory: product.TrackInventory,
            Availability: product.Availability,
            Status: product.Status,
            PrimaryImageUrl: null,
            Images: [],
            ConcurrencyToken: Guid.NewGuid(),
            ClientRequestId: null);

        var controller = new ProductsController(scope.Db, scope.CurrentUser, new FailingWooSyncService());
        var result = await controller.Update(product.Id, request);

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            conflict.Value,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("product_concurrency", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            product.ConcurrencyToken,
            json.RootElement.GetProperty("currentProduct").GetProperty("concurrencyToken").GetGuid());
    }

    [Fact]
    public async Task Update_SavesEveryEditableField_WhenWooSynchronizationFails()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var oldCategoryId = scope.NextWooId();
        var newCategoryId = scope.NextWooId();
        scope.Db.WooCategories.AddRange(
            scope.NewCategory(oldCategoryId, "Danh mục cũ"),
            scope.NewCategory(newCategoryId, "Danh mục mới"));

        var originalToken = Guid.NewGuid();
        var remoteProductId = scope.NextWooId();
        var product = new Product
        {
            CompanyId = scope.CompanyId,
            Sku = $"REGRESSION-{Guid.NewGuid():N}",
            Name = "Tên cũ",
            ShortDescription = "Mô tả ngắn cũ",
            Description = "Mô tả cũ",
            Brand = "Thương hiệu cũ",
            CategoryName = "Danh mục cũ",
            WooCategoryId = oldCategoryId,
            SalePrice = 100,
            RegularPrice = 120,
            CostPrice = 80,
            StockQuantity = 3,
            Unit = "Cái",
            TrackInventory = true,
            Availability = ProductAvailability.OutOfStock,
            CatalogVisibility = ProductCatalogVisibility.Hidden,
            Status = ProductStatus.Draft,
            TagsJson = ProductTagCollection.Serialize([new ProductTag(10, "Thẻ cũ")]),
            PrimaryImageUrl = "https://example.test/old.jpg",
            SyncState = ProductSyncState.Synced,
            ConcurrencyToken = originalToken
        };
        product.CategoryAssignments.Add(new ProductCategoryAssignment
        {
            CompanyId = scope.CompanyId,
            Product = product,
            WooCategoryId = oldCategoryId,
            Name = "Danh mục cũ"
        });
        product.Images.Add(new ProductImage
        {
            CompanyId = scope.CompanyId,
            Product = product,
            Url = "https://example.test/old.jpg",
            Position = 0
        });
        product.WooLink = new WooProductLink
        {
            CompanyId = scope.CompanyId,
            Product = product,
            ProductId = product.Id,
            WooProductId = remoteProductId,
            WooPermalink = $"https://example.test/product/{remoteProductId}"
        };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();

        var controller = new ProductsController(
            scope.Db,
            scope.CurrentUser,
            new FailingWooSyncService());
        var publishedAt = new DateTimeOffset(2026, 11, 25, 14, 30, 0, TimeSpan.Zero);
        var request = new SaveProductRequest(
            Sku: null,
            Name: "Tên mới",
            ShortDescription: "Mô tả ngắn mới",
            Description: "Mô tả chi tiết mới",
            Brand: "Thương hiệu mới",
            CategoryName: "Giá trị này phải được thay bằng danh mục đã chọn",
            WooCategoryId: newCategoryId,
            WooCategoryIds: [newCategoryId],
            SalePrice: 200,
            RegularPrice: 250,
            CostPrice: 150,
            StockQuantity: 0,
            Unit: "Bộ",
            TrackInventory: false,
            Availability: ProductAvailability.InStock,
            Status: ProductStatus.Active,
            PrimaryImageUrl: "https://example.test/new-primary.jpg",
            Images:
            [
                new SaveProductImageRequest(101, "https://example.test/new-primary.jpg", "https://example.test/thumb.jpg", "Ảnh chính", "Máy tính mới", 0),
                new SaveProductImageRequest(102, "https://example.test/new-gallery.jpg", null, "Ảnh phụ", null, 1)
            ],
            ConcurrencyToken: originalToken,
            ClientRequestId: null,
            CatalogVisibility: ProductCatalogVisibility.Search,
            Tags: [new ProductTag(21, "Laptop văn phòng"), new ProductTag(null, "Mỏng nhẹ")],
            Slug: "Tên mới tối ưu SEO",
            PublishedAtUtc: publishedAt);

        var result = await controller.Update(product.Id, request);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<ProductDetails>(ok.Value);
        Assert.NotNull(response.SyncWarning);
        Assert.Equal("WOO_HTTP_400", response.SyncErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(response.SyncTraceId));
        Assert.Contains("chưa đồng bộ WooCommerce", response.SyncWarning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ProductSyncState.Failed, response.SyncState);

        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products
            .Include(item => item.CategoryAssignments)
            .Include(item => item.Images)
            .Include(item => item.WooLink)
            .SingleAsync(item => item.Id == product.Id);

        Assert.Equal(product.Sku, saved.Sku);
        Assert.Equal("Tên mới", saved.Name);
        Assert.Equal("ten-moi-toi-uu-seo", saved.Slug);
        Assert.Equal(publishedAt, saved.PublishedAtUtc);
        Assert.Equal("Mô tả ngắn mới", saved.ShortDescription);
        Assert.Equal("Mô tả chi tiết mới", saved.Description);
        Assert.Equal("Thương hiệu mới", saved.Brand);
        Assert.Equal("Danh mục mới", saved.CategoryName);
        Assert.Equal(newCategoryId, saved.WooCategoryId);
        Assert.Equal([newCategoryId], saved.CategoryAssignments.Select(item => item.WooCategoryId));
        Assert.Equal(200, saved.SalePrice);
        Assert.Equal(250, saved.RegularPrice);
        Assert.Equal(150, saved.CostPrice);
        Assert.Equal(0, saved.StockQuantity);
        Assert.Equal("Bộ", saved.Unit);
        Assert.False(saved.TrackInventory);
        Assert.Equal(ProductAvailability.InStock, saved.Availability);
        Assert.Equal(ProductCatalogVisibility.Search, saved.CatalogVisibility);
        Assert.Equal(ProductStatus.Active, saved.Status);
        Assert.Equal(
            ["Laptop văn phòng", "Mỏng nhẹ"],
            ProductTagCollection.Deserialize(saved.TagsJson).Select(item => item.Name));
        Assert.Equal(ProductSyncState.Failed, saved.SyncState);
        Assert.Equal("https://example.test/new-primary.jpg", saved.PrimaryImageUrl);
        Assert.Equal(
            ["https://example.test/new-primary.jpg", "https://example.test/new-gallery.jpg"],
            saved.Images.OrderBy(item => item.Position).Select(item => item.Url));
        Assert.Equal(remoteProductId, saved.WooLink?.WooProductId);
        Assert.NotEqual(originalToken, saved.ConcurrencyToken);
    }

    private sealed class FailingWooSyncService : IWooProductSyncService
    {
        public Task PushFieldAsync(Product product, string field, CancellationToken cancellationToken, bool includePublicationDate = false) => throw new NotSupportedException();
        public Task<WooSyncResult> PullAllAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task PushAsync(Guid productId, CancellationToken cancellationToken = default) =>
            throw Failure();

        public Task VerifyLinkedAsync(Product product, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<WooDescriptionReport> CheckDescriptionsAsync(Product product, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PushAsync(Product product, CancellationToken cancellationToken = default, bool syncBrand = false,
            WooContentBeforeEdit? beforeEdit = null) =>
            throw Failure();

        public Task DeleteAsync(Guid productId, bool force = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        private static WooCommerceRequestException Failure() => new(
            "Cập nhật sản phẩm Woo #16453 không thành công [woocommerce_rest_invalid_product]: Trạng thái kho không hợp lệ.",
            HttpStatusCode.BadRequest,
            "woocommerce_rest_invalid_product");
    }

    private sealed class TestCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestFixture(
        AppDbContext db,
        TestCurrentUser currentUser,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
        : IAsyncDisposable
    {
        private long nextWooId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 100_000;

        public AppDbContext Db { get; } = db;
        public TestCurrentUser CurrentUser { get; } = currentUser;
        public Guid CompanyId => CurrentUser.CompanyId!.Value;

        public static async Task<TestFixture?> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("MTL_TEST_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString)) return null;

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            await using var discovery = new AppDbContext(options, new TestCurrentUser(Guid.Empty));
            var companyId = await discovery.Companies.Select(company => company.Id).FirstAsync();
            var currentUser = new TestCurrentUser(companyId);
            var db = new AppDbContext(options, currentUser);
            var transaction = await db.Database.BeginTransactionAsync();
            return new TestFixture(db, currentUser, transaction);
        }

        public long NextWooId() => Interlocked.Increment(ref nextWooId);

        public WooCategory NewCategory(long wooCategoryId, string name) => new()
        {
            CompanyId = CompanyId,
            WooCategoryId = wooCategoryId,
            Name = name,
            Slug = $"regression-{wooCategoryId}",
            LastSyncedAtUtc = DateTimeOffset.UtcNow
        };

        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await Db.DisposeAsync();
        }
    }
}
