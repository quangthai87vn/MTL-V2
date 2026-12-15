using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MTL.Api.Controllers;
using MTL.Api.Printing;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using System.Text.Json;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using System.Security.Claims;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public class PrintSpoolTests
{
    private readonly Guid company = Guid.NewGuid();
    private readonly Guid actor = Guid.NewGuid();
    private static readonly PrintDocument Doc = new("HD-TEST", [new("Private customer fixture")], []);

    private sealed record Staff(Guid? CompanyId, Guid? UserId) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public string? Email => null;
    }

    [Fact]
    public async Task Trade_in_cannot_use_sales_print_permission_or_a_mixed_order()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var staff = new Staff(company, actor);
            using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options, staff);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var identity = new ClaimsIdentity("test");
            foreach (var permission in new[] { Permissions.SalesRead, Permissions.SalesManage, Permissions.SettingsManage, Permissions.TradeInsRead })
                identity.AddClaim(new Claim("permission", permission));
            var controller = new PrintController(config, new EphemeralDataProtectionProvider(), staff, db) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
            };
            var label = new PrintController.Order(Guid.NewGuid(), "label", Guid.NewGuid(), null);
            Assert.IsType<BadRequestResult>(await controller.Submit(label with { Products = [Guid.NewGuid()] }, default));
            Assert.IsType<BadRequestResult>(await controller.Submit(label with { Test = true }, default));
            Assert.IsType<BadRequestResult>(await controller.Submit(label with { Copies = 101 }, default));
            var order = new PrintController.Order(Guid.NewGuid(), "bill", null, null, TradeInId: Guid.NewGuid());
            Assert.IsType<ForbidResult>(await controller.Submit(order, default));
            identity.AddClaim(new Claim("permission", Permissions.TradeInsManage));
            Assert.IsType<BadRequestResult>(await controller.Submit(order with { InvoiceId = Guid.NewGuid() }, default));
            Assert.IsType<BadRequestResult>(await controller.Submit(order with { Kind = "label" }, default));
            Assert.IsType<BadRequestResult>(await controller.Submit(order with { Test = true }, default));
        }
        finally { dir.Delete(true); }
    }

    [PostgresFact]
    public async Task Printed_repair_label_opens_the_saved_invoice_only_with_sales_access()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString()).Options;
        await using var setup = new AppDbContext(options, new Staff(null, null));
        var tenant = await setup.Companies.Select(x => x.Id).FirstAsync();
        var staff = new Staff(tenant, actor);
        await using var db = new AppDbContext(options, staff);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var invoice = new SalesInvoice {
            CompanyId = tenant, Type = SalesInvoiceType.Repair, Number = "SC20261214-002",
            CustomerName = "Khách thử", CustomerPhone = "0900123456"
        };
        var sale = new SalesInvoice { CompanyId = tenant, Number = "HD20261214-001", CustomerName = "Khách thử" };
        db.SalesInvoices.AddRange(invoice, sale);
        db.Products.Add(new Product { CompanyId = tenant, Sku = "WOO-7201", Name = "Máy thử" });
        await db.SaveChangesAsync();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var provider = new EphemeralDataProtectionProvider();
            var queue = new PrintSpool(config, provider);
            queue.Use(tenant, (s, now) => {
                s.Seen = now;
                s.Printers = ["TEST"];
                s.Routes = new(Label: "TEST");
                return true;
            });
            var identity = new ClaimsIdentity("test");
            var controller = new PrintController(config, provider, staff, db) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
            };
            async Task<JsonElement> Lookup(string code) =>
                JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await controller.Lookup(code, default)).Value);
            var order = new PrintController.Order(Guid.NewGuid(), "label", invoice.Id, null);
            Assert.IsType<ForbidResult>(await controller.Lookup(invoice.Number, default));
            identity.AddClaim(new Claim("permission", Permissions.ProductsRead));
            identity.AddClaim(new Claim("permission", Permissions.ProductsManage));
            Assert.True((await Lookup("WOO-7201")).GetProperty("product").GetBoolean());
            Assert.Equal(JsonValueKind.Null, (await Lookup(invoice.Number)).GetProperty("invoiceId").ValueKind);
            Assert.IsType<ForbidResult>(await controller.Submit(order, default));
            identity.AddClaim(new Claim("permission", Permissions.SalesRead));
            Assert.Equal(sale.Id, (await Lookup(sale.Number)).GetProperty("invoiceId").GetGuid());
            Assert.IsType<ForbidResult>(await controller.Submit(order, default));
            identity.AddClaim(new Claim("permission", Permissions.SalesManage));
            Assert.IsType<NotFoundResult>(await controller.Submit(order with { InvoiceId = sale.Id }, default));
            Assert.IsType<OkObjectResult>(await controller.Submit(order, default));
            var work = Assert.IsType<PrintWork>(queue.Use(tenant, (s, now) => s.Claim(now)));
            var label = Assert.Single(work.Document.Labels);
            Assert.Equal(invoice.Id, (await Lookup(label.Sku)).GetProperty("invoiceId").GetGuid());

            sale.Number = label.Sku;
            await db.SaveChangesAsync();
            var duplicate = await Lookup(label.Sku);
            Assert.True(duplicate.GetProperty("ambiguous").GetBoolean());
            Assert.Equal(JsonValueKind.Null, duplicate.GetProperty("invoiceId").ValueKind);
            Assert.IsType<ConflictObjectResult>(await controller.Submit(order with { Id = Guid.NewGuid() }, default));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Repair_label_fits_existing_agent_and_only_encodes_the_reference()
    {
        var id = Guid.Parse("f2b4d8e1-2606-4d8f-9a0c-b6ce5f04a117");
        var doc = PrintForms.RepairLabel(id, "SC20261214-002", "Anh Thành", "0900123456", 2);
        var label = Assert.Single(doc.Labels);
        Assert.Equal("R:CE5F04A117", label.Sku);
        Assert.Equal("SC20261214-002 · Anh Thành", label.Name);
        Assert.Equal("0900123456", label.Price);
        Assert.Equal(2, doc.Copies);
        Assert.DoesNotContain("0900123456", doc.Reference);
    }

    [Theory]
    [InlineData(TradeInReceiptStatus.Completed, "ĐÃ HOÀN TẤT")]
    [InlineData(TradeInReceiptStatus.Cancelled, "ĐÃ HỦY")]
    [InlineData(TradeInReceiptStatus.InProgress, "ĐANG XỬ LÝ")]
    public void Trade_in_prints_the_saved_value_and_local_date_without_claiming_payment(TradeInReceiptStatus status, string expected)
    {
        var doc = PrintForms.TradeIn("Cửa hàng", "TH-001", new DateTimeOffset(2026,12,14,17,0,0,TimeSpan.Zero),
            status, "Khách", [new("Laptop", 2, "Cái", 1000000, 2000000), new("Sạc", 1, "Cái", 50000, 50000)], 2050000);
        Assert.Equal("TH-001", doc.Reference);
        Assert.Contains(doc.Lines, x => x.Text == expected);
        Assert.Contains(doc.Lines, x => x.Text == "Ngày thu: 15/12/2026");
        Assert.Contains(doc.Lines, x => x.Text == "2 Cái × 1.000.000 đ" && x.Amount == "2.000.000 đ");
        Assert.Contains(doc.Lines, x => x.Text == "Tổng giá trị" && x.Amount == "2.050.000 đ");
        Assert.Contains(doc.Lines, x => x.Text.Contains("không xác nhận thanh toán"));
        Assert.Empty(doc.Labels);
    }

    [Fact]
    public async Task Device_is_scoped_and_claim_is_durable_even_on_lost_response()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var provider = new EphemeralDataProtectionProvider();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var queue = new PrintSpool(config, provider);
            const string key = "test-credential";
            queue.Use(company, (_,_) => true, newKey:key);
            Assert.Throws<UnauthorizedAccessException>(() => queue.Use(company, (_,_) => true, agent:"wrong"));
            Assert.Throws<UnauthorizedAccessException>(() => queue.Use(Guid.NewGuid(), (_,_) => true, agent:key));
            queue.Use(company, (s,now) => {
                s.Seen = now;
                s.Printers = ["TEST"];
                s.Routes = new("TEST");
                return s.Queue(Guid.NewGuid(), actor, "staff", "a4", Doc, now).Id;
            });
            var bytes = File.ReadAllBytes(Directory.GetFiles(dir.FullName, "*.bin", SearchOption.AllDirectories).Single());
            Assert.DoesNotContain("Private customer fixture", System.Text.Encoding.UTF8.GetString(bytes));
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => new PrintSpool(config,provider).Use(company,(s,t)=>s.Claim(t),agent:key))));
            Assert.Equal("Private customer fixture", Assert.Single(results.OfType<PrintWork>()).Document.Lines[0].Text);
            queue.Use(company, (s, now) => {
                var job = Assert.Single(s.Jobs);
                Assert.Null(job.Document);
                s.Expire(now.AddMinutes(4));
                Assert.Equal("unknown",job.Status);
                Assert.Null(s.Claim(now.AddMinutes(4)));
                return true;
            });
            queue.Use(company, (_,_)=>true, newKey:"replacement");
            Assert.Throws<UnauthorizedAccessException>(()=>queue.Use(company, (_,_)=>true, agent:key));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Offline_unmapped_expired_and_duplicate_orders_are_not_dispatched()
    {
        var s = new PrintState();
        var now = DateTimeOffset.UtcNow;
        Guid id = Guid.NewGuid();
        PrintJob Submit(Guid key) => s.Queue(key, actor, "staff", "bill", Doc, now);
        Assert.Throws<PrintConflict>(()=>Submit(id));
        s.Seen = now;
        Assert.Throws<PrintConflict>(()=>Submit(id));
        s.Printers = ["POS80"];
        s.Routes = new(Bill:"POS80");
        Assert.Equal("POS80", Submit(id).Printer);
        Assert.Same(Submit(id), Submit(id));
        Assert.Throws<PrintConflict>(()=>Submit(Guid.NewGuid()));
        Assert.Throws<PrintConflict>(()=>s.Queue(id, actor,"staff","bill",Doc with { Reference="changed" }, now));
        s.Expire(now.AddMinutes(3));
        Assert.Null(s.Claim(now.AddMinutes(3)));
        Assert.Equal("expired",Assert.Single(s.Jobs).Status);
    }
}
