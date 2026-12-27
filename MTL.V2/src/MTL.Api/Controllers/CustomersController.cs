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
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CustomersController(AppDbContext db, ICurrentUser currentUser) : ControllerBase
{
    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CustomerDetailsItem>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        return customer is null ? NotFound() : Ok(await ToDetails(customer, cancellationToken));
    }

    public sealed record PhoneLookup(string Phone, Guid? CustomerId);
    public sealed record CustomerSearch(string? Search);

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpPost("lookup")]
    [ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
    public Task<ActionResult<CustomerLookupResult>> Lookup(PhoneLookup data, CancellationToken ct)
        => LookupByPhone(data.Phone,data.CustomerId,ct);

    [Authorize(Policy = Permissions.CustomersRead)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpPost("search")]
    public Task<ActionResult<PagedResult<CustomerListItem>>> Search(CustomerSearch data, CancellationToken ct,
        [FromQuery] int page=1,[FromQuery] int pageSize=25,[FromQuery] string? sort=null,
        [FromQuery] string? purchaseStatus=null,[FromQuery] string? contactStatus=null,
        [FromQuery] decimal? minRevenue=null,[FromQuery] decimal? maxRevenue=null,
        [FromQuery] DateOnly? lastPurchaseFrom=null,[FromQuery] DateOnly? lastPurchaseTo=null,
        [FromQuery] Guid? updatedByUserId=null)
        => GetAll(data.Search,page,pageSize,sort,purchaseStatus,contactStatus,minRevenue,maxRevenue,
            lastPurchaseFrom,lastPurchaseTo,updatedByUserId,ct);

    [Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpPost("contacts")]
    public Task<ActionResult<IReadOnlyList<CustomerContact>>> Contacts(CustomerSearch data, CancellationToken ct,
        [FromQuery] string? purchaseStatus=null,[FromQuery] string? contactStatus=null,
        [FromQuery] decimal? minRevenue=null,[FromQuery] decimal? maxRevenue=null,
        [FromQuery] DateOnly? lastPurchaseFrom=null,[FromQuery] DateOnly? lastPurchaseTo=null,
        [FromQuery] Guid? updatedByUserId=null)
        => GetContacts(data.Search,purchaseStatus,contactStatus,minRevenue,maxRevenue,lastPurchaseFrom,lastPurchaseTo,updatedByUserId,ct);

    [Authorize(Policy = Permissions.CustomersRead)]
    [HttpGet("lookup")]
    public async Task<ActionResult<CustomerLookupResult>> LookupByPhone(
        [FromQuery] string phone,
        [FromQuery] Guid? customerId,
        CancellationToken cancellationToken)
    {
        var normalizedPhone = NormalizePhone(phone) ?? "";
        if (normalizedPhone.Length < 8)
            return BadRequest(new { message = "Số điện thoại chưa hợp lệ." });

        Customer? customer;
        if (customerId.HasValue)
        {
            customer = await CustomerProfiles.Matches(db, normalizedPhone).AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == customerId.Value, cancellationToken);
        }
        else
        {
            var matches = await CustomerProfiles.Matches(db, normalizedPhone).AsNoTracking()
                .OrderByDescending(x => x.UpdatedAtUtc)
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
        var trades = ActiveTrades;
        var total = await query.CountAsync(cancellationToken);
        var orderedQuery = sort?.Trim().ToLowerInvariant() switch
        {
            "revenue-desc" => query.OrderByDescending(x => x.SaleTotal + x.RepairTotal).ThenByDescending(x => x.Customer.CreatedAtUtc),
            "last-purchase-desc" => query.OrderByDescending(x => x.LastPurchaseAtUtc.HasValue).ThenByDescending(x => x.LastPurchaseAtUtc),
            "updated-desc" => query.OrderByDescending(x => x.Customer.UpdatedAtUtc).ThenByDescending(x => x.Customer.CreatedAtUtc),
            "name-asc" => query.OrderBy(x => x.Customer.FullName).ThenByDescending(x => x.Customer.CreatedAtUtc),
            _ => query.OrderBy(x => x.Rank).ThenByDescending(x => x.Customer.CreatedAtUtc)
        };
        var items = await orderedQuery.ThenByDescending(x => x.Customer.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CustomerListItem(
                x.Customer.Id,
                x.Customer.Code,
                x.Customer.FullName,
                x.Customer.Phone,
                x.Customer.Email,
                x.Customer.Address,
                null,
                x.SaleTotal + x.RepairTotal,
                x.LastPurchaseAtUtc,
                db.SalesInvoices.Count(invoice => invoice.CustomerId == x.Customer.Id),
                x.SaleCount,
                x.RepairCount,
                canReadTradeIns ? trades.Count(t => t.CustomerId == x.Customer.Id) : null,
                x.Customer.UpdatedAtUtc,
                db.Users
                    .Where(user => user.Id == x.Customer.UpdatedByUserId)
                    .Select(user => user.FullName)
                    .FirstOrDefault())
            {
                Sales = new CustomerValues(x.SaleTotal, x.OpenSaleCount, x.OpenSaleTotal),
                Repairs = new CustomerValues(x.RepairTotal, x.OpenRepairCount, x.OpenRepairTotal),
                TradeIns = canReadTradeIns ? new CustomerValues(
                    trades.Where(t => t.CustomerId == x.Customer.Id && t.Status == TradeInReceiptStatus.Completed)
                        .Sum(t => t.TotalAmount),
                    trades.Count(t => t.CustomerId == x.Customer.Id && t.Status == TradeInReceiptStatus.InProgress),
                    trades.Where(t => t.CustomerId == x.Customer.Id && t.Status == TradeInReceiptStatus.InProgress)
                        .Sum(t => t.TotalAmount)) : null
            })
            .ToListAsync(cancellationToken);
        return Ok(new PagedResult<CustomerListItem>(items, total, page, pageSize));
    }

    private bool CanReadTradeIns => User?.HasClaim("permission", Permissions.TradeInsRead) == true;

    // One value per document, never per device, service or payment. Match the sales
    // workflow for pre-status sales, final delivery and net fees on stopped repairs.
    private IQueryable<InvoiceValue> InvoiceValues => db.SalesInvoices.AsNoTracking().Select(i => new InvoiceValue
    {
        Invoice = i,
        Active = i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Refunded &&
            i.SalesOrderStatus != SalesOrderStatus.Draft && i.SalesOrderStatus != SalesOrderStatus.Cancelled &&
            i.SalesOrderStatus != SalesOrderStatus.Returned && i.RepairStatus != RepairStatus.Cancelled,
        Delivered = i.Type == SalesInvoiceType.Sale
            ? i.SalesOrderStatus == null || i.SalesOrderStatus == SalesOrderStatus.Delivered
            : i.RepairStatus == RepairStatus.Delivered || i.RepairStatus == RepairStatus.Returned,
        Amount = i.RepairStatus == RepairStatus.Cancelled ? 0m :
            i.RepairStatus == RepairStatus.Stopped || i.RepairStatus == RepairStatus.Returned
                ? Math.Max(0m, i.TotalAmount - (db.CreditNotes
                    .Where(c => c.SalesInvoiceId == i.Id && c.Status == FinancialAdjustmentStatus.Posted)
                    .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m))
                : i.TotalAmount
    });

    private sealed class InvoiceValue
    {
        public required SalesInvoice Invoice { get; init; }
        public bool Active { get; init; }
        public bool Delivered { get; init; }
        public decimal Amount { get; init; }
    }

    private sealed class CustomerSummary
    {
        public required Customer Customer { get; init; }
        public int Rank { get; init; }
        public DateTimeOffset? LastPurchaseAtUtc { get; init; }
        public int SaleCount { get; init; }
        public decimal SaleTotal { get; init; }
        public int OpenSaleCount { get; init; }
        public decimal OpenSaleTotal { get; init; }
        public int RepairCount { get; init; }
        public decimal RepairTotal { get; init; }
        public int OpenRepairCount { get; init; }
        public decimal OpenRepairTotal { get; init; }
    }

    // Group before pagination. The list, history, sorting, filters and contacts
    // all use this same read projection, including customers with no invoices.
    private IQueryable<CustomerSummary> Summarize(IQueryable<Customer> customers, string? search = null)
    {
        var totals = InvoiceValues.Where(x => x.Active && x.Invoice.CustomerId.HasValue)
            .GroupBy(x => x.Invoice.CustomerId)
            .Select(g => new
            {
                Id = g.Key,
                Last = g.Max(x => x.Delivered ? x.Invoice.DeliveredAtUtc ?? x.Invoice.InvoiceDateUtc : (DateTimeOffset?)null),
                Sales = g.Count(x => x.Invoice.Type == SalesInvoiceType.Sale),
                Sold = g.Sum(x => x.Invoice.Type == SalesInvoiceType.Sale && x.Delivered ? x.Amount : 0m),
                OpenSales = g.Count(x => x.Invoice.Type == SalesInvoiceType.Sale && !x.Delivered),
                OpenSaleValue = g.Sum(x => x.Invoice.Type == SalesInvoiceType.Sale && !x.Delivered ? x.Amount : 0m),
                Repairs = g.Count(x => x.Invoice.Type == SalesInvoiceType.Repair),
                Repaired = g.Sum(x => x.Invoice.Type == SalesInvoiceType.Repair && x.Delivered ? x.Amount : 0m),
                OpenRepairs = g.Count(x => x.Invoice.Type == SalesInvoiceType.Repair && !x.Delivered),
                OpenRepairValue = g.Sum(x => x.Invoice.Type == SalesInvoiceType.Repair && !x.Delivered ? x.Amount : 0m)
            });
        return from match in CustomerDirectory.Search(customers, search, includeContacts: true)
               let customer = match.Customer
               join t in totals on (Guid?)customer.Id equals t.Id into values
               from t in values.DefaultIfEmpty()
               select new CustomerSummary
               {
                   Customer = customer,
                   Rank = match.Rank,
                   LastPurchaseAtUtc = t!.Last,
                   SaleCount = (int?)t!.Sales ?? 0,
                   SaleTotal = (decimal?)t!.Sold ?? 0m,
                   OpenSaleCount = (int?)t!.OpenSales ?? 0,
                   OpenSaleTotal = (decimal?)t!.OpenSaleValue ?? 0m,
                   RepairCount = (int?)t!.Repairs ?? 0,
                   RepairTotal = (decimal?)t!.Repaired ?? 0m,
                   OpenRepairCount = (int?)t!.OpenRepairs ?? 0,
                   OpenRepairTotal = (decimal?)t!.OpenRepairValue ?? 0m
               };
    }

    private Task<CustomerSummary> Summary(Guid customerId, CancellationToken ct) =>
        Summarize(db.Customers.AsNoTracking().Where(x => x.Id == customerId)).SingleAsync(ct);

    private IQueryable<TradeInReceipt> ActiveTrades => db.TradeInReceipts.AsNoTracking()
        .Where(t => t.Status != TradeInReceiptStatus.Cancelled);

    private IQueryable<CustomerSummary> FilterCustomers(string? search, string? purchaseStatus, string? contactStatus,
        decimal? minRevenue, decimal? maxRevenue, DateOnly? lastPurchaseFrom, DateOnly? lastPurchaseTo, Guid? updatedByUserId)
    {
        var query = db.Customers.AsNoTracking();
        var invoices = InvoiceValues.Where(x => x.Active).Select(x => x.Invoice);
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
        if (updatedByUserId.HasValue) query = query.Where(customer => customer.UpdatedByUserId == updatedByUserId.Value);
        var results = Summarize(query, search);
        if (minRevenue is >= 0) results = results.Where(x => x.SaleTotal + x.RepairTotal >= minRevenue.Value);
        if (maxRevenue is >= 0) results = results.Where(x => x.SaleTotal + x.RepairTotal <= maxRevenue.Value);
        if (lastPurchaseFrom.HasValue)
        {
            var fromUtc = StartOfLocalDayUtc(lastPurchaseFrom.Value);
            results = results.Where(x => x.LastPurchaseAtUtc >= fromUtc);
        }
        if (lastPurchaseTo.HasValue)
        {
            var toExclusiveUtc = StartOfLocalDayUtc(lastPurchaseTo.Value.AddDays(1));
            results = results.Where(x => x.LastPurchaseAtUtc < toExclusiveUtc);
        }

        return results;
    }

    [Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.CustomersManage)]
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
        return Ok(await customers.Select(x => x.Customer).OrderByDescending(c => c.UpdatedAtUtc).ThenBy(c => c.Id)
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
        return await SaveProfile(null, request, companyId, cancellationToken);
    }

    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpGet("{id:guid}/profile")]
    public async Task<IActionResult> Profile(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id,ct);
        if (customer == null) return NotFound();
        CustomerProfiles.Audit(db, customer, currentUser.UserId, "readProfile", null, ["citizenId"]);
        await db.SaveChangesAsync(ct);
        return Ok(CustomerProfiles.View(customer));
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
        var totals = await Summary(customer.Id, cancellationToken);
        var source = InvoiceValues.Where(x => x.Invoice.CustomerId == customer.Id);
        if (type.HasValue) source = source.Where(x => x.Active && x.Invoice.Type == type.Value);
        var invoices = await source.OrderByDescending(x => x.Invoice.InvoiceDateUtc)
            .ThenByDescending(x => x.Invoice.Id)
            .Skip(offset)
            .Take(30)
            .Select(x => new CustomerInvoiceHistoryItem(
                x.Invoice.Id,
                x.Invoice.Number,
                x.Invoice.Type,
                x.Invoice.InvoiceDateUtc,
                x.Invoice.Status,
                x.Amount,
                x.Invoice.PaidAmount,
                x.Amount - x.Invoice.PaidAmount)
            {
                Included = x.Active && x.Delivered,
                Open = x.Active && !x.Delivered
            })
            .ToListAsync(cancellationToken);

        return new CustomerLookupResult(
            customer.Id,
            customer.Code,
            customer.FullName,
            customer.Phone,
            customer.Email,
            customer.Address,
            null,
            customer.Notes,
            totals.SaleTotal + totals.RepairTotal,
            totals.LastPurchaseAtUtc,
            invoices)
        {
            UpdatedAtUtc = customer.UpdatedAtUtc,
            TaxCode = customer.TaxCode,
            Sales = new CustomerValues(totals.SaleTotal, totals.OpenSaleCount, totals.OpenSaleTotal),
            Repairs = new CustomerValues(totals.RepairTotal, totals.OpenRepairCount, totals.OpenRepairTotal)
        };
    }

    [Authorize(Policy = Permissions.CustomersManage)]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<CustomerDetailsItem>> Update(
        Guid id,
        SaveCustomerRequest request,
        CancellationToken cancellationToken)
    {
        return await SaveProfile(id,request,currentUser.CompanyId ?? throw new UnauthorizedAccessException(),cancellationToken);
    }

    private async Task<ActionResult<CustomerDetailsItem>> SaveProfile(Guid? id, SaveCustomerRequest request, Guid company, CancellationToken ct)
    {
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        await CustomerProfiles.Lock(db, company, ct);
        var c = id.HasValue ? await db.Customers.SingleOrDefaultAsync(x => x.Id == id,ct) :
            new Customer { CompanyId = company, Code = await NextCustomerCode(company,ct) };
        if (c == null) return NotFound();
        if (!id.HasValue) db.Customers.Add(c);
        if (id.HasValue && (request.Fields != null || request.ExpectedVersion != null) &&
            CustomerProfiles.Version(c) != request.ExpectedVersion)
            return Conflict(new { code="PROFILE_STALE", message="Hồ sơ đã đổi. Đối chiếu lại trước khi lưu." });
        // Original clients cannot express explicit clears. Preserve omitted or blank optional values.
        var fields = request.Fields ?? new Dictionary<string,object?> {
            ["fullName"]=request.FullName, ["phone"]=request.Phone, ["address"]=request.Address,
            ["email"]=request.Email, ["citizenId"]=request.CitizenId, ["taxCode"]=request.TaxCode,
            ["birthday"]=request.Birthday, ["notes"]=request.Notes
        }.Where(x => x.Key=="fullName" || !string.IsNullOrWhiteSpace(x.Value?.ToString())).Select(x=>x.Key).ToArray();
        if (request.Fields != null)
        {
            foreach (var field in fields)
            {
                var empty = field switch {
                    "phone"=>string.IsNullOrWhiteSpace(request.Phone), "email"=>string.IsNullOrWhiteSpace(request.Email),
                    "address"=>string.IsNullOrWhiteSpace(request.Address), "birthday"=>request.Birthday==null,
                    "taxCode"=>string.IsNullOrWhiteSpace(request.TaxCode), "notes"=>string.IsNullOrWhiteSpace(request.Notes),
                    _=>false
                };
                if (empty && request.ClearFields?.Contains(field)!=true)
                    return BadRequest(new {code="PROFILE_MISSING_VALUE",message="Chưa xác nhận xóa trường thông tin."});
            }
        }
        if (!id.HasValue && !fields.Contains("fullName")) return BadRequest(new { code="PROFILE_NAME",message="Cần tên khách hàng." });
        try
        {
            var source = request.Source is "sale" or "repair" or "quote" ? request.Source : "directory";
            await CustomerProfiles.Apply(db,c,request,fields,currentUser.UserId,source,request.DocumentId,ct);
            await db.SaveChangesAsync(ct);
            var details = await ToDetails(c,ct);
            if (tx != null) await tx.CommitAsync(ct);
            return Ok(details);
        }
        catch (ProfileError e) { return e.Result(); }
        catch (DbUpdateException) { return Conflict(new { code="PROFILE_CONFLICT",message="Hồ sơ đã thay đổi. Kiểm tra lại." }); }
    }

    private async Task<CustomerDetailsItem> ToDetails(Customer customer, CancellationToken cancellationToken)
    {
        var totals = await Summary(customer.Id, cancellationToken);
        return new CustomerDetailsItem(
            customer.Id, customer.Code, customer.FullName, customer.Phone, customer.Email, customer.Address,
            null, customer.TaxCode, customer.Birthday, customer.Notes,
            totals.SaleTotal + totals.RepairTotal, totals.LastPurchaseAtUtc) { UpdatedAtUtc = customer.UpdatedAtUtc };
    }

    private static string? NormalizePhone(string? value) => CustomerProfiles.Phone(value);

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
    string? Notes, string[]? Fields = null, string? ExpectedVersion = null, string? Source = null, Guid? DocumentId = null, string[]? ClearFields = null);

