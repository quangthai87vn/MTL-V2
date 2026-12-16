using MTL.PrintAgent;
using SkiaSharp;

namespace MTL.PrintService;

internal static class Raster
{
    private static string TakeLine(string text, SKFont font, float width)
    {
        int n = (int)font.BreakText(text, width);
        if (n < 1) throw new InvalidDataException("Không đủ chỗ cho nội dung.");
        if (n < text.Length && text[n] != ' ')
        {
            var space = text.LastIndexOf(' ', n - 1);
            if (space > 0) n = space;
            if (char.IsHighSurrogate(text[n - 1])) n--;
        }
        if (n == 0) throw new InvalidDataException("Ký tự quá rộng.");
        return text[..n].TrimEnd();
    }

    internal static IEnumerable<SKBitmap> Pages(Document doc, string kind, int w, int h, int offsetX = 0, int offsetY = 0)
    {
        if (kind == "a4" && doc.SaleA4 is { Version: 1 } sale && sale.Number == doc.Reference)
        {
            using var renderer = new SaleRenderer(sale);
            foreach (var page in renderer.Pages(w, h, offsetX, offsetY)) yield return page;
            yield break;
        }
        bool bill = kind == "bill";
        using var regularFace = SKTypeface.FromFamilyName("Arial");
        using var boldFace = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
        using var paint = new SKPaint { Color = SKColors.Black };
        using var normal = new SKFont(regularFace, bill ? 24 : 43);
        using var bold = new SKFont(boldFace, normal.Size);
        using var title = new SKFont(boldFace, normal.Size * 1.25f);
        SKBitmap Page() => new(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        if (kind == "label")
        {
            if (doc.Copies is < 1 or > 100 || doc.Labels.Length > 100 / doc.Copies)
                throw new InvalidDataException("Tối đa 100 tem.");
            normal.Size = h * .085f;
            bold.Size = h * .083f;
            title.Size = h * .13f;
            foreach (var item in doc.Labels)
            {
                using var image = Page();
                using var c = new SKCanvas(image);
                c.Clear(SKColors.White);
                var name = item.Name.ReplaceLineEndings(" ").Trim();
                for (int row = 0; row < 2 && name.Length > 0; row++)
                {
                    var line = TakeLine(name, bold, w - 16);
                    name = name[line.Length..].TrimStart();
                    if (row == 1 && name.Length > 0)
                        line = TakeLine(line, bold, w - 16 - bold.MeasureText("…")) + "…";
                    c.DrawText(line, w / 2f, h * (.115f + row * .102f), SKTextAlign.Center, bold, paint);
                }
                title.Size = Math.Min(h * .13f, (w - 12) * title.Size / Math.Max(1, title.MeasureText(item.Price)));
                c.DrawText(item.Price, w / 2f, h * .405f, SKTextAlign.Center, title, paint);
                Barcode.Draw(item.Sku, w, (x, pixels) => c.DrawRect(x, (int)(h * .48), pixels, (int)(h * .32), paint));
                c.DrawText("mytholaptop.vn", w / 2f, h * .92f, SKTextAlign.Center, normal, paint);
                for (int i = 0; i < doc.Copies; i++) yield return image;
            }
            yield break;
        }
        if (!bill && kind != "a4") throw new InvalidDataException("Sai loại phiếu.");
        int pad = bill ? 14 : 90;
        int index = 0;
        string? rest = null;
        for (var page = 1; index < doc.Lines.Length; page++)
        {
            if (page > 40) throw new InvalidDataException("Phiếu quá dài.");
            using var image = Page();
            using var c = new SKCanvas(image);
            c.Clear(SKColors.White);
            float y = pad;
            if (page > 1)
            {
                c.DrawText($"{doc.Reference} · Trang {page}", pad, y + normal.Size, bold, paint);
                y += normal.Size * 1.6f;
            }
            while (index < doc.Lines.Length)
            {
                var row = doc.Lines[index];
                var font = row.Style switch { "title" => title, "heading" or "bold" => bold, _ => normal };
                float lead = font.Size * 1.35f;
                bool rule = row.Style == "heading" && rest == null;
                if (y + lead + (rule ? 12 : 0) > h - pad) break;
                if (rule) { c.DrawRect(pad, y, w - 2 * pad, 2, paint); y += 12; }
                var text = rest ?? row.Text.ReplaceLineEndings(" ").Trim();
                float available = w - 2 * pad;
                if (rest == null && row.Amount != null)
                {
                    available -= font.MeasureText(row.Amount) + 12;
                    if (available < font.Size) throw new InvalidDataException("Số tiền vượt chiều rộng giấy.");
                    c.DrawText(row.Amount, w - pad, y + font.Size, SKTextAlign.Right, font, paint);
                }
                var line = text.Length == 0 ? "" : TakeLine(text, font, available);
                bool center = row.Style is "center" or "title";
                c.DrawText(line, pad + (center ? available / 2 : 0), y + font.Size,
                    center ? SKTextAlign.Center : SKTextAlign.Left, font, paint);
                y += lead;
                rest = text[line.Length..].TrimStart();
                if (rest.Length == 0) { index++; rest = null; y += normal.Size * .16f; }
            }
            yield return image;
        }
    }
}
