using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.TradeIns;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    private sealed record PeopleInvoice(
        string Number, DateTimeOffset Date, DateTimeOffset Handover, SalesInvoiceType Type, Guid? Creator,
        Guid? Customer, string Name, string? Phone, decimal Amount, decimal Paid, DateTimeOffset? Due)
    {
        public decimal Balance => Math.Max(0m, Amount - Paid);
        public string Kind => Type == SalesInvoiceType.Sale ? "Bán hàng" : "Sửa chữa";
    }

    private Task<List<PeopleInvoice>> PeopleInvoicesAsync(
        IQueryable<SalesInvoice> invoices, bool includeDebt, CancellationToken ct) =>
        invoices.AsNoTracking().OrderByDescending(i => i.InvoiceDateUtc).ThenBy(i => i.Number)
            .Select(i => new PeopleInvoice(i.Number, i.InvoiceDateUtc, i.DeliveredAtUtc ?? i.InvoiceDateUtc, i.Type, i.CreatedByUserId,
                i.CustomerId, i.CustomerName, i.CustomerPhone,
                i.RepairStatus == RepairStatus.Returned
                    ? i.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == i.Id &&
                            c.Status == FinancialAdjustmentStatus.Posted)
                        .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m)
                    : i.TotalAmount,
                includeDebt ? i.PaidAmount : 0m, includeDebt ? i.PaymentDueDateUtc : null))
            .ToListAsync(ct);

    private static string? PeopleSerials(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var serials = System.Text.Json.JsonSerializer.Deserialize<string[]>(json);
            return serials is null ? null : string.Join(", ", serials);
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }

    private static string PeopleDay(DateTimeOffset value, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(value, zone).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<Panel> BuildStaffAsync(
        DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        var invoices = await PeopleInvoicesAsync(CompletedInvoices(start, end), false, ct);
        var repairs = await ActiveInvoices().Where(i => i.Type == SalesInvoiceType.Repair && i.Status != InvoiceStatus.Cancelled)
            .SelectMany(i => i.Repairs).Where(r => r.Status != RepairStatus.Cancelled && (
                (r.ReceivedAtUtc >= start && r.ReceivedAtUtc < end) ||
                (r.CompletedAtUtc >= start && r.CompletedAtUtc < end) ||
                (r.DeliveredAtUtc >= start && r.DeliveredAtUtc < end)))
            .Select(r => new { r.AssignedTechnicianId, r.SalesInvoice.Number, r.DeviceModel,
                r.ReceivedAtUtc, r.RepairStartedAtUtc, r.CompletedAtUtc, r.DeliveredAtUtc,
                Due = r.ExpectedReturnAtUtc ?? r.SalesInvoice.ExpectedReturnAtUtc,
                Stopped = r.Status == RepairStatus.Stopped || r.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped) })
            .OrderByDescending(r => r.ReceivedAtUtc).ThenBy(r => r.Number).ToListAsync(ct);
        var queue = await OpenRepairs().OrderBy(r => r.ReceivedAtUtc).Select(r => new {
            r.Id,r.SalesInvoice.Number,r.DeviceModel,r.SerialNumber,r.AssignedTechnicianId,r.Status,r.ConcurrencyToken,
            Due = r.ExpectedReturnAtUtc ?? r.SalesInvoice.ExpectedReturnAtUtc }).ToListAsync(ct);
        var names = await db.Users.AsNoTracking().Where(u => u.CompanyId == db.CurrentCompanyId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string StaffName(Guid? id) => id is Guid key
            ? names.GetValueOrDefault(key, "Không tìm thấy tài khoản") : "Chưa ghi nhận";
        bool InPeriod(DateTimeOffset? date) => date >= start && date < end;
        string? EventDay(DateTimeOffset? date) => date is DateTimeOffset d && InPeriod(d) ? PeopleDay(d, zone) : null;
        bool OnTime(DateTimeOffset done, DateTimeOffset due) =>
            TimeZoneInfo.ConvertTime(done,zone).Date <= TimeZoneInfo.ConvertTime(due,zone).Date;

        var creators = invoices.GroupBy(i => i.Creator).OrderByDescending(g => g.Sum(i => i.Amount));
        var work = new Sheet("Hiệu suất kỹ thuật", ["Kỹ thuật viên","Đang giữ","Nhận","Xong","Giao","Giờ sửa TB","Đúng hẹn","Có hẹn","Đúng hẹn (%)"], [],
            "Đang giữ theo hiện tại. Nhận, xong và giao theo từng mốc trong kỳ. Tính đúng hẹn theo ngày sửa xong so với ngày hẹn tại Việt Nam. Loại máy ngừng sửa và thiếu hẹn khỏi tỷ lệ.");
        foreach (var id in repairs.Select(r => r.AssignedTechnicianId).Concat(queue.Select(r => r.AssignedTechnicianId)).Distinct())
        {
            var group = repairs.Where(r => r.AssignedTechnicianId == id).ToList();
            var done = group.Where(r => InPeriod(r.CompletedAtUtc) && !r.Stopped).ToList();
            var due = done.Where(r => r.Due.HasValue).ToList();
            var timely = due.Count(r => OnTime(r.CompletedAtUtc!.Value,r.Due!.Value));
            var hours = done.Where(r => r.RepairStartedAtUtc <= r.CompletedAtUtc)
                .Select(r => (double?)(r.CompletedAtUtc!.Value-r.RepairStartedAtUtc!.Value).TotalHours).Average();
            work.Rows.Add([id == null ? "Chưa phân công" : StaffName(id),queue.Count(r => r.AssignedTechnicianId == id),
                group.Count(r => InPeriod(r.ReceivedAtUtc)),done.Count,group.Count(r => InPeriod(r.DeliveredAtUtc)),
                hours.HasValue ? Math.Round(hours.Value,1) : null,timely,due.Count,
                due.Count == 0 ? null : Math.Round(100m*timely/due.Count,1)]);
        }
        var assignments = new Sheet("Phân công hiện tại",["Hóa đơn","Thiết bị","Serial","Kỹ thuật viên","Tình trạng","Hẹn trả"],
            queue.Select(r => new object?[]{r.Number,r.DeviceModel,r.SerialNumber,
                r.AssignedTechnicianId == null ? "Chưa phân công" : StaffName(r.AssignedTechnicianId),
                RepairReportStatus(r.Status),r.Due.HasValue ? PeopleDay(r.Due.Value,zone) : null}).ToList(),
            "Chỉ tính phân công trực tiếp từng máy. Người thao tác trạng thái có thể là nhân viên khác.")
            { Actions = CanAssign ? queue.Select(r => (RowAction?)new RowAction("assign",r.Id,r.ConcurrencyToken,r.AssignedTechnicianId)).ToList() : null };
        var panel = new Panel(
            [
                new("Người lập hóa đơn", invoices.Select(i => i.Creator).OfType<Guid>().Distinct().Count()),
                new("Hóa đơn hoàn tất", invoices.Count),
                new("Giá trị hóa đơn", invoices.Sum(i => i.Amount), "₫"),
                new("Máy sửa xong trong kỳ", repairs.Count(r => InPeriod(r.CompletedAtUtc) && !r.Stopped)),
                new("Chưa phân công",queue.Count(r => r.AssignedTechnicianId == null),"máy","Hiện tại")
            ],
            [
                assignments,work,
                new("Theo người lập hóa đơn", ["Người lập", "Đơn bán", "Đơn sửa", "Giá trị (₫)", "Trung bình (₫)"],
                    creators.Select(g => new object?[] { StaffName(g.Key),
                        g.Count(i => i.Type == SalesInvoiceType.Sale), g.Count(i => i.Type == SalesInvoiceType.Repair),
                        g.Sum(i => i.Amount), Math.Round(g.Average(i => i.Amount), 0) }).ToList(),
                    "Tính theo tài khoản tạo hóa đơn. Người thu tiền có thể là người khác."),
                new("Hóa đơn theo người lập", ["Người lập", "Hóa đơn", "Ngày lập", "Loại", "Khách hàng", "Giá trị (₫)"],
                    invoices.Select(i => new object?[] { StaffName(i.Creator), i.Number, PeopleDay(i.Date, zone),
                        i.Kind, i.Name, i.Amount }).ToList()),
                new("Chi tiết sửa chữa", ["Kỹ thuật viên", "Hóa đơn", "Thiết bị", "Ngày nhận", "Ngày sửa xong", "Ngày giao","Hẹn trả"],
                    repairs.Select(r => new object?[] { StaffName(r.AssignedTechnicianId), r.Number, r.DeviceModel,
                        EventDay(r.ReceivedAtUtc), r.Stopped ? null : EventDay(r.CompletedAtUtc), EventDay(r.DeliveredAtUtc),
                        r.Due.HasValue ? PeopleDay(r.Due.Value,zone) : null }).ToList(),
                    "Các mốc nhận, xong, giao chỉ hiển thị khi phát sinh trong kỳ.")
            ]);
        if (admin && financialPayments.IsFinancialCoreWriter)
        {
            var active = ActiveInvoices();
            var received = await SalesReceiptMovements(db).Where(a => a.Payment.Status != PaymentStatus.Draft && active.Any(i => i.Id == a.SalesInvoiceId))
                .Select(a => new { a.PaymentId, a.Payment.ConfirmedByUserId,
                    At = a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc,
                    Amount = a.ReversalOfAllocationId == null ? a.Amount : -a.Amount,
                    a.Payment.DataQualityStatus }).Where(x => x.At >= start && x.At < end).ToListAsync(ct);
            panel.Sheets.Add(new("Theo người thu tiền", ["Người xác nhận","Chứng từ","Đã xác minh (₫)","Cần đối chiếu (₫)"],
                received.GroupBy(x => x.ConfirmedByUserId).Select(g => new object?[] { StaffName(g.Key),
                    g.Select(x => x.PaymentId).Distinct().Count(),
                    g.Where(x => x.DataQualityStatus == FinancialDataQualityStatus.Verified).Sum(x => x.Amount),
                    g.Where(x => x.DataQualityStatus != FinancialDataQualityStatus.Verified).Sum(x => x.Amount) }).ToList(),
                "Phân bổ thu bán hàng và sửa chữa theo ngày nhận. Đảo ghi âm theo người xác nhận khoản đảo."));
        }
        return panel;
    }

    private async Task<Panel> BuildCustomersAsync(
        DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct, int? maintenanceMonths)
    {
        var zone = GetBusinessTimeZone();
        var canContact = User.HasClaim("permission", Permissions.CustomersRead);
        var completed = CompletedInvoices(start, end);
        var invoices = await PeopleInvoicesAsync(completed, admin, ct);
        var trade = await db.TradeInReceipts.AsNoTracking().Where(t => admin && t.Status == TradeInReceiptStatus.Completed &&
                t.ReceivedAtUtc >= start && t.ReceivedAtUtc < end)
            .Select(t => new { t.CustomerId,t.TotalAmount,t.ReceivedAtUtc }).ToListAsync(ct);
        var ids = invoices.Select(i => i.Customer).OfType<Guid>().Concat(trade.Select(t => t.CustomerId)).Distinct().ToArray();
        var customers = await db.Customers.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Code, c.FullName, c.Phone }).ToDictionaryAsync(c => c.Id, ct);
        var prior = await CompletedInvoices(DateTimeOffset.MinValue, start)
            .Where(i => i.CustomerId.HasValue && ids.Contains(i.CustomerId.Value))
            .Select(i => i.CustomerId!.Value).Distinct().ToListAsync(ct);
        var returning = prior.ToHashSet();
        var ranked = invoices.Where(i => i.Customer.HasValue).GroupBy(i => i.Customer!.Value)
            .Select(g => new { Id = g.Key, Latest = g.First(), Count = g.Count(), Amount = g.Sum(i => i.Amount),
                Previous = returning.Contains(g.Key) })
            .OrderByDescending(x => x.Amount).ThenByDescending(x => x.Count).ThenBy(x => x.Id).ToList();
        object?[] CustomerRow(Guid id, PeopleInvoice latest, int count, decimal amount, bool previous)
        {
            customers.TryGetValue(id, out var c);
            return [c?.Code, c?.FullName ?? latest.Name, canContact ? c?.Phone ?? latest.Phone : null, count, amount,
                PeopleDay(latest.Date, zone), previous ? "Có" : "Không"];
        }
        string[] columns = ["Mã khách", "Khách hàng", "Điện thoại", "Số hóa đơn", "Giá trị (₫)", "Ngày lập gần nhất", "Đã mua trước kỳ"];
        var repeat = ranked.Where(x => x.Previous || x.Count > 1).ToList();
        var panel = new Panel(
            [
                new("Khách có hồ sơ trên hóa đơn", ranked.Count),
                new("Khách mua lại", repeat.Count),
                new("Hóa đơn chưa gắn khách", invoices.Count(i => i.Customer == null)),
                new("Tổng giá trị hóa đơn", invoices.Sum(i => i.Amount), "₫")
            ],
            [
                new("Khách hàng theo giá trị mua", columns,
                    ranked.Select(x => CustomerRow(x.Id, x.Latest, x.Count, x.Amount, x.Previous)).ToList(),
                    "Xếp hạng theo giá trị hóa đơn hoàn tất trong kỳ có liên kết khách hàng."),
                new("Khách mua lại", columns,
                    repeat.Select(x => CustomerRow(x.Id, x.Latest, x.Count, x.Amount, x.Previous)).ToList(),
                    "Có hóa đơn hoàn tất trước kỳ hoặc ít nhất hai hóa đơn hoàn tất trong kỳ."),
                new("Tra cứu theo số điện thoại",
                    ["Điện thoại trên đơn", "Điện thoại hiện tại", "Khách hàng", "Hóa đơn", "Ngày lập", "Loại", "Giá trị (₫)"],
                    invoices.Select(i => new object?[] { i.Phone,
                        i.Customer is Guid id ? customers.GetValueOrDefault(id)?.Phone : null,
                        i.Name, i.Number, PeopleDay(i.Date, zone), i.Kind, i.Amount }).ToList())
            ]);

        if (!canContact) panel.Sheets.RemoveAll(s => s.Title == "Tra cứu theo số điện thoại");
        var purchaseGroups = invoices.ToLookup(x => x.Customer);
        var tradeGroups = trade.ToLookup(x => x.CustomerId);
        var activity = new Sheet("Giao dịch từng khách", admin
            ? ["Mã khách","Khách hàng","Khách mua (₫)","Phiếu sửa (₫)","Bán cho MTL (₫)","Gần nhất"]
            : ["Mã khách","Khách hàng","Khách mua (₫)","Phiếu sửa (₫)","Gần nhất"], [],
            "Theo mã hồ sơ, không gộp theo tên. Phiếu sửa gồm cả vật tư. Gần nhất theo ngày giao (thiếu thì dùng ngày lập) hoặc ngày thu trong kỳ.");
        foreach (var id in ids)
        {
            var items = purchaseGroups[id];
            var seller = tradeGroups[id];
            var last = items.Select(i => i.Handover).Concat(seller.Select(t => t.ReceivedAtUtc)).Max();
            var customer = customers.GetValueOrDefault(id);
            List<object?> row = [customer?.Code, customer?.FullName ?? items.FirstOrDefault()?.Name,
                items.Where(i => i.Type == SalesInvoiceType.Sale).Sum(i => i.Amount),
                items.Where(i => i.Type == SalesInvoiceType.Repair).Sum(i => i.Amount)];
            if (admin) row.Add(seller.Sum(t => t.TotalAmount));
            row.Add(PeopleDay(last,zone));
            activity.Rows.Add(row.ToArray());
        }
        panel.Sheets.Insert(0,activity);
        if (maintenanceMonths.HasValue && User.HasClaim("permission", Permissions.CustomersRead) &&
            User.HasClaim("permission", Permissions.SalesRead))
            await AddMaintenance(panel,end,maintenanceMonths.Value,ct);

        var products = await completed.AsNoTracking().SelectMany(i => i.Lines.Select(l => new {
            i.Number, i.CustomerName, i.CustomerPhone, i.InvoiceDateUtc, l.ProductName, l.SerialNumbersJson, l.WarrantyPeriod
        })).ToListAsync(ct);
        var services = await completed.AsNoTracking().SelectMany(i => i.Repairs).SelectMany(r => r.ServiceTypes
            .Select(s => new { r.SalesInvoice.Number, r.SalesInvoice.CustomerName, r.SalesInvoice.CustomerPhone,
                r.SalesInvoice.InvoiceDateUtc, r.DeviceModel, r.SerialNumber, s.ServiceType.Name, s.WarrantyPeriod }))
            .ToListAsync(ct);
        panel.Sheets.Add(new("Tra cứu bảo hành",
            ["Điện thoại", "Khách hàng", "Hóa đơn", "Ngày lập", "Sản phẩm / thiết bị", "Số sê-ri", "Dịch vụ", "Thời hạn ghi trên đơn"],
            products.Select(p => new object?[] { canContact ? p.CustomerPhone : null, p.CustomerName, p.Number, PeopleDay(p.InvoiceDateUtc, zone),
                p.ProductName, PeopleSerials(p.SerialNumbersJson), null, p.WarrantyPeriod })
            .Concat(services.Select(s => new object?[] { canContact ? s.CustomerPhone : null, s.CustomerName, s.Number,
                PeopleDay(s.InvoiceDateUtc, zone), s.DeviceModel, s.SerialNumber, s.Name, s.WarrantyPeriod })).ToList(),
            "Thời hạn theo từng mặt hàng hoặc dịch vụ. Ngày lập hóa đơn có thể khác ngày bắt đầu bảo hành."));

        if (admin)
        {
            var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
            var debts = invoices.Where(i => i.Balance > 0).Select(i => new
            {
                Invoice = i,
                Days = i.Due is DateTimeOffset due ? (today - TimeZoneInfo.ConvertTime(due, zone).Date).Days : (int?)null
            }).OrderByDescending(x => x.Days).ToList();
            panel.Metrics.Add(new("Còn nợ hiện tại", debts.Sum(x => x.Invoice.Balance), "₫"));
            panel.Metrics.Add(new("Nợ quá hạn", debts.Where(x => x.Days > 0).Sum(x => x.Invoice.Balance), "₫"));
            panel.Sheets.Add(new("Công nợ và tuổi nợ",
                ["Khách hàng", "Điện thoại", "Hóa đơn", "Ngày lập", "Hạn thanh toán", "Nhóm tuổi nợ", "Số ngày quá hạn", "Còn nợ (₫)"],
                debts.Select(x => new object?[] { x.Invoice.Name, canContact ? x.Invoice.Phone : null, x.Invoice.Number,
                    PeopleDay(x.Invoice.Date, zone), x.Invoice.Due is DateTimeOffset d ? PeopleDay(d, zone) : null,
                    x.Days switch { null => "Chưa có hạn", <= 0 => "Chưa quá hạn", <= 30 => "1–30 ngày",
                        <= 60 => "31–60 ngày", <= 90 => "61–90 ngày", _ => "Trên 90 ngày" },
                    x.Days is int days ? Math.Max(0, days) : null, x.Invoice.Balance }).ToList(),
                "Số dư hiện tại của hóa đơn hoàn tất trong kỳ. Tuổi nợ tính từ hạn thanh toán đến hôm nay theo giờ Việt Nam."));
        }
        return panel;
    }

    private async Task AddMaintenance(Panel panel, DateTimeOffset end, int months, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        var asOf = TimeZoneInfo.ConvertTime(end.AddTicks(-1),zone).Date;
        var invoices = ActiveInvoices().Where(i => i.Status != InvoiceStatus.Cancelled && i.CustomerId != null);
        var sales = await (from serial in db.ProductSerials.AsNoTracking()
            join line in db.SalesInvoiceLines on serial.SalesInvoiceLineId equals line.Id
            join i in invoices on line.SalesInvoiceId equals i.Id
            where serial.ProductId == line.ProductId && serial.Status == ProductSerialStatus.Sold &&
                i.Type == SalesInvoiceType.Sale && i.SalesOrderStatus == SalesOrderStatus.Delivered && i.DeliveredAtUtc < end
            select new { Customer = i.CustomerId!.Value, Serial = serial.SerialNumber, Model = line.ProductName,
                At = i.DeliveredAtUtc!.Value, i.Number }).ToListAsync(ct);
        var service = await invoices.Where(i => i.Type == SalesInvoiceType.Repair).SelectMany(i => i.Repairs)
            .Where(r => r.SerialNumber != null && r.SerialNumber.Trim() != "" && r.Status == RepairStatus.Delivered &&
                r.DeliveredAtUtc < end && !r.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped))
            .Select(r => new { Customer = r.SalesInvoice.CustomerId!.Value, Serial = r.SerialNumber!, Model = r.DeviceModel,
                At = r.DeliveredAtUtc!.Value, r.SalesInvoice.Number }).ToListAsync(ct);
        var contacts = await db.Customers.AsNoTracking().Where(c => c.Phone != null && c.Phone.Trim() != "")
            .Select(c => new { c.Id,c.Code,c.FullName,c.Phone }).ToDictionaryAsync(c => c.Id,ct);
        var due = new Sheet("Nhắc bảo dưỡng",["Mã khách","Khách hàng","Điện thoại","Thiết bị","Serial","Hóa đơn","Giao gần nhất","Đến hạn","Quá hạn (ngày)"], [],
            $"Chu kỳ {months} tháng từ lần giao bán hoặc sửa xong trả khách gần nhất đến {asOf:dd/MM/yyyy}. Cần serial duy nhất, hồ sơ và số liên hệ. Chỉ gợi ý, không gửi tin.");
        foreach (var group in sales.Concat(service).Where(x => !string.IsNullOrWhiteSpace(x.Serial))
                     .GroupBy(x => x.Serial.Trim(),StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Max(x => x.At)))
        {
            var last = group.MaxBy(x => x.At)!;
            if (group.Any(x => x.Customer != last.Customer) || !contacts.TryGetValue(last.Customer,out var c)) continue;
            var next = TimeZoneInfo.ConvertTime(last.At,zone).Date.AddMonths(months);
            if (next <= asOf)
                due.Rows.Add([c.Code,c.FullName,c.Phone,last.Model,last.Serial,last.Number,PeopleDay(last.At,zone),
                    next.ToString("dd/MM/yyyy",System.Globalization.CultureInfo.InvariantCulture),(asOf-next).Days]);
        }
        panel.Metrics.Add(new("Đến hạn bảo dưỡng",due.Rows.Count,"máy",$"Chu kỳ {months} tháng"));
        panel.Sheets.Insert(0,due);
    }
}
