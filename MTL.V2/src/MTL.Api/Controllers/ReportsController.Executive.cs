using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    // A reversal is a separate event on its own date. Its original still belongs to the original period.
    internal static Task<decimal> EventRevenue(AppDbContext context, DateTimeOffset start, DateTimeOffset end, CancellationToken ct) =>
        context.RevenueEvents.AsNoTracking()
            .Where(e => (e.Status == FinancialRecordStatus.Posted || e.Status == FinancialRecordStatus.Reversed) &&
                e.RevenueDateUtc >= start && e.RevenueDateUtc < end)
            .SumAsync(e => e.EventType == RevenueEventType.Reversal ? -e.Amount : e.Amount, ct);

    private sealed record Row(Guid Id, DateTimeOffset At, string Number, string Label, decimal? Amount,
        Guid? InvoiceId = null, string? Phone = null, string? Source = null, string? Account = null, bool Review = false);
    private sealed record MoneyRow(FinanceMovement Move, Row Data);
    private sealed record Link(Guid AllocationId, Guid InvoiceId, Guid PaymentId, string Number, string Account, DateTimeOffset At,
        decimal Amount, FinancialAllocationPurpose Purpose, DateTimeOffset? Delivered, bool Review);

    private async Task<List<Link>> Receipts(DateTimeOffset start, DateTimeOffset end, Guid[] delivered,
        Guid? invoice, CancellationToken ct)
    {
        var active = ActiveInvoices();
        if (!financialPayments.IsFinancialCoreWriter)
            return await db.SalesPayments.AsNoTracking().Where(p => !p.IsScheduled && p.PaidAtUtc < end &&
                (invoice != null ? p.SalesInvoiceId == invoice : p.PaidAtUtc >= start || delivered.Contains(p.SalesInvoiceId)) &&
                active.Any(i => i.Id == p.SalesInvoiceId))
                .Select(p => new Link(p.Id, p.SalesInvoiceId, p.Id, p.SalesInvoice.Number,
                    p.PaymentAccount == null ? "Tiền mặt" : p.PaymentAccount.Name, p.PaidAtUtc, p.Amount,
                    FinancialAllocationPurpose.Settlement, p.SalesInvoice.DeliveredAtUtc, true)).ToListAsync(ct);

        return await SalesReceiptMovements(db).Where(a => active.Any(i => i.Id == a.SalesInvoiceId))
            .Select(a => new { A = a, At = a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc })
            .Where(x => x.At < end && (invoice != null ? x.A.SalesInvoiceId == invoice :
                x.At >= start || delivered.Contains(x.A.SalesInvoiceId)))
            .Select(x => new Link(x.A.Id, x.A.SalesInvoiceId, x.A.PaymentId, x.A.SalesInvoice.Number,
                x.A.Payment.FinancialAccount.Name, x.At, x.A.ReversalOfAllocationId == null ? x.A.Amount : -x.A.Amount,
                x.A.Purpose, x.A.SalesInvoice.DeliveredAtUtc, x.A.Payment.DataQualityStatus != FinancialDataQualityStatus.Verified))
            .ToListAsync(ct);
    }

    private static string ReceiptLabel(FinancialAllocationPurpose p) => p switch
    {
        FinancialAllocationPurpose.Deposit => "Đặt cọc",
        FinancialAllocationPurpose.DebtCollection => "Thu nợ",
        FinancialAllocationPurpose.Reversal => "Đảo thu",
        _ => "Thanh toán"
    };

    private async Task<Dictionary<string,List<Row>>> Alerts(DateTimeOffset now, bool admin, bool sales, CancellationToken ct)
    {
        Dictionary<string,List<Row>> groups = [];
        if (sales)
        {
            groups["late"] = []; groups["long"] = []; groups["pickup"] = [];
            var devices = await ActiveInvoices().Where(i => i.Type == SalesInvoiceType.Repair && i.Status != InvoiceStatus.Cancelled)
                .SelectMany(i => i.Repairs).Where(r => r.ReceivedAtUtc <= now && r.Status != RepairStatus.Cancelled &&
                    r.Status != RepairStatus.Delivered && r.Status != RepairStatus.Returned)
                .Select(r => new { r.Id, r.SalesInvoiceId, r.SalesInvoice.Number, r.DeviceModel, r.SalesInvoice.CustomerName,
                    r.SalesInvoice.CustomerPhone, r.Status, r.ReceivedAtUtc, r.RepairStartedAtUtc,
                    Due = r.ExpectedReturnAtUtc ?? r.SalesInvoice.ExpectedReturnAtUtc,
                    Ready = r.StatusHistory.Where(h => h.ToStatus == RepairStatus.AwaitingPickup ||
                        h.ToStatus == RepairStatus.ReadyForReturn || h.ToStatus == RepairStatus.Stopped ||
                        h.ToStatus == RepairStatus.RepairCompleted).Max(h => (DateTimeOffset?)h.ChangedAtUtc) ?? r.CompletedAtUtc })
                .ToListAsync(ct);
            foreach (var d in devices)
            {
                var ready = d.Status is RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn or RepairStatus.Stopped or RepairStatus.RepairCompleted;
                var since = d.RepairStartedAtUtc ?? d.ReceivedAtUtc;
                var row = new Row(d.Id, since, d.Number, d.DeviceModel + " · " + d.CustomerName, null, d.SalesInvoiceId, d.CustomerPhone);
                if (d.Due is {} due && due < now) groups["late"].Add(row with { At = due });
                if (!ready && since <= now.AddDays(-3)) groups["long"].Add(row);
                if (ready && d.Ready is {} at && at <= now.AddHours(-48)) groups["pickup"].Add(row with { At = at });
            }
        }
        if (admin)
        {
            var overdue = CompletedInvoices(DateTimeOffset.MinValue, now).Where(i => i.PaymentDueDateUtc < now);
            groups["due"] = (await ReadDebt(overdue, now, ct)).Where(d => d.Balance > 0)
                .Select(d => new Row(d.Id, d.Due!.Value, d.Number, d.Name, d.Balance, sales ? d.Id : null, sales ? d.Phone : null)).ToList();
        }
        if (User.HasClaim("permission", Permissions.ProductsRead))
            groups["stock"] = await (from s in db.ProductSerials.AsNoTracking()
                join p in db.Products.AsNoTracking() on s.ProductId equals p.Id
                where (s.Status == ProductSerialStatus.InStock || s.Status == ProductSerialStatus.Reserved) &&
                    s.PurchasedAtUtc <= now.AddDays(-90)
                select new Row(s.Id, s.PurchasedAtUtc!.Value, p.Sku, s.SerialNumber + " · " + p.Name, null, null, null, null, null, false)).ToListAsync(ct);
        return groups;
    }

    [HttpGet("executive")]
    public async Task<IActionResult> Executive(DateOnly from, DateOnly to, CancellationToken ct,
        string? detail = null, string? source = null, Guid? invoice = null, int page = 1, int size = 25,
        string? bucket = null, DateTimeOffset? asOf = null)
    {
        var zone = GetBusinessTimeZone();
        var clock = DateTimeOffset.UtcNow;
        var now = asOf?.ToUniversalTime() ?? clock;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (from.Year < 1900 || to < from || to > today || to.DayNumber - from.DayNumber > 3660 ||
            now > clock || now < clock.AddHours(-2)) return BadRequest(new { message = "Kiểm tra lại kỳ báo cáo hoặc làm mới dữ liệu." });
        var start = ToUtcStart(from, zone);
        var end = to == today ? now : ToUtcStart(to.AddDays(1), zone);
        var span = to.DayNumber - from.DayNumber + 1;
        var previous = start.AddDays(-span);
        var prevEnd = end.AddDays(-span);
        var admin = User.IsInRole(SystemRoles.Administrator);
        var sales = User.HasClaim("permission", Permissions.SalesRead);
        string Bucket(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).ToString(span == 1 ? "HH'h'" :
            span > 92 ? "MM/yyyy" : "dd/MM/yyyy");

        IActionResult PageOf(IEnumerable<Row> rows)
        {
            page = Math.Clamp(page, 1, 1000000);
            size = Math.Clamp(size, 1, 100);
            var list = rows.Where(r => bucket == null || Bucket(r.At) == bucket)
                .OrderByDescending(r => r.At).ThenBy(r => r.Id).ToList();
            return Ok(new { count = list.Count, total = list.Sum(r => r.Amount ?? 0), page, size,
                items = list.Skip((page-1)*size).Take(size) });
        }

        if (detail == "history")
        {
            if (!admin || !sales || invoice == null) return Forbid();
            var history = await Receipts(start, now, [], invoice, ct);
            return PageOf(history.Select(x => new Row(x.AllocationId,x.At,x.Number,ReceiptLabel(x.Purpose),x.Amount,
                null,null,null,x.Account,x.Review)));
        }
        var alerts = detail is null or "late" or "long" or "pickup" or "due" or "stock"
            ? await Alerts(now, admin, sales, ct) : [];
        if (detail != null && alerts.TryGetValue(detail, out var alertRows)) return PageOf(alertRows);
        if (detail != null && (detail != "delivered" && !admin || detail == "delivered" && !sales)) return Forbid();

        var docs = await CompletedInvoices(detail == null ? previous : start,end).OrderBy(i => i.Id)
            .Select(i => new { i.Id, i.Number, i.CustomerName, i.Type, i.TotalAmount, i.DeliveredAtUtc,
                Date = i.DeliveredAtUtc ?? i.InvoiceDateUtc,
                Credit = i.RepairStatus == RepairStatus.Returned ? db.CreditNotes.Where(c =>
                    c.SalesInvoiceId == i.Id && c.Status == FinancialAdjustmentStatus.Posted && c.EffectiveAtUtc < end)
                    .Sum(c => c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount) : 0m }).ToListAsync(ct);
        var delivered = docs.Where(i => i.Date >= start).Select(i => new Row(i.Id,i.Date,i.Number,
            (i.Type == SalesInvoiceType.Sale ? "Bán hàng" : "Sửa chữa") + " · " + i.CustomerName,
            i.TotalAmount - i.Credit, sales ? i.Id : null, Review:i.DeliveredAtUtc == null)).ToList();
        if (detail == "delivered") return PageOf(delivered);
        var value = delivered.Sum(r => r.Amount ?? 0);
        var previousValue = docs.Where(i => i.Date < prevEnd).Sum(i => i.TotalAmount - i.Credit);
        var moves = admin ? await ReadMoves(detail == null ? previous : start,end,ct) : [];
        var period = moves.Where(m => m.At >= start).ToList();
        var links = admin ? await Receipts(start,end,delivered.Select(r => r.Id).ToArray(),null,ct) : [];
        var byPayment = links.ToLookup(a => a.PaymentId);
        var names = admin ? await db.PaymentAccounts.AsNoTracking().Where(a => a.Currency == "VND")
            .ToDictionaryAsync(a => a.Id,a => a.Name,ct) : [];
        var cash = period.Where(m => !m.Internal).Select(m => {
            var docsForPayment = byPayment[m.PaymentId ?? m.Id].ToList();
            var match = docsForPayment.Count > 0 && docsForPayment.All(x=>x.InvoiceId==docsForPayment[0].InvoiceId)
                ? docsForPayment[0] : null;
            var label = m.Kind switch {
                FinancialLedgerEntryType.Reversal => "Đảo · " + (m.OriginalNumber ?? "Cần đối chiếu"),
                FinancialLedgerEntryType.Refund => "Hoàn tiền",
                FinancialLedgerEntryType.Disbursement => "Chi tiền",
                _ => match == null ? "Giao dịch" : ReceiptLabel(match.Purpose)
            };
            var account = m.Account is {} id && names.TryGetValue(id,out var name) ? name : m.Cash ? "Tiền mặt" : "Chưa rõ nguồn";
            var reference = docsForPayment.Count > 0 ? string.Join(", ",docsForPayment.Select(d=>d.Number).Distinct()) :
                m.Invoice ?? m.Reference ?? "Chưa rõ chứng từ";
            return new MoneyRow(m,new Row(m.Id,m.At,reference,label,m.Amount,sales ? match?.InvoiceId : null,null,
                m.Account?.ToString() ?? (m.Cash ? "cash" : "unknown"),account,m.Review));
        }).ToList();
        var inbound = cash.Where(x=>x.Move.Receipt).Select(x=>x.Data).ToList();
        var outbound = cash.Where(x=>!x.Move.Receipt).Select(x=>x.Data with { Amount = -x.Data.Amount }).ToList();
        if (detail != null) return detail switch {
            "in" => PageOf(inbound.Where(x => source == null || x.Source == source)),
            "out" => PageOf(outbound),
            "net" => PageOf(cash.Select(x => x.Data)),
            _ => Forbid()
        };

        var received = inbound.Sum(x => x.Amount ?? 0m);
        var spent = outbound.Sum(x => x.Amount ?? 0m);
        var last = moves.Where(m => !m.Internal && m.At < prevEnd).ToList();
        var previousIn = last.Where(m => m.Receipt).Sum(m => m.Amount);
        var previousOut = -last.Where(m => !m.Receipt).Sum(m => m.Amount);
        var docIds = delivered.Select(x => x.Id).ToHashSet();
        var prior = links.Where(a => a.At < start && docIds.Contains(a.InvoiceId)).Sum(a => a.Amount);
        var debts = links.Where(a => a.At >= start && a.Delivered < start).Sum(a => a.Amount);
        var deposits = links.Where(a => a.At >= start && !docIds.Contains(a.InvoiceId) &&
            (a.Delivered == null || a.Delivered >= end) && a.Purpose == FinancialAllocationPurpose.Deposit).Sum(a => a.Amount);
        var unpaid = admin ? (await ReadDebt(CompletedInvoices(start,end),end,ct)).Sum(d => d.Balance) : 0;
        var deliveredByTime = delivered.ToLookup(r => Bucket(r.At));
        var receiptsByTime = inbound.ToLookup(r => Bucket(r.At));
        var bars = delivered.Concat(inbound).OrderBy(r => r.At).Select(r => Bucket(r.At)).Distinct()
            .Select(key => new { key, delivered = deliveredByTime[key].Sum(r => r.Amount),
                received = admin ? receiptsByTime[key].Sum(r => r.Amount) : null });
        var funds = new List<object>();
        if (admin && financialPayments.IsFinancialCoreWriter)
        {
            var accounts = await db.PaymentAccounts.AsNoTracking().Where(a => a.Currency == "VND")
                .Select(a => new { a.Id,a.Name,a.OpeningBalance,a.LedgerStartAtUtc,
                    Prior = db.FinancialLedgerEntries.Where(e => e.FinancialAccountId == a.Id &&
                        e.Status == FinancialRecordStatus.Posted && e.Currency == "VND" &&
                        e.DataQualityStatus == FinancialDataQualityStatus.Verified &&
                        e.EntryType != FinancialLedgerEntryType.OpeningBalance &&
                        e.EffectiveAtUtc >= a.LedgerStartAtUtc && e.EffectiveAtUtc < start).Sum(e => e.SignedAmount)
                }).ToListAsync(ct);
            foreach (var a in accounts)
            {
                var current = period.Where(x => x.Account == a.Id).ToList();
                var opening = a.LedgerStartAtUtc <= start ? a.OpeningBalance + a.Prior : null;
                var change = current.Where(m => !m.Review).Sum(m => m.Amount);
                funds.Add(new { a.Id,a.Name,opening,change,expected = opening + change,review = current.Count(m => m.Review) });
            }
        }
        return Ok(new {
            now, value, previousValue, count = delivered.Count, estimated = delivered.Count(d => d.Review), sales, bars,
            alerts = alerts.Select(kv => new { key=kv.Key, count=kv.Value.Count, total=kv.Value.Sum(r=>r.Amount) }),
            devices = alerts.Where(a=>a.Key is "late" or "long" or "pickup").SelectMany(a=>a.Value).DistinctBy(r=>r.Id).Count(),
            finance = admin ? new {
                received,spent,previousIn,previousOut,prior,debts,deposits,unpaid,
                review = cash.Count(x=>x.Move.Review), legacy = !financialPayments.IsFinancialCoreWriter,
                revenue = await EventRevenue(db,start,end,ct), funds,
                sources = inbound.GroupBy(x=>x.Source).Select(g=>new { key=g.Key,label=g.First().Account,
                    amount=g.Sum(x=>x.Amount),count=g.Count() }).OrderByDescending(g=>g.amount)
            } : null
        });
    }
}
