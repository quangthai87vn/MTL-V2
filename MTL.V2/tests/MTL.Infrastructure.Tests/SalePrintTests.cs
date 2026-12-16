using System.Text.Json;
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
