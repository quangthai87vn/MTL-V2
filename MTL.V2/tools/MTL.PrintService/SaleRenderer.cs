using MTL.Printing;
using SkiaSharp;

namespace MTL.PrintService;

// All positions are absolute millimetres on physical A4. Measure in the same 300 dpi
// fonts as the raster pass, before opening the Windows document.
internal sealed class SaleRenderer(SaleA4 sale) : IDisposable
{
    private const float Dots = 300 / 25.4f;
    private const float End = 259;
    private const uint Ink = 0xff161f2d, Soft = 0xff49576a, Red = 0xffbb1629, Grey = 0xffb9c5d5;
    private readonly SKTypeface regular = SKTypeface.FromFamilyName("Arial");
    private readonly SKTypeface bold = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
    private readonly SKTypeface italic = SKTypeface.FromFamilyName("Arial", SKFontStyle.Italic);
    private readonly Dictionary<(float, int), SKFont> fonts = [];
    private readonly SKPaint paint = new() { IsAntialias = true };
    private SKCanvas? canvas;
    private SKBitmap? logo;

    private SKFont Font(float size, int style)
    {
        if (!fonts.TryGetValue((size, style), out var font))
            fonts[(size, style)] = font = new SKFont(style switch { 1 => bold, 2 => italic, _ => regular }, size * 300 / 72);
        return font;
    }

    private void Rule(float y, uint color = Grey, float thickness = .23f, float x = 14, float width = 182)
    {
        paint.Color = new SKColor(color);
        canvas?.DrawRect(x * Dots, y * Dots, width * Dots, thickness * Dots, paint);
    }

    private void Accent(float y)
    {
        Rule(y, Ink, .3f);
        Rule(y - .25f, Red, .8f, 14, 27);
    }

    private float Text(string? value, float x, float y, float width, float pt, int style = 0, uint color = Ink,
        SKTextAlign align = SKTextAlign.Left, float leading = 0)
    {
        if (string.IsNullOrWhiteSpace(value)) return y;
        var font = Font(pt, style);
        var step = leading > 0 ? leading : pt * .47f;
        paint.Color = new SKColor(color);
        var anchor = x + (align == SKTextAlign.Center ? width / 2 : align == SKTextAlign.Right ? width : 0);
        foreach (var paragraph in value.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = paragraph.Trim();
            if (text.Length == 0) { y += step; continue; }
            while (text.Length > 0)
            {
                int n = Math.Min(text.Length, (int)font.BreakText(text, width * Dots));
                if (n < 1) throw new InvalidDataException("Vùng chữ quá hẹp.");
                if (n < text.Length && !char.IsWhiteSpace(text[n]))
                {
                    var space = text.LastIndexOf(' ', n - 1);
                    if (space > 0) n = space;
                    if (char.IsHighSurrogate(text[n - 1])) n--;
                }
                if (n == 0) throw new InvalidDataException("Ký tự quá rộng.");
                canvas?.DrawText(text[..n].TrimEnd(), anchor * Dots, y * Dots, align, font, paint);
                text = text[n..].TrimStart();
                y += step;
            }
        }
        return y;
    }

    private void Code()
    {
        if (canvas == null || sale.Bars is not { Length: > 0 and < 130 } pattern ||
            pattern.Any(c => c is < '1' or > '4')) return;
        int length = pattern.Sum(c => c - '0') * 3;
        if (length + 60 > 60 * Dots) return;
        float x = MathF.Round(169 * Dots - length / 2f);
        paint.Color = SKColors.Black;
        for (int i = 0; i < pattern.Length; i++)
        {
            int width = (pattern[i] - '0') * 3;
            if (i % 2 == 0) canvas.DrawRect(x, MathF.Round(15.5f * Dots), width, 132, paint);
            x += width;
        }
    }

