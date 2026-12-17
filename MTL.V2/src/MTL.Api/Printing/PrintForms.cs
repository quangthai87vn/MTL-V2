using System.Globalization;
using MTL.Api.Controllers;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Printing;

namespace MTL.Api.Printing;

public static class PrintForms
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");
    public static string Money(decimal value) => value.ToString("N0", Vietnamese) + " đ";
    private static string Date(DateTimeOffset date) => date.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm", Vietnamese);
    public sealed record TradeInLine(string Name, decimal Quantity, string Unit, decimal Price, decimal Total);

    public static string RepairCode(Guid id) => "R:" + id.ToString("N")[^10..].ToUpperInvariant();

    public static PrintDocument RepairLabel(Guid id, string number, string customer, string? phone, int copies)
    {
        // The current agent draws a two-line heading above one prominent line.
        var contact = string.IsNullOrWhiteSpace(phone) ? "Chưa có SĐT" : phone.Trim();
        return new($"Tem sửa chữa · {number}", [],
            [new PrintLabel($"{number} · {customer}", RepairCode(id), contact)], copies);
    }

    public static PrintDocument TradeIn(string company, string number, DateTimeOffset received, TradeInReceiptStatus status,
        string customer, IReadOnlyList<TradeInLine> lines, decimal total)
    {
        var state = status switch {
            TradeInReceiptStatus.Completed => "ĐÃ HOÀN TẤT",
            TradeInReceiptStatus.Cancelled => "ĐÃ HỦY",
            _ => "ĐANG XỬ LÝ"
        };
        var rows = new List<PrintLine> {
            new(company, "title"), new("PHIẾU THU HÀNG", "heading"), new(number, "center"),
            new(state, "bold"), new("Ngày thu: " + Date(received)[..10]), new("Khách hàng: " + customer)
        };
        foreach (var line in lines)
        {
            rows.Add(new(line.Name, "bold"));
            rows.Add(new($"{line.Quantity.ToString("0.###", Vietnamese)} {line.Unit} × {Money(line.Price)}", "body", Money(line.Total)));
        }
        rows.Add(new("Tổng giá trị", "heading", Money(total)));
        rows.Add(new("Phiếu này không xác nhận thanh toán.", "center"));
        if (status != TradeInReceiptStatus.Cancelled) rows.Add(new("Khách hàng                   Người lập", "center"));
        return new(number, rows.ToArray(), []);
    }

    public static PrintDocument Invoice(SalesInvoiceDetails invoice, string kind = "bill")
    {
        var rows = new List<PrintLine> { new(invoice.Company.Name, "title") };
        void Add(string? text, string style = "body", string? amount = null)
        {
            if (!string.IsNullOrWhiteSpace(text)) rows.Add(new(text.Trim(), style, amount));
        }
        Add(invoice.Company.Address, "center");
        Add(invoice.Company.Phone, "center");
        Add(SaleA4.ContactLine(invoice.Company.Website, invoice.Company.Email), "center");
        var sale = invoice.Type == SalesInvoiceType.Sale
            ? SalePrintModel.Create(invoice, includeLogo: kind == "a4") : null;
        var machines = invoice.Repairs.Count > 0 ? invoice.Repairs : invoice.Repair == null ? [] : new[] { invoice.Repair };
        var stopped = machines.Any(m => m.Status == RepairStatus.Stopped ||
            m.Status == RepairStatus.Returned && m.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped));
        var title = invoice.Type != SalesInvoiceType.Repair ? "HÓA ĐƠN BÁN HÀNG" :
            invoice.RepairStatus == RepairStatus.Cancelled ? "PHIẾU ĐÃ HỦY" :
            stopped ? (invoice.DeliveredAtUtc.HasValue ? "PHIẾU TRẢ MÁY · NGỪNG SỬA" : "NGỪNG SỬA · CHỜ NHẬN") :
            machines.Count == 0 || machines.All(m => m.Status == RepairStatus.Received) ? "PHIẾU TIẾP NHẬN" :
            machines.All(m => m.Status is RepairStatus.Delivered or RepairStatus.Returned) ? "HÓA ĐƠN SỬA CHỮA" :
            machines.All(m => m.Status.ToString() is "Diagnosing" or "Quoted" or "AwaitingCustomerApproval" or "Repairing" or "InProgress" or "AwaitingParts") ? "PHIẾU BÁO GIÁ" : "PHIẾU SỬA CHỮA";
        Add(title, "title");
        Add(invoice.Number + " · " + Date(invoice.InvoiceDateUtc), "center");
        if (sale != null) Add(sale.Status, "center");
        Add("Khách hàng: " + invoice.CustomerName, "bold");
        Add(invoice.CustomerPhone);
        Add(invoice.CustomerAddress);
        Add("Người lập: " + invoice.Issuer.Name);
        if (invoice.ExpectedReturnAtUtc is { } due) Add("Dự kiến trả: " + Date(due));
        Add(invoice.PrintNotes);
        Add("HÀNG HÓA / DỊCH VỤ", "heading");
        if (stopped)
        {
            Add("Phí kiểm tra · " + string.Join(", ", machines.Select(m => m.DeviceModel)), "bold", Money(invoice.TotalAmount));
        }
        else
        {
            foreach (var machine in machines)
            {
                Add(machine.DeviceModel, "bold");
                if (machine.Services.Count == 0) Add("Sửa chữa", "body", Money(machine.EstimatedCost));
                foreach (var service in machine.Services)
                {
                    Add(service.Name, "body", Money(service.Amount));
                    Add(service.Notes);
                    if (!string.IsNullOrWhiteSpace(service.WarrantyPeriod)) Add("Bảo hành: " + service.WarrantyPeriod);
                }
            }
            foreach (var line in invoice.Lines.Where(x => machines.Count == 0 || x.Sku != "DICH-VU-SUA-CHUA"))
            {
                Add(line.ProductName, "bold");
                Add(line.Quantity.ToString("0.###", Vietnamese) + " " + line.UnitName + " × " + Money(line.UnitPrice), "body", Money(line.LineTotal));
                if (!string.IsNullOrWhiteSpace(line.WarrantyPeriod)) Add("Bảo hành: " + line.WarrantyPeriod);
            }
            if (sale == null)
                foreach (var discount in invoice.Discounts) Add(discount.Name, "body", Money(-discount.Amount));
        }
        if (sale != null)
        {
            if (sale.Offers.Length > 0) Add("ƯU ĐÃI ÁP DỤNG", "bold");
            foreach (var offer in sale.Offers) Add(offer);
            foreach (var amount in sale.Amounts)
                Add(amount.Label, amount.Style switch { "total" => "heading", "due" => "bold", _ => "body" }, amount.Value);
        }
        else
        {
            Add("Tổng cộng", "heading", Money(invoice.TotalAmount));
            if (invoice.RefundedAmount > 0) Add("Đã hoàn", "body", Money(invoice.RefundedAmount));
            Add(stopped ? "Thực thu" : "Đã thu", "body", Money(invoice.PaidAmount));
            Add("Còn phải thu", "bold", Money(invoice.OutstandingAmount));
        }
        Add("Khách hàng                   Người lập", "center");
        return new(invoice.Number, rows.ToArray(), [], SaleA4: kind == "a4" ? sale : null);
    }
}
