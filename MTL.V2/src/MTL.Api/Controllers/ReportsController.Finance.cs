using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    private async Task<Panel> BuildFinanceAsync(DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
        => admin ? await BuildFinanceReconciliationAsync(start, end, false, ct) : new Panel([], []);

    private async Task<Panel> BuildClosingAsync(DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
        => admin ? await BuildFinanceReconciliationAsync(start, end, true, ct) : new Panel([], []);

    private sealed record FinanceMovement(DateTimeOffset At, Guid? Account, bool Cash, decimal Amount,
        string? Invoice, string? Reference, string? Note, FinancialLedgerEntryType Kind, bool Review,
        Guid Id, Guid? PaymentId, Guid? InvoiceId, bool Internal, FinancialLedgerEntryType? Original, string? OriginalNumber)
    {
        public bool Receipt => Original == FinancialLedgerEntryType.Receipt ||
            (Original == null && (Kind == FinancialLedgerEntryType.Receipt || Kind == FinancialLedgerEntryType.Adjustment && Amount > 0));
    }

    private async Task<List<FinanceMovement>> ReadMoves(DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var core = financialPayments.IsFinancialCoreWriter;
        var active = ActiveInvoices();
        List<FinanceMovement> moves;
        if (core)
        {
            moves = await db.FinancialLedgerEntries.AsNoTracking()
                .Where(e => e.Status == FinancialRecordStatus.Posted && e.Currency == "VND" &&
                    e.EffectiveAtUtc >= start && e.EffectiveAtUtc < end &&
                    e.EntryType != FinancialLedgerEntryType.OpeningBalance)
                .Select(e => new FinanceMovement(e.EffectiveAtUtc, e.FinancialAccountId,
                    e.FinancialAccount.AccountType == FinancialAccountType.Cash, e.SignedAmount, null,
                    e.Payment != null ? e.Payment.Number : e.InternalTransfer != null ? e.InternalTransfer.Number : null,
                    e.Reason ?? (e.Payment != null ? e.Payment.Notes : null), e.EntryType,
                    e.DataQualityStatus != FinancialDataQualityStatus.Verified, e.Id, e.PaymentId, null,
                    e.InternalTransferId != null || e.EntryType == FinancialLedgerEntryType.TransferIn ||
                    e.EntryType == FinancialLedgerEntryType.TransferOut ||
                    (e.ReversalOfLedgerEntry != null && e.ReversalOfLedgerEntry.InternalTransferId != null),
                    e.ReversalOfLedgerEntry != null ? e.ReversalOfLedgerEntry.EntryType : null,
                    e.ReversalOfLedgerEntry != null && e.ReversalOfLedgerEntry.Payment != null
                        ? e.ReversalOfLedgerEntry.Payment.Number : null)).ToListAsync(ct);
        }
        else
        {
            moves = await db.SalesPayments.AsNoTracking()
                .Where(p => !p.IsScheduled && p.PaidAtUtc >= start && p.PaidAtUtc < end &&
                    active.Any(i => i.Id == p.SalesInvoiceId))
                .Select(p => new FinanceMovement(p.PaidAtUtc, p.PaymentAccountId, p.Method == PaymentMethod.Cash,
                    p.Amount, p.SalesInvoice.Number, p.Reference, p.Notes,
                    p.Amount < 0 ? FinancialLedgerEntryType.Refund : FinancialLedgerEntryType.Receipt,
                    p.Method != PaymentMethod.Cash && p.PaymentAccountId == null, p.Id, null, p.SalesInvoiceId, false, null, null)).ToListAsync(ct);
            moves.AddRange(await db.PurchasePayments.AsNoTracking()
                .Where(p => p.PaidAtUtc >= start && p.PaidAtUtc < end &&
                    p.PurchaseInvoice.Status != PurchaseInvoiceStatus.Cancelled)
                .Select(p => new FinanceMovement(p.PaidAtUtc, p.PaymentAccountId, p.Method == PaymentMethod.Cash,
                    -p.Amount, p.PurchaseInvoice.Number, null, p.Notes, FinancialLedgerEntryType.Disbursement,
                    p.Method != PaymentMethod.Cash && p.PaymentAccountId == null, p.Id, null, null, false, null, null)).ToListAsync(ct));
        }

        return moves;
    }

    private async Task<Panel> BuildFinanceReconciliationAsync(DateTimeOffset start, DateTimeOffset end,
        bool closing, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        string Date(DateTimeOffset at) => Day(at).ToString("dd/MM/yyyy");
        var first = Day(start);
        var until = Day(end.AddTicks(-1)).AddDays(1);
        var core = financialPayments.IsFinancialCoreWriter;
        var accounts = await db.PaymentAccounts.AsNoTracking()
            .Select(a => new { a.Id, a.Name, a.AccountType, a.Currency }).ToDictionaryAsync(a => a.Id, ct);
        string Account(Guid? id, bool cash) => id is Guid key && accounts.TryGetValue(key, out var a)
            ? a.Name : cash ? "Tiền mặt" : "Chưa rõ tài khoản";
        var active = ActiveInvoices().AsNoTracking();
        var moves = await ReadMoves(start, end, ct);
        var external = moves.Where(m => !m.Internal).ToList();
        moves.Sort((a, b) => b.At.CompareTo(a.At));
        var source = core ? "Sổ VND đã ghi nhận, gồm chuyển nội bộ, loại số dư đầu kỳ."
            : "Thanh toán bán hàng, sửa chữa và mua hàng theo ngày thực trả, loại lịch hẹn.";
        decimal In(IEnumerable<FinanceMovement> rows) => rows.Sum(x => Math.Max(x.Amount, 0m));
        decimal Out(IEnumerable<FinanceMovement> rows) => rows.Sum(x => Math.Max(-x.Amount, 0m));
        decimal Cash(IEnumerable<FinanceMovement> rows) => rows.Where(x => x.Cash).Sum(x => x.Amount);
        decimal Received(IEnumerable<FinanceMovement> rows) => rows.Where(x => x.Receipt).Sum(x => x.Amount);
        decimal Spent(IEnumerable<FinanceMovement> rows) => -rows.Where(x => !x.Receipt).Sum(x => x.Amount);
        var metrics = new List<Metric>
        {
            new("Biến động tiền mặt", Cash(moves), "₫", source),
            new("Thực thu", Received(external), "₫", "Loại chuyển nội bộ, trừ đảo thu đúng kỳ."),
            new("Thực chi", Spent(external), "₫", "Gồm hoàn tiền, loại chuyển nội bộ."),
            new("Biến động ròng", Received(external) - Spent(external), "₫"),
            new("Tiền hoàn ra", Out(moves.Where(x => x.Kind == FinancialLedgerEntryType.Refund)), "₫")
        };
        var sheets = new List<Sheet>();
        var exceptions = new Sheet("Cần đối soát", ["Ngày", "Tài khoản", "Chứng từ", "Vấn đề", "Số tiền (₫)"], []);
        var daily = new Sheet("Dòng tiền theo ngày", ["Ngày", "Tiền vào (₫)", "Tiền ra (₫)", "Ròng (₫)", "Biến động tiền mặt (₫)"], [], "Dòng tiền đối ngoại, trừ các khoản đảo theo ngày hiệu lực.");
        foreach (var g in external.GroupBy(x => Day(x.At)))
            daily.Rows.Add([g.Key.ToString("dd/MM/yyyy"), Received(g), Spent(g), Received(g) - Spent(g), Cash(g)]);
        var totals = new Sheet("Đối chiếu tài khoản", ["Tài khoản", "Hình thức", "Số giao dịch", "Vào (₫)", "Ra (₫)", "Ròng (₫)"], [], source);
        foreach (var g in moves.GroupBy(x => (x.Account, x.Cash)))
            totals.Rows.Add([Account(g.Key.Account, g.Key.Cash), g.Key.Cash ? "Tiền mặt" : "Không tiền mặt",
                g.Count(), In(g), Out(g), In(g) - Out(g)]);
        sheets.AddRange([totals, daily, exceptions]);

        Sheet Detail(string title) => new(title, ["Thời điểm", "Tài khoản", "Hóa đơn", "Tham chiếu", "Loại", "Biến động (₫)", "Ghi chú"], [], source);
        var journal = Detail("Sổ giao dịch");
        var expenses = Detail("Các khoản chi");
        var refunds = Detail("Hoàn tiền");
        var changes = Detail("Điều chỉnh và đảo giao dịch");
        foreach (var x in moves)
        {
            var name = Account(x.Account, x.Cash);
            var label = x.Kind switch
            {
                FinancialLedgerEntryType.Receipt => "Thu",
                FinancialLedgerEntryType.Disbursement => "Chi",
                FinancialLedgerEntryType.Refund => "Hoàn tiền",
                FinancialLedgerEntryType.TransferIn => "Chuyển đến",
                FinancialLedgerEntryType.TransferOut => "Chuyển đi",
                FinancialLedgerEntryType.Reversal => "Đảo giao dịch",
                _ => "Điều chỉnh"
            };
            object?[] row = [TimeZoneInfo.ConvertTime(x.At, zone).ToString("dd/MM/yyyy HH:mm"), name,
                x.Invoice, x.Reference, x.OriginalNumber == null ? label : label + " · " + x.OriginalNumber, x.Amount, x.Note];
            journal.Rows.Add(row);
            if (x.Kind == FinancialLedgerEntryType.Disbursement && x.Amount < 0) expenses.Rows.Add(row);
            if (x.Kind == FinancialLedgerEntryType.Refund) refunds.Rows.Add(row);
            if (x.Kind is FinancialLedgerEntryType.Adjustment or FinancialLedgerEntryType.Reversal) changes.Rows.Add(row);
            if (x.Review) exceptions.Rows.Add([Date(x.At), name, x.Invoice ?? x.Reference, "Cần xác minh giao dịch", x.Amount]);
        }
        sheets.AddRange([journal, expenses, refunds, changes]);

        if (core)
        {
            var fees = await db.FinanceDisbursements.AsNoTracking()
                .Where(d => d.Status == FinanceDisbursementStatus.Posted && d.EffectiveAtUtc >= start &&
                    d.EffectiveAtUtc < end && d.FinanceReceivable.Currency == "VND" &&
                    active.Any(i => i.Id == d.FinanceReceivable.SalesInvoiceId))
                .OrderByDescending(d => d.EffectiveAtUtc)
                .Select(d => new { d.EffectiveAtUtc, d.FinanceReceivable.SalesInvoice.Number, d.BankReference,
                    Fee = d.ReversalOfFinanceDisbursementId == null ? d.WithheldFeeAmount : -d.WithheldFeeAmount })
                .ToListAsync(ct);
            metrics.Add(new("Phí giải ngân bị khấu trừ", fees.Sum(d => d.Fee), "₫"));
            sheets.Add(new("Chi phí giải ngân", ["Ngày", "Hóa đơn", "Tham chiếu", "Phí (₫)"],
                fees.Select(d => new object?[] { Date(d.EffectiveAtUtc), d.Number, d.BankReference, d.Fee }).ToList(),
                "Phí đã khấu trừ khi giải ngân, không trừ thêm vào dòng tiền."));
        }

        if (closing)
        {
            var counts = await db.DailyCashClosings.AsNoTracking()
                .Where(c => c.BusinessDate >= first && c.BusinessDate < until && c.FinancialAccount.Currency == "VND")
                .OrderByDescending(c => c.BusinessDate).ToListAsync(ct);
            var check = new Sheet("Kiểm quỹ theo ngày", ["Ngày", "Tài khoản", "Trạng thái", "Đầu ngày (₫)",
                "Cuối ngày theo sổ (₫)", "Thực đếm (₫)", "Chênh lệch (₫)", "Lý do"], [], "Theo biên bản kiểm quỹ đã lưu.");
            var byDay = moves.Where(x => x.Cash && x.Account.HasValue)
                .GroupBy(x => (Day(x.At), x.Account.GetValueOrDefault()))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
            foreach (var c in counts)
            {
                var date = c.BusinessDate.ToString("dd/MM/yyyy");
                var name = Account(c.FinancialAccountId, true);
                var status = c.Status switch
                {
                    DailyCashClosingStatus.Approved => "Đã duyệt",
                    DailyCashClosingStatus.Closed => "Đã chốt",
                    DailyCashClosingStatus.Reopened => "Mở lại",
                    _ => "Nháp"
                };
                if (core && byDay.Remove((c.BusinessDate, c.FinancialAccountId), out var movement))
                {
                    var gap = c.LedgerClosingBalance - c.OpeningBalance - movement;
                    if (gap != 0m) exceptions.Rows.Add([date, name, null, "Biến động khác biên bản kiểm quỹ", gap]);
                }
                var diff = c.CountedAmount - c.LedgerClosingBalance;
                check.Rows.Add([date, name, status, c.OpeningBalance, c.LedgerClosingBalance, c.CountedAmount, diff, c.DifferenceReason]);
                if (diff != 0m) exceptions.Rows.Add([date, name, null, diff == null ? "Chưa kiểm đếm" : "Lệch quỹ", diff]);
            }
            if (core)
                foreach (var ((date, id), amount) in byDay)
                    exceptions.Rows.Add([date.ToString("dd/MM/yyyy"), Account(id, true), null, "Chưa có biên bản kiểm quỹ", amount]);
            sheets.Insert(0, check);
            var completed = await CompletedInvoices(start, end).CountAsync(ct);
            metrics.Add(new("Hóa đơn hoàn tất", completed));
        }
        metrics.Add(new("Mục cần đối soát", exceptions.Rows.Count));
        return new Panel(metrics, sheets);
    }

    private async Task AppendFinanceAgingAsync(DateTimeOffset end, bool core, List<Metric> metrics,
        List<Sheet> sheets, Sheet exceptions, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        var last = Day(end.AddTicks(-1));
        var aging = new Sheet("Tuổi nợ cuối kỳ", ["Loại", "Hóa đơn", "Đối tác", "Ngày hóa đơn", "Tuổi nợ",
            "Giá trị (₫)", "Đã thanh toán (₫)", "Giảm trừ (₫)", "Còn nợ (₫)"], [],
            "Tuổi nợ tính từ ngày hóa đơn đến cuối kỳ, theo trạng thái chứng từ hiện tại.");
        sheets.Add(aging);

        var salesDebt = (await ReadDebt(CompletedInvoices(DateTimeOffset.MinValue, end), end, ct))
            .Select(i => new { i.Number, i.InvoiceDateUtc, i.TotalAmount, Party = i.Name, i.Paid, i.Returned, i.Reduction }).ToList();
        var purchaseDebt = await db.PurchaseInvoices.AsNoTracking().Where(i => i.Status == PurchaseInvoiceStatus.Processed)
            .Where(i => i.InvoiceDateUtc < end)
            .OrderBy(i => i.InvoiceDateUtc)
            .Select(i => new
            {
                i.Number, i.InvoiceDateUtc, i.TotalAmount, Party = i.Supplier.Name,
                Paid = core ? db.PaymentPurchaseAllocations
                    .Where(a => a.PurchaseInvoiceId == i.Id && a.Status == FinancialRecordStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfAllocationId == null ? a.Amount : -a.Amount)
                    : i.Payments.Where(p => p.PaidAtUtc < end).Sum(p => p.Amount),
                Returned = 0m,
                Reduction = core ? db.CreditNotes
                    .Where(a => a.PurchaseInvoiceId == i.Id && a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfCreditNoteId == null ? a.Amount : -a.Amount)
                    + db.WriteOffs
                    .Where(a => a.PurchaseInvoiceId == i.Id && a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfWriteOffId == null ? a.Amount : -a.Amount) : 0m
            }).ToListAsync(ct);
        foreach (var receivable in new[] { true, false })
        {
            var type = receivable ? "Phải thu" : "Phải trả";
            decimal total = 0m;
            foreach (var item in receivable ? salesDebt : purchaseDebt)
            {
                var paid = Math.Max(0m, item.Paid - item.Returned);
                var balance = item.TotalAmount - paid - item.Reduction;
                var date = Day(item.InvoiceDateUtc);
                if (balance < 0)
                    exceptions.Rows.Add([date.ToString("dd/MM/yyyy"), null, item.Number, "Thanh toán vượt " + type.ToLowerInvariant(), -balance]);
                if (balance <= 0) continue;
                var band = (last.DayNumber - date.DayNumber) switch
                {
                    <= 30 => "0–30 ngày",
                    <= 60 => "31–60 ngày",
                    <= 90 => "61–90 ngày",
                    _ => "Trên 90 ngày"
                };
                total += balance;
                aging.Rows.Add([type, item.Number, item.Party, date.ToString("dd/MM/yyyy"), band,
                    item.TotalAmount, paid, item.Reduction, balance]);
            }
            metrics.Add(new(type + " cuối kỳ", total, "₫", receivable ? "Hóa đơn hoàn tất" : "Phiếu mua đã xử lý"));
        }
    }
}
