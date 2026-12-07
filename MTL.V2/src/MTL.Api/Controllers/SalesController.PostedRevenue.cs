using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    private async Task<string?> AdjustPostedRevenueAsync(
        SalesInvoice invoice, decimal previousTotal, string reason, string key, CancellationToken ct)
    {
        if (!financialPayments.IsFinancialCoreWriter || invoice.TotalAmount == previousTotal)
            return null;
        if (revenueRecognition is null)
            return "Không thể điều chỉnh doanh thu vì thiếu dịch vụ ghi nhận doanh thu.";

        var active = await db.RevenueEvents.AsNoTracking()
            .Where(e => e.SalesInvoiceId == invoice.Id && e.Status == FinancialRecordStatus.Posted &&
                e.EventType != RevenueEventType.Reversal)
            .OrderBy(e => e.Id)
            .Select(e => new { e.Id, e.RepairOrderId, e.Amount })
            .ToListAsync(ct);

        var targets = new List<(Guid? RepairId, decimal Amount)>();
        if (invoice.Type == SalesInvoiceType.Repair)
        {
            var repairs = await db.RepairOrders.AsNoTracking()
                .Where(r => r.SalesInvoiceId == invoice.Id)
                .OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.EstimatedCost })
                .ToListAsync(ct);
            if (repairs.Count == 0)
                return "Phiếu sửa chữa không có thiết bị để phân bổ doanh thu.";

            // Match delivery allocation, reserving the rounding remainder for the last device.
            var total = await NetTotalAsync(invoice, ct);
            var basis = repairs.Sum(r => Math.Max(0m, r.EstimatedCost));
            var remaining = total;
            foreach (var repair in repairs)
            {
                var share = basis > 0m
                    ? total * Math.Max(0m, repair.EstimatedCost) / basis
                    : total / repairs.Count;
                var amount = repair.Id == repairs[^1].Id ? remaining
                    : Math.Min(remaining, Math.Round(share, 2, MidpointRounding.AwayFromZero));
                targets.Add((repair.Id, amount));
                remaining -= amount;
            }
        }
        else
        {
            targets.Add((null, invoice.TotalAmount));
        }

        var now = DateTimeOffset.UtcNow;
        FinancialCommandContext Context(string action, object command) =>
            BuildFinancialCommandContext(invoice, $"posted-revenue:{action}", key, now, command);

        // Adjustments must be positive. Reverse only buckets that shrink or disappear.
        foreach (var group in active.GroupBy(e => e.RepairOrderId))
        {
            var target = targets.SingleOrDefault(t => t.RepairId == group.Key).Amount;
            if (group.Sum(e => e.Amount) <= target) continue;
            foreach (var entry in group)
            {
                var reverse = new ReverseRevenueCommand(entry.Id, now, reason);
                await revenueRecognition.ReverseAsync(Context($"reverse:{entry.Id:N}", reverse), reverse, ct);
            }
        }

        foreach (var (repairId, amount) in targets)
        {
            var posted = active.Where(e => e.RepairOrderId == repairId).Sum(e => e.Amount);
            if (amount == 0m || amount == posted) continue;
            var source = repairId ?? invoice.Id;
            if (posted > 0m && posted < amount)
            {
                var adjust = new AdjustRevenueCommand(invoice.Id, repairId, amount - posted, now, reason);
                await revenueRecognition.AdjustAsync(Context($"adjust:{source:N}", adjust), adjust, ct);
            }
            else
            {
                var recognize = new RecognizeRevenueCommand(invoice.Id, repairId, amount, now, reason);
                await revenueRecognition.RecognizeAsync(Context($"recognize:{source:N}", recognize), recognize, ct);
            }
        }
        return null;
    }
}
