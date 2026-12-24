using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MTL.Domain.Integrations;

namespace MTL.Api.StaffBot;

public record BotPayload(BotSnapshot Data, BotOptions Allowed);
public record BotMachine(string Model, string? Request, string? Accessories, string[] Services, string? Technician);
public record BotSource(string Name, decimal Amount, DateTimeOffset At);
public enum EditCategory { Document, Payment, Appointment, Status, Note, Admin }
public record BotSnapshot(Guid Id, string Kind, string Number, string Actor, string? Customer, string? Phone,
    DateTimeOffset Date, DateTimeOffset At, DateTimeOffset? Appointment, decimal Total, decimal Discount,
    decimal Settled, decimal Previous, BotSource[] Sources, string[] Products, BotMachine[] Machines, int Held,
    decimal Deposit = 0, decimal PriorDeposit = 0, EditCategory Edit = EditCategory.Document)
{
    public static string Clean(string? value)
    {
        var s = Regex.Replace((value ?? "").Normalize(), @"\s+", " ").Trim();
        // Never include unrestricted notes, identity fields or credentials, even in previews.
        if (Regex.IsMatch(s, @"(?i)cccd|căn cước|mật khẩu|password|pass\b|\b(?:mk|pwd|pin|pw|cmnd)\b|mat khau|giá vốn|lợi nhuận|địa chỉ|ghi chú nội bộ|(?:\d[\s.-]*){9}"))
            return "[đã ẩn]";
        return s.Length > 160 ? s[..(char.IsHighSurrogate(s[158]) ? 158 : 159)] + "…" : s;
    }

    static string? MaskPhone(string? value, bool hide)
    {
        if (Regex.IsMatch(value ?? "", @"^\d{4}\*{1,4}\d{3}$")) return value;
        var digits = new string((value ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is < 8 or > 11) return null;
        return hide ? digits[..4] + new string('*', digits.Length - 7) + digits[^3..] : digits;
    }

    // Apply privacy before persisting and again on render. Turning a field on later
    // cannot disclose data excluded when the transaction committed.
    public BotSnapshot Filter(BotOptions o) => this with
    {
        Customer = Kind != "Edit" && o.Customer ? Clean(Customer) : null,
        Phone = Kind != "Edit" && o.Phone ? MaskPhone(Phone, o.Mask) : null,
        Actor = o.Staff ? Clean(Actor) : "",
        Products = Kind != "Edit" && o.Products ? Products.Select(Clean).ToArray() : [],
        Machines = Kind == "Edit" ? [] : Machines.Select(m => new BotMachine(o.Products ? Clean(m.Model) : "",
            o.Services ? Clean(m.Request) : null, o.Products ? Clean(m.Accessories) : null,
            o.Services ? m.Services.Select(Clean).ToArray() : [], o.Staff ? Clean(m.Technician) : null)).ToArray(),
        Sources = Kind == "Edit" ? [] : Sources.Select(s => s with { Name = o.Sources ? Clean(s.Name) : "", Amount = o.Money ? s.Amount : 0 }).ToArray(),
        Total = o.Money ? Total : 0, Discount = o.Money ? Discount : 0,
        Deposit = o.Money ? Deposit : 0, PriorDeposit = o.Money ? PriorDeposit : 0,
        Previous = o.Money ? Previous : 0, Settled = o.Money ? Settled : 0
    };

    static string Stamp(DateTimeOffset date) => date.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy - HH:mm");
    internal static string Vnd(decimal n) => n.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " đ";

    public string Render(BotOptions options)
    {
        var x = Filter(options);
        var title = Kind switch
        {
            "Sale" => "🟢 HÓA ĐƠN BÁN HÀNG", "Intake" => "🔵 TIẾP NHẬN SỬA CHỮA",
            "Ready" => "🟣 SỬA XONG – CHỜ KHÁCH NHẬN", "Pickup" => "✅ ĐÃ TRẢ MÁY",
            "Trade" => "🟠 PHIẾU THU HÀNG", "Payment" => "💳 THU TIỀN CÔNG NỢ",
            "Cancel" => "⛔ HỦY HÓA ĐƠN", "Edit" => "✏️ ĐÃ CHỈNH SỬA PHIẾU", _ => throw new ArgumentException(nameof(Kind))
        };
        var head = new StringBuilder(title).AppendLine().AppendLine().AppendLine($"🧾 {Number}");
        if (x.Actor.Length > 0) head.AppendLine($"👤 Nhân viên: {x.Actor}");
        if (!string.IsNullOrEmpty(x.Customer)) head.AppendLine($"👥 {(Kind == "Trade" ? "Người bán" : "Khách hàng")}: {x.Customer}");
        if (!string.IsNullOrEmpty(x.Phone)) head.AppendLine($"📞 {x.Phone}");
        var body = new StringBuilder();
        if (Kind == "Edit")
        {
            // Only enum labels. Never forward free-form reasons, notes, contacts or payment references.
            body.AppendLine(Edit switch
            {
                EditCategory.Payment => "Điều chỉnh khoản thu hoặc nguồn tiền",
                EditCategory.Appointment => "Đổi lịch hẹn trả máy",
                EditCategory.Status => "Cập nhật tiến độ sửa chữa",
                EditCategory.Note => "Cập nhật ghi chú",
                EditCategory.Admin => "Điều chỉnh quản trị",
                _ => "Cập nhật nội dung phiếu"
            });
        }
        if (x.Products.Length > 0) body.AppendLine("📦 SẢN PHẨM");
        foreach (var p in x.Products) body.AppendLine("• " + p);
        for (int i = 0; i < x.Machines.Length; i++)
        {
            var m = x.Machines[i];
            if (options.Products || options.Services) body.AppendLine($"💻 Máy {i + 1}: {m.Model}");
            if (!string.IsNullOrEmpty(m.Request)) body.AppendLine("🔧 Yêu cầu: " + m.Request);
            foreach (var service in m.Services) body.AppendLine("• " + service);
            if (!string.IsNullOrEmpty(m.Technician)) body.AppendLine("Kỹ thuật viên: " + m.Technician);
            if (!string.IsNullOrEmpty(m.Accessories)) body.AppendLine("📦 Phụ kiện: " + m.Accessories);
        }
        var tail = new StringBuilder();
        if (Kind == "Pickup") tail.AppendLine($"Đã trả đợt này: {Machines.Length} máy · Còn giữ: {Held} máy");
        if (Kind == "Edit")
        {
            if (options.Money && Edit == EditCategory.Payment)
                tail.AppendLine($"Đã thu trước và sau điều chỉnh: {Vnd(x.Previous)} → {Vnd(x.Settled)}");
            else if (options.Money && Edit == EditCategory.Document)
                tail.AppendLine($"Giá trị phiếu: {Vnd(x.Total)}");
        }
        else if (options.Money)
        {
            var label = Kind switch { "Intake" => "Dự kiến", "Trade" => "Giá trị thu", "Cancel" => "Giá trị phiếu hủy", _ => "Tổng tiền" };
            tail.AppendLine($"💰 {label}: {Vnd(x.Total)}");
            if (Kind == "Sale") tail.AppendLine($"🎁 Giảm giá: {Vnd(x.Discount)}");
            if (Kind is "Pickup" or "Payment") tail.AppendLine($"Đã thu trước đó: {Vnd(x.Previous)}");
            if (Kind != "Cancel")
            {
                if (x.PriorDeposit > 0) tail.AppendLine($"Trong đó đã đặt cọc: {Vnd(x.PriorDeposit)}");
                var action = Kind == "Trade" ? "Đã chi" : "Thu lần này";
                if (x.Deposit > 0 && x.Deposit == x.Sources.Sum(s => s.Amount)) action = "Đặt cọc lần này";
                else if (x.Deposit > 0) tail.AppendLine($"Trong khoản thu mới có tiền cọc: {Vnd(x.Deposit)}");
                if (Kind is not "Ready") tail.AppendLine($"{action}: {Vnd(x.Sources.Sum(s => s.Amount))}");
                if (Kind != "Trade") tail.AppendLine($"✅ Tổng đã thu: {Vnd(x.Settled)}").AppendLine($"🔴 Còn phải thu: {Vnd(Math.Max(0, x.Total - x.Settled))}");
            }
        }
        if (options.Sources)
            foreach (var s in x.Sources.Where(s => s.Name.Length > 0))
                body.AppendLine($"💳 {s.Name}{(options.Money ? ": " + Vnd(s.Amount) : "")} · {Stamp(s.At)}");
        if (Kind == "Intake" && Appointment.HasValue)
            tail.AppendLine($"📅 Hẹn trả: {Appointment.Value.ToOffset(TimeSpan.FromHours(7)):dd/MM/yyyy}");
        if (Kind != "Trade") tail.AppendLine("Ngày lập: " + Stamp(Date));
        var when = Kind switch { "Ready" => "Hoàn thành", "Payment" => "Thu tiền", "Trade" => "Ngày thu hàng",
            "Pickup" => "Bàn giao", "Intake" => "Tiếp nhận", "Cancel" => "Đã hủy", "Edit" => "Chỉnh sửa", _ => "Ghi nhận" };
        tail.AppendLine($"🕐 {when}: {Stamp(At)}");
        if (options.Link && Id != Guid.Empty)
            tail.Append($"🔗 https://admin.mtl.vn/{(Kind == "Trade" ? "trade-ins" : "sales")}?detail={Id:D}");
        int room = 1996 - head.Length - tail.Length;
        if (body.Length > room)
        {
            body.Length = Math.Max(0, room);
            if (body.Length > 0 && char.IsHighSurrogate(body[body.Length-1])) body.Length--;
            body.AppendLine("…");
        }
        return (head.ToString() + body + tail).TrimEnd();
    }
}
