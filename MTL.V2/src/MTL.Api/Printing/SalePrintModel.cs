using System.Globalization;
using MTL.Api.Controllers;
using MTL.Domain.Sales;
using MTL.PrintAgent;
using MTL.Printing;
using SkiaSharp;

namespace MTL.Api.Printing;

public static class SalePrintModel
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static SaleA4 Create(SalesInvoiceDetails invoice, bool includeLogo)
    {
        if (invoice.Type != SalesInvoiceType.Sale) throw new ArgumentException("Expected Sale.", nameof(invoice));
        var company = invoice.Company;
        var site = company.Website?.Trim().TrimEnd('/');
        if (Uri.TryCreate(site, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
            site = url.Host + url.AbsolutePath.TrimEnd('/');
        // LineTotal already includes its own line discount. SalesController.ToDetailsAsync
        // supplies discounts from either the applied rows or the legacy promotion/voucher
        // fields. Never sum both sources or treat the old DiscountAmount as a payment.
        var goods = invoice.Lines.Count == 0 ? invoice.Subtotal : invoice.Lines.Sum(line => line.LineTotal);
        var discount = invoice.Discounts.Where(d => d.Amount > 0m).Sum(d => d.Amount);
        var amounts = new List<SaleAmount> {
            new("Tiền hàng", PrintForms.Money(goods)),
            new("Giảm giá", discount > 0m ? "−" + PrintForms.Money(discount) : PrintForms.Money(0m))
        };
        if (invoice.TaxAmount != 0) amounts.Add(new("Thuế", PrintForms.Money(invoice.TaxAmount)));
        amounts.Add(new("TỔNG CỘNG", PrintForms.Money(invoice.TotalAmount), "total"));

        // Financial Core already reports posted receipts NET of refunds. Legacy
        // installment invoices could include planned installments in PaidAmount.
        var legacySchedule = !invoice.SaleWizardEnabled && invoice.Payments.Any(p => p.IsScheduled);
        var paid = legacySchedule
            ? Math.Max(0m, invoice.Payments.Where(p => !p.IsScheduled).Sum(p => p.IsRefund ? -p.Amount : p.Amount))
            : invoice.PaidAmount;
        var closed = invoice.SalesOrderStatus is SalesOrderStatus.Returned or SalesOrderStatus.Cancelled
            || invoice.Status is InvoiceStatus.Cancelled or InvoiceStatus.Refunded
            || invoice.PaymentStatus == DocumentPaymentStatus.Refunded;
        var due = closed ? 0m : Math.Max(0m, invoice.TotalAmount - paid);
        if (invoice.RefundedAmount > 0) amounts.Add(new("Đã hoàn", PrintForms.Money(invoice.RefundedAmount)));
        amounts.Add(new(invoice.RefundedAmount > 0 ? "Thực thu" : "Đã thu", PrintForms.Money(paid)));
        if (!closed && paid > invoice.TotalAmount)
            amounts.Add(new("Thu dư", PrintForms.Money(paid - invoice.TotalAmount)));
        amounts.Add(new("Còn phải thu", PrintForms.Money(due), "due"));

        var mismatch = goods - discount + invoice.TaxAmount != invoice.TotalAmount
            || invoice.Discounts.Any(d => d.Amount < 0m) || paid < 0m
            || (!legacySchedule && due != invoice.OutstandingAmount);
        var status = !closed && mismatch ? "CẦN ĐỐI SOÁT"
            : PaymentLabel(invoice with { PaidAmount = paid, OutstandingAmount = due });
        var offers = invoice.Discounts.Select(d =>
        {
            var prefix = d.Source == SalesDiscountSource.Voucher && !string.IsNullOrWhiteSpace(d.Code)
                ? $"Voucher {d.Code} · " : "";
            return $"{prefix}{d.Name} · {PrintForms.Money(d.Amount)}";
        }).ToArray();
        return new(1, invoice.Number, Barcode.InvoicePattern(invoice.Number),
            invoice.InvoiceDateUtc.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy   ·   HH:mm", Vi),
            status, status == "ĐÃ THANH TOÁN", company.Name.Trim(), company.Address?.Trim(),
            company.Phone?.Trim(), site, includeLogo ? Logo(company.LogoDataUrl) : null,
            invoice.CustomerName, invoice.CustomerPhone, invoice.CustomerAddress, invoice.Issuer.Name,
            invoice.PrintNotes, invoice.Lines.Select(Item).ToArray(), offers, Words(invoice.TotalAmount), amounts.ToArray(),
            Email: company.Email?.Trim());
    }

    private static SaleItem Item(SalesInvoiceLineItem line)
    {
        var parts = line.ProductName.Split(" | ", 2, StringSplitOptions.TrimEntries);
        var split = parts.Length == 2 && parts.All(x => x.Length > 0);
        var warranty = line.WarrantyPeriod?.Trim();
        if (!string.IsNullOrEmpty(warranty) && warranty != "Không BH" &&
            !warranty.StartsWith("Bảo hành", StringComparison.OrdinalIgnoreCase)) warranty = "Bảo hành " + warranty;
        return new(split ? parts[0] : line.ProductName, split ? parts[1].Replace(" | ", "  ·  ") : null,
            warranty, line.UnitName, line.Quantity.ToString("0.###", Vi),
            PrintForms.Money(line.UnitPrice), PrintForms.Money(line.LineTotal));
    }

    private static string PaymentLabel(SalesInvoiceDetails i)
    {
        if (i.SalesOrderStatus == SalesOrderStatus.Cancelled || i.Status == InvoiceStatus.Cancelled) return "ĐÃ HỦY";
        if (i.SalesOrderStatus == SalesOrderStatus.Returned || i.Status == InvoiceStatus.Refunded || i.PaymentStatus == DocumentPaymentStatus.Refunded)
            return i.SalesOrderStatus == SalesOrderStatus.Returned && i.RefundedAmount == 0 ? "ĐÃ TRẢ HÀNG" : "ĐÃ HOÀN TIỀN";
        if (i.RefundedAmount > 0) return i.PaidAmount > 0 ? "HOÀN MỘT PHẦN" : "ĐÃ HOÀN TIỀN";
        if (i.Status == InvoiceStatus.Draft) return "BẢN NHÁP";
        if (i.PaidAmount > i.TotalAmount) return "THU DƯ";
        if (i.TotalAmount == 0) return "MIỄN PHÍ";
        if (i.PaymentStatus == DocumentPaymentStatus.Paid && i.PaidAmount >= i.TotalAmount &&
            i.OutstandingAmount == 0) return "ĐÃ THANH TOÁN";
        if (i.OutstandingAmount <= 0) return "CẦN ĐỐI SOÁT";
        if (i.PaidAmount > 0) return i.SalesOrderStatus is SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery
            ? "ĐÃ ĐẶT CỌC" : "THU MỘT PHẦN";
        return i.SalesOrderStatus == SalesOrderStatus.Delivered ? "CÒN NỢ" : "CHƯA THANH TOÁN";
    }

    private static string? Logo(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 12_000_000 ||
            !data.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        var comma = data.IndexOf(',');
        if (comma < 0 || !data[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var bytes = SKData.CreateCopy(Convert.FromBase64String(data[(comma + 1)..]));
            using var codec = SKCodec.Create(bytes);
            if (codec == null || (long)codec.Info.Width * codec.Info.Height > 16_000_000) return null;
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap == null) return null;
            foreach (var size in new[] { 320, 192, 112 })
            {
                var scale = Math.Min(1d, (double)size / Math.Max(bitmap.Width, bitmap.Height));
                using var small = bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)),
                    Math.Max(1, (int)(bitmap.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear));
                using var png = small?.Encode(SKEncodedImageFormat.Png, 100);
                if (png is { Size: <= 80000 }) return Convert.ToBase64String(png.ToArray());
            }
        }
        catch (FormatException) { return null; }
        return null;
    }

    private static string Words(decimal amount)
    {
        string[] digit = ["không", "một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín"];
        string[] scale = ["", "nghìn", "triệu"];
        var n = Math.Round(Math.Max(amount, 0), 0, MidpointRounding.AwayFromZero);
        if (n == 0) return "Không đồng.";
        var groups = new Stack<int>();
        while (n > 0) { groups.Push((int)(n % 1000)); n = decimal.Truncate(n / 1000); }
        var words = new List<string>();
        while (groups.TryPop(out var part))
        {
            if (part == 0) continue;
            int hundreds = part / 100, tens = part / 10 % 10, ones = part % 10;
            if (hundreds != 0 || words.Count > 0) words.Add(digit[hundreds] + " trăm");
            if (tens > 1) words.Add(digit[tens] + " mươi");
            else if (tens == 1) words.Add("mười");
            else if (ones > 0 && words.Count > 0) words.Add("lẻ");
            if (ones > 0) words.Add(ones == 1 && tens > 1 ? "mốt" : ones == 5 && tens > 0 ? "lăm" : digit[ones]);
            if (groups.Count % 3 != 0) words.Add(scale[groups.Count % 3]);
            for (int k = groups.Count / 3; k > 0; k--) words.Add("tỷ");
        }
        var text = string.Join(' ', words);
        return char.ToUpper(text[0], Vi) + text[1..] + " đồng.";
    }
}
