using MTL.Api.Controllers;
using MTL.Infrastructure.Persistence;
using MTL.PrintAgent;
using MTL.Printing;
using SkiaSharp;
using System.Globalization;

namespace MTL.Api.Printing;

internal sealed class QuoteRenderer(string number, QuoteVersion revision, Quoted data, bool draft) : A4Canvas
{
    private enum Layout { Regular, Compact, Dense }
    private Layout layout;
    private bool Dense => layout == Layout.Dense;
    private float Step => layout switch { Layout.Regular => 4.6f, Layout.Compact => 4.1f, _ => 3.85f };
    private float Padding => layout switch { Layout.Regular => 3.8f, Layout.Compact => 2.8f, _ => 1.7f };
    private const float Bottom = 266;
    private const SKTextAlign Right = SKTextAlign.Right, Center = SKTextAlign.Center;
    private static readonly float[] Edges = [14,23,99,117,129,139,166,196];
    private static readonly string[] Labels = ["STT","HÀNG HÓA / DỊCH VỤ","BH","ĐVT","SL","ĐƠN GIÁ","THÀNH TIỀN"];
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static string Vnd(decimal n) => n.ToString("N0", Vi) + " đ";
    private QuoteForm Form => data.Form;
    private string Author => data.Author ?? "—";
    private string Version => $"BẢN {revision.Version:00}" + (draft ? " · NHÁP" : "");
    private static string Join(params string?[] fields) => string.Join(" · ", fields.Where(s => !string.IsNullOrWhiteSpace(s)));

    private float Header(bool first)
    {
        if (!first)
        {
            Text("BÁO GIÁ   " + Version, 14, 16, 104, 11, 1);
            Text(number, 120, 16, 76, 11, 1, Ink, Right);
            return Table(20);
        }
        if (logo != null && canvas != null)
        {
            float k = 20 * Dots / Math.Max(logo.Width, logo.Height);
            canvas.DrawBitmap(logo, SKRect.Create(14 * Dots, 11 * Dots, logo.Width*k, logo.Height*k));
        }
        var x = logo == null ? 14 : 38;
        var y = Text(data.Company, x, 15, 136-x, 14, 1, leading:5.7f);
        y = Text(data.Address, x, y, 136-x, 9, leading:4.1f);
        y = Text(data.Hotline, x, y, 136-x, 9, leading:4.1f);
        y = Text(SaleA4.ContactLine(data.Website, data.Email), x, y, 136-x, 9, 1, Red, leading:4);
        DrawCode(Barcode.InvoicePattern(number));
        Text(number, 140, 31, 56, 10, 1, Ink, Center);
        y = Math.Max(y, 35);
        Accent(y);
        y += 7.5f;
        Text("BÁO GIÁ",14,y,32,16,1);
        Text(Version,46,y,36,9,1,draft ? Red : Soft);
        Text($"Ngày lập   {revision.Issued:dd/MM/yyyy}",82,y,48,10,0,Soft);
        y = Text($"Hiệu lực đến hết {revision.Until:dd/MM/yyyy}",130,y,66,10,1,Red,Right) + 3;
        Text("KHÁCH HÀNG",14,y,68,9,1,Soft);
        Text("ĐIỆN THOẠI",89,y,44,9,1,Soft);
        Text("NGƯỜI LẬP",140,y,56,9,1,Soft);
        y += 5;
        var end = Text(Form.Customer,14,y,71,10,1);
        end = Math.Max(end, Text(string.IsNullOrWhiteSpace(Form.Phone) ? "—" : Form.Phone,89,y,46,10,1));
        end = Math.Max(end, Text(Author,140,y,56,10,1));
        Rule(y-7, Grey, end-y+4, 85.8f, .23f);
        Rule(y-7, Grey, end-y+4, 137, .23f);
        end = Text(Join(Form.Contact, string.IsNullOrWhiteSpace(Form.TaxCode) ? null : "MST "+Form.TaxCode, Form.Address),
            14, end, 182, 9, 0, Soft);
        return Table(end+1);
    }

