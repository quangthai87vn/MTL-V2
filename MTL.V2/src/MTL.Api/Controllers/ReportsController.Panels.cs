using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Sales;
using MTL.Domain.Identity;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    public sealed record Metric(string Label, object Value, string Unit = "", string? Hint = null);
    public sealed record Sheet(string Title, string[] Columns, List<object?[]> Rows, string? Hint = null)
    {
        public List<RowAction?>? Actions { get; init; }
    }
    public sealed record RowAction(string Kind, Guid Id, Guid? Revision, Guid? Selected = null, decimal? Cost = null);
    public sealed record Panel(List<Metric> Metrics, List<Sheet> Sheets);

    private IQueryable<SalesInvoice> ActiveInvoices() => db.SalesInvoices.AsNoTracking()
        .Where(x => !db.AuditLogs.Any(log => log.CompanyId == x.CompanyId &&
            log.EntityType == nameof(SalesInvoice) && log.Action == "Archive" && log.EntityId == x.Id.ToString()));

    private IQueryable<SalesInvoice> CompletedInvoices(DateTimeOffset start, DateTimeOffset end) =>
        Completed(ActiveInvoices()).Where(x => (x.DeliveredAtUtc ?? x.InvoiceDateUtc) >= start &&
            (x.DeliveredAtUtc ?? x.InvoiceDateUtc) < end);

    internal static IQueryable<SalesInvoice> Completed(IQueryable<SalesInvoice> invoices) =>
        invoices.Where(x => x.Status != InvoiceStatus.Cancelled &&
            ((x.Type == SalesInvoiceType.Sale && x.SalesOrderStatus == SalesOrderStatus.Delivered) ||
            (x.Type == SalesInvoiceType.Repair && (x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned))));

    [HttpGet("panel/{section}")]
    public async Task<ActionResult<Panel>> GetPanel(string section, DateOnly from, DateOnly to, CancellationToken ct, int? maintenanceMonths = null)
    {
        var admin = User.IsInRole(SystemRoles.Administrator);
        if (!admin && section is "finance" or "closing" or "debt" or "trade") return Forbid();
        if (maintenanceMonths is < 1 or > 60)
            return BadRequest(new { message = "Chọn chu kỳ bảo dưỡng từ 1 đến 60 tháng." });
        if (from.Year < 1900 || to.Year > 9998 || from > to || to.DayNumber - from.DayNumber > 3660)
            return BadRequest(new { message = "Chọn khoảng báo cáo hợp lệ, tối đa 10 năm." });
        var zone = GetBusinessTimeZone();
        var start = ToUtcStart(from, zone);
        var end = ToUtcStart(to.AddDays(1), zone);
        var now = DateTimeOffset.UtcNow;
        if (start >= now) return BadRequest(new { message = "Chưa đến kỳ báo cáo." });
        if (end > now) end = now;
        return section switch
        {
            "debt" => await DebtPanel(end, now, ct),
            "trade" => await TradePanel(start, end, ct),
            "sales" => await BuildSalesAsync(start, end, admin, ct),
            "repairs" => await BuildRepairsAsync(start, end, admin, ct),
            "finance" => await BuildFinanceAsync(start, end, admin, ct),
            "inventory" => await BuildInventoryAsync(start, end, admin, ct),
            "staff" => await BuildStaffAsync(start, end, admin, ct),
            "customers" => await BuildCustomersAsync(start, end, admin, ct, maintenanceMonths),
            "closing" => await BuildClosingAsync(start, end, admin, ct),
            _ => NotFound()
        };
    }
}
