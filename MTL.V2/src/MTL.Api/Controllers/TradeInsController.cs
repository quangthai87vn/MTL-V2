using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Crm;
using MTL.Domain.Identity;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/trade-ins")]
public sealed class TradeInsController(AppDbContext db, ICurrentUser currentUser) : ControllerBase
{
    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet]
    public async Task<ActionResult<PagedResult<TradeInListItem>>> GetAll(
        [FromQuery] string? search,
        [FromQuery] TradeInReceiptStatus? status,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.TradeInReceipts.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var phone = NormalizePhone(term);
            query = query.Where(x =>
                EF.Functions.ILike(x.Number, $"%{term}%") ||
                EF.Functions.ILike(x.Customer.FullName, $"%{term}%") ||
                (x.Customer.Phone != null && (x.Customer.Phone.Contains(term) || (phone != null && x.Customer.Phone.Contains(phone)))) ||
                (x.Customer.CitizenId != null && x.Customer.CitizenId.Contains(term)) ||
                x.Lines.Any(line => EF.Functions.ILike(line.ProductName, $"%{term}%")));
        }

        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (from.HasValue) query = query.Where(x => x.ReceivedAtUtc >= LocalDateStartUtc(from.Value));
        if (to.HasValue) query = query.Where(x => x.ReceivedAtUtc < LocalDateStartUtc(to.Value.AddDays(1)));

        var total = await query.CountAsync(cancellationToken);
        var rawItems = await query
            .OrderByDescending(x => x.UpdatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id, x.Number, x.CustomerId, x.Customer.FullName, x.Customer.Phone, x.Customer.CitizenId,
                x.ReceivedAtUtc, x.Status, x.TotalAmount, x.Notes, x.CreatedByUserId, x.UpdatedAtUtc,
                LineCount = x.Lines.Count,
                TotalQuantity = x.Lines.Sum(line => line.Quantity),
                ProductNames = x.Lines.OrderBy(line => line.CreatedAtUtc).Select(line => line.ProductName).Take(3).ToList()
            })
            .ToListAsync(cancellationToken);

        var creatorIds = rawItems.Where(x => x.CreatedByUserId.HasValue).Select(x => x.CreatedByUserId!.Value).Distinct().ToList();
        var creators = await db.Users.AsNoTracking().Where(x => creatorIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.FullName, cancellationToken);
        var items = rawItems.Select(x => new TradeInListItem(
            x.Id, x.Number, x.CustomerId, x.FullName, x.Phone, x.CitizenId, x.ReceivedAtUtc, x.Status,
            x.TotalAmount, x.LineCount, x.TotalQuantity, x.ProductNames,
            x.CreatedByUserId.HasValue && creators.TryGetValue(x.CreatedByUserId.Value, out var name) ? name : "Nhân viên",
            x.UpdatedAtUtc, x.Notes)).ToList();

        return Ok(new PagedResult<TradeInListItem>(items, total, page, pageSize));
    }

    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet("summary")]
    public async Task<ActionResult<TradeInSummary>> GetSummary(CancellationToken cancellationToken)
    {
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BusinessTimeZone()).Date;
        var from = new DateTimeOffset(today, BusinessTimeZone().GetUtcOffset(today)).ToUniversalTime();
        var to = from.AddDays(1);
        var completedValue = await db.TradeInReceipts
            .Where(x => x.Status == TradeInReceiptStatus.Completed)
            .SumAsync(x => (decimal?)x.TotalAmount, cancellationToken) ?? 0;
        var todayValue = await db.TradeInReceipts
            .Where(x => x.Status == TradeInReceiptStatus.Completed && x.ReceivedAtUtc >= from && x.ReceivedAtUtc < to)
            .SumAsync(x => (decimal?)x.TotalAmount, cancellationToken) ?? 0;
        var inProgress = await db.TradeInReceipts.CountAsync(x => x.Status == TradeInReceiptStatus.InProgress, cancellationToken);
        var completedCount = await db.TradeInReceipts.CountAsync(x => x.Status == TradeInReceiptStatus.Completed, cancellationToken);
        return Ok(new TradeInSummary(completedValue, todayValue, inProgress, completedCount));
    }

    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet("customers/lookup")]
    public async Task<ActionResult<TradeInCustomerItem>> LookupCustomer([FromQuery] string phone, CancellationToken cancellationToken)
    {
        var normalized = NormalizePhone(phone);
        if (normalized is null) return BadRequest(new { message = "Vui lòng nhập số điện thoại khách hàng." });
        var customer = await db.Customers.AsNoTracking()
            .Where(x => x.Phone != null)
            .OrderByDescending(x => x.UpdatedAtUtc)
            .FirstOrDefaultAsync(x => x.Phone!.Replace(" ", "").Replace(".", "").Replace("-", "") == normalized, cancellationToken);
        return customer is null ? NotFound(new { message = "Chưa có khách hàng với số điện thoại này." }) : Ok(ToCustomer(customer));
    }

    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TradeInDetails>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var receipt = await db.TradeInReceipts.AsNoTracking()
            .Include(x => x.Customer).Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (receipt is null) return NotFound();
        return Ok(await ToDetails(receipt, cancellationToken));
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPost]
    [RequestSizeLimit(8_000_000)]
    public async Task<ActionResult<TradeInDetails>> Create(SaveTradeInRequest request, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var receipt = new TradeInReceipt { CompanyId = companyId, Number = await NextNumber(cancellationToken) };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var error = await Populate(receipt, request, companyId, cancellationToken);
        if (error is not null) return BadRequest(new { message = error });
        db.TradeInReceipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = receipt.Id }, await ToDetails(receipt, cancellationToken));
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPut("{id:guid}")]
    [RequestSizeLimit(8_000_000)]
    public async Task<ActionResult<TradeInDetails>> Update(Guid id, SaveTradeInRequest request, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var receipt = await db.TradeInReceipts.Include(x => x.Customer).Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (receipt is null) return NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Persist the soft-deleted lines before rebuilding the collection. Replacing required
        // children in one tracked graph can leave EF with an orphaned relationship snapshot and
        // fail when the audit layer converts hard deletes into soft deletes.
        db.TradeInReceiptLines.RemoveRange(receipt.Lines);
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        receipt = await db.TradeInReceipts.Include(x => x.Customer)
            .SingleAsync(x => x.Id == id, cancellationToken);

        var error = await Populate(receipt, request, companyId, cancellationToken);
        if (error is not null) return BadRequest(new { message = error });
        // Line IDs are application-generated GUIDs. When they are discovered through an existing
        // receipt navigation EF assumes they already exist, so mark this rebuilt collection as new.
        db.TradeInReceiptLines.AddRange(receipt.Lines);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Ok(await ToDetails(receipt, cancellationToken));
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var receipt = await db.TradeInReceipts.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (receipt is null) return NotFound();
        db.TradeInReceiptLines.RemoveRange(receipt.Lines);
        db.TradeInReceipts.Remove(receipt);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<string?> Populate(TradeInReceipt receipt, SaveTradeInRequest request, Guid companyId, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Status)) return "Trạng thái phiếu thu không hợp lệ.";
        if (string.IsNullOrWhiteSpace(request.Customer.FullName)) return "Tên khách hàng là bắt buộc.";
        var phone = NormalizePhone(request.Customer.Phone);
        if (phone is null || phone.Length < 9) return "Số điện thoại khách hàng không hợp lệ.";
        if (request.Lines.Count == 0) return "Phiếu thu cần ít nhất một sản phẩm.";
        var imageError = ValidateIdentityImage(request.CitizenIdFrontImageDataUrl) ?? ValidateIdentityImage(request.CitizenIdBackImageDataUrl);
        if (imageError is not null) return imageError;

        Customer? customer = null;
        if (request.Customer.Id.HasValue)
            customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == request.Customer.Id.Value, cancellationToken);
        customer ??= await db.Customers.OrderByDescending(x => x.UpdatedAtUtc)
            .FirstOrDefaultAsync(x => x.Phone != null && x.Phone.Replace(" ", "").Replace(".", "").Replace("-", "") == phone, cancellationToken);
        if (customer is null)
        {
            customer = new Customer { CompanyId = companyId, Code = await NextCustomerCode(cancellationToken), Phone = phone };
            db.Customers.Add(customer);
        }
        customer.FullName = request.Customer.FullName.Trim();
        customer.Phone = phone;
        customer.Address = Clean(request.Customer.Address) ?? customer.Address;
        customer.CitizenId = Clean(request.Customer.CitizenId) ?? customer.CitizenId;

        receipt.CustomerId = customer.Id;
        receipt.Customer = customer;
        receipt.ReceivedAtUtc = request.ReceivedAtUtc.ToUniversalTime();
        receipt.Status = request.Status;
        receipt.Notes = Clean(request.Notes);
        receipt.CitizenIdFrontImageDataUrl = Clean(request.CitizenIdFrontImageDataUrl);
        receipt.CitizenIdBackImageDataUrl = Clean(request.CitizenIdBackImageDataUrl);

        decimal total = 0;
        foreach (var input in request.Lines)
        {
            var productName = Clean(input.ProductName);
            if (productName is null) return "Tên sản phẩm thu là bắt buộc.";
            if (input.Quantity <= 0) return $"Số lượng của {productName} phải lớn hơn 0.";
            if (input.UnitPrice < 0) return $"Giá thu của {productName} không hợp lệ.";
            var lineTotal = decimal.Round(input.Quantity * input.UnitPrice, 2);
            receipt.Lines.Add(new TradeInReceiptLine
            {
                CompanyId = companyId,
                Category = Clean(input.Category) ?? "Khác",
                ProductName = productName,
                Quantity = input.Quantity,
                UnitName = Clean(input.UnitName) ?? "Cái",
                UnitPrice = input.UnitPrice,
                LineTotal = lineTotal,
                Notes = Clean(input.Notes)
            });
            total += lineTotal;
        }
        receipt.TotalAmount = total;
        return null;
    }

    private async Task<TradeInDetails> ToDetails(TradeInReceipt receipt, CancellationToken cancellationToken)
    {
        var creatorName = receipt.CreatedByUserId.HasValue
            ? await db.Users.AsNoTracking().Where(x => x.Id == receipt.CreatedByUserId.Value).Select(x => x.FullName).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new TradeInDetails(
            receipt.Id, receipt.Number, ToCustomer(receipt.Customer), receipt.ReceivedAtUtc, receipt.Status,
            receipt.TotalAmount, receipt.Notes, receipt.CitizenIdFrontImageDataUrl, receipt.CitizenIdBackImageDataUrl,
            creatorName ?? "Nhân viên", receipt.UpdatedAtUtc,
            receipt.Lines.OrderBy(x => x.CreatedAtUtc).Select(x => new TradeInLineItem(
                x.Id, x.Category, x.ProductName, x.Quantity, x.UnitName, x.UnitPrice, x.LineTotal, x.Notes)).ToList());
    }

    private async Task<string> NextNumber(CancellationToken cancellationToken)
    {
        var prefix = $"TH{TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BusinessTimeZone()):yyyyMMdd}-";
        var values = await db.TradeInReceipts.AsNoTracking().Where(x => x.Number.StartsWith(prefix)).Select(x => x.Number).ToListAsync(cancellationToken);
        var next = values.Select(x => int.TryParse(x[prefix.Length..], out var value) ? value : 0).DefaultIfEmpty().Max() + 1;
        return $"{prefix}{next:000}";
    }

    private async Task<string> NextCustomerCode(CancellationToken cancellationToken)
    {
        var codes = await db.Customers.AsNoTracking().Where(x => x.Code.StartsWith("KH")).Select(x => x.Code).ToListAsync(cancellationToken);
        var next = codes.Select(x => int.TryParse(x[2..], out var value) ? value : 0).DefaultIfEmpty().Max() + 1;
        return $"KH{next:000000}";
    }

    private static string? ValidateIdentityImage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || !value.Contains(";base64,"))
            return "Ảnh CCCD không đúng định dạng.";
        if (value.Length > 3_200_000) return "Mỗi ảnh CCCD phải nhỏ hơn 2,4 MB.";
        return null;
    }

    private static DateTimeOffset LocalDateStartUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, BusinessTimeZone().GetUtcOffset(local)).ToUniversalTime();
    }
    private static TimeZoneInfo BusinessTimeZone() => TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static TradeInCustomerItem ToCustomer(Customer x) => new(x.Id, x.Code, x.FullName, x.Phone, x.Address, x.CitizenId);
    private static string? NormalizePhone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84") && digits.Length >= 11) digits = "0" + digits[2..];
        return digits.Length == 0 ? null : digits;
    }
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record TradeInSummary(decimal CompletedValue, decimal TodayValue, int InProgressCount, int CompletedCount);
public sealed record TradeInListItem(Guid Id, string Number, Guid CustomerId, string CustomerName, string? CustomerPhone,
    string? CitizenId, DateTimeOffset ReceivedAtUtc, TradeInReceiptStatus Status, decimal TotalAmount, int LineCount,
    decimal TotalQuantity, IReadOnlyList<string> ProductNames, string CreatedByName, DateTimeOffset UpdatedAtUtc, string? Notes);
