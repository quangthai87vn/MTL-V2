using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Exports;

public sealed record ExportRequest(string Kind, string Scope, bool Details, Dictionary<string, string> Filters,
    Guid[]? Ids = null, bool Confirm = false)
{
    internal string Label => Kind switch
    {
        "quotes" => "BaoGia",
        "products" => "SanPham",
        "trade" => "ThuHang",
        "sales" => "BanHang",
        "repair" => "SuaChua",
        _ => "HoaDon"
    };
    internal bool Valid => Kind is "products" or "trade" or "sales" or "repair" or "both" or "quotes"
        && Filters is { Count: <= 40 } && Filters.All(k => k.Value is { Length: <= 500 })
        && (Scope == "filtered" || Scope == "all" && Confirm || Scope == "selected" && Ids is { Length: > 0 and <= 5000 });
}

internal sealed class Lists(IServiceProvider services, AppDbContext db, IHttpContextAccessor http,
    IFinancialDocumentPaymentGateway gateway)
{
    private T Controller<T>() where T : ControllerBase
    {
        var controller = ActivatorUtilities.CreateInstance<T>(services);
        controller.ControllerContext = new ControllerContext { HttpContext = http.HttpContext! };
        return controller;
    }
    private static PagedResult<T> Page<T>(ActionResult<PagedResult<T>> result)
        => (PagedResult<T>)((OkObjectResult)result.Result!).Value!;

    internal async Task<int> Run(ExportRequest request, Access access, Workbook? book, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var at = DateTimeOffset.UtcNow;
        string? F(string key) => request.Scope == "filtered" ? request.Filters.GetValueOrDefault(key) : null;
        T? E<T>(string key) where T : struct, Enum => F(key) is { Length: > 0 } v ? Enum.Parse<T>(v, true) : null;
        Guid? G(string key) => F(key) is { Length: > 0 } v ? Guid.Parse(v) : null;
        var from = F("from") is { Length: > 0 } start ? DateOnly.ParseExact(start, "yyyy-MM-dd") : (DateOnly?)null;
        var to = F("to") is { Length: > 0 } end ? DateOnly.ParseExact(end, "yyyy-MM-dd") : (DateOnly?)null;
        var ids = request.Scope == "selected" ? request.Ids!.Distinct().ToArray() : [];
        int batch = book == null ? 1 : 400;
        var detail = request.Details ? book : null;
        int total = 0;
        foreach (var kind in request.Kind == "both" ? new[] { "sales", "repair" } : [request.Kind])
        {
            int count = 0;
            for (int page = 1; page == 1 || book != null && (page - 1) * batch < count; page++)
            {
                if (kind == "quotes")
                {
                    var ctl = Controller<SalesController>();
                    decimal? Amount(string key) => F(key) is { Length: > 0 } n
                        ? decimal.Parse(n, System.Globalization.CultureInfo.InvariantCulture) : null;
                    var filter = new QuoteFilter(F("search"), F("status"),
                        F("until") is { Length: > 0 } day ? DateOnly.ParseExact(day, "yyyy-MM-dd") : null,
                        G("owner"), G("customer"), from, to, Amount("min"), Amount("max"),
                        F("converted") is { Length: > 0 } flag ? bool.Parse(flag) : null, F("sort"), F("asc") == "true");
                    var query = ctl.QuoteRows(filter, access.Invoice, access.Phone);
                    if (ids.Length > 0) query = query.Where(x => ids.Contains(x.Id));
                    if (page == 1) count = await query.CountAsync(ct);
                    if (book == null) break;
                    var rows = await SalesController.OrderQuotes(query, filter).Skip((page - 1) * batch).Take(batch).ToListAsync(ct);
                    await Quotes(book, detail, rows, ct);
                }
                else if (kind == "products")
                {
                    var ctl = Controller<ProductsController>();
                    ctl.ExportIds = ids;
                    var data = Page(await ctl.GetAll(F("search"), F("stock") ?? "all", E<ProductStatus>("status"),
                        E<ProductSyncState>("syncState"), F("categoryId") is { Length: > 0 } cat ? long.Parse(cat) : null,
                        F("category"), F("brand"), F("warning") ?? "all", F("sort") ?? "newest", page, batch, ct, F("exactSku")));
                    count = data.Total;
                    if (book == null) break;
                    var sheet = book.Tab("Sản phẩm", "SKU|Mã Woo|Tên|Danh mục|Hãng|Giá niêm yết|Giá bán|Tồn|Trạng thái kho|Xuất bản|Đồng bộ|Cập nhật|ID");
                    if (detail != null)
                    {
                        var keys = data.Items.Select(x => x.Id).ToArray();
                        var variants = db.ProductVariants.AsNoTracking().Where(x => keys.Contains(x.ProductId))
                            .OrderBy(x => x.ProductId).ThenBy(x => x.Id)
                            .Select(x => new { x.ProductId, x.Sku, x.Name, x.SalePrice, x.StockQuantity, x.WooVariationId, x.IsActive, x.Id });
                        await foreach (var v in variants.AsAsyncEnumerable().WithCancellation(ct))
                            detail.Tab("Biến thể", "ID sản phẩm|SKU|Tên|Giá bán|Tồn|Mã Woo|Hoạt động|ID")
                                .Row(v.ProductId, v.Sku, v.Name, v.SalePrice, v.StockQuantity, v.WooVariationId?.ToString(), v.IsActive ? "Có" : "Không", v.Id);
                    }
                    foreach (var x in data.Items)
                    {
                        sheet.Row(x.Sku, x.WooProductId?.ToString(), x.Name, string.Join(", ", x.CategoryNames), x.Brand, x.RegularPrice,
                            x.SalePrice, x.TrackInventory ? x.StockQuantity : null, x.Availability, x.Status, x.SyncState, x.UpdatedAtUtc, x.Id);
                        if (access.Cost) detail?.Tab("Giá vốn", "SKU|Giá vốn|ID").Row(x.Sku, x.CostPrice, x.Id);
                    }
                }
                else if (kind == "trade")
                {
                    var ctl = Controller<TradeInsController>();
                    ctl.ExportIds = ids;
                    var data = Page(await ctl.GetAll(F("search"), E<TradeInReceiptStatus>("status"), from, to, page, batch, ct));
                    count = data.Total;
                    if (book == null) break;
                    var sheet = book.Tab("Thu hàng", "Mã phiếu|Ngày thu|Người bán|SĐT|Trạng thái|SL|Giá trị thu mua|Người lập|ID");
                    foreach (var x in data.Items)
                        sheet.Row(x.Number, x.ReceivedAtUtc, x.CustomerName, access.Phone ? x.CustomerPhone : null,
                            x.Status switch { TradeInReceiptStatus.Completed => "Đã hoàn tất", TradeInReceiptStatus.Cancelled => "Đã hủy", _ => "Đang xử lý" },
                            x.TotalQuantity, x.TotalAmount, x.CreatedByName, x.Id);
                    if (detail != null) await Trade(detail, data.Items.ToDictionary(x => x.Id, x => x.Number), ct);
                }
                else
                {
                    var ctl = Controller<SalesController>();
                    ctl.ExportIds = ids;
                    bool repair = kind == "repair";
                    var data = Page(await ctl.GetAll(F("search"), repair ? SalesInvoiceType.Repair : SalesInvoiceType.Sale,
                        E<InvoiceStatus>("status"), G("serviceTypeId"), F("repairProgress"), F("saleMode"), F("paymentMethod"),
                        G("createdByUserId"), G("paymentAccountId"), page, batch, ct, E<SalesOrderStatus>("salesOrderStatus"),
                        E<DocumentPaymentStatus>("paymentStatus"), F("outstandingOnly") == "true", F("debtStatus"), F("recordView"),
                        F("quick"), from, to, G("customerId"), F("sort"), F("asc") == "true"));
                    count = data.Total;
                    if (book != null) await Sales(book, detail, repair, data.Items, access, ct);
                }
            }
            total += count;
        }
        if (ids.Length > 0 && total != ids.Length) throw new UnauthorizedAccessException();
        book?.Tab("Phạm vi", "Chốt số liệu (GMT+7)|Mốc lọc|Từ ngày|Đến ngày|Số bản ghi|Phạm vi")
            .Row(at, request.Kind == "products" ? "Danh sách sản phẩm" : "Ngày chứng từ", from?.ToString("dd/MM/yyyy"),
                to?.ToString("dd/MM/yyyy"), total, request.Scope);
        await transaction.CommitAsync(ct);
        return total;
    }

    private async Task Trade(Workbook book, Dictionary<Guid, string> numbers, CancellationToken ct)
    {
        var ids = numbers.Keys.ToArray();
        var goods = book.Tab("Hàng thu", "Mã phiếu|Loại|Hàng hóa|Cấu hình và phụ kiện|SL|ĐVT|Giá thu|Thành tiền|ID");
        var paid = book.Tab("Thực chi", "Mã phiếu|Ngày chi|Nguồn tiền|Số tiền|ID");
        await foreach (var l in db.TradeInReceiptLines.AsNoTracking().Where(l => ids.Contains(l.TradeInReceiptId))
            .OrderBy(x => x.TradeInReceiptId).ThenBy(x => x.Id).AsAsyncEnumerable().WithCancellation(ct))
            goods.Row(numbers[l.TradeInReceiptId], l.Category, l.ProductName, l.Notes, l.Quantity, l.UnitName, l.UnitPrice, l.LineTotal, l.Id);
        var payments = db.PaymentTradeInAllocations.AsNoTracking().Where(x => ids.Contains(x.TradeInReceiptId)
            && x.Status == FinancialRecordStatus.Posted && x.ReversalOfAllocationId == null
            && x.Payment.Status != PaymentStatus.Reversed && x.Payment.Status != PaymentStatus.Failed
            && !db.PaymentTradeInAllocations.Any(y => y.ReversalOfAllocationId == x.Id && y.Status == FinancialRecordStatus.Posted))
            .Select(x => new { x.TradeInReceiptId, x.EffectiveAtUtc, x.Payment.FinancialAccount.Name, x.Amount, x.Id });
        await foreach (var x in payments.AsAsyncEnumerable().WithCancellation(ct))
            paid.Row(numbers[x.TradeInReceiptId], x.EffectiveAtUtc, x.Name, x.Amount, x.Id);
    }

    private async Task Sales(Workbook book, Workbook? detail, bool repair, IReadOnlyList<SalesInvoiceListItem> rows, Access access, CancellationToken ct)
    {
        var sheet = repair
            ? book.Tab("Sửa chữa", "Mã phiếu|Ngày tiếp nhận|Khách|SĐT|Số máy|Trạng thái|Hẹn trả|Sửa xong|Trả máy|Tổng|Cọc trong đã thu|Đã thu|Còn thu|Phụ trách|ID")
            : book.Tab("Bán hàng", "Mã phiếu|Ngày lập|Khách|SĐT|Trạng thái giao|Tiền hàng|Giảm|Tổng|Đã thu|Còn phải thu|Nguồn tiền|Người lập|ID");
        var numbers = rows.ToDictionary(x => x.Id, x => x.Number);
        var ids = numbers.Keys.ToArray();
        var amounts = await db.SalesInvoices.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Subtotal, x.DiscountAmount }).ToDictionaryAsync(x => x.Id, ct);
        var allocations = SalesController.ValidCoreSalesAllocations(db).Where(x => ids.Contains(x.SalesInvoiceId));
        var core = gateway.IsFinancialCoreWriter;
        var deposits = await allocations.Where(x => x.Payment.Purpose == FinancialPaymentPurpose.Deposit)
            .GroupBy(x => x.SalesInvoiceId).Select(g => new { g.Key, Value = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        var machines = await db.RepairOrders.AsNoTracking().Where(x => ids.Contains(x.SalesInvoiceId))
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
            .Select(x => new
            {
                x.Id,
                x.SalesInvoiceId,
                x.DeviceModel,
                x.SerialNumber,
                x.CustomerRequest,
                x.Accessories,
                x.EstimatedCost,
                Tech = db.Users.Where(u => u.Id == x.TechnicianUserId).Select(u => u.FullName).FirstOrDefault()
            }).ToListAsync(ct);
        var byInvoice = machines.ToLookup(x => x.SalesInvoiceId);
        foreach (var x in rows)
        {
            var phone = access.Phone ? x.CustomerPhone : null;
            bool voided = x.Status == InvoiceStatus.Cancelled || x.RepairStatus == RepairStatus.Cancelled ||
                x.SalesOrderStatus is SalesOrderStatus.Returned or SalesOrderStatus.Cancelled;
            var total = voided ? 0 : x.TotalAmount;
            var paid = voided ? 0 : x.PaidAmount;
            var debt = voided ? 0 : x.OutstandingAmount;
            if (repair)
            {
                var tech = string.Join(", ", byInvoice[x.Id].Select(y => y.Tech).Where(y => y != null).Distinct());
                sheet.Row(x.Number, x.InvoiceDateUtc, x.CustomerName, phone, x.RepairDeviceCount, x.RepairStatus, x.ExpectedReturnAtUtc,
                    x.Machines.Max(y => y.CompletedAtUtc), x.Machines.Max(y => y.DeliveredAtUtc), total,
                    core ? deposits.GetValueOrDefault(x.Id) : null, paid, debt, tech, x.Id);
            }
            else sheet.Row(x.Number, x.InvoiceDateUtc, x.CustomerName, phone, x.SalesOrderStatus?.ToString() ?? x.Status.ToString(),
                amounts[x.Id].Subtotal, amounts[x.Id].DiscountAmount, total, paid, debt,
                string.Join(", ", x.PaymentSources.Where(y => !y.IsScheduled).Select(y => y.PaymentAccountName ?? y.Method.ToString()).Distinct()), x.CreatedByName, x.Id);
        }
        if (detail == null) return;
        if (repair)
        {
            var devices = book.Tab("Máy", "Mã phiếu|Máy|Serial|Yêu cầu|Phụ kiện|Dự kiến|Phụ trách|ID");
            foreach (var x in machines)
                devices.Row(numbers[x.SalesInvoiceId], x.DeviceModel, access.Serial ? x.SerialNumber : null, x.CustomerRequest, x.Accessories, x.EstimatedCost, x.Tech, x.Id);
            var servicesTab = book.Tab("Dịch vụ", "Mã phiếu|ID máy|Dịch vụ|Bảo hành|Giá|ID");
            var links = db.RepairOrderServiceTypes.Where(x => ids.Contains(x.RepairOrder.SalesInvoiceId))
                .Select(x => new { x.RepairOrder.SalesInvoiceId, x.RepairOrderId, x.ServiceType.Name, x.WarrantyPeriod, x.Amount, x.Id });
            await foreach (var x in links.AsAsyncEnumerable().WithCancellation(ct))
                servicesTab.Row(numbers[x.SalesInvoiceId], x.RepairOrderId, x.Name, x.WarrantyPeriod, x.Amount, x.Id);
        }
        var goods = book.Tab(repair ? "Hàng kèm" : "Hàng bán", "Mã phiếu|SKU|Hàng hóa|SL|ĐVT|Giá|Giảm|Bảo hành|Thành tiền|ID");
        await foreach (var l in db.SalesInvoiceLines.AsNoTracking().Where(l => ids.Contains(l.SalesInvoiceId))
            .OrderBy(l => l.SalesInvoiceId).ThenBy(l => l.Id).AsAsyncEnumerable().WithCancellation(ct))
            goods.Row(numbers[l.SalesInvoiceId], l.Sku, l.ProductName, l.Quantity, l.UnitName, l.UnitPrice, l.DiscountAmount, l.WarrantyPeriod, l.LineTotal, l.Id);
        var money = book.Tab("Giao dịch", "Mã phiếu|Ngày giao dịch|Loại|Nguồn tiền|Số tiền|ID");
        if (!core)
        {
            var legacy = db.SalesPayments.Where(x => ids.Contains(x.SalesInvoiceId) && !x.IsScheduled)
                .Select(x => new { x.SalesInvoiceId, x.PaidAtUtc, x.Method, x.Amount, x.Id });
            await foreach (var x in legacy.AsAsyncEnumerable().WithCancellation(ct))
                money.Row(numbers[x.SalesInvoiceId], x.PaidAtUtc, "Thu", x.Method, x.Amount, x.Id);
            return;
        }
        var receipts = allocations.Select(x => new { x.SalesInvoiceId, x.EffectiveAtUtc, x.Payment.Purpose, x.Payment.FinancialAccount.Name, x.Amount, x.Id });
        await foreach (var x in receipts.AsAsyncEnumerable().WithCancellation(ct))
            money.Row(numbers[x.SalesInvoiceId], x.EffectiveAtUtc, x.Purpose == FinancialPaymentPurpose.Deposit ? "Cọc" : "Thu", x.Name, x.Amount, x.Id);
        // A payment can cover several invoices. Without a credit note, link only unambiguous refunds.
        var attributed = db.PaymentRefunds.Select(x => new
        {
            Invoice = x.CreditNote != null ? x.CreditNote.SalesInvoiceId :
                x.OriginalPayment.SalesAllocations.Select(y => y.SalesInvoiceId).Distinct().Count() == 1
                    ? x.OriginalPayment.SalesAllocations.Select(y => (Guid?)y.SalesInvoiceId).FirstOrDefault() : null,
            x.RefundPayment.Status,
            x.EffectiveAtUtc,
            x.RefundPayment.FinancialAccount.Name,
            x.Amount,
            x.Id
        });
        var refunds = attributed.Where(x => x.Invoice.HasValue && ids.Contains(x.Invoice.Value)
            && x.Status != PaymentStatus.Reversed && x.Status != PaymentStatus.Failed);
        await foreach (var x in refunds.AsAsyncEnumerable().WithCancellation(ct))
            money.Row(numbers[x.Invoice!.Value], x.EffectiveAtUtc, "Hoàn", x.Name, -x.Amount, x.Id);
    }

    private async Task Quotes(Workbook book, Workbook? detail, List<QuoteRow> rows, CancellationToken ct)
    {
        var sheet = book.Tab("Tổng hợp báo giá", "Mã báo giá|Phiên bản|Ngày lập|Khách hàng|Số điện thoại|Công ty|Trạng thái|Ngày hết hạn|Tổng tiền hàng|Giảm giá|Tổng báo giá|Người phụ trách|Hóa đơn liên kết");
        var lines = detail?.Tab("Chi tiết báo giá", "Mã báo giá|SKU|Sản phẩm|Cấu hình|Bảo hành|Đơn vị|Số lượng|Đơn giá|Giảm giá|Thành tiền");
        var keys = rows.Select(r => r.Revision).ToArray();
        // Avoid loading published PDFs or logos when reading the immutable line items.
        var forms = await db.QuoteVersions.Where(v => keys.Contains(v.Id)).Select(v => new { v.Id, v.Snapshot })
            .ToDictionaryAsync(v => v.Id, v => System.Text.Json.JsonSerializer.Deserialize<Quoted>(v.Snapshot)!.Form, ct);
        foreach (var row in rows)
        {
            var form = forms[row.Revision];
            var gross = form.Lines.Sum(l => l.Quantity * l.Price);
            var status = row.Status switch {
                "Draft" => "Nháp", "Issued" => "Phát hành", "Sent" => "Đã gửi", "Accepted" => "Đã chốt",
                "Converted" => "Đã chuyển", "Expired" => "Hết hạn", "Rejected" => "Từ chối", "Cancelled" => "Đã hủy", _ => row.Status };
            // The existing wizard uses one buyer/company title and an optional contact.
            var business = !string.IsNullOrWhiteSpace(form.Contact) || !string.IsNullOrWhiteSpace(form.TaxCode)
                || row.Customer.StartsWith("Công ty ", StringComparison.OrdinalIgnoreCase);
            sheet.Row(row.Number, row.Version, row.Issued, string.IsNullOrWhiteSpace(form.Contact) ? row.Customer : form.Contact,
                row.Phone, business ? row.Customer : null, status, row.Until, gross, gross - row.Total, row.Total, row.Agent, row.Invoice);
            if (lines == null) continue;
            foreach (var l in form.Lines)
                lines.Row(row.Number, l.Sku, l.Name, l.Configuration, l.Warranty, l.Unit, l.Quantity, l.Price,
                    l.Discount, SalePricing.LineNet(l.Quantity, l.Price, l.Discount));
        }
    }
}
