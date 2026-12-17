using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using MTL.Api.Controllers;
using MTL.Api.Printing;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class SalePrintTests
{
    private static SalesInvoiceDetails Example() => new SalesInvoiceDetails(
        Guid.NewGuid(), "HD20261216-002", SalesInvoiceType.Sale, null, "Nguyễn Minh Thái", "0900 000 123", null, null,
        new DateTimeOffset(2026, 12, 16, 7, 25, 0, TimeSpan.Zero), InvoiceStatus.Paid, 2990000, 200000,
        null, null, 0, null, 0, 2790000, 2790000, 0, false, null, null, null, "Private",
        new("MỸ THO LAPTOP", null, "46/7 Lê Thị Hồng Gấm, P. Thới Sơn, Đồng Tháp",
            "Kinh doanh  0907 077 226     ·     Kỹ thuật  0918 738 281", null, "https://mytholaptop.vn/", null),
        new(null, "Trần Hoàng Phúc", null),
        [new(Guid.NewGuid(), SalesDiscountSource.Manual, null, null, "Đổi bộ quà tặng lấy ưu đãi", null, 200000, "Private")],
        [new(Guid.NewGuid(), null, "PC", "Dell OptiPlex 3020 | Core i5-4570 | RAM 8 GB | SSD 128 GB",
            1, "Cái", 2990000, 0, 2990000, "Private") { WarrantyPeriod = "3 tháng" }], [], null)
        { PaymentStatus = DocumentPaymentStatus.Paid, SalesOrderStatus = SalesOrderStatus.Delivered };

    [Fact]
    public void Only_sale_A4_has_structured_content_and_legacy_lines_are_preserved()
    {
        var sale = Example();
        var print = PrintForms.Invoice(sale, "a4");
        var bill = PrintForms.Invoice(sale, "bill");
        Assert.Equal(bill.Lines, print.Lines);
        Assert.Null(bill.SaleA4);
        Assert.DoesNotContain("SaleA4", JsonSerializer.Serialize(bill));
        Assert.Null(PrintForms.Invoice(sale with { Type = SalesInvoiceType.Repair }, "a4").SaleA4);
        var a4 = print.SaleA4!;
        Assert.Equal(SalePrintModel.Create(sale, false).Number, a4.Number);
        Assert.Equal("16/12/2026   ·   14:25", a4.Date);
        Assert.True(a4.Paid);
        Assert.Equal(189, a4.Bars!.Sum(x => x - '0'));
        Assert.Equal("2.790.000 đ", a4.Amounts.Single(x => x.Style == "total").Value);
        Assert.Equal("0 đ", a4.Amounts.Last().Value);
        Assert.Equal("Hai triệu bảy trăm chín mươi nghìn đồng.", a4.Words);
        Assert.DoesNotContain("Private", JsonSerializer.Serialize(a4));
        Assert.Equal("Bảo hành 3 tháng", a4.Items.Single().Warranty);
        Assert.Contains("SSD", a4.Items.Single().Configuration);
        var longNumber = sale with { Number = "Mã không vừa khung mã vạch 1234567890" };
        var fallback = SalePrintModel.Create(longNumber, false);
        Assert.Null(fallback.Bars);
        Assert.Equal(longNumber.Number, fallback.Number);
    }

    [Fact]
    public void Payment_uses_invoice_position_not_delivery_or_promotions()
    {
        var sale = Example();
        var partial = sale with { PaymentStatus = DocumentPaymentStatus.PartiallyPaid, PaidAmount = 1000000,
            OutstandingAmount = 1790000, SalesOrderStatus = SalesOrderStatus.AwaitingDelivery };
        var a4 = SalePrintModel.Create(partial, false);
        Assert.Equal("ĐÃ ĐẶT CỌC", a4.Status);
        Assert.Equal("1.790.000 đ", a4.Amounts.Last().Value);
        Assert.False(a4.Paid);
        Assert.Equal("THU MỘT PHẦN", SalePrintModel.Create(partial with { SalesOrderStatus = SalesOrderStatus.Delivered }, false).Status);
        Assert.Equal("ĐÃ HỦY", SalePrintModel.Create(sale with { Status = InvoiceStatus.Cancelled }, false).Status);
        var refund = SalePrintModel.Create(sale with { RefundedAmount = 2790000, PaymentStatus = DocumentPaymentStatus.Refunded }, false);
        Assert.False(refund.Paid);
        Assert.Contains(refund.Amounts, x => x.Label == "Đã hoàn" && x.Value == "2.790.000 đ");
        var gift = sale.Discounts[0] with { Name = "Bộ quà tặng", Amount = 0 };
        var offers = SalePrintModel.Create(sale with { Discounts = [gift, sale.Discounts[0]] }, false);
        Assert.Equal(2, offers.Offers.Length);
        Assert.Contains("0 đ", offers.Offers[0]);
        Assert.Empty(SalePrintModel.Create(sale with { Discounts = [], DiscountAmount = 0 }, false).Offers);
    }

    [Fact]
    public void Only_paired_agent_can_claim_pdf_and_acknowledge_once()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var company = Guid.NewGuid();
            var key = $"{company:N}.{Guid.NewGuid():N}{Guid.NewGuid():N}";
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var provider = new EphemeralDataProtectionProvider();
            var spool = new PrintSpool(config, provider);
            var id = Guid.NewGuid();
            spool.Use(company, (state, now) => {
                state.Seen = now;
                state.Printers = ["HP"];
                state.Routes = new(A4: "HP");
                return state.Queue(id, Guid.NewGuid(), "test", "a4", PrintForms.Invoice(Example(), "a4"), now);
            }, newKey: key);
            var context = new DefaultHttpContext();
            var controller = new PrintController(config, provider, null!, null!) {
                ControllerContext = new ControllerContext { HttpContext = context }
            };
            var poll = new PrintController.Poll("station", ["HP"], AcceptsPdfA4: true);
            context.Request.Headers.Authorization = $"Bearer {company:N}.{new string('0', 64)}";
            Assert.IsType<UnauthorizedResult>(controller.PollAgent(poll));
            context.Request.Headers.Authorization = $"Bearer {key}";
            var work = Assert.IsType<PrintWork>(Assert.IsType<OkObjectResult>(controller.PollAgent(poll)).Value);
            Assert.Equal(id, work.Id);
            Assert.True(work.PdfA4.AsSpan().StartsWith("%PDF-"u8));
            Assert.IsType<NoContentResult>(controller.PollAgent(poll));
            Assert.IsType<NoContentResult>(controller.PollAgent(poll with { Done = id }));
            Assert.IsType<NoContentResult>(controller.PollAgent(poll with { Done = id, Error = "stale" }));
            Assert.Equal("spooled", spool.Use(company, (s, _) => Assert.Single(s.Jobs).Status));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Server_pdf_is_negotiated_only_for_claimed_sale_A4_and_never_stored_in_history()
    {
        var sale = Example();
        var doc = PrintForms.Invoice(sale, "a4");
        var now = DateTimeOffset.UtcNow;
        var state = new PrintState { Seen = now, Printers = ["HP"], Routes = new(A4: "HP") };
        var id = Guid.NewGuid();
        var job = state.Queue(id, id, "test", "a4", doc, now);
        var work = Assert.IsType<PrintWork>(state.Claim(now));
        Assert.Null(state.Claim(now));
        Assert.Same(work, work.ForDevice(false));
        Assert.Null(work.PdfA4);
        Assert.Null(job.Document);
        var pdf = work.ForDevice(true);
        Assert.Equal(work.Id, pdf.Id);
        Assert.Equal(work.Printer, pdf.Printer);
        Assert.Empty(pdf.Document.Lines);
        Assert.Null(pdf.Document.SaleA4);
        Assert.True(pdf.PdfA4.AsSpan().StartsWith("%PDF-"u8));
        Assert.DoesNotContain("PdfA4", JsonSerializer.Serialize(state));
        Assert.Throws<InvalidDataException>(() =>
            (work with { Document = doc with { Reference = "wrong" } }).ForDevice(true));
        foreach (var other in new[] {
            work with { Kind = "bill", Document = PrintForms.Invoice(sale, "bill") },
            work with { Kind = "label", Document = PrintForms.RepairLabel(id, "SC", "Test", null, 1) },
            work with { Document = PrintForms.Invoice(sale with { Type = SalesInvoiceType.Repair }, "a4") },
            work with { Document = new PrintDocument("TH", [new("Thu hàng")], []) }
        }) Assert.Same(other, other.ForDevice(true));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(10, 1)]
    [InlineData(21, 2)]
    public void Server_paginates_sale_A4_before_sending_it_to_Windows(int count, int expectedPages)
    {
        var doc = PrintForms.Invoice(Example(), "a4");
        var sale = doc.SaleA4!;
        var items = Enumerable.Range(1, count).Select(n => sale.Items[0] with {
            Name = $"Linh kiện {n}", Configuration = "Cấu hình máy tính", Warranty = "36 tháng"
        }).ToArray();
        var work = new PrintWork(Guid.NewGuid(), "a4", "HP", doc with { SaleA4 = sale with { Items = items } });
        var pdf = work.ForDevice(true).PdfA4!;
        // Skia emits an uncompressed page dictionary for each sheet, plus a separate /Pages tree.
        var content = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.Equal(expectedPages, System.Text.RegularExpressions.Regex.Count(content, @"/Type /Page\b"));
    }

    [Fact]
    public void Oversized_logo_is_removed_before_fingerprinting_without_removing_items()
    {
        var sale = Example();
        var broken = PrintForms.Invoice(sale with { Company = sale.Company with { LogoDataUrl = "data:image/png;base64,%%%" } }, "a4");
        Assert.Null(broken.SaleA4!.LogoPng);
        var large = broken with { SaleA4 = broken.SaleA4 with { LogoPng = new string('x', 128000) } };
        var now = DateTimeOffset.UtcNow;
        var state = new PrintState { Seen = now, Printers = ["test"], Routes = new(A4: "test") };
        var id = Guid.NewGuid();
        var job = state.Queue(id, id, "test", "a4", large, now);
        Assert.Equal(broken, job.Document);
        Assert.Same(job, state.Queue(id, id, "test", "a4", broken, now));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(job.Document).Length <= 128000);
        Assert.Throws<PrintConflict>(() => state.Queue(Guid.NewGuid(), id, "test", "a4",
            broken with { Lines = [new PrintLine(new string('x', 128001))] }, now));
    }
}
