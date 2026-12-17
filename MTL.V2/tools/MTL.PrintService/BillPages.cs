using SkiaSharp;

namespace MTL.PrintService;

// Validate every page before opening a Windows job. Never lay out business data here.
internal static class BillPages
{
    internal const int Width = 575;
    internal static IEnumerable<SKBitmap> Read(byte[][] pages, string kind, int width, int height)
    {
        if (kind != "bill" || pages.Length is < 1 or > 40)
            throw new InvalidDataException("Lệnh bill không hợp lệ hoặc sai máy in.");
        long size = 0;
        foreach (var data in pages)
        {
            if (data == null || data.Length < 32 || (size += data.Length) > 8_000_000)
                throw new InvalidDataException("Dung lượng bill không hợp lệ.");
            using var input = SKData.CreateCopy(data);
            using var codec = SKCodec.Create(input);
            if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                codec.Info.Width != Width || codec.Info.Height is < 1 or > 2350 ||
                (long)codec.Info.Height * width > (long)height * Width)
                throw new InvalidDataException("Sai định dạng hoặc kích thước bill. Kiểm tra khổ giấy.");
        }
        foreach (var data in pages)
        {
            using var bitmap = SKBitmap.Decode(data) ?? throw new InvalidDataException("Không đọc được bill.");
            using var output = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, SKRect.Create(width, bitmap.Height * width / (float)Width));
            yield return output;
        }
    }
}
