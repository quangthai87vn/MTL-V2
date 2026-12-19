using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MTL.Api.Controllers;
using MTL.Api.Printing;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    [PostgresFact]
    public async Task Preview_rechecks_current_data_rights_and_station_before_one_durable_job()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var staff = new TestCurrentUser(seed.CompanyId, seed.ActorUserId);
        var gateway = CreateCoreGateway(db, seed, CreateServices(db, seed).Payment);
        using var services = new ServiceCollection().AddSingleton(db).AddSingleton<ICurrentUser>(staff)
            .AddSingleton<ILegacyFinancialWriteGuard>(new TestLegacyFinancialWriteGuard())
            .AddSingleton<IFinancialDocumentPaymentGateway>(gateway).BuildServiceProvider();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var provider = new EphemeralDataProtectionProvider();
            var spool = new PrintSpool(config, provider);
            var principal = PermissionPrincipal(Permissions.SalesRead, Permissions.SalesManage,
                Permissions.ProductsRead, Permissions.ProductsManage);
            var context = new DefaultHttpContext { RequestServices = services, User = principal };
            var controller = new PrintController(config, provider, staff, db)
            {
                ControllerContext = new ControllerContext { HttpContext = context }
            };
            void Station(string a4, bool online = true) => spool.Use(seed.CompanyId, (s, now) => {
                s.Routes = new(a4, "POS", "XP");
                s.Printers = [a4, "POS", "XP"];
                s.Seen = online ? now : null;
                return true;
            });
            async Task<PrintController.Order> Preview(PrintController.Order order)
            {
                var response = Assert.IsType<OkObjectResult>(await controller.Preview(order, default));
                var proof = JsonSerializer.SerializeToElement(response.Value);
                var key = proof.GetProperty("previewKey").GetString();
                Assert.False(string.IsNullOrWhiteSpace(key));
                return order with { PreviewKey = key };
            }
            int Jobs() => spool.Use(seed.CompanyId, (s, _) => s.Jobs.Count);

            Station("HP");
            var sale = new PrintController.Order(Guid.NewGuid(), "a4", seed.InvoiceId, null);
            var pdf = Assert.IsType<FileContentResult>(await controller.SalePdf(seed.InvoiceId, default));
            Assert.True(pdf.FileContents.AsSpan().StartsWith("%PDF-"u8));
            var before = await Preview(sale);
            var bill = await Preview(sale with { Id = Guid.NewGuid(), Kind = "bill" });
            Assert.Equal(0, Jobs());
            await gateway.PostSalesAsync(new FinancialSalesPaymentRequest(seed.InvoiceId, seed.CustomerId,
                "Financial Test Customer", "HD-TEST", FinancialBusinessSource.Sale, FinancialPaymentPurpose.ImmediatePayment,
                [new FinancialDocumentPaymentDraft(FinancialPaymentMethod.BankTransfer, seed.BankAccountId, 100_000m, EffectiveAtUtc)],
                "preview-test", "preview-test"));
            Assert.IsType<ConflictObjectResult>(await controller.Submit(before, default));
            Assert.IsType<ConflictObjectResult>(await controller.Submit(bill, default));
            var product = new Product { CompanyId = seed.CompanyId, Name = "Tem thử", Sku = $"MTL-AUTO-{Guid.NewGuid():N}", SalePrice = 500000 };
            db.Products.Add(product);
            await db.SaveChangesAsync();
            var labelOrder = new PrintController.Order(Guid.NewGuid(), "label", null, [product.Id], 2);
            Assert.IsType<BadRequestObjectResult>(await controller.Preview(labelOrder, default));
            product.Sku = "WOO-12345";
            await db.SaveChangesAsync();
            var label = await Preview(labelOrder);
            product.SalePrice += 10000;
            await db.SaveChangesAsync();
            Assert.IsType<ConflictObjectResult>(await controller.Submit(label, default));

            var confirmed = await Preview(sale);
            Assert.IsType<ConflictObjectResult>(await controller.Submit(confirmed with { Id = Guid.NewGuid() }, default));
            Station("HP2");
            Assert.IsType<ConflictObjectResult>(await controller.Submit(confirmed, default));
            Station("HP", false);
            Assert.IsType<ConflictObjectResult>(await controller.Submit(confirmed, default));
            Assert.IsType<ConflictObjectResult>(await controller.Preview(sale, default));
            Station("HP");
            context.User = PermissionPrincipal(Permissions.SalesRead);
            Assert.IsType<ForbidResult>(await controller.Submit(confirmed, default));
            Assert.IsType<ForbidResult>(await controller.Preview(sale, default));
            Assert.Equal(0, Jobs());
            context.User = principal;
            Assert.IsType<OkObjectResult>(await controller.Submit(confirmed, default));
            Assert.IsType<OkObjectResult>(await controller.Submit(confirmed, default));
            Assert.Equal(1, Jobs());
            var work = spool.Use(seed.CompanyId, (s, now) => s.Claim(now))!;
            Assert.Equal("HP", work.Printer);
            Assert.True(work.ForDevice(true).PdfA4.AsSpan().StartsWith("%PDF-"u8));
            // Legacy clients omit the key. The unconfirmed bill above was never queued.
            Assert.IsType<OkObjectResult>(await controller.Submit(bill with { PreviewKey = null }, default));
            Assert.Equal(2, Jobs());
            var thermal = spool.Use(seed.CompanyId, (s, now) => s.Claim(now))!;
            Assert.Null(thermal.ForDevice(true).PdfA4);
            Assert.Contains(thermal.Document.Lines, row => row.Text == "Đã thu" && row.Amount == "100.000 đ");
            Assert.Equal(100_000m, (await gateway.GetSalesAsync(seed.InvoiceId)).SettledAmount);
        }
        finally { dir.Delete(true); }
    }
}