public sealed record CustomerContact(string FullName, string? Phone, string? Email);
public sealed record CustomerTradeIn(string Number, DateTimeOffset ReceivedAtUtc, TradeInReceiptStatus Status,
    decimal TotalAmount, IReadOnlyList<CustomerTradeInLine> Lines);
public sealed record CustomerTradeInLine(string ProductName, decimal Quantity, string UnitName, decimal LineTotal);

public sealed record CustomerValues(decimal Completed, int OpenCount, decimal OpenAmount);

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
    string? UpdatedByName)
{
    public CustomerValues? Sales { get; init; }
    public CustomerValues? Repairs { get; init; }
    public CustomerValues? TradeIns { get; init; }
}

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
    DateTimeOffset? LastPurchaseAtUtc)
{
    public DateTimeOffset? UpdatedAtUtc { get; init; }
}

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
    IReadOnlyList<CustomerInvoiceHistoryItem> Invoices)
{
    public DateTimeOffset? UpdatedAtUtc { get; init; }
    public string? TaxCode { get; init; }
    public CustomerValues? Sales { get; init; }
    public CustomerValues? Repairs { get; init; }
}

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
    decimal OutstandingAmount)
{
    public bool Included { get; init; }
    public bool Open { get; init; }
}

public sealed record CustomerFilterOptions(IReadOnlyList<CustomerFilterEmployee> Updaters, string? GoogleContactsClientId);

public sealed record CustomerFilterEmployee(Guid Id, string Name);

