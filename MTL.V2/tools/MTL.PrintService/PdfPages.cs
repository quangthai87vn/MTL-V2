using SkiaSharp;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace MTL.PrintService;

// The Windows PDF engine runs in-process. No desktop session, external viewer or temporary file.
// Print the physical sheet at 100% through the existing GDI driver, one page at a time.
internal static class PdfPages
{
    internal static IEnumerable<SKBitmap> Read(byte[] bytes, string kind, int width, int height, int offsetX, int offsetY)
    {
        if (kind != "a4" || bytes.Length is < 100 or > 8_388_608 || !bytes.AsSpan().StartsWith("%PDF-"u8))
            throw new InvalidDataException("Lệnh PDF không hợp lệ hoặc sai máy in.");
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }
        stream.Seek(0);
        var pdf = PdfDocument.LoadFromStreamAsync(stream).AsTask().GetAwaiter().GetResult();
        if (pdf.IsPasswordProtected || pdf.PageCount is 0 or > 40)
            throw new InvalidDataException("PDF được bảo vệ hoặc vượt giới hạn 40 trang.");
        // Check every media box before opening a Windows print job.
        for (uint i = 0; i < pdf.PageCount; i++)
        {
            using var page = pdf.GetPage(i);
            if (Math.Abs(page.Size.Width * 25.4 / 96 - 210) > 1 || Math.Abs(page.Size.Height * 25.4 / 96 - 297) > 1)
                throw new InvalidDataException("PDF phải có khổ A4 dọc.");
        }
        var options = new PdfPageRenderOptions { DestinationWidth = 2480, DestinationHeight = 3508 };
        for (uint i = 0; i < pdf.PageCount; i++)
        {
            using var page = pdf.GetPage(i);
            using var buffer = new InMemoryRandomAccessStream();
            page.RenderToStreamAsync(buffer, options).AsTask().GetAwaiter().GetResult();
            buffer.Seek(0);
            using var input = buffer.AsStreamForRead();
            using var bitmap = SKBitmap.Decode(input) ?? throw new InvalidDataException("Không đọc được trang PDF.");
            using var output = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, -offsetX, -offsetY);
            yield return output;
        }
    }
}
