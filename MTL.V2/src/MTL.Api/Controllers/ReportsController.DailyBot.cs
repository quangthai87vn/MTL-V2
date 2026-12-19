using Microsoft.EntityFrameworkCore;
using MTL.Api.StaffBot;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    internal async Task<DailyReport> DailyBotReport(DateOnly date, string time, DateTimeOffset start,
        DateTimeOffset end, bool money, CancellationToken ct)
    {
        decimal? revenue = null, collected = null, outstanding = null;
        if (money)
        {
            revenue = await EventRevenue(db, start, end, ct);
            collected = (await Receipts(start, end, [], null, ct)).Sum(r => r.Amount);
            outstanding = (await ReadDebt(CompletedInvoices(DateTimeOffset.MinValue, end), end, ct))
                .Sum(row => row.Balance);
        }

        // Count devices independently by event date, including work on earlier intakes.
        var counts = await ActiveInvoices()
            .Where(i => i.Type == SalesInvoiceType.Repair && i.Status != InvoiceStatus.Cancelled)
            .SelectMany(i => i.Repairs)
            .Where(r => r.Status != RepairStatus.Cancelled &&
                (r.ReceivedAtUtc >= start && r.ReceivedAtUtc < end ||
                 r.CompletedAtUtc >= start && r.CompletedAtUtc < end ||
                 r.DeliveredAtUtc >= start && r.DeliveredAtUtc < end))
            .Select(r => new {
                Received = r.ReceivedAtUtc >= start && r.ReceivedAtUtc < end,
                Completed = r.CompletedAtUtc >= start && r.CompletedAtUtc < end && r.Status != RepairStatus.Stopped &&
                    !r.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped && h.ChangedAtUtc < end),
                Delivered = r.DeliveredAtUtc >= start && r.DeliveredAtUtc < end &&
                    (r.Status == RepairStatus.Delivered || r.Status == RepairStatus.Returned)
            }).ToListAsync(ct);
        return new DailyReport(date, time, revenue, collected, outstanding, counts.Count(c => c.Received),
            counts.Count(c => c.Completed), counts.Count(c => c.Delivered));
    }
}
