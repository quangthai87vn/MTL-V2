using System.Text.Json;
using MTL.Api.Controllers;
using MTL.Api.Printing;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class RepairHandoverPrintTests
{
    private static readonly DateTimeOffset Intake = new(2026, 12, 17, 7, 39, 0, TimeSpan.Zero);

    private static RepairOrderItem Device(string model, decimal cost, RepairStatus status) =>
        new(model, null, null, "Private", "Private", "Private", cost, Intake.AddDays(5), status, "Private")
        {
            Id = Guid.NewGuid(),
            ReceivedAtUtc = Intake,
            CompletedAtUtc = Intake.AddHours(1),
            DeliveredAtUtc = status is RepairStatus.Delivered or RepairStatus.Returned ? Intake.AddDays(1) : null
        };

    private static SalesInvoiceDetails Example()
    {
        var first = Device("Lenovo G40-70", 100000, RepairStatus.AwaitingPickup) with
        {
            Services = [new(Guid.NewGuid(), "KHÁC", "OTHER", 100000, "Sửa lỗi Windows", "Không BH")]
        };
        var second = Device("Asus A540L", 850000, RepairStatus.ReadyForReturn) with
        {
            SerialNumber = "TEST-123", Accessories = "Sạc",
            Services = [new(Guid.NewGuid(), "SSD", "SSD", 850000, null, "12 tháng")]
        };
        return new(Guid.NewGuid(), "SC20261217-001", SalesInvoiceType.Repair, null, "Khách thử", null, null, null,
            Intake, InvoiceStatus.Confirmed, 950000, 0, null, null, 0, null, 0, 950000, 0, 950000,
            false, null, null, null, "Private", new("Cửa hàng thử", null, null, null, null, null, null),
            new(null, "Nhân viên thử", null), [],
            [new(Guid.NewGuid(), null, "DICH-VU-SUA-CHUA", "Private", 1, "Lần", 950000, 0, 950000, "Private")],
            [], first)
        {
            Repairs = [first, second], RepairStatus = RepairStatus.AwaitingPickup,
            ExpectedReturnAtUtc = Intake.AddDays(5), PrintNotes = "Kiểm tra máy khi nhận"
        };
    }

    [Fact]
    public void Ready_bill_and_A4_are_read_only_and_print_each_service_once()
    {
        var repair = Example();
        var original = JsonSerializer.Serialize(repair);
        var bill = PrintForms.Invoice(repair);
        var document = PrintForms.Invoice(repair, "a4");
        Assert.Null(bill.SaleA4);
        Assert.Equal(bill.Lines, document.Lines);
        Assert.Contains(bill.Lines, row => row.Text == "PHIẾU BÀN GIAO");
        Assert.Contains(bill.Lines, row => row.Text == "Sửa xong: 17/12/2026 15:39");
        Assert.DoesNotContain(bill.Lines, row => row.Text.Contains("Dự kiến trả") || row.Text.Contains("Đã trả"));
        var a4 = document.SaleA4!;
        Assert.True(a4.Handover);
        Assert.Equal(2, a4.Version);
        Assert.Equal("CHỜ NHẬN MÁY", a4.Status);
        Assert.Equal("Kiểm tra máy khi nhận", a4.PrintNotes);
        Assert.Equal(2, a4.Items.Length);
        Assert.Equal("Máy 1 · Lenovo G40-70", a4.Items[0].Name);
        Assert.Contains("Sửa lỗi Windows", a4.Items[0].Configuration);
        Assert.Equal("100.000 đ", a4.Items[0].Total);
        Assert.Contains("S/N: TEST-123", a4.Items[1].Configuration);
        Assert.Contains("Phụ kiện: Sạc", a4.Items[1].Configuration);
        Assert.Equal("Bảo hành 12 tháng", a4.Items[1].Warranty);
        Assert.Equal("850.000 đ", a4.Items[1].Total);
        Assert.Equal(new[] { "950.000 đ", "0 đ", "950.000 đ" }, a4.Amounts.Select(x => x.Value).ToArray());
        foreach (var amount in a4.Amounts)
            Assert.Single(bill.Lines, row => row.Text == amount.Label && row.Amount == amount.Value);
        Assert.DoesNotContain("Private", JsonSerializer.Serialize(document));
        Assert.DoesNotContain("22/12/2026", JsonSerializer.Serialize(document));
        Assert.Equal(original, JsonSerializer.Serialize(repair));
    }

    [Theory]
    [InlineData(RepairStatus.Received)]
    [InlineData(RepairStatus.Repairing)]
    [InlineData(RepairStatus.RepairCompleted)]
    [InlineData(RepairStatus.Cancelled)]
    [InlineData(RepairStatus.Stopped)]
    public void One_ready_device_must_not_convert_an_entire_mixed_ticket(RepairStatus status)
    {
        var invoice = Example();
        var mixed = invoice with { Repairs = [invoice.Repairs[0], Device("Máy 2", 850000, status)] };
        var doc = PrintForms.Invoice(mixed, "a4");
        Assert.Null(doc.SaleA4);
        Assert.DoesNotContain(doc.Lines, row => row.Text == "PHIẾU BÀN GIAO");
        Assert.Contains(doc.Lines, row => row.Text == "Dự kiến trả: 22/12/2026 14:39");
    }

    [Fact]
    public void Cancelled_and_stopped_returns_keep_their_own_titles()
    {
        var invoice = Example();
        var stopped = Device("Máy 1", 950000, RepairStatus.Returned) with {
            StatusHistory = [new(null, RepairStatus.Stopped, Intake, null, "Private")]
        };
        var returned = invoice with { Repairs = [stopped], RepairStatus = RepairStatus.Returned, DeliveredAtUtc = Intake.AddDays(1) };
        var doc = PrintForms.Invoice(returned, "a4");
        Assert.Null(doc.SaleA4);
        Assert.Contains(doc.Lines, row => row.Text == "PHIẾU TRẢ MÁY · NGỪNG SỬA");
        var cancelled = invoice with { RepairStatus = RepairStatus.Cancelled };
        Assert.Contains(PrintForms.Invoice(cancelled).Lines, row => row.Text == "PHIẾU ĐÃ HỦY");
    }

    [Fact]
    public void Handover_keeps_actual_dates_and_net_amounts_on_reprint()
    {
        var invoice = Example();
        var first = Device("Máy 1", 100000, RepairStatus.Delivered);
        var second = Device("Máy 2", 850000, RepairStatus.AwaitingPickup);
        var partial = invoice with { Repairs = [first, second], PaidAmount = 200000, OutstandingAmount = 750000, RefundedAmount = 50000 };
        var model = SalePrintModel.CreateHandover(partial, false);
        Assert.Equal("ĐÃ TRẢ MỘT PHẦN", model.Status);
        Assert.Contains("Đã trả: 18/12/2026 14:39", model.Items[0].Configuration);
        Assert.DoesNotContain("Đã trả", model.Items[1].Configuration);
        Assert.Contains(model.Amounts, a => a.Label == "Thực thu" && a.Value == "200.000 đ");
        Assert.Equal("750.000 đ", model.Amounts.Last().Value);
        var delivered = partial with { Repairs = [first, Device("Máy 2", 850000, RepairStatus.Returned)] };
        Assert.Equal("ĐÃ TRẢ MÁY", PrintForms.Invoice(delivered, "a4").SaleA4!.Status);
    }

    [Theory]
    [InlineData("sale", "HD20261217-002")]
    [InlineData("intake", "SC20261217-001")]
    [InlineData("handover", "SC20261217-001")]
    [InlineData("long", "SC20261217-12345")]
    public void Bill_reference_is_printed_on_an_intact_page_for_both_paths(string kind, string number)
    {
        var data = Example() with { Number = number };
        if (kind == "sale")
            data = data with { Type = SalesInvoiceType.Sale, Repair = null, RepairStatus = null, Repairs = [],
                CustomerName = "Khách lẻ", ExpectedReturnAtUtc = null, PrintNotes = null, Status = InvoiceStatus.Paid,
                PaymentStatus = DocumentPaymentStatus.Paid,
                PaidAmount = data.TotalAmount, OutstandingAmount = 0, SalesOrderStatus = SalesOrderStatus.Delivered,
                Lines = [data.Lines[0] with { ProductName = "Laptop thử nghiệm", Sku = "SP001", UnitName = "Máy" }] };
        else if (kind is "intake" or "handover")
        {
            bool intake = kind == "intake";
            var device = Device("HP 450 G5", 600000, intake ? RepairStatus.Received : RepairStatus.Delivered) with {
                CustomerRequest = "Thay bàn phím", DeviceCondition = "Trầy nhẹ", Accessories = "Sạc",
                SerialNumber = "TEST-123", CompletedAtUtc = intake ? null : Intake.AddHours(1),
                Services = [new(Guid.NewGuid(), "Bàn phím", "KB", 600000, null, "3 tháng")]
            };
            data = data with { Repair = device, Repairs = [device], RepairStatus = device.Status,
                CustomerName = intake ? "Chờ bổ sung SĐT" : "Khách kiểm thử", CustomerPhone = intake ? null : "0900001029",
                Status = intake ? data.Status : InvoiceStatus.Paid, DeliveredAtUtc = device.DeliveredAtUtc,
                TotalAmount = 600000, Subtotal = 600000, PaidAmount = intake ? 150000 : 600000,
                OutstandingAmount = intake ? 450000 : 0 };
        }
        var doc = PrintForms.Invoice(data);
        if (kind == "sale") Assert.Contains(doc.Lines, row => row.Text == "ĐÃ THANH TOÁN");
        int height = kind == "long" ? BillRenderer.MinHeight : BillRenderer.DefaultHeight;
        doc = doc with { Bill = doc.Bill! with { PageHeight = height } };
        var browser = BillRenderer.Render(doc);
        var store = new PrintWork(Guid.NewGuid(), "bill", "POS80", doc).ForDevice(false, height).BillPng!;
        Assert.Equal(browser, store);
        Assert.Equal(number, doc.Reference);
        if (kind == "long") Assert.True(browser.Length > 1);
        using var image = SkiaSharp.SKBitmap.Decode(browser[^1]);
        Assert.InRange(image.Height, 180, height);
        var folder = Environment.GetEnvironmentVariable("MTL_BILL_TEST_OUTPUT");
        if (folder != null)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"{kind}-browser-{doc.Reference}.png"), browser[^1]);
            File.WriteAllBytes(Path.Combine(folder, $"{kind}-store-{doc.Reference}.png"), store[^1]);
        }
    }

    [Fact]
    public void Bill_preview_and_station_share_pixels_without_requiring_a_pdf_capable_agent()
    {
        using var logo = new SkiaSharp.SKBitmap(64, 64);
        logo.Erase(SkiaSharp.SKColors.Black);
        using var png = logo.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var invoice = Example();
        var doc = PrintForms.Invoice(invoice with {
            Company = invoice.Company with { LogoDataUrl = "data:image/png;base64," + Convert.ToBase64String(png.ToArray()) }
        });
        doc = doc with { Bill = doc.Bill! with { PageHeight = 1678 } };
        var preview = BillRenderer.Render(doc);
        using var first = SkiaSharp.SKBitmap.Decode(Assert.Single(preview));
        Assert.Equal(575, first.Width);
        Assert.Equal(SkiaSharp.SKColors.Black, first.GetPixel(287, 45));
        var copy = JsonSerializer.Deserialize<PrintDocument>(JsonSerializer.Serialize(doc))!;
        var job = new PrintWork(Guid.NewGuid(), "bill", "POS80", copy);
        var rendered = job.ForDevice(false, 1678);
        Assert.Equal(preview[0], Assert.Single(rendered.BillPng!));
        Assert.Null(rendered.PdfA4);
        Assert.Empty(rendered.Document.Lines);
        Assert.Throws<InvalidDataException>(() => job.ForDevice(true, 0));
        var old = job with { Document = copy with { Bill = null } };
        Assert.Same(old, old.ForDevice(true));
        var many = doc with { Lines = Enumerable.Repeat(doc.Lines, 3).SelectMany(x => x).ToArray() };
        var pages = BillRenderer.Render(many);
        Assert.True(pages.Length > 1);
        foreach (var page in pages)
        {
            using var image = SkiaSharp.SKBitmap.Decode(page);
            Assert.InRange(image.Height, 1, 1678);
        }
        Assert.Throws<InvalidDataException>(() => BillRenderer.Render(doc with { Bill = doc.Bill with { PageHeight = 0 } }));
    }

    [Fact]
    public void Handover_snapshot_survives_queue_and_falls_back_safely_on_legacy_agents()
    {
        var doc = PrintForms.Invoice(Example(), "a4");
        var copy = JsonSerializer.Deserialize<PrintDocument>(JsonSerializer.Serialize(doc))!;
        var job = new PrintWork(Guid.NewGuid(), "a4", "TEST", copy);
        var modern = job.ForDevice(true);
        Assert.True(modern.PdfA4.AsSpan().StartsWith("%PDF-"u8));
        var legacy = job.ForDevice(false);
        Assert.Null(legacy.PdfA4);
        Assert.Null(legacy.Document.SaleA4);
        Assert.Equal(doc.Lines, legacy.Document.Lines);
        Assert.Contains(legacy.Document.Lines, row => row.Text == "PHIẾU BÀN GIAO");
    }
}
