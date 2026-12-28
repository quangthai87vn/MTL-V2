using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

public sealed record QuoteFilter(string? Search = null, string? Status = null, DateOnly? Until = null,
    Guid? Owner = null, Guid? Customer = null, DateOnly? From = null, DateOnly? To = null,
    decimal? Min = null, decimal? Max = null, bool? Converted = null, string? Sort = null, bool Asc = false);

internal sealed class QuoteRow
{
    public Guid Id { get; init; }
    public Guid Token { get; init; }
    public Guid Revision { get; init; }
    public required string Number { get; init; }
    public Guid Owner { get; init; }
    public required string Agent { get; init; }
    public Guid? CustomerId { get; init; }
    public DateTimeOffset Updated { get; init; }
    public int Version { get; init; }
    public required string Customer { get; init; }
    public required string Phone { get; init; }
    public required string Items { get; init; }
    public DateOnly Issued { get; init; }
    public DateOnly Until { get; init; }
    public decimal Total { get; init; }
    public required string Status { get; init; }
    public Guid? InvoiceId { get; init; }
    public string? Invoice { get; init; }
}

public sealed partial class SalesController
{
    internal IQueryable<QuoteRow> QuoteRows(QuoteFilter f, bool invoices, bool phones, bool includeDeleted = false)
    {
        var day = Today;
        // One current version per quote. A conversion has a unique company + quote index.
        var rows = from q in db.Quotes.AsNoTracking()
                   join v in db.QuoteVersions on q.Current equals v.Id
                   join c in db.QuoteConversions.Where(_ => invoices) on q.Id equals c.QuoteId into links
                   from link in links.DefaultIfEmpty()
                   join i in db.SalesInvoices.Where(_ => invoices) on link.InvoiceId equals i.Id into invoicesForQuote
                   from invoice in invoicesForQuote.DefaultIfEmpty()
                   where v.QuoteId == q.Id && (includeDeleted || q.Status != "Deleted")
                   select new QuoteRow {
                       Id = q.Id, Token = q.Token, Number = q.Number, Owner = q.Owner, Agent = q.Agent, CustomerId = q.CustomerId,
                       Updated = q.Updated, Revision = v.Id, Version = v.Version, Customer = v.Customer,
                       Phone = phones ? v.Phone : "", Items = v.Items, Issued = v.Issued, Until = v.Until, Total = v.Total,
                       InvoiceId = (Guid?)invoice.Id, Invoice = invoice.Number,
                       Status = v.Until < day && q.Status != "Deleted" && q.Status != "Converted" && q.Status != "Rejected" && q.Status != "Cancelled"
                           ? "Expired" : q.Status };
        if (f.Customer != null) rows = rows.Where(r => r.CustomerId == f.Customer);
        if (f.Owner != null) rows = rows.Where(r => r.Owner == f.Owner);
        if (f.Until != null) rows = rows.Where(r => r.Until <= f.Until);
        if (f.From != null) rows = rows.Where(r => r.Issued >= f.From);
        if (f.To != null) rows = rows.Where(r => r.Issued <= f.To);
        if (f.Min != null) rows = rows.Where(r => r.Total >= f.Min);
        if (f.Max != null) rows = rows.Where(r => r.Total <= f.Max);
        if (f.Converted != null) rows = rows.Where(r => (r.Status == "Converted") == f.Converted);
        if (Clean(f.Status) != null) rows = rows.Where(r => r.Status == f.Status);
        if (Clean(f.Search) is string raw)
        {
            var term = CustomerDirectory.Fold(raw);
            var phone = System.Text.RegularExpressions.Regex.IsMatch(raw, @"^\+?[0-9\s.()\-]+$") ? CustomerProfiles.Phone(raw) : null;
            if (phone != null && raw.StartsWith("+84") && phone.StartsWith("84") && phone.Length > 2) phone = "0" + phone[2..];
            if (term.Length == 0) return rows.Where(_ => false);
            // Customer is the buyer name/company field, Items contains both names and SKUs.
            rows = rows.Where(r => AppDbContext.RegexReplace(AppDbContext.Translate(
                r.Number + " " + r.Customer + " " + r.Items, CustomerDirectory.From, CustomerDirectory.To).ToLower(),
                @"[\s ]+", " ", "g").Contains(term) || (phone != null && r.Phone.Contains(phone!)));
        }
        return rows;
    }

    internal static IOrderedQueryable<QuoteRow> OrderQuotes(IQueryable<QuoteRow> rows, QuoteFilter f) =>
        (f.Sort switch {
            "issued" => f.Asc ? rows.OrderBy(x => x.Issued) : rows.OrderByDescending(x => x.Issued),
            "until" => f.Asc ? rows.OrderBy(x => x.Until) : rows.OrderByDescending(x => x.Until),
            "number" => f.Asc ? rows.OrderBy(x => x.Number) : rows.OrderByDescending(x => x.Number),
            "customer" => f.Asc ? rows.OrderBy(x => x.Customer) : rows.OrderByDescending(x => x.Customer),
            "total" => f.Asc ? rows.OrderBy(x => x.Total) : rows.OrderByDescending(x => x.Total),
            _ => f.Asc ? rows.OrderBy(x => x.Updated) : rows.OrderByDescending(x => x.Updated)
        }).ThenByDescending(x => x.Updated).ThenBy(x => x.Id);

    [Authorize(Policy = Permissions.QuotesRead), HttpGet("/api/quotes")]
    public async Task<IActionResult> QuoteList(CancellationToken ct, [FromQuery] QuoteFilter filter, int page = 1, int pageSize = 25)
    {
        if (!QuotesOn) return Forbid();
        if (filter.From > filter.To || filter.Min > filter.Max || filter.Search?.Length > 500)
            return BadRequest(new { message = "Kiểm tra từ khóa, khoảng ngày hoặc giá trị báo giá." });
        if (pageSize is not (25 or 50 or 100)) pageSize = 25;
        var status = Clean(filter.Status);
        var manage = Has(Permissions.QuotesManage);
        if (status == "Deleted" && !manage) return Forbid();
        var rows = QuoteRows(filter with { Status = null }, Has(Permissions.SalesRead), true, includeDeleted: manage);
        var counts = await rows.GroupBy(r => r.Status)
            .Select(g => new { status = g.Key, count = g.Count(), amount = g.Sum(r => r.Total) }).ToListAsync(ct);
        var deletedCount = counts.Where(c => c.status == "Deleted").Sum(c => c.count);
        if (status != "Deleted") rows = rows.Where(r => r.Status != "Deleted");
        if (status != null) rows = rows.Where(r => r.Status == status);
        var filtered = counts.Where(c => status == null ? c.status != "Deleted" : c.status == status).ToArray();
        var total = filtered.Sum(c => c.count);
        page = Math.Clamp(page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var items = await OrderQuotes(rows, filter).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var agents = await db.Quotes.Where(q => manage || q.Status != "Deleted").Select(q => new { q.Owner, q.Agent }).Distinct().OrderBy(x => x.Agent).ToListAsync(ct);
        return Ok(new { counts = counts.Where(c => c.status != "Deleted"), deletedCount, items, agents, page, pageSize, total,
            valid = filtered.Where(c => c.status is "Draft" or "Issued" or "Sent" or "Accepted").Sum(c => c.amount),
            accepted = filtered.Where(c => c.status == "Accepted").Sum(c => c.amount),
            converted = filtered.Where(c => c.status == "Converted").Sum(c => c.amount) });
    }
}
