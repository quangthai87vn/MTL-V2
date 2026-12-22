using Microsoft.AspNetCore.Mvc;
using MTL.Api.Controllers;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Companies;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using MTL.Infrastructure.Security;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed partial class WooProductCreationTests
{
    private const long RemoteProductId = 9_876_543_210;
    private static readonly DateTimeOffset Revision = DateTimeOffset.Parse("2026-12-15T10:15:00Z");

    [Fact]
    public async Task PushNewTrackedProduct_SavesProductAndWooLinkInOneDatabaseSave()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression create");
        scope.Db.Products.Add(product);
        var requests = new List<HttpMethod>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.Method);
            if (request.Method == HttpMethod.Post) return Json(HttpStatusCode.Created, WooProduct(product));
            return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/products")
                ? Array.Empty<object>() : WooProduct(product));
        });

        var service = scope.CreateService(handler);
        await service.PushAsync(product);

        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], requests);
        Assert.Equal(ProductSyncState.Synced, product.SyncState);
        Assert.Equal(RemoteProductId, product.WooLink?.WooProductId);
        Assert.True(await scope.Db.Products.AnyAsync(item => item.Id == product.Id));
        Assert.True(await scope.Db.WooProductLinks.AnyAsync(item => item.ProductId == product.Id));
    }

    [Fact]
    public async Task PushNewTrackedProduct_RetryRecoversWooProductInsteadOfCreatingDuplicate()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression retry");
        scope.Db.Products.Add(product);
        var requests = new List<HttpMethod>();
        var remoteProduct = WooProduct(product);
        var handler = new StubHandler(request =>
        {
            requests.Add(request.Method);
            return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/products")
                ? new[] { remoteProduct }
                : remoteProduct);
        });

        var service = scope.CreateService(handler);
        await service.PushAsync(product);

        Assert.Equal([HttpMethod.Get, HttpMethod.Get], requests);
        Assert.DoesNotContain(HttpMethod.Post, requests);
        Assert.Equal(RemoteProductId, product.WooLink?.WooProductId);
    }

    [Fact]
    public async Task PushPersistedProduct_AddsNewWooLinkInsteadOfUpdatingMissingRow()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression persisted create");
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var originalToken = product.ConcurrencyToken;

        var requests = new List<HttpMethod>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.Method);
            if (request.Method == HttpMethod.Post) return Json(HttpStatusCode.Created, WooProduct(product));
            return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/products")
                ? Array.Empty<object>() : WooProduct(product));
        });

        await scope.CreateService(handler).PushAsync(product);

        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], requests);
        scope.Db.ChangeTracker.Clear();
        var savedLink = await scope.Db.WooProductLinks.SingleAsync(link => link.ProductId == product.Id);
        Assert.Equal(RemoteProductId, savedLink.WooProductId);
        Assert.Equal(originalToken, await scope.Db.Products
            .Where(item => item.Id == product.Id)
            .Select(item => item.ConcurrencyToken)
            .SingleAsync());
    }

    [Fact]
    public async Task PushPersistedProduct_ConcurrencyAfterWooCreate_ReloadsWithoutPostingDuplicate()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression concurrent create");
        product.Status = ProductStatus.Active;
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();

        var requests = new List<HttpMethod>();
        var handler = new AsyncStubHandler(async (request, cancellationToken) =>
        {
            requests.Add(request.Method);
            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/products")
                    ? Array.Empty<object>() : WooProduct(product));
            }

            await scope.Db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Products\" SET \"ConcurrencyToken\" = {Guid.NewGuid()} WHERE \"Id\" = {product.Id}",
                cancellationToken);
            return Json(HttpStatusCode.Created, WooProduct(product));
        });

        await scope.CreateService(handler).PushAsync(product);

        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], requests);
        Assert.Single(requests, method => method == HttpMethod.Post);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products
            .Include(item => item.WooLink)
            .SingleAsync(item => item.Id == product.Id);
        Assert.Equal(ProductSyncState.Synced, saved.SyncState);
        Assert.Equal(RemoteProductId, saved.WooLink?.WooProductId);
        Assert.NotNull(saved.WooLink?.LastPushedAtUtc);
    }

    [Theory]
    [InlineData("echo", "woo_fields_mismatch")]
    [InlineData("missing", "woo_verify_failed")]
    [InlineData("revision", "woo_verify_failed")]
    [InlineData("network", "woo_verify_failed")]
    [InlineData("recovered", "woo_fields_mismatch")]
    [InlineData("invalid", "woo_invalid_response")]
    public async Task CreateOrRecovery_NeverTrustsEchoOrReplaysCreate(string mode, string code)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Máy kiểm tra");
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var posts = 0;
        var reads = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                Assert.EndsWith("/products", request.RequestUri!.AbsolutePath);
                return Json(HttpStatusCode.Created, mode == "invalid" ? new { id = 0 } : WooProduct(product));
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/products"))
                return Json(HttpStatusCode.OK, mode == "recovered" ? new[] { WooProduct(product) } : Array.Empty<object>());
            Assert.Contains("context=edit", request.RequestUri.Query);
            Assert.True(request.Headers.CacheControl?.NoCache);
            Assert.True(await scope.Db.WooProductLinks.AsNoTracking().AnyAsync(
                x => x.ProductId == product.Id && x.WooProductId == RemoteProductId && x.LastPushedAtUtc == null, ct));
            reads++;
            if (mode == "network") throw new HttpRequestException("timeout");
            var response = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
            if (mode == "missing") response.Remove("tags");
            else if (mode == "revision") response.Remove("date_modified_gmt");
            else response["price"] = "900";
            return Json(HttpStatusCode.OK, response);
        });
        var ex = await Assert.ThrowsAsync<WooCommerceRequestException>(() => scope.CreateService(handler).PushAsync(product));
        Assert.Equal(code, ex.ErrorCode);
        Assert.Equal(mode == "recovered" ? 0 : 1, posts);
        Assert.Equal(mode == "invalid" ? 0 : 1, reads);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.Include(x => x.WooLink).SingleAsync(x => x.Id == product.Id);
        Assert.Null(saved.LastSyncedAtUtc);
        Assert.Equal(0, saved.SalePrice);
        if (mode == "invalid") Assert.Null(saved.WooLink);
        else
        {
            Assert.Equal(RemoteProductId, saved.WooLink!.WooProductId);
            Assert.Null(saved.WooLink.LastPushedAtUtc);
            Assert.Equal(ProductSyncState.Failed, saved.SyncState);
        }
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("server")]
    [InlineData("bad-id")]
    [InlineData("found")]
    [InlineData("rejected")]
    public async Task PushAfterUncertainCreate_SearchesOriginalNameAndNeverRepeatsPost(string mode)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("original-title");
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var posted = WooProduct(product);
        var posts = 0;
        var queries = 0;
        var service = scope.CreateService(new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                if (posts == 2) return Json(HttpStatusCode.Created, WooProduct(product));
                return mode switch
                {
                    "timeout" => throw new HttpRequestException("Timeout"),
                    "rejected" => Json(HttpStatusCode.BadRequest, new { code = "invalid_price" }),
                    "bad-id" => Json(HttpStatusCode.Created, new { id = 0 }),
                    _ => Json(HttpStatusCode.InternalServerError, new { code = "server_error" })
                };
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (!request.RequestUri!.AbsolutePath.EndsWith("/products"))
                return Json(HttpStatusCode.OK, mode == "found" ? posted : WooProduct(product));
            queries++;
            Assert.Contains(mode == "rejected" && queries == 2 ? "search=new-title" : "search=original-title",
                request.RequestUri.Query);
            return Json(HttpStatusCode.OK, mode == "found" && queries == 2 ? new[] { posted } : Array.Empty<object>());
        }));
        if (mode == "timeout") await Assert.ThrowsAsync<HttpRequestException>(() => service.PushAsync(product));
        else await Assert.ThrowsAsync<WooCommerceRequestException>(() => service.PushAsync(product));

        scope.Db.ChangeTracker.Clear();
        product = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == product.Id);
        product.Name = "new-title";
        await scope.Db.SaveChangesAsync();
        if (mode == "rejected")
        {
            await service.PushAsync(product);
            Assert.Equal(ProductSyncState.Synced, product.SyncState);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<WooCommerceRequestException>(() => service.PushAsync(product));
            Assert.Equal(mode == "found" ? "woo_fields_mismatch" : "woo_recovery_conflict", failure.ErrorCode);
            if (mode == "found") Assert.Equal(RemoteProductId, product.WooLink?.WooProductId);
            else Assert.Null(product.WooLink);
        }
        Assert.Equal(2, queries);
        Assert.Equal(mode == "rejected" ? 2 : 1, posts);
    }

    [Fact]
    public async Task PushLinkedProduct_StopsBeforeWritingOverNewerWooPrice()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Máy kiểm tra giá");
        product.WooModifiedAtUtc = Revision.AddSeconds(-1);
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var service = scope.CreateService(new StubHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var response = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
            response["regular_price"] = "900";
            response["price"] = "900";
            return Json(HttpStatusCode.OK, response);
        }));
        var ex = await Assert.ThrowsAsync<WooCommerceRequestException>(() => service.PushAsync(product));
        Assert.Equal("woo_remote_newer", ex.ErrorCode);
        Assert.Null(product.WooLink.LastPushedAtUtc);
    }

    [Fact]
    public async Task PushNewTrackedProduct_UnmarkedRecentWooProductStopsBeforeCreatingDuplicate()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression orphan guard");
        scope.Db.Products.Add(product);
        var requests = new List<HttpMethod>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.Method);
            return Json(HttpStatusCode.OK, new[]
            {
                new
                {
                    id = RemoteProductId,
                    name = product.Name,
                    status = "draft",
                    date_created_gmt = DateTimeOffset.UtcNow,
                    categories = Array.Empty<object>(),
                    images = Array.Empty<object>(),
                    meta_data = Array.Empty<object>()
                }
            });
        });

        var service = scope.CreateService(handler);
        var error = await Assert.ThrowsAsync<WooProductRecoveryRequiredException>(
            () => service.PushAsync(product));

        Assert.Equal([HttpMethod.Get], requests);
        Assert.Contains(RemoteProductId.ToString(), error.Message);
    }

    [Theory]
    [InlineData("stock", "stock_status", "instock")]
    [InlineData("price", "sale_price", "12000000")]
    [InlineData("date", "date_created_gmt", "2026-12-01T02:38:00Z")]
    public async Task QuickEdit_OnlyWritesSelectedField(string field, string key, string expected)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Quick edit");
        product.Availability = ProductAvailability.InStock;
        product.RegularPrice = 15000000;
        product.SalePrice = 12000000;
        product.PublishedAtUtc = DateTimeOffset.Parse("2026-12-01T02:38:00Z");
        product.WooLink = new WooProductLink
        {
            CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId
        };
        var writes = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, stock_status = "instock",
                    price = "12000000", regular_price = "15000000", sale_price = "12000000",
                    date_created_gmt = product.PublishedAtUtc, date_modified_gmt = Revision });
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal(expected, body.RootElement.GetProperty(key).GetString());
            writes++;
            return Json(HttpStatusCode.OK, new { id = RemoteProductId, date_modified_gmt = Revision });
        });
        await scope.CreateService(handler).PushFieldAsync(product, field, CancellationToken.None);
        Assert.Equal(1, writes);
        Assert.NotNull(product.WooLink.LastPushedAtUtc);
        Assert.Equal(Revision, product.WooModifiedAtUtc);
    }

    [Theory]
    [InlineData(ProductAvailability.OutOfStock, "outofstock", false)]
    [InlineData(ProductAvailability.InStock, "instock", false)]
    [InlineData(ProductAvailability.InStock, "instock", true)]
    public async Task QuickStock_SendsAndVerifiesStockAndPublicationTogether(
        ProductAvailability availability, string wooStock, bool staleDate)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Quick stock and date");
        product.SyncState = ProductSyncState.Synced;
        product.Availability = availability == ProductAvailability.InStock
            ? ProductAvailability.OutOfStock : ProductAvailability.InStock;
        var oldDate = DateTimeOffset.Parse("2020-01-01T00:00:00Z");
        product.PublishedAtUtc = oldDate;
        product.WooLink = new WooProductLink
        {
            CompanyId = product.CompanyId, ProductId = product.Id, Product = product,
            WooProductId = RemoteProductId, WooCreatedAtUtc = oldDate
        };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var publication = DateTimeOffset.Parse("2024-03-02T00:15:00+07:00");
        var writes = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, stock_status = wooStock,
                    price = "0", regular_price = "0", sale_price = "", date_modified_gmt = Revision,
                    date_created_gmt = staleDate ? oldDate : publication.ToUniversalTime() });
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(2, body.RootElement.EnumerateObject().Count());
            Assert.Equal(wooStock, body.RootElement.GetProperty("stock_status").GetString());
            Assert.Equal("2024-03-01T17:15:00Z", body.RootElement.GetProperty("date_created_gmt").GetString());
            writes++;
            return Json(HttpStatusCode.OK, new { id = RemoteProductId, date_modified_gmt = Revision });
        });
        var controller = new ProductsController(scope.Db, scope.CurrentUser, scope.CreateService(handler));
        Assert.IsType<OkObjectResult>(await controller.QuickUpdate(product.Id,
            new(product.ConcurrencyToken, "stock", availability, null, publication), default));
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == product.Id);
        Assert.Equal(availability, saved.Availability);
        Assert.Equal(publication, saved.PublishedAtUtc);
        Assert.Equal(staleDate ? 2 : 1, writes);
        Assert.Equal(staleDate ? ProductSyncState.Failed : ProductSyncState.Synced, saved.SyncState);
        Assert.Equal(staleDate ? oldDate : publication, saved.WooLink!.WooCreatedAtUtc);
    }

    [Fact]
    public async Task PushLinkedUntrackedProduct_ChangesStockStatusWithoutSendingStockQuantity()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression stock status");
        product.TrackInventory = false;
        product.StockQuantity = 0;
        product.Availability = ProductAvailability.InStock;
        product.CatalogVisibility = ProductCatalogVisibility.Search;
        product.TagsJson = ProductTagCollection.Serialize([new ProductTag(42, "Laptop văn phòng")]);
        product.WooLink = new WooProductLink
        {
            CompanyId = product.CompanyId,
            ProductId = product.Id,
            Product = product,
            WooProductId = RemoteProductId
        };
        scope.Db.Products.Add(product);

        string? requestBody = null;
        var handler = new AsyncStubHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, WooProduct(product));
            Assert.Equal(HttpMethod.Put, request.Method);
            requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return Json(HttpStatusCode.OK, WooProduct(product));
        });

        await scope.CreateService(handler).PushAsync(product);

        Assert.NotNull(requestBody);
        using var payload = JsonDocument.Parse(requestBody);
        Assert.False(payload.RootElement.GetProperty("manage_stock").GetBoolean());
        Assert.Equal("instock", payload.RootElement.GetProperty("stock_status").GetString());
        Assert.False(payload.RootElement.TryGetProperty("stock_quantity", out _));
        Assert.Equal("search", payload.RootElement.GetProperty("catalog_visibility").GetString());
        Assert.Equal("Laptop văn phòng", payload.RootElement.GetProperty("tags")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkedProduct_RetriesOnlyMismatchesAndVerifiesFinalState(bool recovered)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("MTL readback");
        var expected = DateTimeOffset.Parse("2026-12-01T02:38:00Z");
        product.PublishedAtUtc = expected;
        product.Availability = ProductAvailability.OutOfStock;
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var reads = 0;
        var retries = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            Assert.EndsWith($"/products/{RemoteProductId}", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Get)
            {
                Assert.True(request.Headers.CacheControl?.NoCache);
                reads++;
                if (!recovered || reads == 1) return Json(HttpStatusCode.OK, WooProduct(product));
                return Json(HttpStatusCode.OK, WooProduct(product, "outofstock", expected));
            }
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            if (request.Method == HttpMethod.Post)
            {
                retries++;
                Assert.Equal(2, body.RootElement.EnumerateObject().Count());
            }
            Assert.Equal("outofstock", body.RootElement.GetProperty("stock_status").GetString());
            Assert.Equal("2026-12-01T02:38:00Z", body.RootElement.GetProperty("date_created_gmt").GetString());
            return Json(HttpStatusCode.OK, new { id = RemoteProductId, stock_status = "outofstock", date_created_gmt = expected, date_modified_gmt = Revision });
        });
        if (recovered)
            await scope.CreateService(handler).PushAsync(product);
        else
        {
            var error = await Assert.ThrowsAsync<WooCommerceRequestException>(() => scope.CreateService(handler).PushAsync(product));
            Assert.Contains("trạng thái kho", error.Message);
            Assert.Contains("ngày xuất bản", error.Message);
        }
        Assert.Equal(2, reads);
        Assert.Equal(1, retries);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.SingleAsync(x => x.Id == product.Id);
        Assert.Equal(expected, saved.PublishedAtUtc);
        Assert.Equal(ProductAvailability.OutOfStock, saved.Availability);
        Assert.Equal(recovered ? ProductSyncState.Synced : ProductSyncState.Failed, saved.SyncState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedEdit_ClearsOptionalFieldsAndChecksStoredDataInsteadOfPutEcho(bool stale)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Laptop & phụ kiện");
        product.RegularPrice = product.SalePrice = 12500000;
        product.Brand = "Acer";
        product.Description = "<p>Acer\r\nLaptop</p>";
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var writes = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/products/brands"))
                return Json(HttpStatusCode.OK, new[] { new { id = 21, name = "Acer" } });
            if (request.Method == HttpMethod.Put)
            {
                writes++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var data = body.RootElement;
                Assert.Equal("12500000", data.GetProperty("regular_price").GetString());
                Assert.Equal("", data.GetProperty("sale_price").GetString());
                Assert.Equal("", data.GetProperty("short_description").GetString());
                Assert.Empty(data.GetProperty("categories").EnumerateArray());
                Assert.Empty(data.GetProperty("images").EnumerateArray());
                Assert.Equal(21, data.GetProperty("brands")[0].GetProperty("id").GetInt32());
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, regular_price = "12500000" });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains("short_description", request.RequestUri.Query);
            return Json(HttpStatusCode.OK, new
            {
                id = RemoteProductId, name = "Laptop &amp; phụ kiện", status = "draft",
                catalog_visibility = "visible", stock_status = "instock", regular_price = "12500000.00",
                sale_price = stale ? "9000000" : "", price = stale ? "9000000" : "12500000",
                short_description = stale ? "Cũ" : "", description = "<p>Acer\nLaptop</p>",
                slug = "", sku = "", manage_stock = false, tags = Array.Empty<object>(),
                categories = Array.Empty<object>(), date_created_gmt = Revision, date_modified_gmt = Revision,
                brands = new[] { new { id = 21, name = "Acer" } },
                images = stale ? new[] { new { id = 9 } } : []
            });
        });
        var service = scope.CreateService(handler);
        if (stale)
        {
            var error = await Assert.ThrowsAsync<WooCommerceRequestException>(() => service.PushAsync(product, syncBrand: true));
            Assert.Equal("woo_fields_mismatch", error.ErrorCode);
            Assert.Contains("giá khuyến mãi", error.Message);
            Assert.Contains("mô tả ngắn", error.Message);
            Assert.Contains("ảnh sản phẩm", error.Message);
            Assert.DoesNotContain("tên sản phẩm", error.Message);
        }
        else await service.PushAsync(product, syncBrand: true);
        Assert.Equal(1, writes);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.Include(x => x.Images).SingleAsync(x => x.Id == product.Id);
        Assert.Equal(stale ? ProductSyncState.Failed : ProductSyncState.Synced, saved.SyncState);
        Assert.Equal(12500000, saved.SalePrice);
        Assert.Empty(saved.Images);
    }

    [Theory]
    [InlineData("delayed", 2, 0)]
    [InlineData("correct", 3, 1)]
    [InlineData("newer", 1, 0)]
    [InlineData("format", 1, 0)]
    [InlineData("persistent", 3, 1)]
    public async Task LinkedEdit_VerifiesStoredContentAndProtectsNewerChanges(string mode, int expectedReads, int expectedRetries)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Dell 1000GB");
        product.RegularPrice = product.SalePrice = 12500000;
        product.Description = "<p>Bảo hành<br /><img src='a' /></p>";
        product.ShortDescription = "SSD 1000GB";
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var revision = DateTimeOffset.Parse("2026-12-14T04:54:00Z");
        var reads = 0;
        var retries = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            Assert.EndsWith($"/products/{RemoteProductId}", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Put)
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, date_modified_gmt = revision });
            if (request.Method == HttpMethod.Post)
            {
                retries++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(2, body.RootElement.EnumerateObject().Count());
                Assert.Equal(product.Name, body.RootElement.GetProperty("name").GetString());
                Assert.Equal(product.ShortDescription, body.RootElement.GetProperty("short_description").GetString());
                return Json(HttpStatusCode.OK, new { id = RemoteProductId });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            reads++;
            var matched = mode == "format" || mode == "delayed" && reads > 1 || mode == "correct" && retries > 0;
            return Json(HttpStatusCode.OK, new
            {
                id = RemoteProductId, name = matched ? product.Name : "Dell 512GB", status = "draft",
                date_modified_gmt = mode == "newer" ? revision.AddSeconds(1) : revision,
                slug = "", sku = "", manage_stock = false, tags = Array.Empty<object>(), date_created_gmt = revision,
                categories = Array.Empty<object>(), brands = Array.Empty<object>(), images = Array.Empty<object>(),
                catalog_visibility = "visible", stock_status = "instock", regular_price = "12500000",
                sale_price = "", price = "12500000", description = "<p>Bảo hành<br><img src='a'></p>",
                short_description = matched ? product.ShortDescription : "SSD 512GB"
            });
        });
        var service = scope.CreateService(handler);
        if (mode is "persistent" or "newer")
        {
            var error = await Assert.ThrowsAsync<WooCommerceRequestException>(() => service.PushAsync(product));
            Assert.Equal("woo_fields_mismatch", error.ErrorCode);
            Assert.Contains("mô tả ngắn", error.Message);
            Assert.Equal(ProductSyncState.Failed, product.SyncState);
        }
        else
        {
            await service.PushAsync(product);
            Assert.Equal(ProductSyncState.Synced, product.SyncState);
        }
        Assert.Equal(expectedReads, reads);
        Assert.Equal(expectedRetries, retries);
    }

    [Fact]
    public async Task LinkedEdit_WordPressFormattingDoesNotRetryOrLeakImageCss()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Dell 5559");
        const string original = """
            <div class="img has-hover"  id="image_9030"  >
            <a href="https://example.org/contact" ><img src="/wp-content/uploads/a.jpg" decoding="async" srcset="/wp-content/uploads/a.jpg 150w, /wp-content/uploads/a-24x10.jpg 24w" sizes="150px" /></a>
            <style>
            #image_9030 {
              width: 100%;
            }
            </style>
            </div>
            """;
        product.Description = original;
        product.ShortDescription = """<span style="color: #ff0000;">– Memory:</span> 8GB DDR3L<br>""";
        product.RegularPrice = product.SalePrice = 4990000;
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var writes = 0;
        var reads = 0;
        var revision = DateTimeOffset.Parse("2026-12-14T08:47:00Z");
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Put)
            {
                writes++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var html = body.RootElement.GetProperty("description").GetString()!;
                Assert.DoesNotContain("#image_9030", html);
                Assert.Contains("style=\"width: 100%\"", html);
                Assert.Contains("https://example.org/contact", html);
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, date_modified_gmt = revision });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            reads++;
            return Json(HttpStatusCode.OK, new
            {
                id = RemoteProductId, name = product.Name, status = "draft", date_modified_gmt = revision,
                slug = "", sku = "", manage_stock = false, tags = Array.Empty<object>(), date_created_gmt = revision,
                categories = Array.Empty<object>(), brands = Array.Empty<object>(), images = Array.Empty<object>(),
                catalog_visibility = "visible", stock_status = "instock", regular_price = "4990000",
                sale_price = "", price = "4990000",
                description = "<div class=\"img has-hover\" id=\"image_9030\" style=\"width: 100%\">\n" +
                    "<a href=\"https://example.org/contact\"><img src=\"/wp-content/uploads/a.jpg\" /></a>\n\n</div>",
                short_description = """<span style="color: #ff0000">&#8211; Memory:</span> 8GB DDR3L<br />"""
            });
        });
        await scope.CreateService(handler).PushAsync(product);
        Assert.Equal(1, writes);
        Assert.Equal(1, reads);
        Assert.Equal(ProductSyncState.Synced, product.SyncState);
        Assert.Equal(original, product.Description);
    }

    [Fact]
    public void PastedEditorColors_SurviveWooWithoutHidingContentLoss()
    {
        const string html = """
            <h2 style="color: rgb(34, 34, 34); font-family: arial, verdana, sans-serif;">Máy</h2>
            <a title="A > B" href="/may" style='color: rgb(51, 102, 255); text-decoration: none; cursor: pointer !important;'>Xem</a>
            <img src="a.jpg" style="border-width: medium; border-style: none; border-color: currentcolor; border-image: none; display: block; margin-left: auto; margin-right: auto;">
            """;
        const string stored = """
            <h2 style="color: #222222;font-family: arial, verdana, sans-serif">Máy</h2>
            <a title="A > B" href="/may" style="color: #3366ff;text-decoration: none;cursor: pointer !important">Xem</a>
            <img src="a.jpg" style="border-width: medium;border-style: none;border-color: currentcolor;display: block;margin-left: auto;margin-right: auto">
            """;
        var payload = WooProductHtml.Prepare(html);
        Assert.Equal(html, payload);
        var filtered = stored.Replace("color: #3366ff;", "").Replace("color: #222222;", "");
        Assert.False(WooProductHtml.Equivalent(filtered, payload));
        Assert.True(WooProductHtml.MatchesWrite(filtered, payload));
        Assert.True(WooProductHtml.MatchesSaved(filtered, html));
        Assert.Contains("RGB", WooProductHtml.CompareForReview(html, filtered).Reason);
        Assert.False(WooProductHtml.MatchesSaved(filtered.Replace("a.jpg", "b.jpg"), html));
        Assert.False(WooProductHtml.MatchesSaved(filtered.Replace("/may", "/khac"), html));
        Assert.False(WooProductHtml.MatchesSaved(filtered.Replace("Máy", "Khác"), html));
        Assert.False(WooProductHtml.MatchesSaved(filtered, stored));
        Assert.Equal(payload, WooProductHtml.Prepare(payload));
        Assert.True(WooProductHtml.Equivalent(stored, payload));
        Assert.True(WooProductHtml.MatchesSaved(stored, html));
        Assert.True(WooProductHtml.CompareForReview(html, stored).Matches);
        foreach (var changed in new[] { stored.Replace("color: #3366ff;", ""), stored.Replace("222222", "222223"),
            stored.Replace("a.jpg", "b.jpg"), stored.Replace("/may", "/khac"), stored.Replace("Máy", "Khác") })
            Assert.False(WooProductHtml.MatchesSaved(changed, html));
    }

    [Theory]
    [InlineData("<p data-style='color: rgb(1,2,3)'>rgb(1,2,3)</p>")]
    [InlineData("<p style='color: rgb(256,2,3)'>Test</p>")]
    [InlineData("<span style='--brand: rgb(1,2,3)'>Test</span>")]
    [InlineData("<img style='border-image: url(a.jpg); border-style: none'>")]
    [InlineData("<p style='color: rgba(0,0,0,0.4)'>Test</p>")]
    public void Prepare_LeavesUnrelatedCssUntouched(string html)
    {
        Assert.Equal(html, WooProductHtml.Prepare(html));
        Assert.False(WooProductHtml.MatchesSaved("<span>Test</span>", html));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PastedColor_CreateAndEdit_VerifyPersistedDescription(bool linked)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Pasted color");
        product.Description = "<span style=\"color: rgb(51, 102, 255);\">Máy</span>";
        product.ShortDescription = "<b style='color: rgb(1, 2, 3);'>Mới</b>";
        if (linked) product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        int writes = 0, reads = 0;
        var stored = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/products"))
                return Json(HttpStatusCode.OK, Array.Empty<object>());
            if (request.Method != HttpMethod.Get)
            {
                Assert.Equal(linked ? HttpMethod.Put : HttpMethod.Post, request.Method);
                writes++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                foreach (var field in new[] { "description", "short_description" })
                {
                    var content = body.RootElement.GetProperty(field).GetString()!;
                    Assert.Contains("color: rgb(", content);
                    stored[field] = field == "description" ? "<span>Máy</span>" : "<b>Mới</b>";
                }
            }
            else reads++;
            return Json(HttpStatusCode.OK, stored);
        });
        await scope.CreateService(handler).PushAsync(product, beforeEdit: linked ? new WooContentBeforeEdit("", "") : null);
        Assert.Equal(1, writes);
        Assert.Equal(1, reads);
        Assert.Equal(ProductSyncState.Synced, product.SyncState);
        Assert.Contains("rgb(", product.Description);
    }

    [Fact]
    public void HtmlComparison_NormalizesOnlySimpleStyleSpacing()
    {
        const string html = "<span style='color: #ff0000; font-size: 16px;'>Tiếng Việt [ux_image id=5]</span>";
        Assert.True(WooProductHtml.Equivalent(html,html.Replace(": ",":").Replace("; ",";")));
        Assert.False(WooProductHtml.Equivalent(html,html.Replace("color: #ff0000; ","")));
        Assert.False(WooProductHtml.Equivalent(html,html.Replace("id=5","id=6")));
    }

    [Theory]
    [InlineData("<span style='color: red'>8GB</span>", "<span style='color: red;'>16GB</span>")]
    [InlineData("<b>8GB</b>", "8GB")]
    [InlineData("<span style='color: red'>8GB</span>", "<span style='color: blue'>8GB</span>")]
    [InlineData("<img src='a.jpg'>", "<img src='b.jpg'>")]
    [InlineData("<a href='/a'>Link</a>", "<a href='/b'>Link</a>")]
    [InlineData("<img src='/wp-content/uploads/a.jpg'>", "<img src='/wp-content/uploads/a.jpg' srcset='/wp-content/uploads/b.jpg 2x'>")]
    [InlineData("&lt;br&gt;", "<br>")]
    [InlineData("#image_5 {width:100%}", "<style>#image_5 {width:100%}</style>")]
    public void HtmlComparison_PreservesMeaningfulDifferences(string stored, string expected)
        => Assert.False(WooProductHtml.Equivalent(stored, expected));

    [Fact]
    public void Prepare_OnlyMovesTargetedWidthRulesWithoutRepairingLegacyMarkup()
    {
        const string block = "<div class=\"img has-hover\"  id=\"image_9030\" ><a href=\"/contact\"></p>" +
            "<img src=\"zalo.jpg\" /></a>\r\n<style>\r\n#image_9030 {\r\n  width: 100%;\r\n}\r\n</style></p></div>";
        const string unchanged = "<p>⭐ Laptop &amp; phụ kiện</p>\r\n<style>.note {color:blue}</style>";
        var html = unchanged + block + block.Replace("9030", "9031");
        var result = WooProductHtml.Prepare(html);
        Assert.Equal(html.Replace("<div class=", "<div style=\"width: 100%\" class=")
            .Replace("<style>\r\n#image_9030 {\r\n  width: 100%;\r\n}\r\n</style>", "")
            .Replace("<style>\r\n#image_9031 {\r\n  width: 100%;\r\n}\r\n</style>", ""), result);
        Assert.Equal(result, WooProductHtml.Prepare(result));
    }

    [Fact]
    public void Prepare_LeavesUnrelatedStylesAndExistingInlineRulesIntact()
    {
        const string html = """<div class="img" id="image_1" style="width: 60%"></div><style>#image_1 {width:100%}</style><style>.note {color:blue}</style>""";
        Assert.Equal(html, WooProductHtml.Prepare(html));
    }

    [Theory]
    [InlineData("<img src='a' loading='lazy'>", "<img src='a'>")]
    [InlineData("<img fetchpriority='high' src='a' alt='A'>", "<img alt='A' src='a'>")]
    [InlineData("<p>Một</p>\n  <p>Hai</p>", "<p>Một</p><p>Hai</p>")]
    [InlineData("<p>ma&#769;y</p>", "<p>máy</p>")]
    public void WooFormatting_RetainsContent(string remote, string source)
    {
        Assert.True(WooProductHtml.Equivalent(remote, source));
        Assert.True(WooProductHtml.CompareForReview(source, remote).Matches);
    }

    [Theory]
    [InlineData("<img src='a' alt='Đúng'>", "<img src='a' alt='Sai'>")]
    [InlineData("<p>8GB</p>", "<p>16GB</p>")]
    [InlineData("<span>A</span>\n<span>B</span>", "<span>A</span><span>B</span>")]
    [InlineData("<pre>A\n B</pre>", "<pre>A B</pre>")]
    [InlineData("<p>[ux_image id='3']</p>", "<p>[ux_image id='5']</p>")]
    [InlineData("<img src='a'>", "")]
    [InlineData("", "<p>Đã xóa?</p>")]
    public void WooReview_PreservesRealDifferences(string remote, string source)
    {
        var result = WooProductHtml.CompareForReview(source, remote);
        Assert.False(result.Matches);
        Assert.NotEqual(result.Local, result.Remote);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("clear")]
    [InlineData("missing")]
    [InlineData("newer")]
    [InlineData("different")]
    public async Task Editor_ProtectsDescriptionsAndChecksOmittedFields(string mode)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Máy tính");
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        var revision = DateTimeOffset.Parse("2026-12-14T04:54:00Z");
        product.WooModifiedAtUtc = revision;
        const string original = "<p>8 GB</p>";
        product.Description = mode switch { "clear" => "", "newer" => "16 GB", _ => original };
        product.ShortDescription = "SSD";
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var writes = 0;
        var reads = 0;
        var handler = new AsyncStubHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Put)
            {
                writes++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.False(body.RootElement.TryGetProperty("short_description", out _));
                Assert.Equal(mode == "clear", body.RootElement.TryGetProperty("description", out var text));
                if (mode == "clear") Assert.Equal("", text.GetString());
                return Json(HttpStatusCode.OK, new { id = RemoteProductId, date_modified_gmt = revision.AddSeconds(1) });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains("context=edit", request.RequestUri!.Query);
            reads++;
            var remote = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
            remote["date_modified_gmt"] = revision.AddSeconds(writes > 0 || mode == "newer" ? 1 : 0);
            if (mode == "clear" && writes == 0) remote["description"] = original;
            if (mode is "different" or "newer") remote["description"] = "32 GB";
            if (mode == "missing" && writes > 0) remote.Remove("description");
            return Json(HttpStatusCode.OK, remote);
        });
        var service = scope.CreateService(handler);
        Task Push() => service.PushAsync(product, beforeEdit: new(original, "SSD"));
        if (mode is "unchanged" or "clear")
        {
            await Push();
            Assert.Equal(ProductSyncState.Synced, product.SyncState);
        }
        else
        {
            var error = await Assert.ThrowsAsync<WooCommerceRequestException>(Push);
            Assert.Equal(mode switch
            {
                "newer" => "woo_description_conflict",
                "missing" => "woo_verify_failed",
                _ => "woo_fields_mismatch"
            }, error.ErrorCode);
            Assert.NotEqual(ProductSyncState.Synced, product.SyncState);
        }
        Assert.Equal(mode == "newer" ? 0 : 1, writes);
        Assert.Equal(mode == "newer" ? 1 : 2, reads);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("price")]
    [InlineData("regular-price")]
    [InlineData("sale-price")]
    [InlineData("stock")]
    [InlineData("quantity")]
    [InlineData("image")]
    [InlineData("image-alt")]
    [InlineData("description")]
    [InlineData("short")]
    [InlineData("partial")]
    [InlineData("changed")]
    public async Task VerifyFailed_NeverWritesToWooAndRequiresFullMatch(string mode)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Máy thử");
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        product.SyncState = ProductSyncState.Failed;
        product.Description = "<p>Ảnh</p><p><img src='a'></p>";
        product.Slug = "may-thu";
        product.TrackInventory = true;
        product.StockQuantity = 3;
        product.Images.Add(new ProductImage { CompanyId = product.CompanyId, Product = product,
            WooMediaId = 42, Url = "https://example.test/a.png", AltText = "Ảnh máy" });
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var token = product.ConcurrencyToken;
        var calls = 0;
        var controller = new ProductsController(scope.Db, scope.CurrentUser, scope.CreateService(new StubHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            calls++;
            var remote = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
            remote["description"] = "<p>Ảnh</p>\n<p><img loading='lazy' src='a'></p>";
            remote["slug"] = product.Slug;
            remote["sku"] = "";
            remote["date_modified_gmt"] = DateTimeOffset.UtcNow;
            remote["sale_price"] = "";
            remote["brands"] = new System.Text.Json.Nodes.JsonArray();
            Assert.Contains("context=edit", request.RequestUri!.Query);
            Assert.True(request.Headers.CacheControl?.NoStore);
            remote["manage_stock"] = true;
            remote["stock_quantity"] = mode == "quantity" ? 2 : 3;
            remote["images"] = JsonSerializer.SerializeToNode(new[] { new {
                id = mode == "image" ? 43 : 42, src = "https://example.test/a.png",
                alt = mode == "image-alt" ? "Sai" : "Ảnh máy" } });
            if (mode == "stock") remote["stock_status"] = "outofstock";
            if (mode == "regular-price") remote["regular_price"] = "999";
            if (mode == "sale-price") remote["sale_price"] = "999";
            if (mode == "description") remote["description"] = "<p>Đã đổi</p>";
            if (mode == "short") remote["short_description"] = "Đã đổi";
            if (mode == "price") remote["price"] = "999";
            if (mode == "partial") remote.Remove("tags");
            return Json(HttpStatusCode.OK, remote);
        })));
        var result = await controller.VerifyWoo(product.Id,
            new(mode == "changed" ? Guid.NewGuid() : token, RemoteProductId), default);
        Assert.Equal(mode == "changed" ? 0 : 1, calls);
        if (mode == "ok") Assert.IsType<OkObjectResult>(result.Result);
        else if (mode == "partial") Assert.Equal(502, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        else Assert.IsType<ConflictObjectResult>(result.Result);
        scope.Db.ChangeTracker.Clear();
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(x => x.Id == product.Id);
        Assert.Equal(mode == "ok" ? ProductSyncState.Synced : ProductSyncState.Failed, saved.SyncState);
        Assert.Equal(mode == "ok", saved.ConcurrencyToken != token);
        Assert.Null(saved.WooLink!.LastPushedAtUtc);
        Assert.Equal(product.Description, saved.Description);
    }

    [Fact]
    public void Review_SeparatesPreparationFromWooChanges()
    {
        const string original = "<div class='img' id='image_1'><img src='a'><style>#image_1 {width:100%}</style></div>";
        var prepared = WooProductHtml.Prepare(original);
        var match = WooProductHtml.CompareForReview(original, prepared);
        Assert.True(match.Matches);
        Assert.NotNull(match.Preparation);
        Assert.Null(match.FirstDifference);
        var changed = WooProductHtml.CompareForReview(original, prepared.Replace("src='a'", "src='b'"));
        Assert.False(changed.Matches);
        Assert.Equal(match.Preparation, changed.Preparation);
        Assert.Contains("ảnh", changed.Reason);
        Assert.NotNull(changed.FirstDifference);
    }

    [Theory]
    [InlineData("<p>8 GB</p>", "<p>16 GB</p>", 4, "chữ")]
    [InlineData("<p>😀8</p>", "<p>😀9</p>", 5, "chữ")]
    [InlineData("<p>😀</p>", "<p>😁</p>", 4, "chữ")]
    [InlineData("<p></p>", "<p><img src='a'></p>", 5, "ảnh")]
    public void Review_ReportsFirstNormalizedCharacter(string original, string stored, int position, string category)
    {
        var result = WooProductHtml.CompareForReview(original, stored);
        Assert.Equal(position, result.FirstDifference);
        Assert.Contains(category, result.Reason);
    }

    [Fact]
    public async Task WooReview_OnlyReadsAndDoesNotResolveFailures()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Lenovo");
        product.WooLink = new WooProductLink { CompanyId = product.CompanyId, ProductId = product.Id,
            Product = product, WooProductId = RemoteProductId };
        product.SyncState = ProductSyncState.Failed;
        product.Description = new string('a', 200) + "8 GB";
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var calls = 0;
        var controller = new ProductsController(scope.Db, scope.CurrentUser, scope.CreateService(new StubHandler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains("context=edit", request.RequestUri!.Query);
            Assert.True(request.Headers.CacheControl?.NoStore);
            return Json(HttpStatusCode.OK, new { id = RemoteProductId, stock_status = "instock",
                description = new string('a', 200) + "16 GB", short_description = "" });
        })));
        var result = await controller.CheckDescriptions(product.Id, default);
        var report = Assert.IsType<WooDescriptionReport>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(product.ConcurrencyToken, report.ConcurrencyToken);
        Assert.False(report.Description.Matches);
        Assert.Equal(201, report.Description.FirstDifference);
        Assert.Contains("16 GB", report.Description.Remote);
        Assert.True(report.Description.Local!.Length <= 100);
        Assert.True(report.ShortDescription.Matches);
        Assert.Equal(1, calls);
        Assert.False(scope.Db.ChangeTracker.HasChanges());
        Assert.Equal(ProductSyncState.Failed, product.SyncState);
    }

    [Fact]
    public async Task PushLinkedProduct_WooErrorIncludesRemoteCodeAndMessage()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL regression Woo error");
        product.WooLink = new WooProductLink
        {
            CompanyId = product.CompanyId,
            ProductId = product.Id,
            Product = product,
            WooProductId = RemoteProductId
        };
        scope.Db.Products.Add(product);
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest, new
        {
            code = "woocommerce_rest_invalid_product",
            message = "Trạng thái kho không hợp lệ."
        }));

        var error = await Assert.ThrowsAsync<WooCommerceRequestException>(
            () => scope.CreateService(handler).PushAsync(product));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("woocommerce_rest_invalid_product", error.ErrorCode);
        Assert.Contains("woocommerce_rest_invalid_product", error.Message);
        Assert.Contains("Trạng thái kho không hợp lệ.", error.Message);
    }

    [Fact]
    public async Task PushProduct_MissingDataProtectionKeyReturnsActionableConfigurationError()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;

        await using var scope = fixture;
        var product = scope.NewProduct("MTL missing key regression");
        scope.Db.Products.Add(product);

        var error = await Assert.ThrowsAsync<WooCommerceRequestException>(
            () => scope.CreateService(new StubHandler(_ => throw new InvalidOperationException()), new UnreadableProtector())
                .PushAsync(product));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Equal("woocommerce_credentials_unreadable", error.ErrorCode);
        Assert.Contains("Data Protection", error.Message);
        Assert.DoesNotContain("key ring", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static object WooProduct(Product product, string stockStatus = "instock", DateTimeOffset? published = null) => new
    {
        id = RemoteProductId,
        name = product.Name,
        description = product.Description ?? "",
        short_description = product.ShortDescription ?? "",
        regular_price = "0",
        price = "0",
        sale_price = "",
        slug = product.Slug ?? "",
        sku = "",
        date_modified_gmt = Revision,
        brands = Array.Empty<object>(),
        status = product.Status == ProductStatus.Active ? "publish" : "draft",
        catalog_visibility = product.CatalogVisibility switch
        {
            ProductCatalogVisibility.Catalog => "catalog",
            ProductCatalogVisibility.Search => "search",
            ProductCatalogVisibility.Hidden => "hidden",
            _ => "visible"
        },
        date_created_gmt = published ?? DateTimeOffset.UtcNow,
        permalink = $"https://example.test/product/{RemoteProductId}",
        manage_stock = false,
        stock_status = stockStatus,
        categories = Array.Empty<object>(),
        images = Array.Empty<object>(),
        tags = ProductTagCollection.Deserialize(product.TagsJson).Select(tag => new
        {
            id = tag.WooTagId ?? 0,
            name = tag.Name,
            slug = tag.Name.ToLowerInvariant().Replace(' ', '-')
        }),
        meta_data = new[]
        {
            new { key = "_mtl_v2_product_id", value = product.Id.ToString("D") }
        }
    };

    private static HttpResponseMessage Json(HttpStatusCode status, object value) => new(status)
    {
        Content = JsonContent.Create(value)
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }

    private sealed class AsyncStubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responseFactory(request, cancellationToken);
    }

    private sealed class PlaintextProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
    }

    private sealed class UnreadableProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string ciphertext) => throw new SecretProtectionException(
            "Không thể giải mã thông tin bảo mật đã lưu.",
            new CryptographicException("The key {test-key-id} was not found in the key ring."));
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
        public AppDbContext Db { get; } = db;
        public ICurrentUser CurrentUser => currentUser;

        public static async Task<TestFixture?> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("MTL_TEST_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString)) return null;

            var discoveryOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            await using var discovery = new AppDbContext(discoveryOptions, new TestCurrentUser(Guid.Empty));
            await discovery.Database.EnsureCreatedAsync();
            var companyId = await discovery.Companies.Select(company => company.Id).FirstOrDefaultAsync();
            if (companyId == Guid.Empty)
            {
                companyId = Guid.NewGuid();
                discovery.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "WooCommerce Test Company",
                    Code = $"WOO-{companyId:N}"
                });
                await discovery.SaveChangesAsync();
            }

            var currentUser = new TestCurrentUser(companyId);
            var db = new AppDbContext(discoveryOptions, currentUser);
            var transaction = await db.Database.BeginTransactionAsync();
            if (!await db.WooCommerceConnections.AnyAsync())
            {
                db.WooCommerceConnections.Add(new WooCommerceConnection
                {
                    CompanyId = companyId,
                    BaseUrl = "https://example.test",
                    ConsumerKeyCiphertext = "test-consumer-key",
                    ConsumerSecretCiphertext = "test-consumer-secret",
                    WebhookSecretCiphertext = "test-webhook-secret",
                    IsEnabled = true
                });
                await db.SaveChangesAsync();
            }

            return new TestFixture(db, currentUser, transaction);
        }

        public Product NewProduct(string name) => NewProduct(name, Guid.NewGuid());

        private Product NewProduct(string name, Guid id) => new()
        {
            Id = id,
            CompanyId = currentUser.CompanyId!.Value,
            Sku = $"MTL-AUTO-{id:N}",
            Name = name,
            Status = ProductStatus.Draft,
            Availability = ProductAvailability.InStock,
            TrackInventory = false,
            SyncState = ProductSyncState.PendingPush
        };

        public WooProductSyncService CreateService(HttpMessageHandler handler, ISecretProtector? secretProtector = null) => new(
            new HttpClient(handler),
            Db,
            secretProtector ?? new PlaintextProtector(),
            currentUser);

        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await Db.DisposeAsync();
        }
    }
}
