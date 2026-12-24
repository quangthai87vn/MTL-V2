using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Integrations;

namespace MTL.Api.StaffBot;

public sealed partial class StaffBotController
{
    static readonly string[] Kinds = ["Sale","Intake","Ready","Pickup","Payment","Edit","Cancel","Trade","Daily"];

    [HttpGet("log")]
    public async Task<IActionResult> Log([FromQuery] string? search, [FromQuery] string? kind,
        [FromQuery] string? status, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken ct, int page = 1)
    {
        if (page is < 1 or > 100000 || to == DateOnly.MaxValue || from > to)
            return BadRequest(new { message = "Kiểm tra lại ngày và số trang." });
        var q = Messages.AsNoTracking();
        if (from.HasValue) q = q.Where(j => j.Created >= LocalDay(from.Value));
        if (to.HasValue) q = q.Where(j => j.Created < LocalDay(to.Value.AddDays(1)));
        if (!string.IsNullOrEmpty(status)) q = q.Where(j => j.Status == status);
        if (!string.IsNullOrEmpty(kind)) q = q.Where(j => j.Kind == kind);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = "%" + search.Trim() + "%";
            q = q.Where(j => EF.Functions.ILike(j.Number, term) || EF.Functions.ILike(j.Actor, term) ||
                EF.Functions.ILike(j.GroupName, term) || EF.Functions.ILike(j.Error!, term));
        }
        return Ok(new
        {
            count = await q.CountAsync(ct),
            items = await q.OrderByDescending(j => j.Id).Skip((page-1)*25).Take(25)
                .Select(j => new { j.Id, j.Number, j.Kind, j.Actor, j.GroupName, j.Status, j.Created, j.Due,
                    j.Attempts, j.Sent, j.MessageId, j.Error, j.ApiCode, j.Detail }).ToListAsync(ct)
        });
    }

    [HttpGet("log/{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct)
    {
        var m = await Messages.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct);
        if (m == null) return NotFound();
        if(m.Kind=="Assistant")return Ok(new {text="Phản hồi trợ lý tiếp nhận. Nội dung tạm đã được ẩn.",canRetry=false});
        var b = await db.StaffBots.AsNoTracking().SingleAsync(ct);
        try
        {
            return Ok(new { text = m.Status == "Cancelled" ? "Thông báo đã hủy." : BotSender.Text(m, b, keys),
                canRetry = BotSender.CanSend(b,m) && m.Status is "Failed" or "Unverified" });
        }
        catch (CryptographicException) { return BadRequest(new { message = "Không mở được dữ liệu. Kiểm tra khóa bảo vệ." }); }
    }

    [HttpPost("log/{id:long}/{operation}")]
    public async Task<IActionResult> Retry(long id, string operation, CancellationToken ct)
    {
        var m = await Messages.SingleOrDefaultAsync(j => j.Id == id, ct);
        if (m == null) return NotFound();
        if(m.Kind=="Assistant")return Conflict(new {message="Không gửi lại lệnh hoặc nháp đã xử lý."});
        if (m.Status is not ("Failed" or "Unverified" or "Pending" or "RetryScheduled"))
            return Conflict(new { message = "Bản tin đã xử lý hoặc đang gửi. Kiểm tra lại nhật ký." });
        if (operation == "cancel")
        {
            m.Status = "Cancelled";
            m.Payload = "";
        }
        else if (operation == "retry" && m.Status is "Failed" or "Unverified" &&
            BotSender.CanSend(await db.StaffBots.AsNoTracking().SingleAsync(ct), m))
        {
            m.Due = DateTimeOffset.UtcNow;
            m.Status = "Pending";
        }
        else return Conflict(new { message = "Kiểm tra trạng thái, nhóm và cấu hình trước khi gửi lại." });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { message = "Bản tin vừa thay đổi." }); }
        return Ok(new { m.Status });
    }

    [HttpPost("preview/{kind}")]
    public async Task<IActionResult> Preview(string kind, BotOptions options, CancellationToken ct)
    {
        if (!Kinds.Contains(kind)) return NotFound();
        var now = DateTimeOffset.UtcNow;
        // Synthetic data only. This route cannot send or enqueue.
        if (kind == "Daily")
        {
            if (!DailyReport.ValidTime(options.DailyTime)) return BadRequest(new { message = "Kiểm tra giờ báo cáo." });
            var sample = new DailyReport(DailyReport.Day(now), options.DailyTime, 12900000, 10700000, 4600000, 7, 5, 4);
            return Ok(new { text = sample.Render(options.Money) });
        }
        if (kind == "Edit")
        {
            var sample = new BotSnapshot(Guid.Empty, kind, "SC-MẪU", "Nhân viên mẫu", null, null,
                now.AddDays(-1), now, null, 2530000, 0, 500000, 300000, [], [], [], 0, Edit: EditCategory.Payment);
            return Ok(new { text = sample.Render(options) });
        }
        var demo = new BotSnapshot(Guid.Empty, kind, "PHIẾU MẪU", "Nhân viên mẫu", "Khách mẫu", "0900000000",
            now.AddDays(-1), now, now.AddDays(2), 900000, 0, 600000, kind is "Payment" or "Pickup" ? 200000 : 0,
            kind is "Cancel" or "Ready" ? [] : [new("Tiền mặt", kind is "Payment" or "Pickup" ? 400000 : 600000, now)],
            kind is "Sale" or "Trade" ? ["Sản phẩm mẫu"] : [],
            kind is "Ready" or "Intake" or "Pickup" ? [new("Máy mẫu", "Kiểm tra", "Sạc", ["Vệ sinh"], "Kỹ thuật viên")] : [], 0);
        return Ok(new { text = demo.Render(options) });
    }
}
