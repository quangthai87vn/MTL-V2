using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using Npgsql;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    private bool CanAssign => User.IsInRole(SystemRoles.Administrator) &&
        User.HasClaim("permission", Permissions.SalesManage) && User.HasClaim("permission", Permissions.SalesRead);
    private bool CanLink => User.IsInRole(SystemRoles.Administrator) &&
        User.HasClaim("permission", Permissions.TradeInsManage) && User.HasClaim("permission", Permissions.ProductsRead);

    private IQueryable<RepairOrder> OpenRepairs() => ActiveInvoices()
        .Where(i => i.Type == SalesInvoiceType.Repair && i.Status != InvoiceStatus.Cancelled)
        .SelectMany(i => i.Repairs).Where(r => r.Status != RepairStatus.Cancelled &&
            r.Status != RepairStatus.Delivered && r.Status != RepairStatus.Returned && r.DeliveredAtUtc == null);

    [HttpGet("assignees")]
    public async Task<IActionResult> Assignees(CancellationToken ct)
    {
        if (!CanAssign) return Forbid();
        return Ok(await db.Users.AsNoTracking().Where(u => u.CompanyId == db.CurrentCompanyId && u.IsActive)
            .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync(ct));
    }

    public sealed record Assignment(Guid? TechnicianId, Guid Revision);

    [HttpPut("assignments/{id:guid}")]
    public async Task<IActionResult> Assign(Guid id, Assignment request, CancellationToken ct)
    {
        if (!CanAssign) return Forbid();
        var device = await OpenRepairs().AsTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (device == null) return NotFound();
        if (device.ConcurrencyToken != request.Revision) return Stale();
        if (request.TechnicianId is Guid user && !await db.Users.AnyAsync(u => u.CompanyId == device.CompanyId &&
                u.IsActive && u.Id == user, ct))
            return BadRequest(new { message = "Tài khoản không còn hoạt động hoặc không thuộc công ty." });
        device.AssignedTechnicianId = request.TechnicianId;
        device.ConcurrencyToken = Guid.NewGuid();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        return NoContent();
    }

    private ConflictObjectResult Stale() => Conflict(new { message = "Dữ liệu đã đổi. Tải lại báo cáo trước khi lưu." });

    public sealed record UnitInput(string? Serial, decimal? Cost, Guid? Revision, bool Remove = false);

    [HttpPut("trade-units/{lineId:guid}")]
    public async Task<IActionResult> SetUnit(Guid lineId, UnitInput input, CancellationToken ct)
    {
        if (!CanLink) return Forbid();
        var number = input.Serial?.Trim();
        if (string.IsNullOrWhiteSpace(number) || input.Cost is < 0 or >= 10000000000000000m ||
            input.Cost is decimal value && decimal.Round(value, 2) != value)
            return BadRequest(new { message = "Kiểm tra serial và chi phí tân trang." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize additions for a multi-unit line. The unique index also guards competing lines.
        var line = await db.TradeInReceiptLines.FromSqlInterpolated(
            $"""SELECT * FROM "TradeInReceiptLines" WHERE "Id" = {lineId} AND "CompanyId" = {db.CurrentCompanyId} FOR UPDATE""")
            .Where(l => l.TradeInReceipt.Status == TradeInReceiptStatus.Completed)
            .Select(l => new { l.Quantity, l.CompanyId, l.TradeInReceipt.ReceivedAtUtc }).SingleOrDefaultAsync(ct);
        if (line == null) return NotFound();
        var serial = await db.ProductSerials.AsNoTracking().SingleOrDefaultAsync(s => s.SerialNumber == number, ct);
        if (serial == null) return BadRequest(new { message = "Không tìm thấy đúng serial trong kho của công ty." });
        var link = await db.TradeInUnitLinks.SingleOrDefaultAsync(x => x.ProductSerialId == serial.Id, ct);
        if (link != null && link.TradeInReceiptLineId != lineId)
            return Conflict(new { message = "Serial đã được liên kết với dòng thu khác." });
        if (link?.Revision != input.Revision) return Stale();
        if (input.Remove)
        {
            if (link == null) return Stale();
            db.TradeInUnitLinks.Remove(link);
        }
        else
        {
            if (link == null)
            {
                if (serial.SoldAtUtc < line.ReceivedAtUtc)
                    return BadRequest(new { message = "Ngày bán serial trước ngày thu hàng." });
                if (await db.TradeInUnitLinks.CountAsync(x => x.TradeInReceiptLineId == lineId, ct) + 1 > line.Quantity)
                    return Conflict(new { message = "Đã đủ số lượng trên dòng thu." });
                link = new TradeInUnitLink { CompanyId = line.CompanyId, ProductSerialId = serial.Id, TradeInReceiptLineId = lineId };
                db.TradeInUnitLinks.Add(link);
            }
            link.RefurbishmentCost = input.Cost;
            link.Revision = Guid.NewGuid();
        }
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" }) { return Stale(); }
        return NoContent();
    }
}
