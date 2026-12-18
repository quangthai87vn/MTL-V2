using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Domain.Inventory;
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
        var receipts = db.TradeInReceipts.AsNoTracking().Where(t =>
            t.ReceivedAtUtc < end && t.Status == TradeInReceiptStatus.Completed);
        var allocations = db.PaymentTradeInAllocations.AsNoTracking()
            .Where(a => a.Status == FinancialRecordStatus.Posted && a.Payment.Status != PaymentStatus.Failed &&
                a.Payment.Status != PaymentStatus.Draft &&
                (a.ReversalOfAllocationId == null ? a.Payment.Direction == PaymentDirection.Outbound :
                    a.Payment.Direction == PaymentDirection.Inbound));
        var payments = allocations.Where(a => a.Payment.DataQualityStatus == FinancialDataQualityStatus.Verified);
        var rows = await receipts
            .OrderByDescending(t => t.ReceivedAtUtc)
            .Select(t => new {
                t.Number, t.ReceivedAtUtc, t.TotalAmount,
                Review = allocations.Any(a => a.TradeInReceiptId == t.Id &&
                    a.Payment.DataQualityStatus != FinancialDataQualityStatus.Verified &&
                    (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) < end),
                Paid = payments.Where(a => a.TradeInReceiptId == t.Id &&
                    (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) < end)
                    .Sum(a => a.ReversalOfAllocationId == null ? a.Amount : -a.Amount),
                Reduction = db.DocumentOffsets.Where(a => a.TradeInReceiptId == t.Id &&
                    a.Status == FinancialAdjustmentStatus.Posted && a.EffectiveAtUtc < end)
                    .Sum(a => a.ReversalOfDocumentOffsetId == null ? a.Amount : -a.Amount)
                    + db.WriteOffs.Where(a => a.TradeInReceiptId == t.Id && a.Status == FinancialAdjustmentStatus.Posted &&
                        a.EffectiveAtUtc < end).Sum(a => a.ReversalOfWriteOffId == null ? a.Amount : -a.Amount)
            }).ToListAsync(ct);
        var zone = GetBusinessTimeZone();
        var period = rows.Where(x => x.ReceivedAtUtc >= start).ToList();
        var panel = new Panel([new("Thu mua", period.Sum(x => x.TotalAmount), "₫", "Phiếu hoàn tất theo ngày thu"),
            new("Đã trả đến cuối kỳ", core ? period.Sum(x => x.Paid) : "Chưa xác minh", "₫", "Của phiếu thu mua trong kỳ"),
            new("Còn phải trả", core ? period.Where(x => !x.Review).Sum(x => Math.Max(0,x.TotalAmount-x.Paid-x.Reduction)) : "Chưa xác minh", "₫", "Của phiếu thu mua trong kỳ")],
            [new("Phiếu thu mua", ["Ngày thu","Phiếu thu","Giá trị (₫)","Đã trả (₫)","Bù trừ và giảm trừ (₫)","Còn lại (₫)"],
                period.Select(x => new object?[]{PeopleDay(x.ReceivedAtUtc, zone),
                    x.Number,x.TotalAmount,core ? x.Paid : null,core ? x.Reduction : null,
                    core && !x.Review ? Math.Max(0,x.TotalAmount-x.Paid-x.Reduction) : core ? "Cần đối chiếu" : null}).ToList(),
                "Chỉ tính khoản chi đã xác minh. Tiền chi trong kỳ có thể thuộc phiếu cũ.")]);
        if (core)
        {
            var paid = await payments.Select(a => new {
                a.TradeInReceipt.Number, Voucher = a.Payment.Number, a.Payment.FinancialAccount.Name,
                At = a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc,
                Amount = a.ReversalOfAllocationId == null ? a.Amount : -a.Amount
            }).Where(a => a.At >= start && a.At < end).OrderByDescending(a => a.At).ToListAsync(ct);
            var review = rows.Where(x => x.Review).ToList();
            if (review.Count > 0)
            {
                panel.Metrics.Add(new("Cần đối chiếu chi trả",review.Count,"phiếu","Tạm loại khỏi tổng phải trả do có phân bổ chưa xác minh."));
                panel.Sheets.Add(new("Phân bổ chưa xác minh",["Ngày thu","Phiếu thu","Giá trị (₫)"],
                    review.Select(x => new object?[]{PeopleDay(x.ReceivedAtUtc,zone),x.Number,x.TotalAmount}).ToList()));
            }
            var owing = rows.Where(x => !x.Review && x.TotalAmount > x.Paid + x.Reduction).ToList();
            panel.Metrics.Add(new("Thực chi thu hàng", paid.Sum(x => x.Amount), "₫", "Theo ngày chi, trừ đảo đúng ngày hiệu lực"));
            panel.Metrics.Add(new("Phải trả mọi kỳ", owing.Sum(x => x.TotalAmount-x.Paid-x.Reduction), "₫", "Đến cuối kỳ chọn"));
            panel.Sheets.Add(new("Chi trả trong kỳ", ["Ngày chi","Phiếu thu","Chứng từ","Quỹ","Phân bổ (₫)"],
                paid.Select(x => new object?[]{PeopleDay(x.At, zone),x.Number,x.Voucher,x.Name,x.Amount}).ToList()));
            panel.Sheets.Add(new("Chưa trả hết", ["Ngày thu","Phiếu thu","Còn lại (₫)"],
                owing.Select(x => new object?[]{PeopleDay(x.ReceivedAtUtc, zone),x.Number,x.TotalAmount-x.Paid-x.Reduction}).ToList(),
                "Bao gồm phiếu hoàn tất trước kỳ. Số tính theo sổ, cần đối chiếu phiếu cũ thiếu chứng từ trước khi trả."));
        }
        await TradeUnits(panel, start, end, ct);
        return panel;
    }

    private async Task TradeUnits(Panel panel, DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        var query = db.TradeInReceiptLines.AsNoTracking().Where(l => l.TradeInReceipt.Status == TradeInReceiptStatus.Completed &&
            l.TradeInReceipt.ReceivedAtUtc >= start && l.TradeInReceipt.ReceivedAtUtc < end);
        var lines = await query.OrderByDescending(l => l.TradeInReceipt.ReceivedAtUtc).ThenBy(l => l.Id)
            .Select(l => new { l.Id,l.TradeInReceipt.Number,l.TradeInReceipt.ReceivedAtUtc,l.ProductName,l.Quantity,l.UnitPrice,l.LineTotal })
            .ToListAsync(ct);
        var links = await (from u in db.TradeInUnitLinks.AsNoTracking()
            join s in db.ProductSerials on u.ProductSerialId equals s.Id
            where query.Any(l => l.Id == u.TradeInReceiptLineId)
            select new { u.TradeInReceiptLineId,u.Revision,u.RefurbishmentCost,s.SerialNumber,s.Status,
                s.SalesInvoiceLineId,s.ProductId }).ToListAsync(ct);
        var byLine = links.ToLookup(x => x.TradeInReceiptLineId);
        var ids = links.Select(x => x.SalesInvoiceLineId).OfType<Guid>().Distinct().ToArray();
        var sold = await Completed(ActiveInvoices()).Where(i => i.Type == SalesInvoiceType.Sale &&
            i.DeliveredAtUtc <= DateTimeOffset.UtcNow && i.Lines.Any(l => ids.Contains(l.Id)))
            .Include(i => i.Lines).ToListAsync(ct);
        var units = (await db.ProductSerials.AsNoTracking().Where(s => s.SalesInvoiceLineId.HasValue &&
                ids.Contains(s.SalesInvoiceLineId.Value) && s.Status == ProductSerialStatus.Sold)
            .Select(s => new { s.SalesInvoiceLineId,s.ProductId,s.SerialNumber }).ToListAsync(ct))
            .ToLookup(s => (s.SalesInvoiceLineId,s.ProductId));
        var resale = new Dictionary<string,(string Number, DateTimeOffset At, decimal Net)>();
        foreach (var invoice in sold)
        {
            if (invoice.Lines.Sum(l => l.LineTotal) <= 0) continue;
            foreach (var (line,net) in NetLines(invoice))
            {
                if (line.ProductId is not Guid product) continue;
                var numbers = units[(line.Id,product)].Select(s => s.SerialNumber).Order(StringComparer.Ordinal).ToArray();
                if (numbers.Length != line.Quantity || !SerialEvidenceMatches(line.SerialNumbersJson, numbers)) continue;
                for (int i=0;i<numbers.Length;i++)
                    resale[numbers[i]] = (invoice.Number,invoice.DeliveredAtUtc!.Value,UnitNet(net,i,numbers.Length));
            }
        }

        var detail = new Sheet("Vòng đời máy thu", ["Phiếu thu","Hàng thu","Serial","Tình trạng","Số lượng","Giá thu / máy (₫)",
            "Tân trang (₫)","Hóa đơn","Ngày bán","Số ngày đến bán","Giá bán thuần (₫)","Lãi gộp (₫)"], [],
            "Tình trạng hiện tại của hàng thu trong kỳ. Liên kết đúng serial kho, kể cả máy bán sau kỳ. Để trống nếu chưa biết phí, nhập 0 nếu xác nhận không tốn phí. Không cộng thêm lãi này vào báo cáo bán hàng.")
            { Actions = CanLink ? [] : null };
        decimal unlinked = 0;
        int held = 0;
        var margins = new List<decimal>();
        var capital = new List<decimal>();
        foreach (var line in lines)
        {
            var linked = byLine[line.Id].ToList();
            decimal? price = line.UnitPrice > 0 && line.UnitPrice * line.Quantity == line.LineTotal ? line.UnitPrice : null;
            foreach (var unit in linked)
            {
                var inStock = unit.Status is ProductSerialStatus.InStock or ProductSerialStatus.Reserved;
                var cost = price + unit.RefurbishmentCost;
                if (inStock)
                {
                    held++;
                    if (cost.HasValue) capital.Add(cost.Value);
                }
                var sale = resale.GetValueOrDefault(unit.SerialNumber);
                var valid = unit.Status == ProductSerialStatus.Sold && sale.Number != null && sale.At >= line.ReceivedAtUtc;
                decimal? margin = valid ? sale.Net - cost : null;
                if (margin.HasValue) margins.Add(margin.Value);
                detail.Rows.Add([line.Number,line.ProductName,unit.SerialNumber,
                    inStock ? "Chưa bán" : valid ? "Đã giao" : "Cần đối chiếu",1,price,unit.RefurbishmentCost,
                    valid ? sale.Number : null,valid ? PeopleDay(sale.At,zone) : null,
                    valid ? (TimeZoneInfo.ConvertTime(sale.At,zone).Date-TimeZoneInfo.ConvertTime(line.ReceivedAtUtc,zone).Date).Days : null,
                    valid ? sale.Net : null,margin]);
                detail.Actions?.Add(new("unit",line.Id,unit.Revision,Cost:unit.RefurbishmentCost));
            }
            var remaining = line.Quantity-linked.Count;
            if (remaining <= 0) continue;
            unlinked += remaining;
            detail.Rows.Add([line.Number,line.ProductName,null,"Chưa liên kết",remaining,price,null,null,null,null,null,null]);
            detail.Actions?.Add(remaining >= 1 ? new("unit",line.Id,null) : null);
        }
        panel.Metrics.Add(new("Chưa liên kết",unlinked,"đơn vị"));
        panel.Metrics.Add(new("Máy thu còn trong kho",held,"máy","Hiện tại, chỉ tính serial đã liên kết"));
        panel.Metrics.Add(new("Vốn máy thu còn kho", capital.Count > 0 ? capital.Sum() : "—","₫",$"{capital.Count}/{held} máy đủ chi phí"));
        panel.Metrics.Add(new("Lãi gộp máy thu",margins.Count > 0 ? margins.Sum() : "—","₫",$"{margins.Count} máy có đủ chứng từ và chi phí"));
        panel.Sheets.Insert(1,detail);
    }
}