    private static float Width(int col) => Edges[col+1]-Edges[col]-1;
    private static SKTextAlign Align(int col) => col >= 5 ? Right : col == 1 ? SKTextAlign.Left : Center;

    private float Table(float y)
    {
        Rule(y, 0xffeef2f6, 7.5f);
        Rule(y, Ink);
        for (int col=0; col<Labels.Length; col++)
            Text(Labels[col], Edges[col]+.5f, y+5, Width(col), 8.5f, 1, Ink, Align(col));
        Rule(y+7.5f);
        return y+7.5f;
    }

    private record Cell(int Column, int Line, string Value, float Size, int Style, uint Color);
    private record Row(int Index, List<Cell> Cells, int Lines);
    private Row Measure(QuoteItem item, int index)
    {
        var cells = new List<Cell>();
        var next = new int[7];
        void Add(int column, string? text, float size, int style = 0, uint color = Ink)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (column >= 5)
                while (size > 8.5f && Font(size,style).MeasureText(text) > Width(column)*Dots) size -= .25f;
            foreach (var part in Wrap(text, Font(size,style), Width(column)))
                cells.Add(new(column, next[column]++, part, size, style, color));
        }
        var parts = item.Name.Split(" | ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var config = parts.Skip(1).Concat((item.Configuration ?? "").Split([" | ", " · "],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.OrdinalIgnoreCase);
        var size = Dense ? 9 : 9.5f;
        Add(0, (index+1).ToString(), size);
        Add(1, parts.FirstOrDefault() ?? item.Name, Dense ? 9.5f : 10, 1);
        Add(1, string.Join(" · ", config), layout == Layout.Regular ? 9 : 8.5f, 0, Soft);
        Add(1, item.Note, 8.5f, 0, Soft);
        if (item.Discount > 0) Add(1, "Giảm dòng −"+Vnd(item.Discount), 8.5f, 1, Red);
        Add(2, item.Warranty, size);
        Add(3, item.Unit, size);
        Add(4, item.Quantity.ToString("0.##", Vi), size);
        Add(5, Vnd(item.Price), size);
        Add(6, Vnd(item.Quantity*item.Price-item.Discount), size, 1);
        return new(index, cells, next.Max());
    }

    private float Summary(float y)
    {
        Rule(y, Ink);
        y += 6;
        var left = Text("SỐ TIỀN BẰNG CHỮ",14,y,94,9,1,Soft);
        left = Text(SalePrintModel.Words(data.Total),14,left,94,10);
        left = Text(Form.Terms?.ReplaceLineEndings(" "),14,left+2,94,9,0,Soft);
        left = Text("Báo giá chưa giữ hàng.",14,left,94,9,0,Soft);
        void Amount(string label, decimal amount, bool total = false)
        {
            var end = Text(label,112,y,40,total ? 10 : 9.5f,total ? 1 : 0);
            y = Math.Max(end, Text(Vnd(amount),153,y,43,total ? 12 : 10,total ? 1 : 0,total ? Red : Ink,Right)) + 1.2f;
        }
        Amount("Tiền hàng",data.Subtotal);
        if (Form.Discount > 0) Amount("Giảm giá",Form.Discount);
        foreach (var offer in data.Offers) Amount(offer.Name,offer.Amount);
        Rule(y-3, Grey, .2f,112,84);
        y += 2;
        Amount("TỔNG BÁO GIÁ",data.Total,true);
        Rule(y-2, Grey,.2f,112,84);
        y = Math.Max(y,left) + (Dense ? 2 : 5);
        Rule(y);
        for (int i=0; i<2; i++)
        {
            float x = 14 + i*94;
            Text(i == 0 ? "KHÁCH HÀNG" : "NGƯỜI LẬP BÁO GIÁ",x,y+7,88,10,1,Ink,Center);
            Text("Ký và ghi rõ họ tên",x,y+12,88,9,2,Soft,Center);
            Rule(y+(Dense ? 28 : 35),Grey,.2f,x+16,56);
        }
        return Text(Author,108,y+(Dense ? 33 : 40),88,10,1,Ink,Center);
    }

