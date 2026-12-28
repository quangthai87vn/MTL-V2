using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Catalog;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Persistence;
using System.Security.Cryptography;
using System.Text.Json;

namespace MTL.Api.Controllers;

public record QuoteItem(Guid? ProductId, string Name, string Sku, string Unit, string? Warranty,
    decimal Quantity, decimal Price, decimal Discount, string? Configuration, string? Note, bool Service = false);
public record QuoteForm(Guid? CustomerId, string? Customer, string? Phone, string? Contact, string? TaxCode, string? Address,
    DateOnly Until, string? Terms, QuoteItem[] Lines, decimal Discount, string? Voucher, Guid? Promotion,
    Guid? Token = null, Guid? OriginId = null, string? Reason = null, bool IsWalkIn = false);
public record QuoteOffer(string Name, decimal Amount, Guid Id, string? Code, DiscountType Type,
    decimal Value, decimal Minimum, decimal? Maximum, DateTimeOffset? Starts, DateTimeOffset? Ends);
public record Quoted(QuoteForm Form, decimal Subtotal, QuoteOffer[] Offers, decimal Total,
    string Company, string? Website, string? Hotline, string? Logo, string? Address = null, string? Email = null, string? Author = null);
public record QuoteStep(Guid RevisionId, Guid Token, string? Reason = null);
public record CloseQuote(Guid RevisionId, Guid Token, Guid CustomerId, decimal Total, bool Accepted,
    bool? Deliver, decimal Paid, PaymentMethod? Method, Guid? AccountId, DateTimeOffset? Due, string? DebtReason,
    string? PriceReason, bool Received = false, string? PriceReview = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    QuoteBuyer? Buyer = null);
public record QuoteBuyer(string FullName, string Phone, DateTimeOffset? UpdatedAtUtc);

public sealed partial class SalesController
{
    private const string GoodsWarranty = "3 tháng", ServiceWarranty = "Không BH";

    private static QuoteForm NormalizeQuote(QuoteForm form)
    {
        if (form.IsWalkIn)
            form = form with { CustomerId = null, Customer = "Khách lẻ", Phone = "", Contact = null, TaxCode = null, Address = null };
        return form with {
            Phone = form.Phone ?? "",
            Lines = (form.Lines ?? []).Select(l => l == null ? null! : l with {
                Warranty = Clean(l.Warranty) ?? (l.Service ? ServiceWarranty : GoodsWarranty)
            }).ToArray()
        };
    }

