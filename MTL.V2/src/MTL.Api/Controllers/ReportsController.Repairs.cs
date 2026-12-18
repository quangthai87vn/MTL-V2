using Microsoft.EntityFrameworkCore;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    private async Task<Panel> BuildRepairsAsync(DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var zone = GetBusinessTimeZone();
        string? Local(DateTimeOffset? time) => time is { } t
            ? TimeZoneInfo.ConvertTime(t, zone).ToString("dd/MM/yyyy HH:mm") : null;

        // Include older devices still in the shop for the live queue only.
        var repairs = ActiveInvoices().AsNoTracking()
            .Where(i => i.Type == SalesInvoiceType.Repair && i.Status != InvoiceStatus.Cancelled)
            .SelectMany(i => i.Repairs);
        var devices = await repairs
            .Where(r => (r.ReceivedAtUtc >= start && r.ReceivedAtUtc < end) ||
                (r.DeliveredAtUtc >= start && r.DeliveredAtUtc < end) ||
                (r.CompletedAtUtc >= start && r.CompletedAtUtc < end) ||
                (r.ReceivedAtUtc <= now && r.Status != RepairStatus.Delivered &&
                 r.Status != RepairStatus.Returned && r.Status != RepairStatus.Cancelled))
            .OrderBy(r => r.ReceivedAtUtc).ThenBy(r => r.Id)
            .Select(r => new
            {
                r.SalesInvoiceId, r.SalesInvoice.Number, r.SalesInvoice.CustomerName, r.SalesInvoice.CustomerPhone,
                r.DeviceModel, r.SerialNumber, r.Status, r.ReceivedAtUtc, r.RepairStartedAtUtc,
                r.CompletedAtUtc, r.DeliveredAtUtc, Due = r.ExpectedReturnAtUtc ?? r.SalesInvoice.ExpectedReturnAtUtc,
                Stopped = r.Status == RepairStatus.Stopped || r.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped),
                ReadyAt = r.StatusHistory.Where(h => h.ToStatus == RepairStatus.AwaitingPickup ||
                        h.ToStatus == RepairStatus.ReadyForReturn || h.ToStatus == RepairStatus.Stopped ||
                        h.ToStatus == RepairStatus.RepairCompleted)
                    .Max(h => (DateTimeOffset?)h.ChangedAtUtc)
            }).ToListAsync(ct);

        var received = devices.Where(r => r.ReceivedAtUtc >= start && r.ReceivedAtUtc < end).ToList();
        var successful = received.Where(r => !r.Stopped && r.Status is
            RepairStatus.RepairCompleted or RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn
            or RepairStatus.Delivered or RepairStatus.Returned).ToHashSet();
        var stopped = received.Count(r => r.Stopped && r.Status != RepairStatus.Cancelled);
        var resolved = successful.Count + stopped;
        var delivered = devices.Where(r => r.DeliveredAtUtc >= start && r.DeliveredAtUtc < end &&
            r.Status is RepairStatus.Delivered or RepairStatus.Returned).ToList();
        var pending = devices.Where(r => r.ReceivedAtUtc <= now &&
            r.Status is not (RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled)).ToList();

        static double? Hours(DateTimeOffset? from, DateTimeOffset? to) =>
            from is { } a && to is { } b && b >= a ? (b - a).TotalHours : null;
        static Metric AverageHours(string label, IEnumerable<double?> samples) =>
            samples.Average() is double mean ? new(label, Math.Round(mean, 2), "giờ") : new(label, "Chưa có dữ liệu");

        List<object?[]> queue = [], overdue = [], callbacks = [];
        var longRepairs = 0;
        var waiting = 0;
        foreach (var r in pending)
        {
            var ready = r.Status is RepairStatus.RepairCompleted or RepairStatus.AwaitingPickup
                or RepairStatus.ReadyForReturn or RepairStatus.Stopped;
            if (ready) waiting++;
            var since = r.ReadyAt ?? r.CompletedAtUtc;
            List<string> alerts = [];
            if (r.Due < now) alerts.Add("Quá hẹn trả");
            if (!ready && now - (r.RepairStartedAtUtc ?? r.ReceivedAtUtc) >= TimeSpan.FromDays(3))
            {
                longRepairs++;
                alerts.Add("Chưa xong từ 3 ngày");
            }
            if (ready && Hours(since, now) >= 48)
            {
                alerts.Add("Chờ nhận từ 48 giờ");
                callbacks.Add([r.Number, r.CustomerName, r.CustomerPhone, r.DeviceModel, r.SerialNumber,
                    RepairReportStatus(r.Status), Local(since), Math.Floor((now - since!.Value).TotalHours)]);
            }
            object?[] row = [r.Number, r.CustomerName, r.DeviceModel, r.SerialNumber, RepairReportStatus(r.Status),
                Local(r.ReceivedAtUtc), Local(r.Due), string.Join(", ", alerts)];
            queue.Add(row);
            if (r.Due < now) overdue.Add(row);
        }

        var services = await CompletedInvoices(start, end).AsNoTracking()
            .Where(i => i.Type == SalesInvoiceType.Repair)
            .SelectMany(i => i.Repairs)
            .Where(r => r.Status != RepairStatus.Cancelled && r.Status != RepairStatus.Stopped &&
                !r.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped))
            .SelectMany(r => r.ServiceTypes, (r, s) => new
            {
                r.SalesInvoice.Number, r.DeviceModel, r.SerialNumber, r.DeliveredAtUtc,
                s.ServiceTypeId, s.ServiceType.Name, s.Amount, s.WarrantyPeriod
            }).ToListAsync(ct);
        var types = services.GroupBy(s => new { s.ServiceTypeId, s.Name })
            .OrderByDescending(g => g.Sum(s => s.Amount))
            .Select(g => new object?[] { g.Key.Name, g.Count(), g.Sum(s => s.Amount) }).ToList();

        string[] queueColumns = ["Hóa đơn", "Khách hàng", "Thiết bị", "Số sê-ri", "Trạng thái",
            "Ngày nhận", "Hẹn trả", "Cảnh báo"];
        return new Panel(
        [
            new("Phiếu nhận trong kỳ", received.Select(r => r.SalesInvoiceId).Distinct().Count()),
            new("Máy nhận trong kỳ", received.Count),
            new("Hoàn thành sửa trong kỳ", devices.Count(r => !r.Stopped && r.CompletedAtUtc >= start && r.CompletedAtUtc < end && r.Status != RepairStatus.Cancelled)),
            new("Sửa thành công trong nhóm nhận", successful.Count),
            new("Ngừng sửa", stopped),
            new("Đã trả khách", delivered.Count, "máy", "Theo ngày trả từng máy, kể cả máy nhận kỳ trước."),
            new("Đã hủy", received.Count(r => r.Status == RepairStatus.Cancelled)),
            resolved == 0 ? new Metric("Tỷ lệ thành công", "Chưa có kết quả")
                : new Metric("Tỷ lệ thành công", Math.Round(100m * successful.Count / resolved, 2), "%",
                    "Máy sửa xong trên tổng số máy sửa xong và ngừng sửa trong nhóm nhận trong kỳ."),
            AverageHours("Từ nhận đến sửa xong", successful.Select(r => Hours(r.ReceivedAtUtc, r.CompletedAtUtc))),
            AverageHours("Thời gian sửa trung bình", successful.Select(r => Hours(r.RepairStartedAtUtc, r.CompletedAtUtc))),
            AverageHours("Từ nhận đến trả máy", delivered.Select(r => Hours(r.ReceivedAtUtc, r.DeliveredAtUtc))),
            new("Máy đang giữ", queue.Count),
            new("Chờ khách nhận", waiting),
            new("Quá hẹn trả", overdue.Count),
            new("Chưa xong từ 3 ngày", longRepairs),
            new("Chờ nhận từ 48 giờ", callbacks.Count),
            new("Doanh thu dịch vụ", services.Sum(s => s.Amount), "₫", "Theo dòng dịch vụ trên hóa đơn hoàn tất trong kỳ, trước giảm giá hóa đơn.")
        ],
        [
            new("Máy nhận trong kỳ", ["Hóa đơn", "Thiết bị", "Số sê-ri", "Trạng thái", "Kết quả", "Ngày nhận", "Bắt đầu sửa", "Sửa xong", "Trả khách"],
                received.Select(r => new object?[] { r.Number, r.DeviceModel, r.SerialNumber, RepairReportStatus(r.Status),
                    r.Status == RepairStatus.Cancelled ? "Đã hủy" : r.Stopped ? "Ngừng sửa" : successful.Contains(r) ? "Thành công" : "Chưa có kết quả",
                    Local(r.ReceivedAtUtc), Local(r.RepairStartedAtUtc), Local(r.CompletedAtUtc), Local(r.DeliveredAtUtc) }).ToList(),
                "Trạng thái hiện tại của máy nhận trong kỳ. Thời gian trung bình chỉ tính các cặp mốc hợp lệ."),
            new("Máy đang giữ", queueColumns, queue, "Tại thời điểm xem, gồm cả máy nhận ngoài kỳ."),
            new("Máy trả trong kỳ", ["Hóa đơn", "Máy", "Nhận", "Trả"], delivered.Select(r => new object?[] { r.Number, r.DeviceModel, Local(r.ReceivedAtUtc), Local(r.DeliveredAtUtc) }).ToList()),
            new("Máy quá hẹn trả", queueColumns, overdue, "Máy đang giữ đã qua giờ hẹn trả."),
            new("Đề xuất gọi lại", ["Hóa đơn", "Khách hàng", "Điện thoại", "Thiết bị", "Số sê-ri", "Trạng thái", "Chờ từ", "Số giờ chờ"], callbacks,
                "Máy chờ khách nhận từ 48 giờ. Chưa có dữ liệu lịch sử cuộc gọi."),
            new("Doanh thu theo loại dịch vụ", ["Loại dịch vụ", "Số lượt", "Doanh thu (₫)"], types,
                "Hóa đơn hoàn tất trong kỳ, loại máy ngừng sửa. Chưa phân bổ giảm giá hoặc hoàn tiền cấp hóa đơn."),
            new("Bảo hành dịch vụ", ["Hóa đơn", "Thiết bị", "Số sê-ri", "Dịch vụ", "Ngày trả", "Thời hạn bảo hành"],
                services.Where(s => !string.IsNullOrWhiteSpace(s.WarrantyPeriod)).Select(s => new object?[]
                    { s.Number, s.DeviceModel, s.SerialNumber, s.Name, Local(s.DeliveredAtUtc), s.WarrantyPeriod }).ToList(),
                "Điều khoản ghi trên dịch vụ của hóa đơn hoàn tất trong kỳ.")
        ]);
    }

    private static string RepairReportStatus(RepairStatus status) => status switch
    {
        RepairStatus.Received => "Đã nhận",
        RepairStatus.Diagnosing => "Đang kiểm tra",
        RepairStatus.Quoted => "Đã báo giá",
        RepairStatus.AwaitingCustomerApproval => "Chờ khách duyệt",
        RepairStatus.Repairing or RepairStatus.InProgress => "Đang sửa",
        RepairStatus.AwaitingParts => "Chờ linh kiện",
        RepairStatus.RepairCompleted => "Đã sửa xong",
        RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn => "Chờ khách nhận",
        RepairStatus.Delivered or RepairStatus.Returned => "Đã trả khách",
        RepairStatus.Cancelled => "Đã hủy",
        RepairStatus.Stopped => "Ngừng sửa",
        _ => "Chưa xác định"
    };
}