public sealed record TradeInCustomerItem(Guid Id, string Code, string FullName, string? Phone, string? Address, string? CitizenId);
public sealed record TradeInDetails(Guid Id, string Number, TradeInCustomerItem Customer, DateTimeOffset ReceivedAtUtc,
    TradeInReceiptStatus Status, decimal TotalAmount, string? Notes, string? CitizenIdFrontImageDataUrl,
    string? CitizenIdBackImageDataUrl, string CreatedByName, DateTimeOffset UpdatedAtUtc, IReadOnlyList<TradeInLineItem> Lines);
public sealed record TradeInLineItem(Guid Id, string Category, string ProductName, decimal Quantity, string UnitName,
    decimal UnitPrice, decimal LineTotal, string? Notes);
public sealed record SaveTradeInCustomerRequest(Guid? Id, string FullName, string? Phone, string? Address, string? CitizenId);
public sealed record SaveTradeInLineRequest(string? Category, string? ProductName, decimal Quantity, string? UnitName,
    decimal UnitPrice, string? Notes);
public sealed record SaveTradeInRequest(SaveTradeInCustomerRequest Customer, DateTimeOffset ReceivedAtUtc,
    TradeInReceiptStatus Status, string? Notes, string? CitizenIdFrontImageDataUrl, string? CitizenIdBackImageDataUrl,
    IReadOnlyList<SaveTradeInLineRequest> Lines);
