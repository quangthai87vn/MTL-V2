using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    private sealed record Debt(Guid Id, string Number, string Name, string? Phone, DateTimeOffset InvoiceDateUtc,
        DateTimeOffset? Due, decimal TotalAmount, decimal Paid, decimal Returned, decimal Reduction)
    {
        public decimal Balance => Math.Max(0, TotalAmount - Reduction - Math.Max(0, Paid - Returned));
    }

    // Same signed movements as FinancialPositionReader, cut off by effective time, never today's PaidAmount.
    private async Task<List<Debt>> ReadDebt(IQueryable<SalesInvoice> invoices, DateTimeOffset end, CancellationToken ct)
    {
        var core = financialPayments.IsFinancialCoreWriter;
        return await invoices
            .Where(i => i.InvoiceDateUtc < end)
            .OrderBy(i => i.InvoiceDateUtc)
            .Select(i => new
            {
                i.Id, i.Number, i.CustomerName, i.CustomerPhone, i.InvoiceDateUtc, i.PaymentDueDateUtc, i.TotalAmount,
                Paid = core ? db.PaymentSalesAllocations
                    .Where(a => a.SalesInvoiceId == i.Id && a.Status == FinancialRecordStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfAllocationId == null ? a.Amount : -a.Amount)
                    : i.Payments.Where(p => !p.IsScheduled && p.PaidAtUtc < end).Sum(p => p.Amount),
                Returned = core ? db.PaymentRefunds.Where(r => r.Source == RefundSource.DocumentOverpayment &&
                    r.CreditNote != null && r.CreditNote.SalesInvoiceId == i.Id && r.EffectiveAtUtc < end &&
                    (r.RefundPayment.Status != PaymentStatus.Reversed || (r.RefundPayment.ReversedByPayment != null && r.RefundPayment.ReversedByPayment.PaidAtUtc >= end)) && r.RefundPayment.Status != PaymentStatus.Failed)
                    .Sum(r => r.Amount) : 0m,
                Reduction = core ? db.CreditNotes
                    .Where(a => a.SalesInvoiceId == i.Id && a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfCreditNoteId == null ? a.Amount : -a.Amount)
                    + db.WriteOffs
                    .Where(a => a.SalesInvoiceId == i.Id && a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfWriteOffId == null ? a.Amount : -a.Amount)
                    + db.DocumentOffsets
                    .Where(a => a.SalesInvoiceId == i.Id && a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfDocumentOffsetId == null ? a.Amount : -a.Amount) : 0m
            }).Select(x => new Debt(x.Id, x.Number, x.CustomerName, x.CustomerPhone, x.InvoiceDateUtc,
                x.PaymentDueDateUtc, x.TotalAmount, x.Paid, x.Returned, x.Reduction)).ToListAsync(ct);

    }

    private async Task<Panel> DebtPanel(DateTimeOffset end, DateTimeOffset now, CancellationToken ct)
    {
        var metrics = new List<Metric>();
        var exceptions = new Sheet("Cần đối soát", ["Ngày", "Tài khoản", "Chứng từ", "Vấn đề", "Số tiền (₫)"], []);
        var sheets = new List<Sheet>();
        await AppendFinanceAgingAsync(end, financialPayments.IsFinancialCoreWriter, metrics, sheets, exceptions, ct);
        var completed = CompletedInvoices(DateTimeOffset.MinValue, now);
        var due = (await ReadDebt(completed, now, ct)).Where(d => d.Balance > 0).ToList();
        var waiting = await ReadDebt(ActiveInvoices().Where(i => i.Status != InvoiceStatus.Cancelled &&
            i.SalesOrderStatus != SalesOrderStatus.Cancelled && i.SalesOrderStatus != SalesOrderStatus.Returned &&
            i.RepairStatus != RepairStatus.Cancelled && !completed.Any(x => x.Id == i.Id)), now, ct);
        metrics.Add(new("Nợ sau giao hiện tại", due.Sum(x => x.Balance), "₫"));
        metrics.Add(new("Quá hạn hiện tại", due.Where(x => x.Due < now).Sum(x => x.Balance), "₫"));
        metrics.Add(new("Chưa có hạn", due.Where(x => x.Due == null).Sum(x => x.Balance), "₫"));
        metrics.Add(new("Tạm tính trước giao", waiting.Sum(x => x.Balance), "₫", "Không cộng vào nợ sau giao."));
        var zone = GetBusinessTimeZone();
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        Sheet ListDebt(string label, IEnumerable<Debt> rows) => new(label,
            ["Hóa đơn", "Khách hàng", "Hạn trả", "Ngày quá hạn", "Còn lại (₫)"],
            rows.Where(x => x.Balance > 0).OrderBy(x => x.Due).Select(x => new object?[] {
                x.Number, x.Name, x.Due is {} d ? TimeZoneInfo.ConvertTime(d, zone).ToString("dd/MM/yyyy HH:mm") : "Chưa có hạn",
                x.Due is {} date ? Math.Max(0, (today - TimeZoneInfo.ConvertTime(date, zone).Date).Days) : null, x.Balance
            }).ToList(), "Hiện tại · Không phụ thuộc kỳ đang xem. Xác minh số liệu cũ trước khi nhắc nợ.");
        sheets.Insert(0, ListDebt("Nợ sau giao", due));
        sheets.Add(ListDebt("Tạm tính trước giao", waiting));
        sheets.Add(exceptions);
        return new(metrics, sheets);
    }

    private async Task<Panel> TradePanel(DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var core = financialPayments.IsFinancialCoreWriter;
        var rows = await db.TradeInReceipts.AsNoTracking()
            .Where(t => t.ReceivedAtUtc >= start && t.ReceivedAtUtc < end && t.Status == TradeInReceiptStatus.Completed)
            .OrderByDescending(t => t.ReceivedAtUtc)
            .Select(t => new {
                t.Number, t.ReceivedAtUtc, t.TotalAmount,
                Paid = db.PaymentTradeInAllocations.Where(a => a.TradeInReceiptId == t.Id &&
                    a.Status == FinancialRecordStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfAllocationId == null ? a.Amount : -a.Amount),
                Reduction = db.DocumentOffsets.Where(a => a.TradeInReceiptId == t.Id &&
                    a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfDocumentOffsetId == null ? a.Amount : -a.Amount)
                    + db.WriteOffs.Where(a => a.TradeInReceiptId == t.Id && a.Status == FinancialAdjustmentStatus.Posted &&
                        a.EffectiveAtUtc < end).Sum(a => a.ReversalOfWriteOffId == null ? a.Amount : -a.Amount)
            }).ToListAsync(ct);
        var zone = GetBusinessTimeZone();
        return new([new("Thu mua", rows.Sum(x => x.TotalAmount), "₫", "Phiếu hoàn tất theo ngày thu"),
            new("Đã trả đến cuối kỳ", core ? rows.Sum(x => x.Paid) : "Chưa xác minh", "₫"),
            new("Còn phải trả", core ? rows.Sum(x => Math.Max(0,x.TotalAmount-x.Paid-x.Reduction)) : "Chưa xác minh", "₫")],
            [new("Phiếu thu mua", ["Ngày thu","Phiếu thu","Giá trị (₫)","Đã trả (₫)","Bù trừ và giảm trừ (₫)","Còn lại (₫)"],
                rows.Select(x => new object?[]{TimeZoneInfo.ConvertTime(x.ReceivedAtUtc, zone).ToString("dd/MM/yyyy"),
                    x.Number,x.TotalAmount,core ? x.Paid : null,core ? x.Reduction : null,
                    core ? Math.Max(0,x.TotalAmount-x.Paid-x.Reduction) : null}).ToList(),
                "Chưa tính lãi từng máy khi thiếu liên kết serial và chi phí tân trang.")]);
    }
}