    private float Start(bool first)
    {
        if (!first)
        {
            Text("HÓA ĐƠN BÁN HÀNG", 14, 18, 90, 12, 1);
            return Text(sale.Number, 104, 18, 92, 12, 1, Ink, SKTextAlign.Right) + 2;
        }
        if (logo != null && canvas != null)
        {
            float k = 27 * Dots / Math.Max(logo.Width, logo.Height);
            float w = logo.Width * k, h = logo.Height * k;
            canvas.DrawBitmap(logo, SKRect.Create(27.5f * Dots - w / 2, 23.5f * Dots - h / 2, w, h));
        }
        float companyX = logo == null ? 14 : 46;
        float companyWidth = 134 - companyX;
        var y = Text(sale.Company, companyX, 17, companyWidth, 15.5f, 1, leading: 6);
        y = Text(sale.Address, companyX, y, companyWidth, 9.6f, leading: 5.3f);
        y = Text(sale.Phone, companyX, y, companyWidth, 9.6f, leading: 5.3f);
        y = Text(sale.Website, companyX, y, companyWidth, 9.6f, 1, Red);
        Code();
        var codeBottom = Text(sale.Number, 142, sale.Bars == null ? 24 : 32.3f, 54, 11, 1, Ink, SKTextAlign.Center);
        y = Math.Max(40, Math.Max(y, codeBottom) + 2);
        Accent(y);
        Text("HÓA ĐƠN BÁN HÀNG", 14, y + 14.5f, 118, 23, 1);
        var statusX = 196 - Font(10, 1).MeasureText(sale.Status) / Dots;
        if (sale.Paid && canvas != null)
        {
            using var pen = new SKPaint { Color = new SKColor(Red), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = .42f * Dots };
            float cx = (statusX - 4.5f) * Dots, cy = (y + 12) * Dots;
            canvas.DrawCircle(cx, cy, 2.15f * Dots, pen);
            canvas.DrawLine(cx - 12, cy, cx - 4, cy + 7, pen);
            canvas.DrawLine(cx - 4, cy + 7, cx + 12, cy - 8, pen);
        }
        Text(sale.Status, 140, y + 13.3f, 56, 10, 1, Red, SKTextAlign.Right);
        Text("Ngày lập   " + sale.Date, 14, y + 21.6f, 180, 10.5f, 0, Soft);
        float top = y + 33;
        float Buyer(float x, float width, string label, string? name)
        {
            Text(label, x, top, width, 9, 1, Soft);
            return Text(string.IsNullOrEmpty(name) ? "—" : name, x, top + 6.5f, width, 12, 1);
        }
        y = Math.Max(Buyer(14, 54, "KHÁCH HÀNG", sale.Customer),
            Math.Max(Buyer(79, 50, "ĐIỆN THOẠI", sale.CustomerPhone), Buyer(140, 56, "NGƯỜI LẬP", sale.Issuer)));
        foreach (var x in new[] { 71.5f, 132 }) Rule(top - 2.5f, Grey, y - top - 2, x, .23f);
        if (!string.IsNullOrWhiteSpace(sale.CustomerAddress)) y = Text("Địa chỉ    " + sale.CustomerAddress, 14, y + 1, 182, 10.5f);
        if (!string.IsNullOrWhiteSpace(sale.PrintNotes)) y = Text("Ghi chú    " + sale.PrintNotes, 14, y + 1, 182, 10.5f);
        return y + 3;
    }

    private float Columns(float y)
    {
        Rule(y, 0xfff0f3f6, 10.5f);
        Rule(y, Ink, .3f);
        Rule(y + 10.5f);
        Text("STT", 14, y + 6.5f, 13, 9, 1, Ink, SKTextAlign.Center);
        Text("HÀNG HÓA / DỊCH VỤ", 28.5f, y + 6.5f, 68, 9, 1);
        Text("ĐVT", 98, y + 6.5f, 16, 9, 1, Ink, SKTextAlign.Center);
        Text("SL", 114, y + 6.5f, 13, 9, 1, Ink, SKTextAlign.Center);
        Text("ĐƠN GIÁ", 127, y + 6.5f, 32, 9, 1, Ink, SKTextAlign.Right);
        Text("THÀNH TIỀN", 161, y + 6.5f, 32.5f, 9, 1, Ink, SKTextAlign.Right);
        return y + 10.5f;
    }

