using System.Drawing.Printing;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace MTL.PrintAgent;

internal static class Renderer
{
    // Only physical queues installed locally by the operator. No job can
    // provide a file path, network destination, printer language or script.
    public static string[] Printers() => PrinterSettings.InstalledPrinters.Cast<string>()
        .Where(p => !p.StartsWith(@"\\") && !p.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase)
            && !p.Contains("PDF", StringComparison.OrdinalIgnoreCase) && !p.Contains("OneNote", StringComparison.OrdinalIgnoreCase)
            && !p.Equals("Fax", StringComparison.OrdinalIgnoreCase)).Take(50).ToArray();

    internal static void Print(Work job)
    {
        if (!Printers().Contains(job.Printer)) throw new InvalidDataException("Không tìm thấy máy in đã chọn trên Windows.");
        using var doc = new PrintDocument { PrintController = new StandardPrintController(), DocumentName = "MTL " + job.Id.ToString("N")[..8] };
        doc.PrinterSettings.PrinterName = job.Printer;
        if (!doc.PrinterSettings.IsValid || doc.PrinterSettings.PrinterName != job.Printer || doc.PrinterSettings.PrintToFile)
            throw new InvalidDataException("Hàng đợi máy in không khả dụng.");
        doc.PrinterSettings.Copies = 1;
        doc.DefaultPageSettings.Landscape = false;
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        if (job.Kind == "a4")
            doc.DefaultPageSettings.PaperSize = doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4)
                ?? throw new InvalidDataException("Máy không hỗ trợ giấy A4.");
        var paper = doc.DefaultPageSettings.PaperSize;
        float mm = paper.Width * .254f;
        bool valid = job.Kind switch {
            "a4" => Math.Abs(mm - 210) < 2,
            "bill" => mm is >= 70 and <= 81 && paper.Height * .254f >= 50,
            "label" => Math.Abs(mm - 50) < 1 && Math.Abs(paper.Height * .254f - 30) < 1,
            _ => false
        };
        if (!valid) throw new InvalidDataException("Sai khổ giấy mặc định trên Windows. Kiểm tra máy in và khổ giấy.");
        var area = doc.DefaultPageSettings.PrintableArea;
        int dpi = job.Kind == "a4" ? 300 : 203;
        int width = (int)(Math.Min(area.Width, paper.Width) * dpi / 100);
        int height = (int)(Math.Min(area.Height, paper.Height) * dpi / 100);
        if (width < 330 || height < 180) throw new InvalidDataException("Driver báo vùng in quá nhỏ.");
        if (job.Kind == "bill") { width = Math.Min(width, 575); height = Math.Min(height, 2350); }
        if (job.Kind == "a4") { width = Math.Min(width, 2480); height = Math.Min(height, 3507); }
        using var pages = Pages(job.Document, job.Kind, width, height).GetEnumerator();
        if (!pages.MoveNext()) throw new InvalidDataException("Phiếu trống.");
        doc.PrintPage += (_, e) => {
            var canvas = e.Graphics ?? throw new InvalidDataException("Không mở được trang in.");
            canvas.PageUnit = GraphicsUnit.Display;
            canvas.DrawImage(pages.Current, 0f, 0f, width * 100f / dpi, height * 100f / dpi);
            e.HasMorePages = pages.MoveNext();
        };
        doc.Print();
    }

    private static IEnumerable<Bitmap> Pages(Document doc, string kind, int w, int h)
    {
        if (kind == "label")
        {
            if (doc.Copies is < 1 or > 100 || doc.Labels.Length > 100 / doc.Copies) throw new InvalidDataException("Tối đa 100 tem.");
            foreach (var item in doc.Labels)
            {
                using var bitmap = new Bitmap(w, h);
                using var g = Graphics.FromImage(bitmap);
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                using var title = new Font("Arial", h * .083f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var price = new Font("Arial", h * .13f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var website = new Font("Arial", h * .085f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
                g.DrawString(item.Name, title, Brushes.Black, new RectangleF(8, 2, w - 16, h * .26f), center);
                g.DrawString(item.Price, price, Brushes.Black, new RectangleF(8, h * .27f, w - 16, h * .18f), center);
                Barcode.Draw(item.Sku, w, (x, pixels) => g.FillRectangle(Brushes.Black, x, (int)(h * .48), pixels, (int)(h * .32)));
                g.DrawString("mytholaptop.vn", website, Brushes.Black, new RectangleF(4, h * .80f, w - 8, h * .17f), center);
                for (int i = 0; i < doc.Copies; i++) yield return bitmap;
            }
            yield break;
        }
        bool bill = kind == "bill";
        int pad = bill ? 14 : 90;
        float size = bill ? 24 : 43;
        using var normal = new Font("Arial", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bold = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel);
        using var titleFont = new Font("Arial", size * 1.25f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var right = new StringFormat { Alignment = StringAlignment.Far };
        using var centerFormat = new StringFormat { Alignment = StringAlignment.Center };
        int index = 0;
        string? rest = null;
        for (int page = 1; index < doc.Lines.Length; page++)
        {
            if (page > 40) throw new InvalidDataException("Phiếu quá dài. Kiểm tra các trang đã in.");
            using var bitmap = new Bitmap(w, h);
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.White);
            g.TextRenderingHint = bill ? TextRenderingHint.SingleBitPerPixelGridFit : TextRenderingHint.AntiAliasGridFit;
            float y = pad;
            if (page > 1)
            {
                g.DrawString(doc.Reference + " · Trang " + page, normal, Brushes.Black, pad, y);
                y += size * 2;
            }
            while (index < doc.Lines.Length)
            {
                var row = doc.Lines[index];
                var font = row.Style switch { "title" => titleFont, "bold" or "heading" => bold, _ => normal };
                var text = rest ?? row.Text;
                float amount = row.Amount == null ? 0 : g.MeasureString(row.Amount, font).Width + 12;
                float width = w - 2 * pad - amount;
                if (width < size * 2) throw new InvalidDataException("Số tiền vượt chiều rộng giấy.");
                var space = new SizeF(width, h - pad - y - size * .65f);
                if (space.Height < size * 2) break;
                using var format = new StringFormat { Alignment = row.Style is "title" or "center" ? StringAlignment.Center : StringAlignment.Near,
                    FormatFlags = StringFormatFlags.LineLimit };
                var measured = g.MeasureString(text, font, space, format, out int count, out _);
                if (count <= 0) throw new InvalidDataException("Không thể dàn trang phiếu.");
                if (count < text.Length && y > pad + size * 3 && g.MeasureString(text, font, (int)width).Height < h - 2 * pad - size * 4) break;
                if (row.Style == "heading") { g.DrawLine(Pens.Black, pad, y, w - pad, y); y += size * .5f; }
                g.DrawString(text[..count], font, Brushes.Black, new RectangleF(pad, y, width, measured.Height + 1), format);
                if (row.Amount != null && rest == null) g.DrawString(row.Amount, font, Brushes.Black, w - pad, y, right);
                y += measured.Height + size * (row.Style is "heading" or "title" ? .48f : .22f);
                if (count < text.Length) { rest = text[count..]; break; }
                index++;
                rest = null;
            }
            yield return bitmap;
        }
    }

    internal static void Preview(string folder)
    {
        Directory.CreateDirectory(folder);
        var doc = new Document("MTL-123", [new("MỸ THO LAPTOP", "title"), new("HÓA ĐƠN BÁN HÀNG", "title"),
            new("Khách hàng: Nguyễn Minh An", "bold"), new("Máy tính Dell Latitude 7420 • 16GB RAM • 512GB SSD", "body"),
            new("1 Cái × 12.345.000 đ", "body", "12.345.000 đ"), new("Tổng cộng", "heading", "12.345.000 đ")],
            [new("HP 240 G8 | Core i3 1005G1 | Ram 8GB | SSD 256GB | 14 inch FHD", "WOO-7201", "5.490.000 đ")]);
        foreach (var (kind, w, h) in new[] { ("label", 400, 240), ("bill", 575, 540), ("a4", 2300, 3300) })
            foreach (var page in Pages(doc, kind, w, h)) page.Save(Path.Combine(folder, kind + ".png"), ImageFormat.Png);
        var many = doc with { Lines = Enumerable.Repeat(doc.Lines, 8).SelectMany(x => x).ToArray() };
        if (Pages(many, "bill", 575, 540).Count() < 2) throw new InvalidDataException();
    }
}