    private record Slice(Row Row, int Offset, int Count);
    private sealed class Sheet
    {
        public List<Slice> Rows { get; } = [];
        public bool Last { get; set; }
    }
    private float Height(Slice slice) => (slice.Count + (slice.Offset > 0 ? 1 : 0))*Step + Padding;
    private List<Sheet> Plan()
    {
        var rows = Form.Lines.Select(Measure).ToArray();
        var pages = new List<Sheet> { new() };
        var start = Header(false);
        var y = Header(true);
        var summary = Summary(0);
        if (start+summary > Bottom || y > Bottom) throw new InvalidDataException("Thông tin công ty hoặc điều kiện giao quá dài.");
        foreach (var row in rows)
        {
            int offset = 0;
            while (offset < row.Lines)
            {
                var slice = new Slice(row, offset, row.Lines-offset);
                if (y+Height(slice) > Bottom && pages[^1].Rows.Count > 0)
                {
                    pages.Add(new());
                    y = start;
                }
                var capacity = (int)((Bottom-y-Padding)/Step) - (offset > 0 ? 1 : 0);
                if (capacity < 1) throw new InvalidDataException("Rút gọn thông tin đầu trang.");
                slice = slice with { Count = Math.Min(capacity, slice.Count) };
                pages[^1].Rows.Add(slice);
                y += Height(slice);
                offset += slice.Count;
            }
        }
        if (y+summary > Bottom)
        {
            var previous = pages[^1].Rows;
            var last = new Sheet();
            y = start;
            while (previous.Count > 1 && y+Height(previous[^1])+summary <= Bottom)
            {
                y += Height(previous[^1]);
                last.Rows.Insert(0,previous[^1]);
                previous.RemoveAt(previous.Count-1);
            }
            pages.Add(last);
        }
        pages[^1].Last = true;
        return pages;
    }

    private byte[] Build()
    {
        List<Sheet>? best = null;
        var chosen = Layout.Regular;
        foreach (var candidate in Enum.GetValues<Layout>())
        {
            layout = candidate;
            List<Sheet> plan;
            try { plan = Plan(); }
            catch (InvalidDataException) when (!Dense || best != null) { continue; }
            if (best != null && best.Count <= plan.Count) continue;
            best = plan;
            chosen = candidate;
            if (best.Count == 1) break;
        }
        layout = chosen;
        using var stream = new MemoryStream();
        using var pdf = SKDocument.CreatePdf(stream);
        int page = 0;
        foreach (var sheet in best!)
        {
            canvas = pdf.BeginPage(210*72/25.4f,297*72/25.4f);
            canvas.Scale(72f/300);
            float y = Header(++page == 1);
            foreach (var slice in sheet.Rows)
            {
                float baseline = y + Step + Padding/2 - .8f;
                if (slice.Offset > 0)
                {
                    Text($"Dòng {slice.Row.Index+1} (tiếp)",23,baseline,75,9,1,Soft);
                    baseline += Step;
                }
                foreach (var cell in slice.Row.Cells)
                {
                    int line = cell.Line - slice.Offset;
                    if (line < 0 || line >= slice.Count) continue;
                    var col = cell.Column;
                    Text(cell.Value, Edges[col]+.5f,baseline+line*Step,Width(col),cell.Size,cell.Style,cell.Color,Align(col));
                }
                y += Height(slice);
                Rule(y);
            }
            if (sheet.Last) Summary(y);
            Accent(273);
            Text("Cảm ơn Quý khách đã lựa chọn " + data.Company + "!",14,279,113,9,1,Red);
            Text(data.Website,128,279,68,9,1,Ink,Right);
            Text($"Trang {page} / {best.Count}",128,289,68,9,0,Soft,Right);
            pdf.EndPage();
            canvas = null;
        }
        pdf.Close();
        return stream.ToArray();
    }

    public static byte[] Render(string number, QuoteVersion v, Quoted data, bool draft)
    {
        using var r = new QuoteRenderer(number, v, data, draft);
        if (data.Logo != null) r.logo = SKBitmap.Decode(Convert.FromBase64String(data.Logo));
        return r.Build();
    }
}
