using MTL.Printing;
using SkiaSharp;

namespace MTL.Api.Printing;

// Measure in 300 dpi coordinates. The PDF page transform maps these to points,
// keeping text, barcode and rules as vectors at the printer's native resolution.
internal sealed class SaleRenderer(SaleA4 sale) : IDisposable
{
    private const float Dots = 300 / 25.4f;
    private enum Layout { Regular, Compact, Dense }
    private Layout layout;
    private bool Small => layout != Layout.Regular;
    private bool Dense => layout == Layout.Dense;
    private string Title => sale.Handover ? "PHIẾU BÀN GIAO" : "HÓA ĐƠN BÁN HÀNG";
    private string Description => sale.Handover ? "MÁY / DỊCH VỤ" : "HÀNG HÓA / DỊCH VỤ";
    private string Help => sale.Handover ? "Khi cần hỗ trợ bảo hành, vui lòng cung cấp mã phiếu."
        : "Khi cần hỗ trợ bảo hành, vui lòng cung cấp mã hóa đơn.";
    private float End => Small ? 267 : 259;
    private const uint Ink = 0xff161f2d, Soft = 0xff49576a, Red = 0xffbb1629, Grey = 0xffb9c5d5;
    internal static SKTypeface Face(string name, SKFontStyle style)
    {
        if (OperatingSystem.IsWindows()) return SKTypeface.FromFamilyName("Arial", style);
        // SkiaSharp.NoDependencies does not use fontconfig.
        foreach (var folder in new[] { "liberation2", "liberation" })
        {
            var path = $"/usr/share/fonts/truetype/{folder}/LiberationSans-{name}.ttf";
            if (File.Exists(path) && SKTypeface.FromFile(path) is { } face) return face;
        }
        throw new InvalidDataException("Thiếu phông Liberation Sans trên máy chủ.");
    }
    private readonly SKTypeface regular = Face("Regular", SKFontStyle.Normal);
    private readonly SKTypeface bold = Face("Bold", SKFontStyle.Bold);
    private readonly SKTypeface italic = Face("Italic", SKFontStyle.Italic);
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
            Text(Title, 14, 18, 90, 12, 1);
            return Text(sale.Number, 104, 18, 92, 12, 1, Ink, SKTextAlign.Right) + 2;
        }
        if (Small) return SmallStart();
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
        y = Text(SaleA4.ContactLine(sale.Website, sale.Email), companyX, y, companyWidth, 9, 1, Red);
        Code();
        var codeBottom = Text(sale.Number, 142, sale.Bars == null ? 24 : 32.3f, 54, 11, 1, Ink, SKTextAlign.Center);
        y = Math.Max(40, Math.Max(y, codeBottom) + 2);
        Accent(y);
        Text(Title, 14, y + 14.5f, 118, 23, 1);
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

    private float SmallStart()
    {
        if (logo != null && canvas != null)
        {
            float k = 23 * Dots / Math.Max(logo.Width, logo.Height);
            float w = logo.Width * k, h = logo.Height * k;
            canvas.DrawBitmap(logo, SKRect.Create(25.5f * Dots - w / 2, 21.5f * Dots - h / 2, w, h));
        }
        float x = logo == null ? 14 : 40;
        float width = 134 - x;
        var y = Text(sale.Company, x, 15, width, 14, 1, leading: 5.7f);
        y = Text(sale.Address, x, y, width, 9, leading: 4.3f);
        y = Text(sale.Phone, x, y, width, 9, leading: 4.3f);
        y = Text(SaleA4.ContactLine(sale.Website, sale.Email), x, y, width, 9, 1, Red, leading: 4);
        Code();
        var codeBottom = Text(sale.Number, 142, sale.Bars == null ? 24 : 32.3f, 54, 10, 1, Ink, SKTextAlign.Center);
        // Text returns the next baseline, not the ink's bottom edge.
        y = Math.Max(35, Math.Max(y, codeBottom - 1.5f));
        Accent(y);
        y += Dense ? 5.8f : 7;
        var title = Text(Title, 14, y, 65, 15, 1, leading: 6);
        var date = Text("Ngày lập  " + sale.Date, 80, y, 61, 9, 0, Soft, leading: 4.3f);
        var status = Text(sale.Status, 142, y, 54, 9.5f, 1, Red, SKTextAlign.Right);
        y = Math.Max(title, Math.Max(date, status));
        float step = Dense ? 3.95f : 4.6f;
        var customer = Text("Khách hàng: " + sale.Customer, 14, y, 74, 9.5f, 1, leading: step);
        var phone = Text("ĐT: " + (sale.CustomerPhone ?? "—"), 90, y, 37, 9.5f, leading: step);
        var issuer = Text("Người lập: " + sale.Issuer, 129, y, 67, 9.5f, 1, Ink, SKTextAlign.Right, step);
        y = Math.Max(customer, Math.Max(phone, issuer));
        if (!string.IsNullOrWhiteSpace(sale.CustomerAddress))
            y = Text("Địa chỉ: " + sale.CustomerAddress, 14, y, 182, 9, leading: step);
        if (!string.IsNullOrWhiteSpace(sale.PrintNotes))
            y = Text("Ghi chú: " + sale.PrintNotes, 14, y, 182, 9, leading: step);
        return y;
    }

    private static string? WarrantyCell(string? value)
    {
        const string prefix = "Bảo hành ";
        if (string.IsNullOrWhiteSpace(value)) return "—";
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return value;
        var duration = value[prefix.Length..].Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(duration, @"^[0-9]+(?: +(ngày|tuần|tháng|năm))?$")
            ? duration : value;
    }

    // Common column boundaries for both the repeated headings and item cells.
    private static readonly float[] Edges = [14, 23.1f, 99.54f, 117.74f, 128.66f, 137.76f, 165.97f, 196];

    private float SmallRow(int index, float top)
    {
        var item = index < 0 ? null : sale.Items[index];
        var header = item == null;
        var y = top + (header ? 4.65f : Dense ? 3.85f : 4.6f);
        float step = Dense ? 3.85f : 4.2f;
        float pt = header || Dense ? 9 : 9.5f;
        if (header) Rule(top, 0xfff0f3f6, 6.8f);
        float Cell(int col, string? value, bool boldCell = false)
        {
            var align = col >= 5 ? SKTextAlign.Right : SKTextAlign.Center;
            return Text(value, Edges[col] + .45f, y, Edges[col + 1] - Edges[col] - .9f, pt,
                header || boldCell ? 1 : 0, Ink, align, step);
        }
        var bottom = Cell(0, header ? "STT" : (index + 1).ToString());
        float x = Edges[1] + .8f, width = Edges[2] - x - .8f;
        var desc = Text(item?.Name ?? Description, x, y, width, header ? 9 : Dense ? 9.5f : 10,
            1, leading: step);
        desc = Text(item?.Configuration, x, desc, width, Dense ? 8.5f : 9, 0, Soft, leading: Dense ? 3.6f : 4);
        bottom = Math.Max(bottom, desc);
        bottom = Math.Max(bottom, Cell(2, header ? "BH" : WarrantyCell(item?.Warranty)));
        bottom = Math.Max(bottom, Cell(3, header ? "ĐVT" : item?.Unit));
        bottom = Math.Max(bottom, Cell(4, header ? "SL" : item?.Quantity));
        bottom = Math.Max(bottom, Cell(5, header ? "ĐƠN GIÁ" : item?.Price));
        bottom = Math.Max(bottom, Cell(6, header ? "THÀNH TIỀN" : item?.Total, true));
        bottom -= header ? step - 2.15f : Dense ? 1.75f : .75f;
        Rule(bottom);
        return bottom;
    }

    private float Columns(float y)
    {
        if (Small) return SmallRow(-1, y);
        Rule(y, 0xfff0f3f6, 10.5f);
        Rule(y, Ink, .3f);
        Rule(y + 10.5f);
        Text("STT", 14, y + 6.5f, 13, 9, 1, Ink, SKTextAlign.Center);
        Text(Description, 28.5f, y + 6.5f, 68, 9, 1);
        Text("ĐVT", 98, y + 6.5f, 16, 9, 1, Ink, SKTextAlign.Center);
        Text("SL", 114, y + 6.5f, 13, 9, 1, Ink, SKTextAlign.Center);
        Text("ĐƠN GIÁ", 127, y + 6.5f, 32, 9, 1, Ink, SKTextAlign.Right);
        Text("THÀNH TIỀN", 161, y + 6.5f, 32.5f, 9, 1, Ink, SKTextAlign.Right);
        return y + 10.5f;
    }

    private float Row(int index, float y)
    {
        if (Small) return SmallRow(index, y);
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

    private float SmallSummary(float y)
    {
        Rule(y, Ink, .35f);
        float left = y + 5, right = left;
        float step = Dense ? 4.45f : 5;
        if (sale.Offers.Length > 0)
        {
            left = Text("ƯU ĐÃI ÁP DỤNG", 14, left, 94, 9, 1, Red, leading: step);
            foreach (var offer in sale.Offers) left = Text(offer, 14, left, 94, 9, leading: step);
            left += 1;
        }
        left = Text("SỐ TIỀN BẰNG CHỮ", 14, left, 94, 9, 1, Soft, leading: step);
        left = Text(sale.Words, 14, left, 94, 9.5f, leading: step);
        foreach (var amount in sale.Amounts)
        {
            bool total = amount.Style == "total", normal = amount.Style == "normal";
            if (total) right += 1.3f;
            var label = Text(amount.Label, 113, right, 33, 9.5f, normal ? 0 : 1,
                normal ? Soft : Ink, leading: step);
            var money = Text(amount.Value, 147, right, 48.55f, total ? 13 : 9.5f,
                normal ? 0 : 1, total ? Red : Ink, SKTextAlign.Right, total ? 5.8f : step);
            right = Math.Max(label, money);
        }
        return Math.Max(left, right);
    }

    private float Summary(float y)
    {
        if (Small) return SmallSummary(y);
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
            if (Small)
            {
                Text(label, x, y + 4.8f, 84, 9.5f, 1, Ink, SKTextAlign.Center);
                Text("Ký và ghi rõ họ tên", x, y + 8.8f, 84, 9, 2, Soft, SKTextAlign.Center);
                float line = y + (Dense ? 26 : 29);
                Rule(line, Grey, .24f, x + 9.5f, 65);
                return Text(name, x, line + 4, 84, 9.5f, 1, Ink, SKTextAlign.Center, 4);
            }
            Text(label, x, y + 12, 84, 10.8f, 1, Ink, SKTextAlign.Center);
            Text("Ký và ghi rõ họ tên", x, y + 18, 84, 9.6f, 2, Soft, SKTextAlign.Center);
            Rule(y + 50, Grey, .24f, x + 9.5f, 65);
            return Text(name, x, y + 56, 84, 10.7f, 1, Ink, SKTextAlign.Center);
        }
        if (sale.Handover)
            return Math.Max(One(14, "NGƯỜI NHẬN MÁY", ""), One(112, "NGƯỜI BÀN GIAO", ""));
        return Math.Max(One(14, "KHÁCH HÀNG", sale.Customer), One(112, "NGƯỜI LẬP PHIẾU", sale.Issuer));
    }

    private void Footer(int index, int count)
    {
        if (Small)
        {
            Accent(270);
            // The full company and site were already printed in the first-page header.
            var thanks = $"Cảm ơn Quý khách đã lựa chọn {sale.Company}!";
            if (thanks.Contains('\n') || thanks.Contains('\r') || Font(9.5f, 1).MeasureText(thanks) > 126 * Dots)
                thanks = sale.Handover ? "Cảm ơn Quý khách đã sử dụng dịch vụ!" : "Cảm ơn Quý khách đã mua hàng!";
            Text(thanks, 14, 275, 126, 9.5f, 1, Red);
            if (sale.Website is { } site && !site.Contains('\n') && !site.Contains('\r') &&
                Font(9, 1).MeasureText(site) <= 54 * Dots)
                Text(site, 142, 275, 54, 9, 1, Ink, SKTextAlign.Right);
            Text(Help, 14, 280, 143, 9, 0, Soft);
            Text($"Trang {index} / {count}", 157, 280, 39, 9, 0, Soft, SKTextAlign.Right);
            return;
        }
        Accent(262);
        var end = Math.Max(Text($"Cảm ơn Quý khách đã lựa chọn {sale.Company}!", 14, 270.5f, 127, 11, 1, Red),
            Text(sale.Website, 142, 270.5f, 54, 10.5f, 1, Ink, SKTextAlign.Right));
        Text(Help, 14, end + 1.7f, 143, 9.6f, 0, Soft);
        Text($"Trang {index} / {count}", 157, end + 1.7f, 39, 9.6f, 0, Soft, SKTextAlign.Right);
    }

    private sealed record Sheet(int From, int To, bool Summary, bool Sign);

    private List<Sheet> BestPlan()
    {
        List<Sheet>? best = null;
        Layout selected = Layout.Regular;
        foreach (var option in new[] { Layout.Regular, Layout.Compact, Layout.Dense })
        {
            layout = option;
            List<Sheet> candidate;
            try { candidate = Plan(); }
            catch (InvalidDataException) when (!Dense || best != null) { continue; }
            if (best != null && candidate.Count >= best.Count) continue;
            selected = option;
            best = candidate;
            if (best.Count == 1) break;
        }
        layout = selected;
        if (best == null) throw new InvalidDataException("Không thể chia trang A4.");
        // When a single item was moved with the total, try moving its neighbour too.
        if (best.Count < 2) return best;
        var last = best[^1];
        var prev = best[^2];
        if (last.Summary && last.Sign && last.To - last.From == 1 && prev.To - prev.From >= 3)
        {
            int from = last.From - 1;
            var y = Row(last.From, Row(from, Columns(Start(false))));
            if (Sign(Summary(y)) <= End)
            {
                best[^2] = prev with { To = from };
                best[^1] = last with { From = from };
            }
        }
        return best;
    }

    private List<Sheet> Plan()
    {
        List<Sheet> plan = [];
        int from = 0;
        while (true)
        {
            if (plan.Count >= 40) throw new InvalidDataException("Phiếu quá dài.");
            bool first = plan.Count == 0;
            var y = Start(first);
            if (y > End) throw new InvalidDataException("Thông tin đầu hóa đơn vượt khổ A4.");
            bool table = from < sale.Items.Length;
            if (table) y = Columns(y);
            if (y > End) throw new InvalidDataException("Tiêu đề bảng vượt khổ A4.");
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

    internal byte[] Pdf()
    {
        using var stream = new MemoryStream();
        using var pdf = SKDocument.CreatePdf(stream) ?? throw new InvalidDataException("Không thể tạo PDF.");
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
        var plan = BestPlan();
        var signatureHeight = Sign(0);
        for (int index = 0; index < plan.Count; index++)
        {
            var sheet = plan[index];
            canvas = pdf.BeginPage(210 * 72 / 25.4f, 297 * 72 / 25.4f);
            canvas.Scale(72f / 300);
            var y = Start(index == 0);
            if (sheet.From < sheet.To) y = Columns(y);
            for (int row = sheet.From; row < sheet.To; row++) y = Row(row, y);
            if (sheet.Summary) y = Summary(y);
            if (sheet.Sign)
            {
                float preferred = Small && sheet.To - sheet.From > 4 ? End - signatureHeight - 2 : 190;
                Sign(signatureHeight <= End - preferred ? Math.Max(y, preferred) : y);
            }
            Footer(index + 1, plan.Count);
            pdf.EndPage();
            canvas = null;
        }
        pdf.Close();
        if (stream.Length is < 100 or > 8_388_608)
            throw new InvalidDataException("Dung lượng PDF nằm ngoài giới hạn in.");
        return stream.ToArray();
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
