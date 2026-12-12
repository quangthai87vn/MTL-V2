using MTL.Domain.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Crm;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/customers")]
public sealed class CustomersController(AppDbContext db, ICurrentUser currentUser) : ControllerBase
{
    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CustomerDetailsItem>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        return customer is null ? NotFound() : Ok(ToDetails(customer));
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("lookup")]
    public async Task<ActionResult<CustomerLookupResult>> LookupByPhone(
        [FromQuery] string phone,
        [FromQuery] Guid? customerId,
        CancellationToken cancellationToken)
    {
        var normalizedPhone = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (normalizedPhone.Length < 8)
            return BadRequest(new { message = "Số điện thoại chưa hợp lệ." });

        Customer? customer;
        if (customerId.HasValue)
        {
            customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == customerId.Value && x.Phone == normalizedPhone, cancellationToken);
        }
        else
        {
            var matches = await db.Customers.AsNoTracking()
                .Where(x => x.Phone == normalizedPhone)
                .OrderByDescending(x => x.TotalSpent)
                .ThenByDescending(x => x.UpdatedAtUtc)
                .Take(2)
                .ToListAsync(cancellationToken);
            if (matches.Count > 1)
                return Conflict(new { message = "Số điện thoại này có nhiều hồ sơ khách hàng. Hãy chọn đúng một hồ sơ trong danh sách." });
            customer = matches.SingleOrDefault();
        }
        if (customer is null) return NotFound(new { message = "Chưa tìm thấy khách hàng theo số điện thoại này." });

        return Ok(await BuildHistory(customer, cancellationToken));
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("{id:guid}/repair-history")]
    public async Task<ActionResult<IReadOnlyList<CustomerRepairVisit>>> GetRepairHistory(
        Guid id, CancellationToken cancellationToken, [FromQuery] Guid? excludeInvoiceId = null)
    {
        if (!await db.Customers.AnyAsync(customer => customer.Id == id, cancellationToken))
            return NotFound();

        // One row per device, independent of the paginated purchase history.
        var visits = await db.RepairOrders.AsNoTracking()
            .Where(r => r.SalesInvoice.CustomerId == id && r.SalesInvoice.Type == SalesInvoiceType.Repair &&
                r.SalesInvoiceId != excludeInvoiceId && r.SalesInvoice.Status != InvoiceStatus.Cancelled &&
                r.SalesInvoice.Status != InvoiceStatus.Draft && r.SalesInvoice.RepairStatus != RepairStatus.Cancelled &&
                r.Status != RepairStatus.Cancelled && r.DeviceModel.Trim() != "" && r.DeviceModel.Trim() != "Thiết bị sửa chữa")
            // Migrated APP.MTL rows were backfilled with the import timestamp, not the visit time.
            .Select(r => new {
                Repair = r,
                ReceivedAtUtc = r.SalesInvoice.LegacySource == "APP.MTL" && r.ReceivedAtUtc == r.CreatedAtUtc
                    ? r.SalesInvoice.InvoiceDateUtc : r.ReceivedAtUtc
            })
            .OrderByDescending(x => x.ReceivedAtUtc)
            .ThenByDescending(x => x.Repair.SalesInvoice.Number).ThenBy(x => x.Repair.Id)
            .Select(x => new CustomerRepairVisit(
                x.Repair.Id, x.Repair.DeviceModel.Trim(), x.Repair.SerialNumber, x.Repair.SalesInvoice.Number,
                x.Repair.SalesInvoice.InvoiceDateUtc, x.Repair.SalesInvoiceId, x.ReceivedAtUtc,
                x.Repair.Status, x.Repair.Status == RepairStatus.Stopped ||
                    (x.Repair.Status == RepairStatus.Returned && x.Repair.StatusHistory.Any(h => h.ToStatus == RepairStatus.Stopped)),
                x.Repair.CustomerRequest, x.Repair.TechnicianAssessment,
                // Legacy single-device bills store the repair work in the invoice notes.
                !x.Repair.ServiceTypes.Any() && !x.Repair.SalesInvoice.Repairs.Any(other => other.Id != x.Repair.Id)
                    ? x.Repair.SalesInvoice.Notes : null,
                x.Repair.ServiceTypes.OrderBy(s => s.ServiceType.DisplayOrder).ThenBy(s => s.ServiceType.Name)
                    .Select(s => new CustomerRepairService(s.ServiceType.Name, s.Notes)).ToList()))
            .ToListAsync(cancellationToken);
        return Ok(visits);
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<CustomerLookupResult>> GetHistory(Guid id, CancellationToken cancellationToken, [FromQuery] int offset = 0, [FromQuery] SalesInvoiceType? type = null)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        return customer is null ? NotFound() : Ok(await BuildHistory(customer, cancellationToken, Math.Max(0, offset), type));
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("filter-options")]
    public async Task<ActionResult<CustomerFilterOptions>> GetFilterOptions(CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var updaters = await db.Users.AsNoTracking()
            .Where(user => user.CompanyId == companyId && db.Customers.Any(customer => customer.UpdatedByUserId == user.Id))
            .OrderBy(user => user.FullName)
            .Select(user => new CustomerFilterEmployee(user.Id, user.FullName))
            .ToListAsync(cancellationToken);
        var clientId = await db.Companies.Where(c => c.Id == companyId && !c.IsDeleted)
            .Select(c => c.GoogleContactsClientId).SingleOrDefaultAsync(cancellationToken);
        return Ok(new CustomerFilterOptions(updaters, clientId));
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet]
    public async Task<ActionResult<PagedResult<CustomerListItem>>> GetAll(
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? sort = null,
        [FromQuery] string? purchaseStatus = null,
        [FromQuery] string? contactStatus = null,
        [FromQuery] decimal? minRevenue = null,
        [FromQuery] decimal? maxRevenue = null,
        [FromQuery] DateOnly? lastPurchaseFrom = null,
        [FromQuery] DateOnly? lastPurchaseTo = null,
        [FromQuery] Guid? updatedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = FilterCustomers(search, purchaseStatus, contactStatus, minRevenue, maxRevenue, lastPurchaseFrom, lastPurchaseTo, updatedByUserId);
        var canReadTradeIns = CanReadTradeIns;
        var invoices = ActiveInvoices;
        var trades = ActiveTrades;
        var total = await query.CountAsync(cancellationToken);
        var orderedQuery = sort?.Trim().ToLowerInvariant() switch
        {
            "revenue-desc" => query.OrderByDescending(customer => customer.TotalSpent).ThenByDescending(customer => customer.CreatedAtUtc),
            "last-purchase-desc" => query.OrderByDescending(customer => customer.LastPurchaseAtUtc).ThenByDescending(customer => customer.CreatedAtUtc),
            "updated-desc" => query.OrderByDescending(customer => customer.UpdatedAtUtc).ThenByDescending(customer => customer.CreatedAtUtc),
            "name-asc" => query.OrderBy(customer => customer.FullName).ThenByDescending(customer => customer.CreatedAtUtc),
            _ => query.OrderByDescending(customer => customer.CreatedAtUtc).ThenByDescending(customer => customer.Id)
        };
        var items = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CustomerListItem(
                x.Id,
                x.Code,
                x.FullName,
                x.Phone,
                x.Email,
                x.Address,
                x.CitizenId,
                x.TotalSpent,
                x.LastPurchaseAtUtc,
                db.SalesInvoices.Count(invoice => invoice.CustomerId == x.Id),
                invoices.Count(i => i.CustomerId == x.Id && i.Type == SalesInvoiceType.Sale),
                invoices.Count(i => i.CustomerId == x.Id && i.Type == SalesInvoiceType.Repair),
                canReadTradeIns ? trades.Count(t => t.CustomerId == x.Id) : null,
                x.UpdatedAtUtc,
                db.Users
                    .Where(user => user.Id == x.UpdatedByUserId)
                    .Select(user => user.FullName)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);
        return Ok(new PagedResult<CustomerListItem>(items, total, page, pageSize));
    }

    private bool CanReadTradeIns => User?.HasClaim("permission", Permissions.TradeInsRead) == true;

    private IQueryable<SalesInvoice> ActiveInvoices => db.SalesInvoices.AsNoTracking().Where(i =>
        i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Refunded &&
        i.SalesOrderStatus != SalesOrderStatus.Cancelled && i.SalesOrderStatus != SalesOrderStatus.Returned &&
        i.RepairStatus != RepairStatus.Cancelled);

    private IQueryable<TradeInReceipt> ActiveTrades => db.TradeInReceipts.AsNoTracking()
        .Where(t => t.Status != TradeInReceiptStatus.Cancelled);

    private IQueryable<Customer> FilterCustomers(string? search, string? purchaseStatus, string? contactStatus,
        decimal? minRevenue, decimal? maxRevenue, DateOnly? lastPurchaseFrom, DateOnly? lastPurchaseTo, Guid? updatedByUserId)
    {
        var query = db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x =>
                EF.Functions.ILike(x.FullName, $"%{term}%") ||
                (x.Phone != null && x.Phone.Contains(term)) ||
                (x.CitizenId != null && x.CitizenId.Contains(term)) ||
                (x.Email != null && EF.Functions.ILike(x.Email, $"%{term}%")) ||
                (x.Address != null && EF.Functions.ILike(x.Address, $"%{term}%")));
        }

        var invoices = ActiveInvoices;
        var sales = invoices.Where(i => i.Type == SalesInvoiceType.Sale);
        var trades = ActiveTrades;
        query = purchaseStatus?.Trim().ToLowerInvariant() switch
        {
            "purchased" => query.Where(c => sales.Any(i => i.CustomerId == c.Id)),
            "not-purchased" => query.Where(c => !sales.Any(i => i.CustomerId == c.Id)),
            "repair" => query.Where(c => invoices.Any(i => i.CustomerId == c.Id && i.Type == SalesInvoiceType.Repair)),
            "trade-in" when CanReadTradeIns => query.Where(c => trades.Any(t => t.CustomerId == c.Id)),
            "both" when CanReadTradeIns => query.Where(c => sales.Any(i => i.CustomerId == c.Id) && trades.Any(t => t.CustomerId == c.Id)),
            "none" when CanReadTradeIns => query.Where(c => !invoices.Any(i => i.CustomerId == c.Id) && !trades.Any(t => t.CustomerId == c.Id)),
            "trade-in" or "both" or "none" => query.Where(c => false),
            _ => query
        };
        query = contactStatus?.Trim().ToLowerInvariant() switch
        {
            "with-phone" => query.Where(customer => customer.Phone != null && customer.Phone != ""),
            "without-phone" => query.Where(customer => customer.Phone == null || customer.Phone == ""),
            "with-address" => query.Where(customer => customer.Address != null && customer.Address != ""),
            "without-address" => query.Where(customer => customer.Address == null || customer.Address == ""),
            _ => query
        };
        if (minRevenue is >= 0) query = query.Where(customer => customer.TotalSpent >= minRevenue.Value);
        if (maxRevenue is >= 0) query = query.Where(customer => customer.TotalSpent <= maxRevenue.Value);
        if (lastPurchaseFrom.HasValue)
        {
            var fromUtc = StartOfLocalDayUtc(lastPurchaseFrom.Value);
            query = query.Where(customer => customer.LastPurchaseAtUtc >= fromUtc);
        }
        if (lastPurchaseTo.HasValue)
        {
            var toExclusiveUtc = StartOfLocalDayUtc(lastPurchaseTo.Value.AddDays(1));
            query = query.Where(customer => customer.LastPurchaseAtUtc < toExclusiveUtc);
        }
        if (updatedByUserId.HasValue) query = query.Where(customer => customer.UpdatedByUserId == updatedByUserId.Value);

        return query;
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.CustomersManage)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpGet("contacts")]
    public async Task<ActionResult<IReadOnlyList<CustomerContact>>> GetContacts(
        [FromQuery] string? search = null, [FromQuery] string? purchaseStatus = null,
        [FromQuery] string? contactStatus = null, [FromQuery] decimal? minRevenue = null,
        [FromQuery] decimal? maxRevenue = null, [FromQuery] DateOnly? lastPurchaseFrom = null,
        [FromQuery] DateOnly? lastPurchaseTo = null, [FromQuery] Guid? updatedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        var customers = FilterCustomers(search, purchaseStatus, contactStatus, minRevenue, maxRevenue,
            lastPurchaseFrom, lastPurchaseTo, updatedByUserId);
        return Ok(await customers.OrderByDescending(c => c.UpdatedAtUtc).ThenBy(c => c.Id)
            .Select(c => new CustomerContact(c.FullName, c.Phone, c.Email)).ToListAsync(cancellationToken));
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet("{id:guid}/trade-ins")]
    public async Task<ActionResult<IReadOnlyList<CustomerTradeIn>>> GetTradeIns(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == id, cancellationToken)) return NotFound();
        return Ok(await ActiveTrades.Where(t => t.CustomerId == id)
            .OrderByDescending(t => t.ReceivedAtUtc).ThenByDescending(t => t.Id)
            .Select(t => new CustomerTradeIn(t.Number, t.ReceivedAtUtc, t.Status, t.TotalAmount,
                t.Lines.OrderBy(l => l.CreatedAtUtc).Select(l =>
                    new CustomerTradeInLine(l.ProductName, l.Quantity, l.UnitName, l.LineTotal)).ToList()))
            .ToListAsync(cancellationToken));
    }

    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpPost]
    public async Task<ActionResult<CustomerDetailsItem>> Create(
        SaveCustomerRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
            return BadRequest(new { message = "Tên khách hàng là bắt buộc." });
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var normalizedPhone = NormalizePhone(request.Phone);
        if (normalizedPhone is not null && await db.Customers.AnyAsync(x => x.Phone == normalizedPhone, cancellationToken))
            return Conflict(new { message = "Số điện thoại này đã thuộc một khách hàng khác." });
        var customer = new Customer
        {
            CompanyId = companyId,
            Code = await NextCustomerCode(companyId, cancellationToken),
            FullName = request.FullName.Trim(),
            Phone = normalizedPhone,
            Email = Clean(request.Email),
            Address = Clean(request.Address),
            CitizenId = Clean(request.CitizenId),
            TaxCode = Clean(request.TaxCode),
            Birthday = request.Birthday,
            Notes = Clean(request.Notes)
        };

        db.Customers.Add(customer);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToDetails(customer));
    }

    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (customer is null) return NotFound();

        var invoiceCount = await db.SalesInvoices.CountAsync(x => x.CustomerId == id, cancellationToken);
        var tradeInCount = await db.TradeInReceipts.CountAsync(x => x.CustomerId == id, cancellationToken);
        if (invoiceCount > 0 || tradeInCount > 0)
        {
            return Conflict(new
            {
                message = $"Không thể xóa khách hàng vì đang liên kết với {invoiceCount} hóa đơn và {tradeInCount} phiếu thu hàng. Bạn vẫn có thể chỉnh sửa hồ sơ khách hàng."
            });
        }

        customer.IsDeleted = true;
        customer.DeletedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<CustomerLookupResult> BuildHistory(Customer customer, CancellationToken cancellationToken, int offset = 0, SalesInvoiceType? type = null)
    {
        var source = type.HasValue ? ActiveInvoices.Where(x => x.Type == type.Value) : db.SalesInvoices;
        var invoices = await source.AsNoTracking()
            .Where(x => x.CustomerId == customer.Id)
            .OrderByDescending(x => x.InvoiceDateUtc)
            .ThenByDescending(x => x.Id)
            .Skip(offset)
            .Take(30)
            .Select(x => new CustomerInvoiceHistoryItem(
                x.Id,
                x.Number,
                x.Type,
                x.InvoiceDateUtc,
                x.Status,
                (x.RepairStatus == RepairStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted)
                    .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m) : x.TotalAmount),
                x.PaidAmount,
                (x.RepairStatus == RepairStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted)
                    .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m) : x.TotalAmount) - x.PaidAmount))
            .ToListAsync(cancellationToken);

        return new CustomerLookupResult(
            customer.Id,
            customer.Code,
            customer.FullName,
            customer.Phone,
            customer.Email,
            customer.Address,
            customer.CitizenId,
            customer.Notes,
            customer.TotalSpent,
            customer.LastPurchaseAtUtc,
            invoices);
    }

    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<CustomerDetailsItem>> Update(
        Guid id,
        SaveCustomerRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
            return BadRequest(new { message = "Tên khách hàng là bắt buộc." });
        var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (customer is null) return NotFound();
        var normalizedPhone = NormalizePhone(request.Phone);
        if (normalizedPhone is not null && await db.Customers.AnyAsync(x => x.Id != id && x.Phone == normalizedPhone, cancellationToken))
            return Conflict(new { message = "Số điện thoại này đã thuộc một khách hàng khác." });

        customer.FullName = request.FullName.Trim();
        customer.Phone = normalizedPhone;
        customer.Email = Clean(request.Email);
        customer.Address = Clean(request.Address);
        customer.CitizenId = Clean(request.CitizenId);
        customer.TaxCode = Clean(request.TaxCode);
        customer.Birthday = request.Birthday;
        customer.Notes = Clean(request.Notes);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToDetails(customer));
    }

    private static CustomerDetailsItem ToDetails(Customer customer) => new(
        customer.Id,
        customer.Code,
        customer.FullName,
        customer.Phone,
        customer.Email,
        customer.Address,
        customer.CitizenId,
        customer.TaxCode,
        customer.Birthday,
        customer.Notes,
        customer.TotalSpent,
        customer.LastPurchaseAtUtc);

    private static string? NormalizePhone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = new string(value.Where(char.IsDigit).ToArray());
        return normalized.Length == 0 ? null : normalized;
    }

    private static DateTimeOffset StartOfLocalDayUtc(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();

    private async Task<string> NextCustomerCode(Guid companyId, CancellationToken cancellationToken)
    {
        var codes = await db.Customers.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Code.StartsWith("KH"))
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);
        var nextNumber = codes
            .Select(code => int.TryParse(code.AsSpan(2), out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;
        return $"KH{nextNumber:000000}";
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record SaveCustomerRequest(
    string FullName,
    string? Phone,
    string? Email,
    string? Address,
    string? CitizenId,
    string? TaxCode,
    DateOnly? Birthday,
    string? Notes);

public sealed record CustomerContact(string FullName, string? Phone, string? Email);
public sealed record CustomerTradeIn(string Number, DateTimeOffset ReceivedAtUtc, TradeInReceiptStatus Status,
    decimal TotalAmount, IReadOnlyList<CustomerTradeInLine> Lines);
public sealed record CustomerTradeInLine(string ProductName, decimal Quantity, string UnitName, decimal LineTotal);

public sealed record CustomerListItem(
    Guid Id,
    string Code,
    string FullName,
    string? Phone,
    string? Email,
    string? Address,
    string? CitizenId,
    decimal TotalSpent,
    DateTimeOffset? LastPurchaseAtUtc,
    int InvoiceCount,
    int SaleCount,
    int RepairCount,
    int? TradeInCount,
    DateTimeOffset UpdatedAtUtc,
    string? UpdatedByName);

public sealed record CustomerDetailsItem(
    Guid Id,
    string Code,
    string FullName,
    string? Phone,
    string? Email,
    string? Address,
    string? CitizenId,
    string? TaxCode,
    DateOnly? Birthday,
    string? Notes,
    decimal TotalSpent,
    DateTimeOffset? LastPurchaseAtUtc);

public sealed record CustomerLookupResult(
    Guid Id,
    string Code,
    string FullName,
    string? Phone,
    string? Email,
    string? Address,
    string? CitizenId,
    string? Notes,
    decimal TotalSpent,
    DateTimeOffset? LastPurchaseAtUtc,
    IReadOnlyList<CustomerInvoiceHistoryItem> Invoices);

public sealed record CustomerRepairService(string Name, string? Notes);

public sealed record CustomerRepairVisit(
    Guid RepairId, string DeviceModel, string? SerialNumber, string InvoiceNumber, DateTimeOffset InvoiceDateUtc,
    Guid InvoiceId, DateTimeOffset ReceivedAtUtc,
    RepairStatus Status, bool Stopped, string CustomerRequest, string? TechnicianAssessment,
    string? InvoiceNotes, IReadOnlyList<CustomerRepairService> Services);

public sealed record CustomerInvoiceHistoryItem(
    Guid Id,
    string Number,
    SalesInvoiceType Type,
    DateTimeOffset InvoiceDateUtc,
    InvoiceStatus Status,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal OutstandingAmount);

public sealed record CustomerFilterOptions(IReadOnlyList<CustomerFilterEmployee> Updaters, string? GoogleContactsClientId);

public sealed record CustomerFilterEmployee(Guid Id, string Name);

