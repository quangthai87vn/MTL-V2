using MTL.Api.Controllers;
using MTL.Infrastructure.Persistence;
using SkiaSharp;
using System.Globalization;

namespace MTL.Api.Printing;

internal sealed class QuoteRenderer(string number, QuoteVersion revision, Quoted data, bool draft) : A4Canvas
{
    private const uint Paper = 0xfff3f6fa, Rose = 0xffffeff0, White = 0xffffffff;
    private const SKTextAlign Right = SKTextAlign.Right;
    private static string Vnd(decimal value) => value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"));
    private string Version => $"BẢN {revision.Version:00}";
    private QuoteForm Form => data.Form;

    private float Header(bool first)
    {
        Rule(0, Red, 2, 0, 210);
        if (logo != null)
        {
            float scale = Math.Min(19f / logo.Width, 14f / logo.Height);
            canvas?.DrawBitmap(logo, SKRect.Create(14 * Dots, 8 * Dots, logo.Width * scale * Dots, logo.Height * scale * Dots));
        }
        var x = logo == null ? 14 : 37;
        var y = Text(data.Company, x, 14, 133 - x, 12, 1);
        y = Text(string.Join("   ·   ", new[] {data.Website, data.Hotline}.Where(t => !string.IsNullOrWhiteSpace(t))), x, y, 133 - x, 9, 0, Soft);
        Rule(9, Rose, 10, 139, 57);
        Text((draft ? "NHÁP  ·  " : "") + Version, 139, 15.5f, 57, 10, 1, Red, SKTextAlign.Center);
        y = Math.Max(y, 26);
        Rule(y);
        Text("BÁO GIÁ", 14, y + 12, 80, 22, 1);
        Text(number, 104, y + 10, 92, 13, 1, Red, Right);
        Text($"Ngày lập {revision.Issued:dd/MM/yyyy}", 110, y + 17, 86, 9, 0, Soft, Right);
        y += 23;
        if (!first) return y;
        var customer = string.Join(" · ", new[] { Form.Contact, Form.Phone, Form.TaxCode == null ? null : "MST " + Form.TaxCode }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        float Info() {
            var next = Text(Form.Customer, 19, y + 14, 102, 11, 1);
            next = Text(customer, 19, next, 102, 9, 0, Soft);
            return Text(Form.Address, 19, next, 102, 9, 0, Soft);
        }
        var live = canvas;
        canvas = null;
        var h = Math.Max(26, Info() - y + 2);
        canvas = live;
        Rule(y, Paper, h);
        Text("KÍNH GỬI", 19, y + 7, 95, 8, 1, Soft);
        Info();
        Text("HIỆU LỰC BÁO GIÁ", 129, y + 7, 62, 8, 1, Soft);
        Text($"Đến hết {revision.Until:dd/MM/yyyy}", 129, y + 14, 62, 11, 1);
        Text("Đơn vị tiền tệ   VND", 129, y + 20, 62, 9, 0, Soft);
        return Text("Trân trọng gửi Quý khách báo giá theo cấu hình và số lượng dưới đây.", 14, y + h + 9, 182, 10) + 3;
    }

    private float Table(float y)
    {
        Rule(y, Ink, 11);
        Text("#", 17, y+7, 8, 9, 1, White);
        Text("Sản phẩm và cấu hình", 27, y+7, 60, 9, 1, White);
        Text("Bảo hành", 94, y+7, 25, 9, 1, White);
        Text("SL", 119, y+7, 13, 9, 1, White, Right);
        Text("Đơn giá", 133, y+7, 29, 9, 1, White, Right);
        Text("Thành tiền", 163, y+7, 30, 9, 1, White, Right);
        return y+11;
    }

    private float Row(float y, int index)
    {
        var l = Form.Lines[index];
        var start = y + 7;
        Text($"{index+1:00}", 16, start, 10, 9, 0, Soft);
        var end = Text(l.Name, 27, start, 65, 10, 1);
        end = Text(l.Configuration, 27, end, 65, 9, 0, Soft);
        end = Text(l.Note, 27, end, 65, 9, 0, Soft);
        if (l.Discount > 0) end = Text($"Giảm dòng −{Vnd(l.Discount)} đ", 27, end, 65, 9, 1, Red);
        end = Math.Max(end, Text(l.Warranty, 94, start, 23, 9));
        end = Math.Max(end, Text(l.Quantity.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN")), 117, start, 15, 9, 1, Ink, Right));
        end = Math.Max(end, Text(l.Unit, 117, start+5, 15, 8, 0, Soft, Right));
        var total = l.Quantity*l.Price-l.Discount;
        Text(Vnd(l.Price), 133, start, 29, l.Price >= 1000000000 ? 8 : 9, 0, Ink, Right);
        Text(Vnd(total), 163, start, 30, total >= 1000000000 ? 8 : 10, 1, Ink, Right);
        Rule(end+2);
        return end+2;
    }

    private float Summary(float y)
    {
        y += 10;
        Text("ĐIỀU KIỆN GIAO HÀNG", 14, y, 78, 9, 1, Soft);
        var left = Text("Báo giá chưa giữ hàng. Cần xác nhận tình trạng hàng và thời gian giao khi đặt mua.", 14, y+7, 78, 10);
        left = Text(Form.Terms, 14, left, 78, 10);
        void Amount(string name, decimal n) {
            Text(Vnd(n) + " đ", 155, y, 38, 10, 1, Ink, Right);
            y = Text(name, 101, y, 53, 9, 0, Soft) + 3;
        }
        Amount("Tiền hàng sau giảm dòng", data.Subtotal);
        if (Form.Discount > 0) Amount("Giảm giá đơn hàng", -Form.Discount);
        foreach (var offer in data.Offers) Amount(offer.Name, -offer.Amount);
        Rule(y-3, Rose, 14, 99, 97);
        Text("TỔNG BÁO GIÁ", 103, y+6, 40, 9, 1, Red);
        Text(Vnd(data.Total) + " đ", 143, y+6, 50, data.Total >= 1000000000 ? 12 : 15, 1, Red, Right);
        y = Math.Max(left, y+13)+4;
        Rule(y);
        Text("Bằng chữ", 14, y+8, 23, 9, 1, Soft);
        y = Text(SalePrintModel.Words(data.Total), 38, y+8, 158, 10, 1);
        y = Text($"Khi đặt hàng, vui lòng cung cấp mã {number} / {Version}.", 14, y+5, 182, 9);
        Text("Xác nhận của khách hàng", 14, y+11, 89, 10, 1, Ink, SKTextAlign.Center);
        Text("Ký và ghi rõ họ tên nếu đồng ý", 14, y+17, 89, 9, 0, Soft, SKTextAlign.Center);
        var end = Text("Đại diện " + data.Company, 107, y+11, 89, 10, 1, Ink, SKTextAlign.Center);
        return Text("Bộ phận kinh doanh", 107, end+1, 89, 9, 0, Soft, SKTextAlign.Center)+14;
    }

    public static byte[] Render(string number, QuoteVersion v, Quoted data, bool draft)
    {
        using var r = new QuoteRenderer(number, v, data, draft);
        if (data.Logo != null) r.logo = SKBitmap.Decode(Convert.FromBase64String(data.Logo));
        return r.Build();
    }

    private byte[] Build()
    {
        var pages = new List<(int From,int To,bool Summary)>();
        int from = 0;
        var y = Table(Header(true));
        for (int j = 0; j < Form.Lines.Length; j++)
        {
            if (Row(y,j) > 276) {
                pages.Add((from,j,false));
                from = j;
                y = Table(Header(false));
            }
            y = Row(y,j);
            if (y > 276) throw new InvalidDataException("Rút gọn cấu hình sản phẩm.");
        }
        if (Summary(y) > 276) {
            // Keep the last items with the signatures whenever they fit.
            int split = Form.Lines.Length;
            var lastY = Table(Header(false));
            while (split > from + 1)
            {
                var proposed = Row(lastY, split - 1);
                if (Summary(proposed) > 276) break;
                lastY = proposed;
                split--;
            }
            pages.Add((from,split,false));
            from = split;
            if (Summary(Header(false)) > 276) throw new InvalidDataException("Rút gọn điều kiện giao hàng.");
        }
        pages.Add((from,Form.Lines.Length,true));
        using var stream = new MemoryStream();
        using var pdf = SKDocument.CreatePdf(stream);
        for (int i = 0; i < pages.Count; i++)
        {
            canvas = pdf.BeginPage(210*72/25.4f,297*72/25.4f);
            canvas.Scale(72f/300);
            y = Header(i == 0);
            var page = pages[i];
            if (page.From < page.To) y = Table(y);
            for (int j = page.From; j < page.To; j++) y = Row(y,j);
            if (page.Summary) Summary(y);
            Rule(281);
            Text($"{number} / {revision.Version:00}    •    {i+1} / {pages.Count}",14,288,182,9,1,Soft,Right);
            pdf.EndPage();
            canvas = null;
        }
        pdf.Close();
        return stream.ToArray();
    }
}