    private float Row(int index, float y)
    {
        var item = sale.Items[index];
        bool compact = sale.Items.Length > 1;
        y += compact ? 6.3f : 8;
        var bottom = Text((index + 1).ToString(), 14, y, 13, 10.8f, 0, Ink, SKTextAlign.Center);
        var t = Text(item.Name, 28.5f, y, 67.4f, 12.5f, 1, leading: 6.4f);
        t = Text(item.Configuration, 28.5f, t, 67.4f, 9.6f, 0, Soft, leading: compact ? 5 : 6);
        if (!string.IsNullOrWhiteSpace(item.Warranty))
        {
            if (canvas != null)
            {
                using var pen = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, Color = new SKColor(Soft), StrokeWidth = .34f * Dots };
                using var path = SKPath.ParseSvgPathData("M9 1 L16 4 V9 Q16 14 9 17 Q2 14 2 9 V4 Z M6 8 L8 10 L12 6");
                path.Transform(SKMatrix.CreateScaleTranslation(Dots * .225f, Dots * .225f, 28.5f * Dots, (t - 3.1f) * Dots));
                canvas.DrawPath(path, pen);
            }
            t = Text(item.Warranty, 34, t, 62, 9.6f);
        }
        bottom = Math.Max(bottom, t);
        bottom = Math.Max(bottom, Text(item.Unit, 98, y, 16, 10.8f, 0, Ink, SKTextAlign.Center));
        bottom = Math.Max(bottom, Text(item.Quantity, 114, y, 13, 10.8f, 0, Ink, SKTextAlign.Center));
        bottom = Math.Max(bottom, Text(item.Price, 127, y, 32, 10.8f, 0, Ink, SKTextAlign.Right));
        bottom = Math.Max(bottom, Text(item.Total, 161, y, 32.5f, 10.8f, 1, Ink, SKTextAlign.Right));
        bottom += compact ? .6f : 2.5f;
        Rule(bottom);
        return bottom;
    }

    private float Summary(float y)
    {
        Rule(y, Ink, .35f);
        float right = y + 10;
        foreach (var amount in sale.Amounts)
        {
            bool total = amount.Style == "total";
            if (total) { Rule(right - 3, Grey, .24f, 116, 80); right += 7; }
            var label = Text(amount.Label, 116, right, 32, 10.7f, amount.Style == "normal" ? 0 : 1,
                amount.Style == "normal" ? Soft : Ink);
            var money = Text(amount.Value, 149, right, 44.5f, total ? 16.5f : 10.7f,
                amount.Style == "normal" ? 0 : 1, total ? Red : Ink, SKTextAlign.Right);
            right = Math.Max(label, money) + 2.8f;
            if (total) { Rule(right - 5.5f, Grey, .24f, 116, 80); right += 2; }
        }
        var left = y + 10;
        if (sale.Offers.Length > 0)
        {
            left = Text("ƯU ĐÃI ÁP DỤNG", 14, left, 90, 9, 1, Red) + 2;
            foreach (var offer in sale.Offers) left = Text(offer, 14, left, 90, 10.7f, 1) + 1;
        }
        left = Text("SỐ TIỀN BẰNG CHỮ", 14, Math.Max(left + 4, right - 19), 90, 9, 1, Soft) + 2;
        left = Text(sale.Words, 14, left, 90, 10);
        return Math.Max(left, right) + .4f;
    }

    private float Sign(float y)
    {
        Rule(y);
        float One(float x, string label, string name)
        {
            Text(label, x, y + 12, 84, 10.8f, 1, Ink, SKTextAlign.Center);
            Text("Ký và ghi rõ họ tên", x, y + 18, 84, 9.6f, 2, Soft, SKTextAlign.Center);
            Rule(y + 50, Grey, .24f, x + 9.5f, 65);
            return Text(name, x, y + 56, 84, 10.7f, 1, Ink, SKTextAlign.Center);
        }
        return Math.Max(One(14, "KHÁCH HÀNG", sale.Customer), One(112, "NGƯỜI LẬP PHIẾU", sale.Issuer));
    }

    private void Footer(int index, int count)
    {
        Accent(262);
        var end = Math.Max(Text($"Cảm ơn Quý khách đã lựa chọn {sale.Company}!", 14, 270.5f, 127, 11, 1, Red),
            Text(sale.Website, 142, 270.5f, 54, 10.5f, 1, Ink, SKTextAlign.Right));
        Text("Khi cần hỗ trợ bảo hành, vui lòng cung cấp mã hóa đơn.", 14, end + 1.7f, 143, 9.6f, 0, Soft);
        Text($"Trang {index} / {count}", 157, end + 1.7f, 39, 9.6f, 0, Soft, SKTextAlign.Right);
    }

    private sealed record Sheet(int From, int To, bool Summary, bool Sign);

    private List<Sheet> Plan()
    {
        List<Sheet> plan = [];
        int from = 0;
        while (true)
        {
            if (plan.Count >= 40) throw new InvalidDataException("Phiếu quá dài.");
            bool first = plan.Count == 0;
            var y = Start(first);
            bool table = from < sale.Items.Length;
            if (table) y = Columns(y);
            int to = from;
            for (; to < sale.Items.Length; to++)
            {
                var next = Row(to, y);
                if (next > End) break;
                y = next;
            }
            if (to == sale.Items.Length && Sign(Summary(y)) <= End)
            {
                plan.Add(new(from, to, true, true));
                return plan;
            }
            if (to == from && !first)
            {
                if (table || Summary(y) > End || Sign(y) > End)
                    throw new InvalidDataException("Một mục vượt khổ A4. Hãy in từ trình duyệt.");
                plan.Add(new(from, to, true, false));
                plan.Add(new(from, to, false, true));
                return plan;
            }
            if (to == sale.Items.Length && to > from + 1 &&
                Sign(Summary(Row(to - 1, Columns(Start(false))))) <= End) to--;
            plan.Add(new(from, to, false, false));
            from = to;
        }
    }

    internal IEnumerable<SKBitmap> Pages(int width, int height, int offsetX, int offsetY)
    {
        if (sale.LogoPng is { Length: > 0 and <= 128000 } png)
        {
            try
            {
                using var data = SKData.CreateCopy(Convert.FromBase64String(png));
                using var codec = SKCodec.Create(data);
                if (codec != null && codec.Info.Width <= 320 && codec.Info.Height <= 320) logo = SKBitmap.Decode(codec);
            }
            catch (FormatException) { /* Keep the store name. */ }
        }
        var plan = Plan();
        var signatureHeight = Sign(0);
        for (int index = 0; index < plan.Count; index++)
        {
            var sheet = plan[index];
            using var image = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var target = new SKCanvas(image);
            target.Clear(SKColors.White);
            target.Translate(-offsetX, -offsetY);
            canvas = target;
            var y = Start(index == 0);
            if (sheet.From < sheet.To) y = Columns(y);
            for (int row = sheet.From; row < sheet.To; row++) y = Row(row, y);
            if (sheet.Summary) y = Summary(y);
            if (sheet.Sign) Sign(signatureHeight <= End - 190 ? Math.Max(y, 190) : y);
            Footer(index + 1, plan.Count);
            canvas = null;
            yield return image;
        }
    }

    public void Dispose()
    {
        foreach (var font in fonts.Values) font.Dispose();
        regular.Dispose();
        bold.Dispose();
        italic.Dispose();
        paint.Dispose();
        logo?.Dispose();
    }
}
