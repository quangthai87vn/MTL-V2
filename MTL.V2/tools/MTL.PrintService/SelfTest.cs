using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MTL.PrintAgent;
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

    private static byte[] CheckPdf(string folder)
    {
        using var output = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(output))
        {
            foreach (var color in new[] { SKColors.Black, SKColors.Red })
            {
                var page = pdf.BeginPage(210 * 72 / 25.4f, 297 * 72 / 25.4f);
                using var brush = new SKPaint { Color = color };
                page.DrawRect(72, 72, 12, 12, brush);
                pdf.EndPage();
            }
            pdf.Close();
        }
        var bytes = output.ToArray();
        int n = 0;
        foreach (var page in PdfPages.Read(bytes, "a4", 2300, 3300, 90, 104))
        {
            if (page.GetPixel(225, 211) != (n == 0 ? SKColors.Black : SKColors.Red) ||
                page.GetPixel(200, 180) != SKColors.White) throw new InvalidDataException("PDF scale or offsets");
            using var png = page.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(folder, $"pdf-{++n}.png"), png.ToArray());
        }
        if (n != 2) throw new InvalidDataException("PDF page count");
        foreach (var kind in new[] { "bill", "label", "a4" })
        {
            try { PdfPages.Read(kind == "a4" ? [] : bytes, kind, 2300, 3300, 0, 0).First(); }
            catch (InvalidDataException) { continue; }
            throw new InvalidDataException("Invalid PDF was accepted");
        }
        return bytes;
    }

    internal static void Run(string folder)
    {
        var doc = Render(folder);
        using var strip = new SKBitmap(BillPages.Width, 560);
        strip.Erase(SKColors.White);
        strip.SetPixel(113, 300, SKColors.Black);
        using var encoded = strip.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        int seen = 0;
        foreach (var page in BillPages.Read([png, png], "bill", 575, 1678))
        {
            if (page.GetPixel(113, 300) != SKColors.Black || page.GetPixel(113, 800) != SKColors.White)
                throw new InvalidDataException("Bill scale or padding");
            seen++;
        }
        if (seen != 2) throw new InvalidDataException("Bill page count");
        foreach (var invalid in new[] { ("a4", png), ("label", png), ("bill", new byte[80]) })
        {
            try { BillPages.Read([png, invalid.Item2], invalid.Item1, 575, 1678).First(); }
            catch (InvalidDataException) { continue; }
            throw new InvalidDataException("Unexpected bill format accepted");
        }
        var bytes = CheckPdf(folder);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var job = new Work(Guid.NewGuid(), "a4", "mock-a4", new("PDF", [], []), bytes);
        var fake = new MockApi(job);
        int prints = 0;
        PrintClient.Run(() => "offline", () => [job.Printer], received =>
        {
            if (received.Id == job.Id && received.PdfA4 != null && received.PdfA4.SequenceEqual(bytes)) prints++;
            timeout.Cancel(); // service stop while handling work must still send the acknowledgement
        }, _ => { }, timeout.Token, fake, acceptsPdfA4: true, billPngHeight: () => 1678).GetAwaiter().GetResult();
        if (prints != 1 || !fake.Acknowledged || fake.Calls != 2) throw new InvalidDataException();
        Console.WriteLine("PASS · PNG POS80, PDF A4, A4, POS80, Code 128, poll/ack");
    }

    private sealed class MockApi(Work job) : HttpMessageHandler
    {
        public int Calls;
        public bool Acknowledged;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {

            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            if (!body.GetProperty("acceptsPdfA4").GetBoolean() || body.GetProperty("billPngHeight").GetInt32() != 1678) throw new InvalidDataException();
            if (++Calls == 1) return new(HttpStatusCode.OK) { Content = JsonContent.Create(job) };
            Acknowledged = body.GetProperty("done").GetGuid() == job.Id && body.GetProperty("error").ValueKind == JsonValueKind.Null;
            return new(HttpStatusCode.NoContent);
        }
    }
}
