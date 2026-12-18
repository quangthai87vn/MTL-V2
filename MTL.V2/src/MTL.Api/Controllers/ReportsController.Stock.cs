using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class ReportsController
{
    // Share the exact discount and rounding policy with trade-in resale attribution.
    private static IEnumerable<(SalesInvoiceLine Line, decimal Net)> NetLines(SalesInvoice invoice)
    {
        var subtotal = invoice.Lines.Sum(l => l.LineTotal);
        var target = invoice.TotalAmount - invoice.TaxAmount;
        decimal running = 0, allocated = 0;
        foreach (var line in invoice.Lines.OrderBy(l => l.Id))
        {
            running += line.LineTotal;
            var cumulative = subtotal == 0 ? running : running == subtotal ? target : Math.Round(target * running / subtotal, 2);
            yield return (line, cumulative - allocated);
            allocated = cumulative;
        }
    }

    private static bool SerialEvidenceMatches(string? json, string[] numbers)
    {
        if (string.IsNullOrWhiteSpace(json)) return true;
        try
        {
            var recorded = JsonSerializer.Deserialize<string[]>(json);
            return recorded != null && (recorded.Length == 0 || recorded.Order(StringComparer.Ordinal).SequenceEqual(numbers));
        }
        catch (JsonException) { return false; }
    }

    private static decimal UnitNet(decimal net, int index, int count) =>
        Math.Round(net * (index + 1) / count, 2) - Math.Round(net * index / count, 2);

    private async Task<Panel> BuildSalesAsync(DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
    {
        var query = CompletedInvoices(start, end).AsNoTracking().Where(i => i.Type == SalesInvoiceType.Sale);
        var invoices = await query.Include(i => i.Lines).Include(i => i.Discounts).AsSplitQuery()
            .OrderByDescending(i => i.InvoiceDateUtc).ThenBy(i => i.Number).ToListAsync(ct);
        var returns = await ActiveInvoices().AsNoTracking()
            .Where(i => i.Type == SalesInvoiceType.Sale && i.ReturnedAtUtc >= start && i.ReturnedAtUtc < end)
            .OrderByDescending(i => i.ReturnedAtUtc)
            .Select(i => new { i.Number, i.ReturnedAtUtc, i.TotalAmount }).ToListAsync(ct);
        var zone = GetBusinessTimeZone();
        var lines = query.SelectMany(i => i.Lines);
        var products = await db.Products.AsNoTracking().Where(p => lines.Any(l => l.ProductId == p.Id))
            .Select(p => new { p.Id, p.Brand, p.CategoryName, p.TagsJson }).ToDictionaryAsync(p => p.Id, ct);
        var serials = (await db.ProductSerials.AsNoTracking()
            .Where(s => lines.Any(l => l.Id == s.SalesInvoiceLineId && l.ProductId == s.ProductId) && s.Status == ProductSerialStatus.Sold)
            .Select(s => new { s.SalesInvoiceLineId, s.SerialNumber, Cost = admin ? s.CostPrice : 0m })
            .OrderBy(s => s.SerialNumber).ToListAsync(ct)).ToLookup(s => s.SalesInvoiceLineId);
        var postedCosts = new Dictionary<(Guid?, Guid), decimal>();
        if (admin)
        {
            var byId = invoices.ToDictionary(i => i.Id);
            var moves = await db.StockMovements.AsNoTracking()
                .Where(m => m.Type == StockMovementType.Sale && m.ReferenceType == nameof(SalesInvoice)
                    && query.Any(i => i.Id == m.ReferenceId))
                .Select(m => new { m.ReferenceId, m.ProductId, m.UnitCost, m.Quantity }).ToListAsync(ct);
            foreach (var g in moves.GroupBy(m => (m.ReferenceId, m.ProductId)))
            {
                var qty = g.Sum(m => -m.Quantity);
                if (qty > 0 && g.All(m => m.UnitCost > 0 && m.Quantity < 0)
                    && g.Key.ReferenceId is Guid invoiceId && byId.TryGetValue(invoiceId, out var sale)
                    && sale.Lines.Where(l => l.ProductId == g.Key.ProductId).Sum(l => l.Quantity) == qty)
                    postedCosts[g.Key] = g.Sum(m => -m.Quantity * m.UnitCost) / qty;
            }
        }

        var sales = new List<(string Number, string Brand, string Model, string Segment, string Condition, decimal Qty, decimal Net)>();
        var extras = new Sheet("Phụ kiện và dịch vụ", ["Hóa đơn", "Mã hàng", "Sản phẩm", "Số lượng", "Doanh thu (₫)"], [],
            "Nhận diện theo tên và nhóm hàng.");
        var discounts = new Sheet("Khuyến mãi và giảm giá", ["Hóa đơn", "Loại", "Tên", "Mã", "Mức giảm (₫)"], []);
        var costs = new Sheet("Giá vốn và lãi gộp", ["Hóa đơn", "Sản phẩm", "Serial", "Số lượng", "Doanh thu (₫)", "Giá vốn (₫)", "Lãi gộp (₫)", "Nguồn giá vốn"], []);
        var missing = new Sheet("Thiếu giá vốn", ["Hóa đơn", "Sản phẩm", "Serial", "Số lượng", "Doanh thu (₫)"], []);
        var volume = new List<(Guid? Id, string Sku, string Name, decimal Quantity, decimal Revenue, decimal? Profit)>();
        var covered = 0;
        decimal knownCost = 0, profit = 0;
        foreach (var invoice in invoices)
        {
            ct.ThrowIfCancellationRequested();
            var before = missing.Rows.Count;
            foreach (var d in invoice.Discounts)
                discounts.Rows.Add([invoice.Number, d.Source switch
                {
                    SalesDiscountSource.Promotion => "Khuyến mãi",
                    SalesDiscountSource.Voucher => "Phiếu giảm giá",
                    _ => "Thủ công"
                }, d.Name, d.Code, d.Amount]);
            if (invoice.Discounts.Count == 0)
            {
                if (invoice.PromotionDiscountAmount > 0)
                    discounts.Rows.Add([invoice.Number, "Khuyến mãi", invoice.PromotionName, null, invoice.PromotionDiscountAmount]);
                if (invoice.VoucherDiscountAmount > 0)
                    discounts.Rows.Add([invoice.Number, "Phiếu giảm giá", null, invoice.VoucherCode, invoice.VoucherDiscountAmount]);
            }

            var noBase = invoice.Lines.Sum(l => l.LineTotal) <= 0 && invoice.TotalAmount != invoice.TaxAmount;
            if (admin && noBase)
                missing.Rows.Add([invoice.Number, "Thiếu căn cứ phân bổ", null, null, invoice.TotalAmount - invoice.TaxAmount]);
            foreach (var (line, net) in NetLines(invoice))
            {
                var product = products.GetValueOrDefault(line.ProductId.GetValueOrDefault());
                var tags = ProductTagCollection.Deserialize(product?.TagsJson);
                var description = $"{product?.CategoryName} {line.ProductName}".ToLowerInvariant();
                var labels = description + " " + string.Join(" ", tags.Select(t => t.Name.ToLowerInvariant()));
                var used = Regex.IsMatch(labels, @"\b(cũ|đã qua sử dụng|used|second hand|like new)\b");
                var fresh = Regex.IsMatch(labels, @"\b(mới|brand new|new)\b");
                var segment = line.UnitPrice switch
                {
                    < 5_000_000 => "Dưới 5 triệu",
                    < 10_000_000 => "5 đến dưới 10 triệu",
                    < 15_000_000 => "10 đến dưới 15 triệu",
                    < 20_000_000 => "15 đến dưới 20 triệu",
                    _ => "Từ 20 triệu"
                };
                sales.Add((invoice.Number, string.IsNullOrWhiteSpace(product?.Brand) ? "Chưa rõ" : product.Brand.Trim(),
                    line.ProductName, segment, used ? "Cũ" : fresh ? "Mới" : "Chưa rõ", line.Quantity, net));
                if (Regex.IsMatch(description, @"\b(phụ kiện|dịch vụ|linh kiện|nâng cấp|chuột|balo|ba lô|túi chống sốc|sạc|tai nghe)\b"))
                    extras.Rows.Add([invoice.Number, line.Sku, line.ProductName, line.Quantity, net]);
                if (line.DiscountAmount > 0)
                    discounts.Rows.Add([invoice.Number, "Giảm theo dòng", line.ProductName, line.Sku, line.DiscountAmount]);
                if (!admin)
                {
                    volume.Add((line.ProductId, line.Sku, line.ProductName, line.Quantity, net, null));
                    continue;
                }

                void RecordCost(string? serial, decimal quantity, decimal revenue, decimal? cost, string source)
                {
                    volume.Add((line.ProductId, line.Sku, line.ProductName, quantity, revenue, revenue - cost));
                    costs.Rows.Add([invoice.Number, line.ProductName, serial, quantity, revenue, cost, revenue - cost, source]);
                    if (cost is decimal value)
                    {
                        knownCost += value;
                        profit += revenue - value;
                    }
                    else missing.Rows.Add([invoice.Number, line.ProductName, serial, quantity, revenue]);
                }

                if (noBase) continue;
                var linked = serials[line.Id].ToDictionary(s => s.SerialNumber, s => s.Cost, StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(line.SerialNumbersJson))
                {
                    try
                    {
                        foreach (var number in JsonSerializer.Deserialize<string[]>(line.SerialNumbersJson) ?? [])
                            if (!string.IsNullOrWhiteSpace(number)) linked.TryAdd(number, 0);
                    }
                    catch (JsonException) { /* Retain verified serial links. */ }
                }
                if (linked.Count > 0 && linked.Count == line.Quantity && SerialEvidenceMatches(line.SerialNumbersJson, linked.Keys.Order(StringComparer.Ordinal).ToArray()))
                {
                    int index = 0;
                    foreach (var (number, cost) in linked.OrderBy(x => x.Key, StringComparer.Ordinal))
                        RecordCost(number, 1, UnitNet(net, index++, linked.Count), cost > 0 ? cost : null,
                            cost > 0 ? "Serial" : "Thiếu giá serial");
                }
                else if (linked.Count == 0 && SerialEvidenceMatches(line.SerialNumbersJson, []) && line.ProductId is Guid id && postedCosts.TryGetValue((invoice.Id, id), out var unit))
                    RecordCost(null, line.Quantity, net, unit * line.Quantity, "Bình quân phiếu xuất");
                else
                    RecordCost(string.Join(", ", linked.Keys), line.Quantity, net, null, linked.Count > 0 ? "Lệch số serial" : "Chưa có giá vốn");
            }
            if (admin && missing.Rows.Count == before && invoice.Lines.Count > 0 &&
                invoice.Lines.Sum(l => l.LineTotal) > 0) covered++;
        }

        List<Metric> metrics = [new("Hóa đơn bán hàng", invoices.Count), new("Doanh thu trước thuế", invoices.Sum(i => i.TotalAmount - i.TaxAmount), "₫"),
            new("Hóa đơn trả hàng", returns.Count), new("Giá trị đơn trả", returns.Sum(i => i.TotalAmount), "₫")];
        metrics.Add(new("Số lượng đã giao", sales.Sum(x => x.Qty)));
        metrics.Add(new("Trung bình mỗi hóa đơn", invoices.Count == 0 ? "—" : Math.Round(invoices.Average(i => i.TotalAmount)), "₫"));
        List<Sheet> sheets = [];
        var ranking = volume.GroupBy(x => (x.Id, x.Sku)).Select(g => new {
            g.Key.Sku, g.First().Name, Qty = g.Sum(x => x.Quantity), Sales = g.Sum(x => x.Revenue),
            Known = g.Where(x => x.Profit != null).Sum(x => x.Revenue),
            Profit = g.Any(x => x.Profit != null) ? g.Sum(x => x.Profit) : null }).ToList();
        sheets.Add(new("Bán chạy theo số lượng", ["Mã hàng","Sản phẩm","Số lượng","Doanh thu (₫)"],
            ranking.OrderByDescending(x => x.Qty).Select(x => new object?[]{x.Sku,x.Name,x.Qty,x.Sales}).ToList()));
        if (admin)
            sheets.Add(new("Xếp hạng lãi gộp", ["Mã hàng","Sản phẩm","Đủ vốn (₫)","Bị loại (₫)","Lãi gộp (₫)"],
                ranking.Where(x => x.Profit.HasValue).OrderByDescending(x => x.Profit)
                    .Select(x => new object?[]{x.Sku,x.Name,x.Known,x.Sales-x.Known,x.Profit}).ToList(),
                "Chỉ xếp hạng phần có vốn. Giá bán trước thuế đã phân bổ giảm giá."));
        foreach (var label in new[] { "Hãng", "Dòng máy", "Khoảng đơn giá", "Tình trạng" })
        {
            var groups = sales.GroupBy(x => label switch
            {
                "Hãng" => x.Brand, "Dòng máy" => x.Model, "Khoảng đơn giá" => x.Segment, _ => x.Condition
            }, StringComparer.OrdinalIgnoreCase);
            sheets.Add(new("Bán theo " + label.ToLowerInvariant(), [label, "Số hóa đơn", "Số lượng", "Doanh thu (₫)"],
                groups.OrderByDescending(g => g.Sum(x => x.Net)).Select(g => new object?[]
                    { g.Key, g.Select(x => x.Number).Distinct().Count(), g.Sum(x => x.Qty), g.Sum(x => x.Net) }).ToList(),
                "Doanh thu trước thuế, phân bổ giảm giá theo thành tiền. Dòng máy theo tên hàng, tình trạng theo tên, nhóm và thẻ."));
        }
        sheets.Add(extras);
        sheets.Add(discounts);
        sheets.Add(new("Trả hàng trong kỳ", ["Hóa đơn", "Ngày trả", "Giá trị đơn (₫)"],
            returns.Select(i => new object?[] { i.Number, TimeZoneInfo.ConvertTime(i.ReturnedAtUtc!.Value, zone).ToString("dd/MM/yyyy"), i.TotalAmount }).ToList()));
        if (admin)
        {
            var known = volume.Any(x => x.Profit != null);
            metrics.Add(new("Hóa đơn đủ giá vốn", invoices.Count == 0 ? "—" : Math.Round(100m * covered / invoices.Count, 1),
                "%", $"{covered} / {invoices.Count} hóa đơn có đủ vốn cho mọi dòng"));
            metrics.Add(new("Doanh thu đủ vốn", knownCost + profit, "₫"));
            metrics.Add(new("Doanh thu bị loại", invoices.Sum(i => i.TotalAmount - i.TaxAmount) - knownCost - profit, "₫",
                "Thiếu vốn hoặc thiếu dòng bán. Không dùng giá vốn 0."));
            metrics.Add(new("Giá vốn đã xác định", known ? knownCost : "—", "₫"));
            metrics.Add(new("Lãi gộp phần đủ giá vốn", known ? profit : "—", "₫"));
            metrics.Add(new("Dòng thiếu giá vốn", missing.Rows.Count));
            sheets.Add(costs);
            sheets.Add(missing);
        }
        return new(metrics, sheets);
    }

    private async Task<Panel> BuildInventoryAsync(DateTimeOffset start, DateTimeOffset end, bool admin, CancellationToken ct)
    {
        var zone = GetBusinessTimeZone();
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Sku)
            .Select(p => new { p.Id, p.Sku, p.Name, p.StockQuantity, p.TrackInventory, p.Availability,
                p.SyncState, WooId = p.WooLink == null ? (long?)null : p.WooLink.WooProductId,
                Cost = admin ? p.CostPrice : 0m }).ToListAsync(ct);
        var serials = (await db.ProductSerials.AsNoTracking()
            .Where(s => s.Status == ProductSerialStatus.InStock || s.Status == ProductSerialStatus.Reserved)
            .OrderBy(s => s.PurchasedAtUtc)
            .Select(s => new { s.ProductId, s.SerialNumber, s.PurchasedAtUtc, s.Status, Cost = admin ? s.CostPrice : 0m })
            .ToListAsync(ct)).ToLookup(s => s.ProductId);
        var movements = await db.StockMovements.AsNoTracking()
            .Where(m => m.OccurredAtUtc >= start && m.OccurredAtUtc < end)
            .GroupBy(m => m.ProductId)
            .Select(g => new { Id = g.Key, In = g.Sum(m => m.Quantity > 0 ? m.Quantity : 0m),
                Out = g.Sum(m => m.Quantity < 0 ? -m.Quantity : 0m) }).ToListAsync(ct);
        var catalog = products.ToDictionary(p => p.Id);
        var changes = new Sheet("Biến động trong kỳ", ["Mã hàng", "Sản phẩm", "Nhập", "Xuất", "Thay đổi"], []);
        foreach (var m in movements)
        {
            var item = catalog.GetValueOrDefault(m.Id);
            changes.Rows.Add([item?.Sku, item?.Name, m.In, m.Out, m.In - m.Out]);
        }

        var invalidSales = await db.ProductSerials.AsNoTracking()
            .Where(s => s.Status == ProductSerialStatus.Sold && !db.SalesInvoiceLines.Any(l =>
                l.Id == s.SalesInvoiceLineId && l.ProductId == s.ProductId &&
                l.SalesInvoice.Status != InvoiceStatus.Cancelled))
            .Select(s => new { s.ProductId,s.SerialNumber }).ToListAsync(ct);
        var stock = new Sheet("Tồn kho hiện tại", ["Mã hàng", "Sản phẩm", "Tồn kho", "Số serial", "Đang giữ"], [],
            "Bao gồm hàng đang giữ. Khoảng ngày chỉ áp dụng cho biến động kho.");
        var ages = new Sheet("Tuổi tồn theo serial", ["Mã hàng", "Sản phẩm", "Serial", "Ngày mua", "Số ngày tồn", "Nhóm tuổi"], []);
        var issues = new Sheet("Tồn kho bất thường", ["Mã hàng", "Sản phẩm", "Tồn kho", "Vấn đề"], []);
        foreach (var bad in invalidSales)
        {
            var product = catalog.GetValueOrDefault(bad.ProductId);
            issues.Rows.Add([product?.Sku,product?.Name,product?.StockQuantity,$"Serial {bad.SerialNumber} đã bán nhưng thiếu dòng bán hợp lệ"]);
        }
        var gaps = new Sheet("Tồn chưa có serial", ["Mã hàng", "Sản phẩm", "Tồn kho", "Số serial", "Chênh lệch"], [],
            "Bao gồm cả hàng có thể không quản lý theo serial.");
        var woo = new Sheet("Đồng bộ WooCommerce", ["Mã hàng", "Sản phẩm", "Mã Woo", "Trạng thái"], []);
        var values = new Sheet("Giá trị tồn kho", ["Mã hàng", "Sản phẩm", "Tồn kho", "Cách tính", "Giá trị (₫)"], [],
            "Ưu tiên giá vốn từng serial. Dùng giá vốn danh mục khi không có serial.");
        var missing = new Sheet("Tồn thiếu giá vốn", ["Mã hàng", "Sản phẩm", "Serial", "Số lượng"], []);
        var aged = new List<(string Bucket, decimal? Value)>();
        decimal total = 0, uncovered = 0;
        foreach (var p in products)
        {
            ct.ThrowIfCancellationRequested();
            var state = p.SyncState switch
            {
                ProductSyncState.Synced => "Đã đồng bộ",
                ProductSyncState.PendingPush => "Chờ đẩy lên",
                ProductSyncState.PendingPull => "Chờ tải về",
                ProductSyncState.Conflict => "Xung đột",
                ProductSyncState.Failed => "Lỗi đồng bộ",
                _ => "Chưa liên kết"
            };
            woo.Rows.Add([p.Sku, p.Name, p.WooId, state]);
            if (!p.TrackInventory) continue;
            var units = serials[p.Id].ToArray();
            var qty = p.StockQuantity;
            stock.Rows.Add([p.Sku, p.Name, qty, units.Length, units.Count(s => s.Status == ProductSerialStatus.Reserved)]);
            void Issue(string message) => issues.Rows.Add([p.Sku, p.Name, qty, message]);
            if (qty < 0) Issue("Tồn âm");
            if (qty > 0 && p.Availability == ProductAvailability.OutOfStock ||
                qty <= 0 && p.Availability == ProductAvailability.InStock) Issue("Trạng thái bán lệch tồn");
            if (units.Length > 0 && units.Length != qty) Issue("Số serial lệch tồn");
            if (qty > units.Length) gaps.Rows.Add([p.Sku, p.Name, qty, units.Length, qty - units.Length]);
            foreach (var unit in units)
            {
                DateTime? date = unit.PurchasedAtUtc is { } purchased ? TimeZoneInfo.ConvertTime(purchased, zone).Date : null;
                int? days = (today - date)?.Days;
                var bucket = days switch
                {
                    null => "Thiếu ngày mua", < 0 => "Ngày mua trong tương lai", < 30 => "Dưới 30 ngày",
                    < 60 => "30–59 ngày", < 90 => "60–89 ngày", _ => "Từ 90 ngày"
                };
                aged.Add((bucket, units.Length == qty && unit.Cost > 0 ? unit.Cost : null));
                ages.Rows.Add([p.Sku, p.Name, unit.SerialNumber, date?.ToString("dd/MM/yyyy"), days, bucket]);
                if (admin && unit.Cost <= 0) missing.Rows.Add([p.Sku, p.Name, unit.SerialNumber, 1]);
            }
            if (!admin || qty <= 0) continue;
            decimal? value = null;
            if (units.Length == 0)
            {
                if (p.Cost > 0) value = qty * p.Cost;
                else missing.Rows.Add([p.Sku, p.Name, null, qty]);
            }
            else if (units.Length == qty && units.Any(s => s.Cost > 0))
                value = units.Where(s => s.Cost > 0).Sum(s => s.Cost);
            uncovered += units.Length == 0 ? (value == null ? qty : 0) :
                units.Length == qty ? units.Count(s => s.Cost <= 0) : qty;
            total += value ?? 0m;
            values.Rows.Add([p.Sku, p.Name, qty, units.Length == 0 ? "Danh mục" : units.Length == qty ? "Theo serial" : "Lệch số serial", value]);
        }
        List<Metric> metrics = [new("Mã hàng còn tồn", products.Count(p => p.TrackInventory && p.StockQuantity > 0)),
            new("Serial trong kho", ages.Rows.Count), new("Mã hàng thiếu serial", gaps.Rows.Count), new("Bất thường", issues.Rows.Count)];
        var buckets = new Sheet("Tuổi tồn hiện tại", admin ? ["Nhóm tuổi","Serial","Chưa đủ vốn","Vốn đã biết (₫)"] : ["Nhóm tuổi","Serial"], [],
            "Tính cả hàng giữ chỗ. Loại vốn serial khi số lượng lệch kho. Hàng không có serial nằm ngoài bảng tuổi tồn.");
        foreach (var label in new[] { "Dưới 30 ngày", "30–59 ngày", "60–89 ngày", "Từ 90 ngày", "Thiếu ngày mua", "Ngày mua trong tương lai" })
        {
            var group = aged.Where(x => x.Bucket == label).ToList();
            buckets.Rows.Add(admin ? [label, group.Count, group.Count(x => x.Value == null),
                group.Any(x => x.Value.HasValue) ? group.Sum(x => x.Value) : null] : [label, group.Count]);
        }
        List<Sheet> sheets = [buckets, stock, changes, ages, issues, gaps, woo];
        if (admin)
        {
            metrics.Add(new("Giá trị tồn đã xác định", total > 0 || uncovered == 0 ? total : "—", "₫",
                "Cộng từng serial có vốn khi đủ số lượng. Dùng vốn danh mục cho hàng không có serial."));
            metrics.Add(new("Tồn chưa xác định vốn", uncovered, "đơn vị"));
            var old = aged.Where(a => a.Bucket == "Từ 90 ngày").ToList();
            metrics.Add(new("Vốn tồn từ 90 ngày", old.Count > 0 && old.All(a => a.Value == null) ? "—" : old.Sum(a => a.Value ?? 0),
                "₫", "Chỉ tính phần có vốn."));
            sheets.Add(values);
            sheets.Add(missing);
        }
        return new(metrics, sheets);
    }
}
