using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MTL.PrintAgent;
using MTL.Printing;
using SkiaSharp;

namespace MTL.PrintService;

// Offline test of the executable, including native Skia, pagination and the poll/ack protocol.
internal static class SelfTest
{
    internal static Document Render(string? folder = null)
    {
        if (folder != null) Directory.CreateDirectory(folder);
        var doc = new Document("MTL-123", [
            new("MỸ THO LAPTOP", "title"), new("HÓA ĐƠN BÁN HÀNG", "title"),
            new("Khách hàng: Nguyễn Minh An", "body"), new("1 × Máy tính HP 240 G8", "bold"),
            new("Tổng cộng", "heading", "5.490.000 đ")],
            [new("HP 240 G8 | Core i3 1005G1 | Ram 8GB | SSD 256GB | 14 inch FHD", "WOO-7201", "5.490.000 đ")]);
        foreach (var (kind, w, h) in new[] { ("label", 400, 240), ("bill", 575, 540), ("a4", 2300, 3300) })
        {
            using var pages = Raster.Pages(doc, kind, w, h).GetEnumerator();
            if (!pages.MoveNext()) throw new InvalidDataException();
            if (folder != null)
            {
                using var png = pages.Current.Encode(SKEncodedImageFormat.Png, 100);
                using var output = File.Create(Path.Combine(folder, kind + ".png"));
                png.SaveTo(output);
            }
            if (pages.MoveNext()) throw new InvalidDataException();
        }
        var many = doc with { Lines = Enumerable.Repeat(doc.Lines, 12).SelectMany(x => x).ToArray() };
        if (Raster.Pages(many, "bill", 575, 540).Count() < 2 ||
            Raster.Pages(doc with { Copies = 3 }, "label", 400, 240).Count() != 3) throw new InvalidDataException();

        return doc;
    }

    private static void SalePages(string folder, Document legacy)
    {
        const string number = "HD20261216-002";
        var item = new SaleItem("Máy tính văn phòng", "CPU • RAM 8 GB • SSD 128 GB",
            "Bảo hành 3 tháng", "Cái", "1", "2.990.000 đ", "2.990.000 đ");
        var data = new SaleA4(1, number, Barcode.InvoicePattern(number), "16/12/2026   ·   14:25",
            "ĐÃ ĐẶT CỌC", false, "Cửa hàng thử", null, null, null, null,
            "Nguyễn Thị Bích Phượng", null, null, "Người lập thử", null, [item],
            ["Ưu đãi · 200.000 đ"], "Hai triệu bảy trăm chín mươi nghìn đồng.",
            [new("Tiền hàng", "2.990.000 đ"), new("Giảm giá", "−200.000 đ"), new("TỔNG CỘNG", "2.790.000 đ", "total"),
             new("Đã thu", "1.000.000 đ"), new("Còn phải thu", "1.790.000 đ", "due")]);
        var doc = legacy with { Reference = number, SaleA4 = data };
        if (data.Bars == null || Barcode.InvoicePattern("Mã phiếu") != null) throw new InvalidDataException();
        using (var pages = Raster.Pages(doc, "a4", 2480, 3508).GetEnumerator())
        {
            if (!pages.MoveNext()) throw new InvalidDataException();
            using var image = pages.Current.Encode(SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(folder, "sale-a4.png"));
            image.SaveTo(output);
            if (pages.MoveNext()) throw new InvalidDataException();
        }
        var longForm = data with { Items = Enumerable.Repeat(item, 20).ToArray(), LogoPng = "invalid!" };
        if (Raster.Pages(doc with { SaleA4 = longForm }, "a4", 2300, 3300, 90, 104).Count() < 2 ||
            Raster.Pages(doc with { SaleA4 = longForm with { Version = 2 } }, "a4", 2300, 3300).Count() != 1 ||
            Raster.Pages(doc with { SaleA4 = longForm }, "bill", 575, 540).Count() != 1)
            throw new InvalidDataException("A4 routing or page count");
    }

    internal static void Run(string folder)
    {
        var doc = Render(folder);
        SalePages(folder, doc);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var job = new Work(Guid.NewGuid(), "label", "mock-usb", doc);
        var fake = new MockApi(job);
        int prints = 0;
        PrintClient.Run(() => "offline", () => [job.Printer], received =>
        {
            if (received.Id == job.Id) prints++;
            timeout.Cancel(); // service stop while handling work must still send the acknowledgement
        }, _ => { }, timeout.Token, fake).GetAwaiter().GetResult();
        if (prints != 1 || !fake.Acknowledged || fake.Calls != 2) throw new InvalidDataException();
        Console.WriteLine("PASS · A4, POS80, Code 128, poll/ack");
    }

    private sealed class MockApi(Work job) : HttpMessageHandler
    {
        public int Calls;
        public bool Acknowledged;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (++Calls == 1) return new(HttpStatusCode.OK) { Content = JsonContent.Create(job) };
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Acknowledged = body.GetProperty("done").GetGuid() == job.Id && body.GetProperty("error").ValueKind == JsonValueKind.Null;
            return new(HttpStatusCode.NoContent);
        }
    }
}
