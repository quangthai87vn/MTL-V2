using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Companies;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class ZaloOrderTests
{
    private sealed class Actor(Guid? companyId) : ICurrentUser
    {
        public Guid? CompanyId => companyId;
        public Guid? UserId { get; } = Guid.NewGuid();
        public bool IsAuthenticated => true;
        public string? Email => null;
    }

    private sealed class Fake : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        public int Sent;
        public int Renewed;
        public string Reply = """{"error":0,"data":{"msg_id":"demo"}}""";
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.Host == "oauth.zaloapp.com")
            {
                Assert.Equal("fake-key", request.Headers.GetValues("secret_key").Single());
                Assert.Contains("refresh_token=one-time", body);
                Renewed++;
                return new(HttpStatusCode.OK) { Content = new StringContent(
                    """{"access_token":"fake-access","refresh_token":"rotated","expires_in":"90000"}""") };
            }
            Assert.Equal("https://business.openapi.zalo.me/message/template", request.RequestUri.AbsoluteUri);
            Assert.Equal("fake-access", request.Headers.GetValues("access_token").Single());
            Interlocked.Increment(ref Sent);
            Body = body;
            await Task.Delay(60, ct);
            if (Reply == "timeout") throw new TaskCanceledException();
            return new(HttpStatusCode.OK) { Content = new StringContent(Reply) };
        }
    }

    [PostgresFact]
    public async Task ZaloOrder_ProtectsSecretsChecksScopeAndReservesBeforeSending()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString()).Options;
        await using var discovery = new AppDbContext(options, new Actor(null));
        Assert.False(discovery.Database.HasPendingModelChanges());
        var company = Guid.NewGuid();
        discovery.Companies.Add(new Company { Id = company, Code = $"ZALO-{company:N}", Name = "Zalo integration test" });
        await discovery.SaveChangesAsync();
        var actor = new Actor(company);
        await using var db = new AppDbContext(options, actor);
        var keys = new EphemeralDataProtectionProvider();
        var fake = new Fake();
        ZaloController Api(AppDbContext context) => new(context, actor, keys, fake);
        var api = Api(db);
        var config = new ZaloController.Settings(true, "demo1", new("customer", "code", "date", "total", "items"),
            "123", true, "fake-key", "one-time", null);
        var ct = CancellationToken.None;
        Assert.IsType<BadRequestObjectResult>(await api.Save(config with { Fields = new("a", "a", "", "") }, ct));
        var saved = Assert.IsType<OkObjectResult>(await api.Save(config, ct));
        Assert.DoesNotContain("fake-key", JsonSerializer.Serialize(saved.Value));
        Assert.DoesNotContain("one-time", (await db.ZaloConnections.SingleAsync()).SettingsCiphertext);

        var order = new SalesInvoice
        {
            CompanyId = company, Number = Guid.NewGuid().ToString("N"), Status = InvoiceStatus.Confirmed,
            SalesOrderStatus = SalesOrderStatus.Delivered, CustomerPhone = "090 123 4567", CustomerName = "Test",
            InvoiceDateUtc = DateTimeOffset.Parse("2026-12-12T18:00:00Z"), TotalAmount = 990000m, Notes = "PRIVATE"
        };
        order.Lines.Add(new SalesInvoiceLine { CompanyId = company, ProductName = "Test item", Notes = "PRIVATE" });
        db.SalesInvoices.Add(order);
        await db.SaveChangesAsync();
        async Task<ZaloController.Preview> Review() => Assert.IsType<ZaloController.Preview>(
            Assert.IsType<OkObjectResult>(await api.Review(order.Id, ct)).Value);
        var preview = await Review();
        Assert.Equal("84901234567", preview.Phone);
        Assert.Equal("13/12/2026", preview.Parameters["date"]);
        Assert.Equal("990000", preview.Parameters["total"]);
        Assert.Equal("Test item", preview.Parameters["items"]);
        var other = new Actor(Guid.NewGuid());
        await using var otherDb = new AppDbContext(options, other);
        Assert.IsType<NotFoundObjectResult>(await new ZaloController(otherDb, other, keys, fake).Review(order.Id, ct));
        Assert.IsType<BadRequestObjectResult>(await api.Send(order.Id, new(preview.Fingerprint, false), ct));
        order.CustomerPhone = "+84901234568";
        await db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await api.Send(order.Id, new(preview.Fingerprint, true), ct));
        Assert.Equal(0, fake.Sent);
        preview = await Review();
        async Task<ZaloController.Status> Send()
        {
            await using var context = new AppDbContext(options, actor);
            var result = await Api(context).Send(order.Id, new(preview.Fingerprint, true), ct);
            return Assert.IsType<ZaloController.Status>(Assert.IsType<OkObjectResult>(result).Value);
        }
        var statuses = await Task.WhenAll(Send(), Send());
        Assert.Contains(statuses, x => x.State == "Accepted" && x.MessageId == "demo");
        Assert.Equal(1, fake.Sent);
        Assert.DoesNotContain("PRIVATE", fake.Body);
        Assert.Contains("84901234568", fake.Body);

        order = new SalesInvoice { CompanyId = company, Number = Guid.NewGuid().ToString("N"),
            Status = InvoiceStatus.Paid, SalesOrderStatus = SalesOrderStatus.Returned, CustomerName = "Test", CustomerPhone = "0901234567" };
        db.SalesInvoices.Add(order);
        await db.SaveChangesAsync();
        // A returned order can still be notified manually, including when archived.
        db.Add(new SalesInvoiceLine { CompanyId = company, SalesInvoiceId = order.Id, ProductName = "Test item" });
        await db.SaveChangesAsync();
        preview = await Review();
        Assert.Equal(SalesOrderStatus.Returned, preview.Document.SalesOrderStatus);
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
        {
            CompanyId = company, EntityId = order.Id.ToString(), EntityType = nameof(SalesInvoice), Action = "Archive"
        });
        await db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await api.Send(order.Id, new(preview.Fingerprint, true), ct));
        Assert.True((await Review()).Document.Archived);
        order.SalesOrderStatus = SalesOrderStatus.Delivered;
        order.CustomerPhone = "0901234567 / 0901234568";
        await db.SaveChangesAsync();
        Assert.IsType<BadRequestObjectResult>(await api.Review(order.Id, ct));
        order.CustomerPhone = "0901234567";
        await db.SaveChangesAsync();
        preview = await Review();
        fake.Reply = """{"error":-124}""";
        Assert.Equal("Rejected", (await Send()).State);
        fake.Reply = "timeout";
        Assert.Equal("Unknown", (await Send()).State);
        Assert.Equal("Unknown", (await Send()).State);
        Assert.Equal(3, fake.Sent);
        Assert.Equal(1, fake.Renewed);

        var previous = order;
        fake.Reply = """{"error":0,"data":{"msg_id":"demo2"}}""";
        order = new SalesInvoice
        {
            CompanyId = company, Number = "SC-" + Guid.NewGuid().ToString("N"), Type = SalesInvoiceType.Repair,
            CustomerName = "Test", CustomerPhone = "0901234567", Status = InvoiceStatus.Confirmed,
            RepairStatus = RepairStatus.Repairing
        };
        order.Repairs.Add(new RepairOrder { CompanyId = company, DeviceModel = "Dell 5620", Notes = "PRIVATE", SerialNumber = "PRIVATE" });
        db.SalesInvoices.Add(order);
        await db.SaveChangesAsync();
        preview = await Review();
        Assert.Equal("Dell 5620", preview.Parameters["items"]);
        Assert.Equal(RepairStatus.Repairing, preview.Document.RepairStatus);
        order.RepairStatus = RepairStatus.Delivered;
        await db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await api.Send(order.Id, new(preview.Fingerprint, true), ct));
        preview = await Review();
        Assert.Equal("Accepted", (await Send()).State);
        Assert.Contains("Dell 5620", fake.Body);
        Assert.DoesNotContain("PRIVATE", fake.Body);
        Assert.Equal(4, fake.Sent);

        order = previous;
        var manual = config with { Automatic = false, AppId = "", Access = "fake-access", Fields = new("", "code", "", "") };
        await using var next = new AppDbContext(options, actor);
        var manualApi = Api(next);
        Assert.IsType<OkObjectResult>(await manualApi.Save(manual, ct));
        Assert.IsType<OkObjectResult>(await manualApi.Save(manual with { Access = "", Enabled = false }, ct));
        Assert.IsType<OkObjectResult>(await manualApi.Save(manual with { Disconnect = true }, ct));
        Assert.False(await next.ZaloConnections.AnyAsync());
        Assert.Equal("Unknown", Assert.IsType<ZaloController.Status>(
            Assert.IsType<OkObjectResult>(await manualApi.Review(order.Id, ct)).Value).State);
    }
}
