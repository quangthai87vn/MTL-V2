using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Integrations.WooCommerce;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class WooProductCreationTests
{
    private static readonly DateTimeOffset KnownRevision = new(2026, 12, 17, 6, 0, 0, TimeSpan.Zero);

    private static JsonObject PullRow(long id = RemoteProductId, string sku = "") =>
        JsonSerializer.SerializeToNode(new
        {
            id, sku, name = $"WordPress {id}", slug = $"wp-{id}", status = "publish",
            price = "7990000", regular_price = "8250000", sale_price = "7990000",
            manage_stock = false, stock_quantity = (int?)null, stock_status = "instock",
            catalog_visibility = "visible", description = "[ux_image id='5']", short_description = "SSD",
            permalink = $"https://example.test/product/{id}",
            date_created_gmt = "2026-12-15T03:00:00", date_modified_gmt = "2026-12-18T06:00:00",
            categories = new[] { new { id = 15, name = "Laptop" } },
            images = new[] { new { id = 4, src = "https://example.test/product.png", name = "Ảnh", alt = "Laptop" } },
            tags = Array.Empty<object>(), attributes = Array.Empty<object>(), brands = Array.Empty<object>()
        })!.AsObject();

    private static async Task<Product> SeedPullProductAsync(TestFixture scope, ProductSyncState state)
    {
        var item = scope.NewProduct("MTL local");
        item.Description = "original draft";
        item.CostPrice = 5300000;
        item.Unit = "Bộ";
        item.WooModifiedAtUtc = KnownRevision;
        item.SyncState = state;
        item.WooLink = new WooProductLink
        {
            CompanyId = item.CompanyId, ProductId = item.Id, Product = item, WooProductId = RemoteProductId
        };
        scope.Db.Products.Add(item);
        await scope.Db.SaveChangesAsync();
        scope.Db.ChangeTracker.Clear();
        return item;
    }

    private static async Task<WooSyncResult> PullPageAsync(TestFixture scope, params JsonObject[] rows)
    {
        var handler = new StubHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/categories")) return Json(HttpStatusCode.OK, Array.Empty<object>());
            Assert.Contains("context=edit", request.RequestUri.Query);
            return Json(HttpStatusCode.OK, rows);
        });
        var result = await scope.CreateService(handler).PullAllAsync();
        scope.Db.ChangeTracker.Clear();
        return result;
    }

    [Theory]
    [InlineData(null, null, "WOO-12345")]
    [InlineData("SP-001", null, "SP-001")]
    [InlineData("MTL-AUTO-1", null, "MTL-AUTO-1")]
    [InlineData(null, "woo-12345", null)]
    public async Task VerifiedCreate_ResolvesOnlyOwnTemporarySku(string? manual, string? occupied, string? expected)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = scope.NewProduct("Test label");
        item.Sku = manual ?? item.Sku;
        var original = item.Sku;
        if (occupied != null)
        {
            var other = scope.NewProduct("Other");
            other.Sku = occupied;
            scope.Db.Products.Add(other);
        }
        scope.Db.Products.Add(item);
        await scope.Db.SaveChangesAsync();
        var remote = JsonSerializer.SerializeToNode(WooProduct(item))!.AsObject();
        remote["id"] = 12345;
        remote["sku"] = manual ?? "";
        var service = scope.CreateService(new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var payload = JsonNode.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!;
                Assert.Equal(manual, payload["sku"]?.GetValue<string>());
                return Json(HttpStatusCode.Created, remote);
            }
            return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/products")
                ? Array.Empty<object>() : remote);
        }));
        await service.PushAsync(item);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == item.Id);
        Assert.Equal(ProductSyncState.Synced, saved.SyncState);
        Assert.Equal(12345, saved.WooLink!.WooProductId);
        Assert.Equal(expected ?? original, saved.Sku);
    }

    [Theory]
    [InlineData(null, "WOO-12345")]
    [InlineData("LOCAL-123", "LOCAL-123")]
    public async Task Pull_EmptyWooSkuKeepsManualOrResolvesPlaceholder(string? manual, string expected)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = scope.NewProduct("Test pull");
        item.Sku = manual ?? item.Sku;
        item.SyncState = ProductSyncState.Synced;
        item.WooLink = new WooProductLink { CompanyId = item.CompanyId, Product = item, WooProductId = 12345 };
        scope.Db.Products.Add(item);
        await scope.Db.SaveChangesAsync();
        scope.Db.ChangeTracker.Clear();
        for (var i = 0; i < 2; i++)
        {
            var result = await PullPageAsync(scope, PullRow(12345));
            Assert.Empty(result.Errors);
            Assert.Equal(expected, await scope.Db.Products.Where(x => x.Id == item.Id).Select(x => x.Sku).SingleAsync());
        }
    }

    [Fact]
    public async Task Pull_SyntheticSkuCannotClaimUnlinkedProduct()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var other = scope.NewProduct("Other");
        other.Sku = "woo-12345";
        scope.Db.Products.Add(other);
        await scope.Db.SaveChangesAsync();
        var result = await PullPageAsync(scope, PullRow(12345));
        Assert.Single(result.Errors);
        Assert.False(await scope.Db.WooProductLinks.AnyAsync(x => x.WooProductId == 12345));
        Assert.Equal("Other", (await scope.Db.Products.SingleAsync(x => x.Id == other.Id)).Name);
    }

    [Theory]
    [InlineData(ProductSyncState.Failed, "2026-12-18T06:00:00")]
    [InlineData(ProductSyncState.Conflict, "2026-12-17T06:00:00Z")]
    [InlineData(ProductSyncState.PendingPush, "2026-12-18T13:00:00+07:00")]
    public async Task Pull_PrefersWordPressAndArchivesUnsentDraft(ProductSyncState state, string revision)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, state);
        if (state == ProductSyncState.PendingPush)
            await scope.Db.Products.Where(p => p.Id == item.Id).ExecuteUpdateAsync(u =>
                u.SetProperty(x => x.UpdatedAtUtc, DateTimeOffset.UtcNow.AddHours(-1)));

        var row = PullRow();
        row["date_modified_gmt"] = revision;
        var result = await PullPageAsync(scope, row);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.BackedUp);
        Assert.Equal(1, result.Updated);
        var saved = await scope.Db.Products.Include(x => x.WooLink).SingleAsync(x => x.Id == item.Id);
        Assert.Equal(ProductSyncState.Synced, saved.SyncState);
        Assert.Equal($"WordPress {RemoteProductId}", saved.Name);
        Assert.Equal("[ux_image id='5']", saved.Description);
        Assert.Equal(7990000m, saved.SalePrice);
        Assert.Equal(item.CostPrice, saved.CostPrice);
        Assert.Equal(item.Unit, saved.Unit);
        Assert.Equal(item.Sku, saved.Sku);
        Assert.Equal(item.WooLink!.Id, saved.WooLink!.Id);
        Assert.Equal(KnownRevision.AddDays(state == ProductSyncState.Conflict ? 0 : 1), saved.WooModifiedAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 3, 0, 0, TimeSpan.Zero), saved.PublishedAtUtc);
        var snapshot = await scope.Db.AuditLogs.SingleAsync(x => x.CompanyId == item.CompanyId &&
            x.Action == "WooPullBackup" && x.EntityId == item.Id.ToString());
        Assert.Contains("original draft", snapshot.ChangesJson);

        var repeat = await PullPageAsync(scope, row);
        Assert.Empty(repeat.Errors);
        Assert.Equal(0, repeat.BackedUp);
        Assert.Single(await scope.Db.WooProductLinks.Where(x => x.WooProductId == RemoteProductId).ToListAsync());
    }

    [Fact]
    public async Task Pull_ProtectsActivePush()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.PendingPush);
        var result = await PullPageAsync(scope, PullRow());
        Assert.Equal(0, result.Processed);
        Assert.Equal(0, result.BackedUp);
        Assert.True(result.Skipped > 0 || result.Errors.Any(x => x.Contains("[WOO_")));
        var saved = await scope.Db.Products.SingleAsync(x => x.Id == item.Id);
        Assert.Equal(item.ConcurrencyToken, saved.ConcurrencyToken);
        Assert.Equal(ProductSyncState.PendingPush, saved.SyncState);
        Assert.Equal(item.Description, saved.Description);
    }

    [Fact]
    public async Task Pull_OlderWooRevisionCannotReplaceNewerSnapshot()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Synced);
        var row = PullRow();
        row["date_modified_gmt"] = "2026-12-17T05:59:59";
        var result = await PullPageAsync(scope, row);
        Assert.Equal(0, result.Processed);
        Assert.Equal(1, result.Skipped);
        var saved = await scope.Db.Products.SingleAsync(x => x.Id == item.Id);
        Assert.Equal(item.ConcurrencyToken, saved.ConcurrencyToken);
        Assert.Equal(item.Description, saved.Description);
    }

    [Fact]
    public async Task Pull_RestoresSoftDeletedPairWithoutDuplicatingWooId()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Synced);
        await scope.Db.Products.Where(x => x.Id == item.Id).ExecuteUpdateAsync(u =>
            u.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAtUtc, KnownRevision));
        await scope.Db.WooProductLinks.Where(x => x.ProductId == item.Id).ExecuteUpdateAsync(u =>
            u.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAtUtc, KnownRevision));
        var result = await PullPageAsync(scope, PullRow());
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Processed);
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == item.Id);
        Assert.Equal(item.WooLink!.Id, saved.WooLink!.Id);
        Assert.Null(saved.DeletedAtUtc);
        Assert.Null(saved.WooLink.DeletedAtUtc);
        Assert.Equal(ProductSyncState.Synced, saved.SyncState);
    }

    [Fact]
    public async Task Pull_RejectsCrossLinkedSkuAndCommitsIndependentRow()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Synced);
        var result = await PullPageAsync(scope, PullRow(RemoteProductId + 1, item.Sku), PullRow(RemoteProductId + 2));
        Assert.Contains("[WOO_", Assert.Single(result.Errors));
        Assert.Equal(1, result.Created);
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == item.Id);
        Assert.Equal(RemoteProductId, saved.WooLink!.WooProductId);
        Assert.Equal(item.Description, saved.Description);
        Assert.True(await scope.Db.WooProductLinks.AnyAsync(x => x.WooProductId == RemoteProductId + 2));
    }

    [Theory]
    [InlineData("missing-description")]
    [InlineData("invalid-date")]
    [InlineData("too-long")]
    public async Task Pull_BadRowCannotPoisonPageOrPartiallyChangeProduct(string failure)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Failed);
        var invalid = PullRow();
        if (failure == "missing-description") invalid.Remove("description");
        if (failure == "invalid-date") invalid["date_modified_gmt"] = "not a timestamp";
        if (failure == "too-long") invalid["images"]![0]!["alt"] = new string('x', 1100);
        var result = await PullPageAsync(scope, invalid, PullRow(RemoteProductId + 1));
        Assert.Contains("[WOO_", Assert.Single(result.Errors));
        Assert.Equal(1, result.Processed);
        Assert.Equal(1, result.Created);
        Assert.Equal(0, result.BackedUp);
        var saved = await scope.Db.Products.SingleAsync(x => x.Id == item.Id);
        Assert.Equal(item.Description, saved.Description);
        Assert.Equal(item.ConcurrencyToken, saved.ConcurrencyToken);
        Assert.False(await scope.Db.AuditLogs.AnyAsync(x => x.Action == "WooPullBackup" && x.EntityId == item.Id.ToString()));
        Assert.True(await scope.Db.WooProductLinks.AnyAsync(x => x.WooProductId == RemoteProductId + 1));
    }

    [Fact]
    public async Task Pull_CategoryErrorHasCodeAndFailedJob()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var handler = new StubHandler(request =>
        {
            Assert.EndsWith("/categories", request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.Forbidden, new { code = "woocommerce_rest_cannot_view", message = "Forbidden" });
        });
        var fault = await Assert.ThrowsAsync<WooCommerceRequestException>(() => scope.CreateService(handler).PullAllAsync());
        Assert.Equal(HttpStatusCode.Forbidden, fault.StatusCode);
        Assert.Equal("WOO_HTTP_403", fault.ErrorCode);
        Assert.Equal("woocommerce_rest_cannot_view", fault.SyncIssue?.WooCode);
        Assert.False(string.IsNullOrWhiteSpace(fault.TraceId));
        scope.Db.ChangeTracker.Clear();
        Assert.True(await scope.Db.SyncJobs.AnyAsync(j => j.Type == "WooProductsPull" &&
            j.Status == SyncJobStatus.Failed && j.CompletedAtUtc != null && j.Error != null));
    }
}