    private IConfiguration QuoteSettings => HttpContext.RequestServices.GetRequiredService<IConfiguration>();
    private bool QuotesOn => HttpContext?.RequestServices?.GetService<IConfiguration>()?.GetValue<bool>("Quotes:Enabled") == true
        && Has(Permissions.QuotesRead);
    private bool Has(string permission) => User.HasClaim("permission", permission);
    private bool CanConvert => QuotesOn && QuoteSettings.GetValue<bool>("Quotes:Conversion") &&
        Has(Permissions.QuotesConvert) && Has(Permissions.SalesManage) && Has(Permissions.SalesRead) &&
        Has(Permissions.CustomersRead) && Has(Permissions.ProductsRead) && Has(Permissions.InventoryRead);
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(
        HttpContext.RequestServices.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow, GetBusinessTimeZone()).Date);
    private Guid Tenant => currentUser.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => currentUser.UserId ?? throw new UnauthorizedAccessException();
    private string Agent => User.Identity?.Name ?? Actor.ToString();
    private Task LockSalesKey(string name, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 0))", ct);

    private static Quoted ContentOf(QuoteVersion v) => JsonSerializer.Deserialize<Quoted>(v.Snapshot)!;
    private static bool Money(decimal n) => n >= 0 && n <= 999999999999 && decimal.Truncate(n) == n;
    private static string? PriceDiff(IEnumerable<ReviewLine> lines)
    {
        var rows = lines.Select((l,i) => (l,i)).Where(x => x.l.Price != x.l.Current)
            .Select(x => $"{x.i + 1}: {x.l.Price:0.##} / {x.l.Current:0.##}").ToList();
        return rows.Count == 0 ? null : string.Join(", ", rows);
    }
    private bool Expired(SalesQuote q, QuoteVersion v) => q.Status is not ("Deleted" or "Converted" or "Cancelled" or "Rejected") && v.Until < Today;
    private void Record(SalesQuote q, string action, string? reason = null, Guid? version = null)
    {
        db.QuoteEvents.Add(new QuoteEvent { CompanyId = Tenant, QuoteId = q.Id, RevisionId = version ?? q.Current,
            Actor = Actor, Agent = Agent, Action = action, Reason = Clean(reason) });
    }
    private void Change(SalesQuote q, string status, string? reason = null, string? action = null)
    {
        q.Status = status;
        q.Token = Guid.NewGuid();
        q.Updated = DateTimeOffset.UtcNow;
        Record(q, action ?? status, reason);
    }
    private Task<SalesQuote?> Locked(Guid id, CancellationToken ct) =>
        db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {id} AND \"CompanyId\" = {Tenant} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    [Authorize, HttpGet("/api/quotes/options")]
    public IActionResult QuoteOptions() => Ok(new {
        enabled = QuotesOn, manage = QuotesOn && Has(Permissions.QuotesManage), convert = CanConvert,
        later = CanConvert && financialPayments.IsFinancialCoreWriter, price = CanConvert && Has(Permissions.QuotesPrice),
        deliver = CanConvert && CanPerform(Permissions.SalesDeliver, Permissions.InventoryManage),
        debt = CanConvert && CanDeliverWithDebt(), pay = CanConvert && Has(Permissions.PaymentsPost),
        goodsWarranty = GoodsWarranty, serviceWarranty = ServiceWarranty,
        today = Today, until = Today.AddDays(Math.Clamp(QuoteSettings.GetValue("Quotes:Days", 7), 1, 365) - 1)
    });

    [Authorize(Policy = Permissions.QuotesRead), HttpGet("/api/quotes/{id:guid}")]
    public async Task<IActionResult> QuoteDetails(Guid id, CancellationToken ct, Guid? revision = null)
    {
        if (!QuotesOn) return Forbid();
        var q = await db.Quotes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (q == null || q.Status == "Deleted") return NotFound();
        var versions = db.QuoteVersions.Where(x => x.QuoteId == id);
        var v = await versions.SingleOrDefaultAsync(x => x.Id == (revision ?? q.Current), ct);
        if (v == null) return NotFound();
        var invoiceId = Has(Permissions.SalesRead)
            ? await db.QuoteConversions.Where(c => c.QuoteId == id).Select(c => (Guid?)c.InvoiceId).SingleOrDefaultAsync(ct) : null;
        return Ok(new { q.Id, q.Number, q.Token, q.Current, q.OriginId, status = Expired(q, v) ? "Expired" : q.Status,
            revisionId = v.Id, v.Version, v.Issued, official = v.Pdf != null, data = ContentOf(v) with { Logo = null }, invoiceId,
            versions = await versions.OrderByDescending(x => x.Version).Select(x => new { x.Id, x.Version, x.Total }).ToListAsync(ct),
            history = await db.QuoteEvents.Where(x => x.QuoteId == id).OrderByDescending(x => x.At).ToArrayAsync(ct) });
    }

    private async Task<Quoted> Price(QuoteForm form, CancellationToken ct)
    {
        var lines = form.Lines;
        if (lines is not { Length: > 0 and <= 100 } || !Money(form.Discount))
            throw new InvalidDataException("Cần 1–100 dòng và khoản giảm hợp lệ.");
        var subtotal = 0m;
        for (int index = 0; index < lines.Length; index++)
        {
            var l = lines[index] ?? throw new InvalidDataException($"Dòng {index + 1} · Thiếu dữ liệu.");
            string? problem = l switch {
                _ when l.Service == l.ProductId.HasValue => "Kiểm tra loại sản phẩm hoặc dịch vụ.",
                _ when Clean(l.Name) == null || l.Name.Length > 300 => "Nhập tên, tối đa 300 ký tự.",
                _ when Clean(l.Unit) == null || l.Unit.Length > 30 => "Nhập đơn vị, tối đa 30 ký tự.",
                _ when Clean(l.Warranty) == null || l.Warranty!.Length > 80 => "Kiểm tra bảo hành, tối đa 80 ký tự.",
                _ when l.Configuration?.Length > 500 => "Cấu hình tối đa 500 ký tự.",
                _ when l.Note?.Length > 200 => "Ghi chú tối đa 200 ký tự.",
                _ when l.Quantity <= 0 => "Số lượng phải lớn hơn 0.",
                _ when l.Quantity > 99999 || decimal.Round(l.Quantity, 2) != l.Quantity => "Số lượng tối đa 99.999 và 2 số thập phân.",
                _ when !Money(l.Price) => "Đơn giá phải là số nguyên từ 0 đến 999.999.999.999 đ.",
                _ when !Money(l.Discount) || l.Discount > l.Quantity * l.Price => "Giảm dòng không hợp lệ hoặc vượt tiền hàng.",
                _ when !Money(SalePricing.LineNet(l.Quantity, l.Price, l.Discount)) => "Thành tiền vượt giới hạn hoặc lẻ dưới 1 đồng.",
                _ => null
            };
            if (problem != null) throw new InvalidDataException($"Dòng {index+1} · {l.Name} · {problem}");
            subtotal += SalePricing.LineNet(l.Quantity, l.Price, l.Discount);
        }
        if (!Money(subtotal) || form.Discount > subtotal) throw new InvalidDataException("Kiểm tra tổng và giảm giá đơn.");
        var left = subtotal - form.Discount;
        var offers = new List<QuoteOffer>();
        var now = DateTimeOffset.UtcNow;
        if (form.Promotion is Guid promo)
        {
            var p = await db.Promotions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == promo && p.IsActive, ct);
            if (p == null || !IsAvailable(p.StartsAtUtc, p.EndsAtUtc, now) || subtotal < p.MinimumOrderAmount)
                throw new InvalidDataException("Khuyến mãi không còn áp dụng.");
            var value = SalePricing.CapDiscount(left, CalculateDiscount(p.DiscountType, p.Value, p.MaximumDiscountAmount, subtotal));
            if (value == 0 && p.Value != 0) throw new InvalidDataException("Không còn tiền để áp dụng khuyến mãi.");
            offers.Add(new(p.Name, value, p.Id, null, p.DiscountType, p.Value, p.MinimumOrderAmount, p.MaximumDiscountAmount, p.StartsAtUtc, p.EndsAtUtc));
            left -= value;
        }
        if (Clean(form.Voucher) is string code)
        {
            var (v, error) = await FindValidVoucher(code, subtotal, now, ct);
            if (error != null || v == null) throw new InvalidDataException(error ?? "Voucher không hợp lệ.");
            var value = SalePricing.CapDiscount(left, CalculateDiscount(v.DiscountType, v.Value, v.MaximumDiscountAmount, subtotal));
            if (value <= 0) throw new InvalidDataException("Voucher chưa giảm được tiền.");
            offers.Add(new(v.Name, value, v.Id, v.Code, v.DiscountType, v.Value, v.MinimumOrderAmount, v.MaximumDiscountAmount, v.StartsAtUtc, v.EndsAtUtc));
            left -= value;
        }
        var seller = await db.Companies.AsNoTracking().Where(c => c.Id == Tenant)
            .Select(c => new { c.Name, c.Website, c.Phone, c.LogoDataUrl, c.Address, c.Email }).SingleAsync(ct);
        var author = await db.Users.AsNoTracking().Where(u => u.CompanyId == Tenant && u.Id == Actor)
            .Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return new(form, subtotal, offers.ToArray(), left, seller.Name, seller.Website, seller.Phone, Printing.SalePrintModel.Logo(seller.LogoDataUrl),
            seller.Address, seller.Email, author);
    }

    [Authorize(Policy = Permissions.ProductsRead), HttpPost("/api/quotes/product-images")]
    public async Task<IActionResult> QuoteImages(Guid[] ids, CancellationToken ct)
    {
        if (!QuotesOn) return Forbid();
        if (ids.Length > 100) return BadRequest();
        return Ok(await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.PrimaryImageUrl }).ToListAsync(ct));
    }

    [Authorize(Policy = Permissions.QuotesManage), HttpPost("/api/quotes/calculate")]
    public async Task<IActionResult> CalculateQuote(QuoteForm form, CancellationToken ct)
    {
        if (!QuotesOn) return Forbid();
        try { var p = await Price(NormalizeQuote(form), ct); return Ok(new { p.Subtotal, p.Total, p.Offers }); }
        catch (InvalidDataException e) { return BadRequest(new { message = e.Message }); }
    }

    [Authorize(Policy = Permissions.QuotesManage), HttpPost("/api/quotes"),
     HttpPut("/api/quotes/{id:guid}"), HttpPost("/api/quotes/{id:guid}/revisions")]
    public async Task<IActionResult> SaveQuote([FromRoute] Guid? id, QuoteForm form, CancellationToken ct)
    {
        if (!QuotesOn) return Forbid();
        form = NormalizeQuote(form);
        var day = Today;
        if (form.Until < day) return BadRequest(new { message = "Hạn báo giá không được trước ngày lập." });
        if (form.Phone == null || string.IsNullOrWhiteSpace(form.Customer) || form.Customer.Length > 200 || form.Phone.Length > 30 ||
            form.Address?.Length > 250 || form.Contact?.Length > 100 || form.TaxCode?.Length > 30 ||
            form.Terms?.Length > 600 || form.Reason?.Length > 300)
            return BadRequest(new { message = "Kiểm tra thông tin khách và hạn báo giá." });
        if (form.CustomerId is Guid customer)
        {
            if (!Has(Permissions.CustomersRead)) return Forbid();
            var selected = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == customer, ct);
            if (selected == null || NormalizePhone(selected.Phone ?? "") != NormalizePhone(form.Phone))
                return Conflict(new { message = "Chọn lại đúng hồ sơ khách và số điện thoại." });
        }
        Quoted data;
        try { data = await Price(form with { Token = null, Reason = null }, ct); }
        catch (InvalidDataException e) { return BadRequest(new { message = e.Message }); }
        var ids = form.Lines.Where(l => !l.Service).Select(l => l.ProductId!.Value).Distinct().ToArray();
        if (ids.Length > 0 && !Has(Permissions.ProductsRead)) return Forbid();
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var l in form.Lines)
            if (l.ProductId is Guid pid && (!products.TryGetValue(pid, out var p) || p.Sku != l.Sku ||
                p.Name != l.Name || p.Unit != l.Unit || string.IsNullOrWhiteSpace(p.Sku)))
                return Conflict(new { message = $"Chọn lại sản phẩm đã thay đổi: {l.Name}." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        SalesQuote root;
        QuoteVersion v;
        if (id is Guid key)
        {
            var q = await Locked(key, ct);
            if (q == null) return NotFound();
            if (q.Token != form.Token || q.Status is "Converted" or "Deleted") return Conflict(new { message = "Báo giá đã thay đổi. Mở lại trước khi sửa." });
            root = q;
            var old = await db.QuoteVersions.SingleAsync(r => r.Id == q.Current, ct);
            if (HttpMethods.IsPut(Request.Method))
            {
                if (old.Pdf != null || q.Status != "Draft" || Expired(q, old))
                    return Conflict(new { message = "Hãy lập phiên bản mới." });
                v = old;
            }
            else
            {
                if (Clean(form.Reason) == null) return BadRequest(new { message = "Nhập lý do lập bản mới." });
                v = new() { Version = old.Version + 1 };
                db.QuoteVersions.Add(v);
            }
        }
        else
        {
            if (form.OriginId is Guid source && await Locked(source, ct) is not { Status: not "Deleted" })
                return NotFound();
            var prefix = $"BG{day:yyyyMMdd}-";
            await LockSalesKey($"quote:{Tenant}:{prefix}", ct);
            var next = await db.Quotes.CountAsync(q => q.Number.StartsWith(prefix), ct) + 1;
            root = new() { Number = $"{prefix}{next:000}", CompanyId = Tenant, Owner = Actor, Agent = Agent, OriginId = form.OriginId };
            db.Quotes.Add(root);
            v = new() { Version = 1 };
            db.QuoteVersions.Add(v);
        }
        v.CompanyId = Tenant;
        v.QuoteId = root.Id;
        v.Issued = day;
        v.Until = form.Until;
        v.Customer = form.Customer;
        v.Phone = NormalizePhone(form.Phone);
        v.Total = data.Total;
        v.Items = string.Join(" • ", form.Lines.Select(l => $"{l.Name} {l.Sku}"));
        v.Snapshot = JsonSerializer.Serialize(data with { Form = data.Form with { OriginId = root.OriginId } });
        try { _ = Printing.QuoteRenderer.Render(root.Number, v, data, true); }
        catch (InvalidDataException e) { return BadRequest(new { message = e.Message }); }
        root.CustomerId = form.CustomerId;
        root.Current = v.Id;
        Change(root, "Draft", form.Reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { root.Id, root.Token, revisionId = v.Id, v.Total });
    }

    private void Issue(SalesQuote q, QuoteVersion v)
    {
        v.Pdf = Printing.QuoteRenderer.Render(q.Number, v, ContentOf(v), false);
        Change(q, "Issued");
    }

    // Status only moves forward within one revision. Revising always creates a new Draft.
    // Use the revision's recorded transitions so expiry is still derived from its original end date.
    private static readonly string[] QuoteStatesBeforeDeletion = ["Draft", "Issued", "Sent", "Accepted", "Rejected", "Cancelled"];

    [Authorize(Policy = Permissions.QuotesManage), HttpPost("/api/quotes/{id:guid}/status/{target}")]
    public async Task<IActionResult> QuoteStatus(Guid id, string target, QuoteStep step, CancellationToken ct)
    {
        if (!QuotesOn || !Has(Permissions.QuotesManage)) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var q = await Locked(id, ct);
        if (q == null) return NotFound();
        if (q.Token != step.Token || q.Current != step.RevisionId)
            return Conflict(new { message = "Báo giá đã thay đổi. Mở lại trước khi thao tác." });
        if (target is "Deleted" or "Restored")
        {
            if (q.Status == "Converted" || await db.QuoteConversions.AnyAsync(c => c.QuoteId == id, ct))
                return Conflict(new { message = "Không thể xóa báo giá đã chuyển thành hóa đơn." });
            if (target == "Deleted")
            {
                if (!QuoteStatesBeforeDeletion.Contains(q.Status))
                    return Conflict(new { message = "Báo giá không còn ở trạng thái có thể xóa." });
                Change(q, target);
            }
            else
            {
                if (q.Status != "Deleted")
                    return Conflict(new { message = "Báo giá không còn trong thùng rác." });
                var actions = await db.QuoteEvents.Where(e => e.QuoteId == id && e.RevisionId == q.Current)
                    .Select(e => e.Action).Distinct().ToListAsync(ct);
                var previous = QuoteStatesBeforeDeletion.LastOrDefault(actions.Contains);
                if (previous == null)
                    return Conflict(new { message = "Không xác định được trạng thái trước khi xóa." });
                Change(q, previous, action: target);
            }
        }
        else
        {
            var v = await db.QuoteVersions.SingleAsync(r => r.Id == q.Current, ct);
            if (Expired(q, v) || !(target switch {
                "Issued" => q.Status == "Draft",
                "Sent" => q.Status == "Issued",
                "Accepted" => q.Status is "Draft" or "Issued" or "Sent",
                "Rejected" => q.Status is "Sent" or "Issued",
                "Cancelled" => q.Status is "Draft" or "Issued" or "Sent" or "Accepted",
                _ => false
            })) return Conflict(new { message = "Trạng thái, phiên bản hoặc hiệu lực đã thay đổi." });
            if (target != "Issued" && (Clean(step.Reason) == null || step.Reason?.Length > 300))
                return BadRequest(new { message = "Ghi rõ kênh xác nhận hoặc lý do." });
            if (q.Status == "Draft" && target is "Issued" or "Accepted") Issue(q, v);
            if (target != "Issued") Change(q, target, step.Reason);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { q.Token, q.Status });
    }

    [Authorize(Policy = Permissions.QuotesRead), HttpGet("/api/print/quotes/{id:guid}/revisions/{revisionId:guid}/a4.pdf")]
    public async Task<IActionResult> QuotePdf(Guid id, Guid revisionId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!QuotesOn) return Forbid();
        var q = await db.Quotes.SingleOrDefaultAsync(x => x.Id == id, ct);
        var v = await db.QuoteVersions.SingleOrDefaultAsync(x => x.QuoteId == id && x.Id == revisionId, ct);
        if (q == null || q.Status == "Deleted" || v == null) return NotFound();
        return File(v.Pdf ?? Printing.QuoteRenderer.Render(q.Number, v, ContentOf(v), true), "application/pdf");
    }

    [Authorize(Policy = Permissions.QuotesRead), HttpPost("/api/quotes/{id:guid}/pdf-event/{kind}")]
    public async Task<IActionResult> QuotePdfEvent(Guid id, string kind, QuoteStep step, CancellationToken ct)
    {
        if (!QuotesOn) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var q = await Locked(id, ct);
        if (q == null || q.Status == "Deleted" || kind is not ("Print" or "Download" or "Share") ||
            !await db.QuoteVersions.AnyAsync(v => v.QuoteId == id && v.Id == step.RevisionId, ct)) return NotFound();
        Record(q, kind, version: step.RevisionId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private sealed record ReviewLine(string Name, decimal Price, decimal? Current, decimal? Available, bool Serial, string? Error);
    private async Task<ReviewLine[]> Review(Quoted data, CancellationToken ct)
    {
        var groups = data.Form.Lines.Where(l => !l.Service).GroupBy(l => l.ProductId!.Value).ToDictionary(g => g.Key);
        var ids = groups.Keys.ToArray();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var held = await db.SalesInventoryReservations.Where(r => ids.Contains(r.ProductId) && r.Status == SalesReservationStatus.Active)
            .GroupBy(r => r.ProductId).ToDictionaryAsync(g => g.Key, g => g.Sum(r => r.Quantity), ct);
        var serials = await db.ProductSerials.Where(s => ids.Contains(s.ProductId)).GroupBy(s => s.ProductId)
            .ToDictionaryAsync(g => g.Key, g => g.Count(s => s.Status == ProductSerialStatus.InStock), ct);
        var result = new List<ReviewLine>();
        foreach (var line in data.Form.Lines)
        {
            if (line.ProductId is not Guid id) continue;
            products.TryGetValue(id, out var p);
            var tracked = serials.TryGetValue(id, out var count);
            var quantity = groups[id].Sum(l => l.Quantity);
            decimal? available = p?.TrackInventory == true ? p.StockQuantity - held.GetValueOrDefault(id) : null;
            var error = p == null || p.Sku != line.Sku ? "Mất liên kết SKU" :
                p.Name != line.Name || p.Unit != line.Unit ? $"Đã đổi tên hoặc đơn vị: {p.Name} / {p.Unit}" :
                p.Status != ProductStatus.Active ? "Ngừng bán" :
                p.Availability == ProductAvailability.OutOfStock ? "Hết hàng" :
                p.Availability != ProductAvailability.InStock || !p.TrackInventory ? "Tồn chưa xác minh" :
                available < quantity ? "Thiếu tồn khả dụng" :
                tracked && (count < quantity || line.Quantity != decimal.Truncate(line.Quantity)) ? "Kiểm tra số lượng và serial" : null;
            result.Add(new(line.Name, line.Price, p?.SalePrice, available, tracked, error));
        }
        return result.ToArray();
    }

    [Authorize(Policy = Permissions.QuotesConvert), HttpPost("/api/quotes/{id:guid}/conversion-preview")]
    public async Task<IActionResult> PreviewQuote(Guid id, QuoteStep step, CancellationToken ct)
    {
        if (!CanConvert) return Forbid();
        var q = await db.Quotes.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (q == null) return NotFound();
        var v = await db.QuoteVersions.SingleAsync(x => x.Id == q.Current, ct);
        if (q.Current != step.RevisionId || q.Token != step.Token || Expired(q, v) ||
            q.Status is not ("Draft" or "Issued" or "Sent" or "Accepted"))
            return Conflict(new { message = "Mở lại phiên bản mới nhất còn hiệu lực." });
        if (q.Status != "Accepted" && !Has(Permissions.QuotesManage)) return Forbid();
        var data = ContentOf(v);
        var lines = await Review(data, ct);
        string? error = null;
        try {
            var priced = await Price(data.Form, ct);
            if (!priced.Offers.SequenceEqual(data.Offers)) error = "Ưu đãi đã đổi. Tạo phiên bản mới.";
        } catch (InvalidDataException e) { error = e.Message; }
        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == data.Form.CustomerId)
            .Select(c => new { c.Code, c.FullName, c.Phone }).SingleOrDefaultAsync(ct);
        if (data.Form.CustomerId.HasValue && (customer == null || NormalizePhone(customer.Phone ?? "") != v.Phone))
            error = "Hồ sơ khách đã thay đổi. Chọn lại khách trên phiên bản mới.";
        if (!data.Form.IsWalkIn && v.Phone.Length < 8) error ??= "Bổ sung số điện thoại trên bản nháp hoặc lập phiên bản mới.";
        return Ok(new { needsBuyer = data.Form.IsWalkIn, lines, error, v.Total, v.Customer, v.Phone, data.Form.CustomerId, profile = customer, priceReview = PriceDiff(lines),
            serial = lines.Any(l => l.Serial), changed = lines.Any(l => l.Price != l.Current) });
    }


    [Authorize(Policy = Permissions.QuotesConvert), HttpPost("/api/quotes/{id:guid}/convert")]
    public async Task<IActionResult> ConvertQuote(Guid id, CloseQuote cmd, CancellationToken ct)
    {
        if (!CanConvert || cmd.Accepted && !Has(Permissions.QuotesManage) ||
            cmd.Paid > 0 && !Has(Permissions.PaymentsPost) ||
            cmd.Deliver == true && !CanPerform(Permissions.SalesDeliver, Permissions.InventoryManage) ||
            cmd.Deliver == true && cmd.Paid < cmd.Total && !CanDeliverWithDebt() ||
            Clean(cmd.PriceReason) != null && !Has(Permissions.QuotesPrice)) return Forbid();
        var key = GetFinancialIdempotencyKey();
        if (key == null) return BadRequest(new { message = "Thiếu khóa yêu cầu." });
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, cmd, Actor })));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSalesKey($"convert:{Tenant}:{key}", ct);
        var q = await Locked(id, ct);
        if (q == null) return NotFound();
        var previous = await db.QuoteConversions.SingleOrDefaultAsync(c => c.Key == key, ct);
        if (previous != null)
            return previous.Fingerprint == hash ? Ok(new { previous.InvoiceId }) :
                Conflict(new { message = "Khóa đã được dùng với nội dung khác." });
        var link = await db.QuoteConversions.SingleOrDefaultAsync(c => c.QuoteId == id, ct);
        if (link != null) return Conflict(new { message = "Đã chuyển. Mở hóa đơn đã lập.", link.InvoiceId });
        var v = await db.QuoteVersions.FromSqlInterpolated($"SELECT * FROM \"QuoteVersions\" WHERE \"CompanyId\"={Tenant} AND \"QuoteId\"={id} AND \"Id\"={q.Current} FOR UPDATE")
            .SingleAsync(ct);
        if (cmd.RevisionId != q.Current || cmd.Token != q.Token || cmd.Total != v.Total || Expired(q, v) ||
            q.Status is not ("Draft" or "Issued" or "Sent" or "Accepted") || q.Status != "Accepted" && !cmd.Accepted)
            return Conflict(new { message = "Chưa xác nhận đúng phiên bản, số tiền hoặc báo giá đã hết hiệu lực." });
        if (cmd.PriceReason?.Length > 300 || cmd.DebtReason?.Length > 300)
            return BadRequest(new { message = "Lý do tối đa 300 ký tự." });
        if (cmd.Deliver == null || (!cmd.Deliver.Value && !financialPayments.IsFinancialCoreWriter))
            return Conflict(new { message = "Chưa có phương án giao hợp lệ." });
        if (!Money(cmd.Paid) || cmd.Paid > v.Total || cmd.Paid > 0 &&
            (!cmd.Received || cmd.Method is not (PaymentMethod.BankTransfer or PaymentMethod.Cash)) ||
            cmd.Method == PaymentMethod.BankTransfer && cmd.AccountId == null)
            return BadRequest(new { message = "Kiểm tra tiền thực nhận và phương thức." });
        if (cmd.Deliver.Value && cmd.Paid < v.Total && (cmd.Due == null || cmd.Due <= DateTimeOffset.UtcNow || Clean(cmd.DebtReason) == null))
            return BadRequest(new { message = "Cần hạn thanh toán và lý do giao nợ." });
        // Take the same sequence lock as direct sales before any customer, product
        // or voucher locks. A quote conversion never reserves inventory.
        await LockSalesKey($"sale-create:{Tenant}", ct);
        var data = ContentOf(v);
        var f = data.Form;
        var customer = await db.Customers.FromSqlInterpolated($"SELECT * FROM \"Customers\" WHERE \"Id\"={cmd.CustomerId} AND \"CompanyId\"={Tenant} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        var phone = NormalizePhone(customer?.Phone ?? "");
        if (customer == null || phone.Length < 8 || string.IsNullOrWhiteSpace(customer.FullName))
            return Conflict(new { message = "Chọn hồ sơ khách hàng có tên và số điện thoại hợp lệ." });
        if (f.IsWalkIn)
        {
            if (cmd.Buyer == null || NormalizePhone(cmd.Buyer.Phone) != phone ||
                cmd.Buyer.FullName != customer.FullName || cmd.Buyer.UpdatedAtUtc != customer.UpdatedAtUtc)
                return Conflict(new { message = "Hồ sơ khách đã thay đổi. Tìm và chọn lại khách trước khi lập hóa đơn." });
        }
        else if (f.CustomerId != null && customer.Id != f.CustomerId || phone != v.Phone)
            return Conflict(new { message = "Xác minh lại khách hàng và số điện thoại." });
        foreach (var pid in f.Lines.Select(l => l.ProductId).OfType<Guid>().Distinct().Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Products\" WHERE \"CompanyId\"={Tenant} AND \"Id\"={pid} FOR UPDATE", ct);
        var lines = await Review(data, ct);
        if (lines.FirstOrDefault(l => l.Error != null) is {} bad)
            return Conflict(new { message = $"{bad.Name} · {bad.Error}" });
        if (cmd.Deliver.Value && lines.Any(l => l.Serial))
            return Conflict(new { message = "Chọn Chờ giao để kiểm serial khi bàn giao." });
        if (lines.Any(l => l.Price != l.Current))
        {
            if (!Has(Permissions.QuotesPrice)) return Forbid();
            if (Clean(cmd.PriceReason) == null) return Conflict(new { message = "Cần lý do duyệt chênh giá." });
            if (cmd.PriceReview != PriceDiff(lines)) return Conflict(new { message = "Giá đã thay đổi. Mở lại bước kiểm tra." });
            Record(q, "Price", $"{cmd.PriceReason} · Dòng, giá báo / danh mục: {cmd.PriceReview}");
        }
        if (f.Promotion is Guid promo)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Promotions\" WHERE \"CompanyId\"={Tenant} AND \"Id\"={promo} FOR UPDATE", ct);
        if (Clean(f.Voucher) is string code) await LockSalesKey($"voucher:{Tenant}:{code.ToUpperInvariant()}", ct);
        try {
            var price = await Price(f, ct);
            if (price.Total != v.Total || !price.Offers.SequenceEqual(data.Offers))
                return Conflict(new { message = "Ưu đãi thay đổi. Hãy lập bản mới." });
        } catch (InvalidDataException e) { return Conflict(new { message = e.Message }); }
        if (q.Status == "Draft") Issue(q, v);
        if (q.Status != "Accepted") Change(q, "Accepted", "Tại quầy");
        var discounts = new List<CreateSalesDiscountRequest>();
        if (f.Discount > 0) discounts.Add(new(SalesDiscountSource.Manual, null, null, "Giảm báo giá", f.Discount, null));
        foreach (var offer in data.Offers)
            discounts.Add(offer.Code == null ? new(SalesDiscountSource.Promotion, offer.Id, null, null, 0, null) :
                new(SalesDiscountSource.Voucher, null, offer.Code, null, 0, null));
        var reference = $"Từ báo giá {q.Number} / bản {v.Version:00}";
        var notes = Clean(f.Terms) is string terms ? $"{reference}\n{terms}" : reference;
        var request = new CreateSalesInvoiceRequest(SalesInvoiceType.Sale, customer.FullName, phone, null, null, null, null,
            f.Lines.Select(l => new CreateSalesInvoiceLineRequest(l.ProductId, l.Name, l.Quantity, l.Unit, l.Price, l.Discount,
                string.Join(" · ", new[] { l.Configuration, l.Note }.Where(n => Clean(n) != null))) { WarrantyPeriod = l.Warranty! }).ToArray(),
            null, null, 0, null, cmd.Paid == 0 ? [] : [new(cmd.Method!.Value, cmd.Method == PaymentMethod.Cash ? null : cmd.AccountId, cmd.Paid, null, null, null)],
            false, null, null, cmd.Due, null, notes)
        {
            SaleWizard = true, CustomerId = customer.Id, Discounts = discounts, PrintNotes = notes,
            ExpectedRepairTotal = v.Total, DeliveryDebtReason = cmd.DebtReason,
            SalesOrderStatus = cmd.Deliver.Value ? SalesOrderStatus.Delivered : SalesOrderStatus.Confirmed,
            SettlementMode = cmd.Paid == 0 ? SalesSettlementMode.PayLater : cmd.Paid == v.Total ? SalesSettlementMode.FullPayment : SalesSettlementMode.Deposit
        };
        var conversion = new QuoteConversion { Actor = Actor, CompanyId = Tenant, QuoteId = id,
            RevisionId = v.Id, Key = key, Fingerprint = hash };
        var response = await CreateSaleDocument(request, ct, conversion);
        if (response.Result is not OkObjectResult ok) return response.Result ?? Conflict();
        if (v.Until < Today) return Conflict(new { message = "Báo giá vừa hết hạn." });
        Change(q, "Converted");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ok;
    }
}
