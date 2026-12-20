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

    internal static IReadOnlyList<RepairOrderItem> Machines(SalesInvoiceDetails invoice) =>
        invoice.Repairs.Count > 0 ? invoice.Repairs : invoice.Repair is { } machine ? [machine] : [];

    private static bool Stopped(RepairOrderItem machine) => machine.Status == RepairStatus.Stopped ||
        machine.Status == RepairStatus.Returned && machine.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped);

    // The aggregate can say AwaitingPickup while another device is still in progress.
    // RepairCompleted is the intermediate state pending the technician's confirmation.
    public static bool IsHandover(SalesInvoiceDetails invoice)
    {
        if (invoice.Type != SalesInvoiceType.Repair || invoice.Status == InvoiceStatus.Cancelled ||
            invoice.RepairStatus is RepairStatus.Cancelled or RepairStatus.Stopped) return false;
        static bool Eligible(RepairStatus? status) => status is RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn
            or RepairStatus.Delivered or RepairStatus.Returned;
        var machines = Machines(invoice);
        return machines.Count == 0 ? Eligible(invoice.RepairStatus) :
            machines.All(m => Eligible(m.Status) && !Stopped(m));
    }

    internal static IEnumerable<string> HandoverFacts(RepairOrderItem machine)
    {
        if (!string.IsNullOrWhiteSpace(machine.SerialNumber)) yield return "S/N: " + machine.SerialNumber.Trim();
        if (!string.IsNullOrWhiteSpace(machine.Accessories)) yield return "Phụ kiện: " + machine.Accessories.Trim();
        if (machine.CompletedAtUtc is { } completed) yield return "Sửa xong: " + Date(completed);
        if (machine.Status is RepairStatus.Delivered or RepairStatus.Returned)
            yield return machine.DeliveredAtUtc is { } delivered ? "Đã trả: " + Date(delivered) : "Đã trả máy";
    }

    internal static string ServiceName(RepairOrderItem machine) => machine.ServiceTypes.Count == 0
        ? "Sửa chữa" : string.Join(", ", machine.ServiceTypes.Select(s => s.Name));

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
        var handover = IsHandover(invoice);
        var model = invoice.Type == SalesInvoiceType.Sale ? SalePrintModel.Create(invoice, includeLogo: kind == "a4")
            : handover ? SalePrintModel.CreateHandover(invoice, includeLogo: kind == "a4") : null;
        var machines = Machines(invoice);
        var stopped = invoice.RepairStatus == RepairStatus.Stopped || machines.Any(Stopped);
        var title = invoice.Type != SalesInvoiceType.Repair ? "HÓA ĐƠN BÁN HÀNG" :
            invoice.Status == InvoiceStatus.Cancelled || invoice.RepairStatus == RepairStatus.Cancelled ? "PHIẾU ĐÃ HỦY" :
            stopped ? (invoice.DeliveredAtUtc.HasValue ? "PHIẾU TRẢ MÁY · NGỪNG SỬA" : "NGỪNG SỬA · CHỜ NHẬN") :
            handover ? "PHIẾU BÀN GIAO" :
            machines.Count == 0 || machines.All(m => m.Status == RepairStatus.Received) ? "PHIẾU TIẾP NHẬN" :
            machines.All(m => m.Status.ToString() is "Diagnosing" or "Quoted" or "AwaitingCustomerApproval" or "Repairing" or "InProgress" or "AwaitingParts") ? "PHIẾU BÁO GIÁ" : "PHIẾU SỬA CHỮA";
        var intakeBill = kind == "bill" && title == "PHIẾU TIẾP NHẬN";
        var noQuote = intakeBill && invoice.TotalAmount == 0 && invoice.PaidAmount == 0 &&
            machines.All(m => m.Services.Count == 0 && m.EstimatedCost == 0) && invoice.Lines.All(l=>l.Sku=="DICH-VU-SUA-CHUA");
        var titleIndex = rows.Count;
        Add(title, "title");
        Add(handover ? invoice.Number : invoice.Number + " · " + Date(invoice.InvoiceDateUtc), "center");
        if (handover) Add("Ngày lập: " + Date(invoice.InvoiceDateUtc), "center");
        if (model != null) Add(model.Status, "center");
        Add("Khách hàng: " + invoice.CustomerName, "bold");
        Add(invoice.CustomerPhone);
        Add(invoice.CustomerAddress);
        Add("Người lập: " + invoice.Issuer.Name);
        if (!handover && invoice.ExpectedReturnAtUtc is { } due) Add("Dự kiến trả: " + Date(due));
        Add(invoice.PrintNotes);
        var itemIndex = rows.Count;
        Add(handover ? "MÁY / DỊCH VỤ" : "HÀNG HÓA / DỊCH VỤ", "heading");
        if (stopped)
        {
            Add("Phí kiểm tra · " + string.Join(", ", machines.Select(m => m.DeviceModel)), "bold", Money(invoice.TotalAmount));
        }
        else
        {
            for (int i = 0; i < machines.Count; i++)
            {
                var machine = machines[i];
                Add(handover ? $"Máy {i + 1} · {machine.DeviceModel}" : machine.DeviceModel, "bold");
                if (handover)
                    foreach (var fact in HandoverFacts(machine)) Add(fact);
                if (intakeBill)
                {
                    if (!string.IsNullOrWhiteSpace(machine.CustomerRequest)) Add("Khách báo: " + machine.CustomerRequest);
                    Add("Phụ kiện: " + (string.IsNullOrWhiteSpace(machine.Accessories) ? "Chưa ghi nhận" : machine.Accessories));
                    if (!string.IsNullOrWhiteSpace(machine.DeviceCondition)) Add("Ngoại trạng: " + machine.DeviceCondition);
                }
                if (!noQuote && machine.Services.Count == 0) Add(ServiceName(machine), "body", Money(machine.EstimatedCost));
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
            if (model == null)
                foreach (var discount in invoice.Discounts) Add(discount.Name, "body", Money(-discount.Amount));
        }
        var paymentIndex = rows.Count;
        if (model != null)
        {
            if (model.Offers.Length > 0) Add("ƯU ĐÃI ÁP DỤNG", "bold");
            foreach (var offer in model.Offers) Add(offer);
            foreach (var amount in model.Amounts)
                Add(amount.Label, amount.Style switch { "total" => "heading", "due" => "bold", _ => "body" }, amount.Value);
        }
        else if (noQuote) Add("Chưa báo giá · Chưa thu", "bold");
        else
        {
            Add("Tổng cộng", "heading", Money(invoice.TotalAmount));
            if (invoice.RefundedAmount > 0) Add("Đã hoàn", "body", Money(invoice.RefundedAmount));
            Add(stopped ? "Thực thu" : "Đã thu", "body", Money(invoice.PaidAmount));
            Add("Còn phải thu", "bold", Money(invoice.OutstandingAmount));
        }
        Add(handover ? "Người nhận       Người bàn giao" : "Khách hàng                   Người lập", "center");
        return new(invoice.Number, rows.ToArray(), [], SaleA4: kind == "a4" ? model : null,
            Bill: kind == "bill" ? new BillLayout(SalePrintModel.Logo(invoice.Company.LogoDataUrl, thermal: true),
                titleIndex, itemIndex, paymentIndex, invoice.Type == SalesInvoiceType.Repair) : null);
    }
}
