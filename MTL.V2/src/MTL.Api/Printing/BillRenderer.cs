using MTL.PrintAgent;
using SkiaSharp;

namespace MTL.Api.Printing;

// Indices refer to the same printable projection used by legacy stations.
// Only this compact snapshot is spooled, never a raster or a full invoice.
public sealed record BillLayout(string? LogoPng, int Title, int Items, int Payment, bool Repair,
    bool TradeIn = false, int PageHeight = 0);

public static class BillRenderer
{
    public const int Width = 575, DefaultHeight = 1678, MinHeight = 320, MaxHeight = 2350;
    // Change when altering layout, so an outstanding preview must be reopened.
    public const int Version = 2;
    private const int Edge = 14, Right = Width - Edge, Inner = Width - Edge * 2;

    public static byte[][] Render(PrintDocument document)
    {
        if (document.Bill is not { PageHeight: >= MinHeight and <= MaxHeight } layout ||
            document.Lines.Length == 0 || document.Lines.Sum(x => x.Text.Length) > 100_000)
            throw new InvalidDataException("Dữ liệu hoặc khổ bill không hợp lệ.");

        using var face = SaleRenderer.Face("Regular", SKFontStyle.Normal);
        using var heavy = SaleRenderer.Face("Bold", SKFontStyle.Bold);
        using var normal = new SKFont(face, 23);
        using var bold = new SKFont(heavy, 24);
        using var title = new SKFont(heavy, 31);
        using var small = new SKFont(face, 20);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var image = new SKBitmap(Width, layout.PageHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var c = new SKCanvas(image);
        c.Clear(SKColors.White);
        int y = Edge, bytes = 0;
        var pages = new List<byte[]>();

        void Finish()
        {
            using var cropped = new SKBitmap();
            if (!image.ExtractSubset(cropped, new SKRectI(0, 0, Width, Math.Min(y + Edge, image.Height))))
                throw new InvalidDataException("Không tạo được trang bill.");
            using var png = cropped.Encode(SKEncodedImageFormat.Png, 100);
            if (pages.Count >= 40 || png == null || (bytes += (int)png.Size) > 8_000_000)
                throw new InvalidDataException("Bill quá dài. Vui lòng chọn in A4.");
            pages.Add(png.ToArray());
        }
        void Room(int space)
        {
            if (y + space <= image.Height - Edge) return;
            Finish();
            c.Clear(SKColors.White);
            y = Edge;
            var carry = document.Reference + "  ·  Trang " + (pages.Count + 1);
            if (small.MeasureText(carry) > Inner) carry = "Trang " + (pages.Count + 1);
            c.DrawText(carry, Edge, y + 20, small, ink);
            y += 34;
        }
        void Rule(int next = 55)
        {
            Room(next + 15);
            c.DrawRect(Edge, y + 5, Inner, 2, ink);
            y += 15;
        }
        void Row(string text, SKFont font, string? amount = null, bool center = false, int gap = 4)
        {
            var lineHeight = (int)Math.Ceiling(font.Size * 1.24);
            float column = amount == null ? Inner : Inner - font.MeasureText(amount) - 14;
            if (column < 65) throw new InvalidDataException("Số tiền vượt khổ bill.");
            var rest = text.ReplaceLineEndings(" ").Trim();
            do
            {
                Room(lineHeight + gap);
                int count = (int)font.BreakText(rest, column);
                if (count < rest.Length)
                {
                    if (count > 0 && char.IsHighSurrogate(rest[count - 1])) count--;
                    if (count == 0) throw new InvalidDataException("Không đủ chỗ trên bill.");
                    var split = rest.LastIndexOf(' ', count);
                    if (split > 0) count = split;
                }
                var line = rest[..count].TrimEnd();
                rest = rest[count..].TrimStart();
                var baseline = y + font.Size;
                c.DrawText(line, center ? Width / 2f : Edge, baseline,
                    center ? SKTextAlign.Center : SKTextAlign.Left, font, ink);
                if (amount != null)
                {
                    c.DrawText(amount, Right, baseline, SKTextAlign.Right, font, ink);
                    amount = null;
                    column = Inner;
                }
                y += lineHeight;
            } while (rest.Length != 0);
            y += gap;
        }

        if (layout.LogoPng is { Length: > 0 } logo)
        {
            using var bitmap = SKBitmap.Decode(Convert.FromBase64String(logo));
            if (bitmap != null)
            {
                float scale = Math.Min(225f / bitmap.Width, 104f / bitmap.Height);
                float w = bitmap.Width * scale, h = bitmap.Height * scale;
                c.DrawBitmap(bitmap, SKRect.Create((Width - w) / 2, y, w, h));
                y += (int)Math.Ceiling(h) + 6;
            }
        }
        var lines = document.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (i == 0) { Row(line.Text, title, center: true); continue; }
            if (i < layout.Title) { Row(line.Text, small, center: true); continue; }
            if (i == layout.Title) { y += 7; Row(line.Text, title, center: true); continue; }
            if (i == layout.Title + 1 && layout.Title > 0)
            {
                Row("Mã phiếu: " + line.Text, normal, center: true);
                Rule();
                continue;
            }
            if (i == layout.Items && layout.Items < layout.Payment)
            {
                Rule(96);
                Row(layout.TradeIn ? "HÀNG HÓA THU" : line.Text, bold, "THÀNH TIỀN");
                Rule();
                if (!layout.TradeIn) continue;
            }
            if (i == layout.Payment)
            {
                Rule(196);
                if (!layout.TradeIn) Row(layout.Repair ? "THANH TOÁN TOÀN PHIẾU" : "THÔNG TIN THANH TOÁN", bold);
            }
            if (i == lines.Length - 1 && line.Style == "center" && line.Text.Contains("       "))
            {
                // Leave the footer and both signature captions on the same page.
                Room(166);
                y += 10;
                var labels = line.Text.Split("       ", 2, StringSplitOptions.TrimEntries);
                c.DrawText(labels[0], Width * .25f, y + 24, SKTextAlign.Center, bold, ink);
                c.DrawText(labels[1], Width * .75f, y + 24, SKTextAlign.Center, bold, ink);
                y += 109;
                continue;
            }
            if (line.Style == "bold" && i > layout.Items && i < layout.Payment) { Room(74); y += 6; }
            Row(line.Text, line.Style is "heading" or "bold" ? bold : normal, line.Amount, line.Style == "center");
        }
        if (!layout.TradeIn && Barcode.InvoicePattern(document.Reference) is { } pattern)
        {
            // POS80 at 203 dpi. Keep ten quiet modules at each edge, even on the longest code.
            const int height = 104;
            int modules = pattern.Sum(ch => ch - '0');
            int unit = Math.Min(3, Inner / (modules + 20));
            int x = (Width - modules * unit) / 2;
            Room(height + 48 + 47);
            y += 8;
            using var bar = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            for (int i = 0; i < pattern.Length; i++)
            {
                int width = (pattern[i] - '0') * unit;
                if (i % 2 == 0) c.DrawRect(x, y, width, height, bar);
                x += width;
            }
            y += height + 6;
            Row(document.Reference, bold, center: true);
        }
        Rule(32);
        Row("HỆ THỐNG PHẦN MỀM MTL TECHNOLOGY", small, center: true, gap: 0);
        Finish();
        return pages.ToArray();
    }
}
