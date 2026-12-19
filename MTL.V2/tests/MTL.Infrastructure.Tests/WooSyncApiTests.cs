using MTL.Api;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Catalog;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Integrations.WooCommerce;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class WooProductCreationTests
{
    [Theory]
    [InlineData("woocommerce_rest_cannot_view", 403)]
    [InlineData("woo_verify_failed", 500)] // Remote codes must not impersonate local messages.
    public async Task PullApi_ReturnsSafeCodeAndTraceForJob(string code, int status)
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var service = scope.CreateService(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/categories")
                ? Json(HttpStatusCode.OK, Array.Empty<object>())
                : Json((HttpStatusCode)status, new { code, message = "sensitive-response" })));
        var controller = new WooCommerceController(scope.Db, scope.CurrentUser, new PlaintextProtector(), service);
        Assert.IsType<AcceptedResult>(await controller.PullProducts(default));
        var job=await scope.Db.SyncJobs.AsNoTracking().SingleAsync(x=>x.ExternalId=="woo:catalog:active");
        var runner=new WooRunner(scope.Db,scope.CurrentUser,job,()=>Task.CompletedTask);
        Assert.True(await runner.Claim(default));
        await runner.Run(service,default);
        var failed=await scope.Db.SyncJobs.AsNoTracking().SingleAsync(x=>x.Id==job.Id);
        Assert.Equal(SyncJobStatus.Failed,failed.Status);
        Assert.Equal($"WOO_HTTP_{status}",WooBatch.Parse(failed).ErrorCode);
        Assert.DoesNotContain("sensitive-response",failed.DetailsJson);
        Assert.DoesNotContain("sensitive-response", failed.Error);
    }

    [Fact]
    public async Task PushApi_FailureSurvivesReopenAndBulkCountsOnlyConfirmed()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Synced);
        var other = scope.NewProduct("Máy thứ hai");
        other.SyncState = ProductSyncState.NotLinked;
        scope.Db.Products.Add(other);
        await scope.Db.SaveChangesAsync();
        var service = scope.CreateService(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith($"/{RemoteProductId}"))
                return Json(HttpStatusCode.TooManyRequests, new { code = "rate_limit", message = "hidden" });
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/products"))
                return Json(HttpStatusCode.OK, Array.Empty<object>());
            var row = JsonSerializer.SerializeToNode(WooProduct(other))!.AsObject();
            row["id"] = RemoteProductId + 1;
            return Json(HttpStatusCode.OK, row);
        }));
        var controller = new ProductsController(scope.Db, scope.CurrentUser, service);
        var reply = Assert.IsType<ObjectResult>(await controller.PushToWoo(item.Id, default));
        Assert.Equal(429, reply.StatusCode);
        var data = JsonSerializer.SerializeToElement(reply.Value);
        Assert.Equal("WOO_HTTP_429", data.GetProperty("code").GetString());
        var result = await controller.GetById(item.Id, default);
        var detail = Assert.IsType<ProductDetails>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(ProductSyncState.Failed, detail.SyncState);
        Assert.Equal("WOO_HTTP_429", detail.SyncErrorCode);
        Assert.Equal(data.GetProperty("traceId").GetString(), detail.SyncTraceId);
        Assert.DoesNotContain("hidden", detail.SyncWarning);
        var batch = await controller.Bulk(new([item.Id, other.Id], "push"), default);
        Assert.IsType<AcceptedResult>(batch);
        var job=await scope.Db.SyncJobs.AsNoTracking().SingleAsync(x=>x.ExternalId=="woo:catalog:active");
        var runner=new WooRunner(scope.Db,scope.CurrentUser,job,()=>Task.CompletedTask);
        Assert.True(await runner.Claim(default));
        await runner.Run(service,default);
        var report=WooBatch.Parse(await scope.Db.SyncJobs.AsNoTracking().SingleAsync(x=>x.Id==job.Id));
        Assert.Equal(2,report.Processed);
        Assert.Equal(1,report.Created);
        Assert.Equal("WOO_HTTP_429",Assert.Single(report.Errors).Code);
        Assert.True(await scope.Db.Products.AnyAsync(p => p.Id == other.Id && p.SyncState == ProductSyncState.Synced));
    }

    [Fact]
    public async Task Pull_AfterLostCreateResponseRecoversPrintedSkuByMarker()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Bản MTL");
        product.SyncState = ProductSyncState.Failed;
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var row = PullRow();
        row["meta_data"] = JsonSerializer.SerializeToNode(new[] { new { key = "_mtl_v2_product_id", value = product.Id } });
        var result = await PullPageAsync(scope, row);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.BackedUp);
        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.Created);
        var saved = await scope.Db.Products.Include(p => p.WooLink).SingleAsync(p => p.Id == product.Id);
        Assert.Equal(RemoteProductId, saved.WooLink?.WooProductId);
        Assert.Equal(product.Sku, saved.Sku);
        Assert.Equal(ProductSyncState.Synced, saved.SyncState);
    }

    [Fact]
    public async Task PushApi_ConfirmsNewUnlinkedProductWithSeparateRead()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var product = scope.NewProduct("Máy mới");
        product.SyncState = ProductSyncState.NotLinked;
        scope.Db.Products.Add(product);
        await scope.Db.SaveChangesAsync();
        var calls = new List<HttpMethod>();
        var service = scope.CreateService(new StubHandler(request =>
        {
            calls.Add(request.Method);
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/products"))
                return Json(HttpStatusCode.OK, Array.Empty<object>());
            var row = JsonSerializer.SerializeToNode(WooProduct(product))!.AsObject();
            row.Remove("brands");
            return Json(HttpStatusCode.OK, row);
        }));
        var controller = new ProductsController(scope.Db, scope.CurrentUser, service);
        var ok = Assert.IsType<OkObjectResult>(await controller.PushToWoo(product.Id, default));
        Assert.True(JsonSerializer.SerializeToElement(ok.Value).GetProperty("verified").GetBoolean());
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], calls);
    }

    [Fact]
    public async Task Quick_DoesNotAdoptNewerRevisionWithUnseenContent()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var item = await SeedPullProductAsync(scope, ProductSyncState.Synced);
        var writes = 0;
        var service = scope.CreateService(new StubHandler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return Json(HttpStatusCode.OK, PullRow());
        }));
        var controller = new ProductsController(scope.Db, scope.CurrentUser, service);
        var ok = Assert.IsType<OkObjectResult>(await controller.QuickUpdate(item.Id,
            new(item.ConcurrencyToken, "stock", ProductAvailability.InStock, null, null), default));
        Assert.Equal("WOO_REMOTE_NEWER", JsonSerializer.SerializeToElement(ok.Value).GetProperty("code").GetString());
        Assert.Equal(0, writes);
        Assert.Equal(KnownRevision, (await scope.Db.Products.AsNoTracking().SingleAsync(p => p.Id == item.Id)).WooModifiedAtUtc);
    }

    [Fact]
    public async Task Pull_2104ProductsAcross22Pages_IsolatesTwoErrorsAndFinishesJob()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        var pages = 0;
        var service = scope.CreateService(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/categories")) return Json(HttpStatusCode.OK, Array.Empty<object>());
            pages++;
            Assert.InRange(pages, 1, 22);
            Assert.Contains($"&page={pages}&", request.RequestUri.Query);
            var rows = Enumerable.Range((pages - 1) * 100, pages == 22 ? 4 : 100)
                .Select(i =>
                {
                    var row = PullRow(RemoteProductId + i);
                    if (i == 1200) row.Remove("description");
                    if (i == 2103) row["price"] = "-10";
                    return row;
                }).ToArray();
            var response = Json(HttpStatusCode.OK, rows);
            response.Headers.Add("X-WP-TotalPages", "22");
            return response;
        }));
        var result = await service.PullAllAsync();
        Assert.Equal(22, pages);
        Assert.Equal(2102, result.Processed);
        Assert.Equal(2102, result.Created);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains("[WOO_INCOMPLETE_PRODUCT]", result.Errors[0]);
        Assert.Contains("[WOO_PRICE_INVALID]", result.Errors[1]);
        Assert.Equal(2102, await scope.Db.WooProductLinks.CountAsync(l => l.WooProductId >= RemoteProductId));
        var job = await scope.Db.SyncJobs.SingleAsync(j => j.Type == "WooProductsPull");
        Assert.Equal(2, job.FailedCount);
        Assert.Equal(2102, job.ProcessedCount);
        Assert.Equal(SyncJobStatus.Failed, job.Status);
        Assert.Contains(result.TraceId!, job.DetailsJson);
    }

    [Fact]
    public async Task Pull_DbConstraintFailureCommitsHealthyNeighboursOnce()
    {
        var fixture = await TestFixture.CreateAsync();
        if (fixture is null) return;
        await using var scope = fixture;
        // This constraint only exists inside the test transaction and is rolled back.
        await scope.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "Products" ADD CONSTRAINT "MTL_Test_Row"
              CHECK ("Name" <> 'synthetic blocked item') NOT VALID
            """);
        var bad = PullRow(RemoteProductId + 1);
        bad["name"] = "synthetic blocked item";
        var result = await PullPageAsync(scope, PullRow(), bad, PullRow(RemoteProductId + 2));
        Assert.Equal(2, result.Processed);
        Assert.Equal(2, result.Created);
        Assert.StartsWith($"Woo #{RemoteProductId + 1}: [WOO_PULL_DB]", Assert.Single(result.Errors));
        Assert.False(await scope.Db.WooProductLinks.AnyAsync(l => l.WooProductId == RemoteProductId + 1));
        Assert.Equal(2, await scope.Db.WooProductLinks.CountAsync(l => l.WooProductId >= RemoteProductId));
    }
}
