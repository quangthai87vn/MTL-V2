using Microsoft.AspNetCore.DataProtection;
using MTL.Application.Financial;
using MTL.Domain.Finance;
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
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class TradeInsController(AppDbContext db, ICurrentUser currentUser,
    IFinancialDocumentPaymentGateway gateway, IFinancialPeriodGuard periods, IFinancialLockManager locks,
    IDataProtectionProvider protection, StaffBot.BotOutbox? bot = null) : ControllerBase
{
    private Guid Company => currentUser.CompanyId ?? throw new UnauthorizedAccessException();
    private bool Can(string permission) => User.HasClaim("permission", permission);
    private bool IdentityAccess => Can(Permissions.TradeInsManage) && Can(Permissions.CustomersManage);
    private static string? Mask(string? value) => string.IsNullOrEmpty(value) ? null : "••••" + value[^Math.Min(4, value.Length)..];

    internal Guid[]? ExportIds { get; set; }

    private IQueryable<TradeInReceipt> Filter(string? search, DateOnly? from, DateOnly? to)
    {
        var query = db.TradeInReceipts.AsNoTracking();
        if (ExportIds is { Length: > 0 } exportIds) query = query.Where(x => exportIds.Contains(x.Id));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var phone = NormalizePhone(term);
            query = query.Where(x =>
                EF.Functions.ILike(x.Number, $"%{term}%") ||
                EF.Functions.ILike(x.SellerName ?? x.Customer.FullName, $"%{term}%") ||
                (x.SellerPhone ?? x.Customer.Phone ?? "").Contains(phone ?? term) ||
                x.Lines.Any(line => EF.Functions.ILike(line.ProductName, $"%{term}%")));
        }

        if (from.HasValue) query = query.Where(x => x.ReceivedAtUtc >= LocalDateStartUtc(from.Value));
        if (to.HasValue) query = query.Where(x => x.ReceivedAtUtc < LocalDateStartUtc(to.Value.AddDays(1)));

        return query;
    }

    [Authorize(Policy = Permissions.TradeInsRead)]
    [HttpGet("counts")]
    public async Task<IActionResult> Counts(string? search, DateOnly? from, DateOnly? to, CancellationToken ct)
        => Ok(await Filter(search, from, to).GroupBy(x => x.Status)
            .Select(g => new { status = g.Key, count = g.Count(), value = g.Sum(x => x.TotalAmount) }).ToListAsync(ct));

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
        pageSize = Math.Clamp(pageSize, 1, ExportIds == null ? 100 : 500);
        var query = Filter(search, from, to);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var total = await query.CountAsync(cancellationToken);
        var rawItems = await query
            .OrderByDescending(x => x.UpdatedAtUtc).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id, x.Number, x.CustomerId, FullName = x.SellerName ?? x.Customer.FullName,
                Phone = x.SellerPhone ?? x.Customer.Phone, CitizenId = x.SellerCitizenIdTail,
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
            x.Id, x.Number, x.CustomerId, x.FullName, x.Phone, Mask(x.CitizenId), x.ReceivedAtUtc, x.Status,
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


    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct)
    {
        var post = gateway.IsFinancialCoreWriter && Can(Permissions.PaymentsPost);
        var accounts = await db.PaymentAccounts.AsNoTracking().Where(a => post && a.IsActive && a.Currency == "VND" &&
                (a.AccountType == FinancialAccountType.Cash || a.AccountType == FinancialAccountType.Bank))
            .OrderBy(a => a.DisplayOrder).Select(a => new { a.Id, a.Name, type = a.AccountType.ToString() }).ToListAsync(ct);
        return Ok(new { post, accounts, core = gateway.IsFinancialCoreWriter, identity = IdentityAccess,
            backdate = Can(Permissions.PaymentsBackdate) });
    }

    public sealed record Lookup(string Phone);

    private IQueryable<Customer> Matches(string phone) => CustomerProfiles.Matches(db,phone);

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPost("customers/search")]
    [ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> SearchSellers(CustomersController.CustomerSearch input, CancellationToken ct)
    {
        var term = input.Search?.Trim() ?? "";
        if (term.Length > 200 || term.Count(char.IsLetter) < 2 && term.Count(char.IsDigit) < 3)
            return BadRequest();
        var items = await CustomerDirectory.Search(db.Customers.AsNoTracking(), term, includeContacts: false)
            .OrderBy(x => x.Rank).ThenBy(x => x.Customer.Code).ThenBy(x => x.Customer.Id)
            .Take(8).Select(x => new { x.Customer.Id, x.Customer.Code, x.Customer.FullName, x.Customer.Phone })
            .ToListAsync(ct);
        return Ok(new { items });
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPost("customers/matches")]
    public async Task<IActionResult> Find(Lookup input, CancellationToken ct)
    {
        if (NormalizePhone(input.Phone) is not { Length: >= 9 } phone) return BadRequest();
        return Ok(await Matches(phone).AsNoTracking().OrderBy(c => c.Code)
            .Select(c => new { c.Id, c.Code, c.FullName, phone }).ToListAsync(ct));
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPost("customers/{id:guid}")]
    [ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> Profile(Guid id, Lookup input, CancellationToken ct)
    {
        var phone = NormalizePhone(input.Phone);
        if (phone is not { Length: >= 9 }) return BadRequest();
        var c = await Matches(phone).AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (c is null) return NotFound();
        if (IdentityAccess) await AuditAccess("Customer", id, ct);
        return Ok(new TradeInCustomerItem(c.Id, c.Code, c.FullName, phone, c.Address, IdentityAccess ? c.CitizenId : null));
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
        => await Save(null, request, cancellationToken);

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpPut("{id:guid}")]
    [RequestSizeLimit(8_000_000)]
    public async Task<ActionResult<TradeInDetails>> Update(Guid id, SaveTradeInRequest request, CancellationToken cancellationToken)
        => await Save(id, request, cancellationToken);

    private async Task<TradeInReceipt?> Locked(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"TradeInReceipts\" WHERE \"CompanyId\"={Company} AND \"Id\"={id} FOR UPDATE", ct);
        return await db.TradeInReceipts.Include(r => r.Customer).Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == id, ct);
    }

    private async Task<ActionResult<TradeInDetails>> Save(Guid? id, SaveTradeInRequest input, CancellationToken ct)
    {
        var key = Request.Headers["Idempotency-Key"].ToString().Trim();
        if (key.Length is 0 or > 160) return BadRequest(new { message = "Thiếu mã yêu cầu lưu." });
        if (input.UpdateCustomer || input.CustomerUpdate?.Fields?.Length > 0)
        {
            if (!IdentityAccess) return StatusCode(403, new { code="PROFILE_FORBIDDEN",message="Cần quyền quản lý Thu hàng và Khách hàng." });
            if (input.Intent is "Cancel" or "NotesOnly" || input.BalanceOnly)
                return BadRequest(new { code="PROFILE_INTENT", message="Thao tác này không thể sửa hồ sơ." });
        }
        var pay = input.Intent == "ConfirmPaid";
        var drafts = input.Payments ?? [];
        if ((!pay && (input.Intent is not ("SaveOnly" or "NotesOnly" or "Desktop" or "Cancel") || drafts.Count != 0))
            || input.Notes?.Length > 2000) return BadRequest(new { message = "Yêu cầu lưu không hợp lệ." });
        if (pay && (!gateway.IsFinancialCoreWriter || !Can(Permissions.PaymentsPost))) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var claim = await gateway.BeginDocumentRequestAsync("trade-in:save", key, new { id, currentUser.UserId, input }, ct);
            if (claim.IsReplay) return await GetById(claim.ResourceId!.Value, ct);
            var gate = $"trade-in:{Company:N}";
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({gate}, 0))", ct);
            if (pay)
            {
                if (drafts.Count is < 1 or > 2 || drafts.Select(p => p.Method).Distinct().Count() != drafts.Count ||
                    drafts.Any(p => p.Amount <= 0 || decimal.Round(p.Amount, 2) != p.Amount ||
                        p.FinancialAccountId is null || p.PaidAtUtc != drafts[0].PaidAtUtc || p.PaidAtUtc > DateTimeOffset.UtcNow ||
                        p.Reference?.Length > 100 || p.Notes?.Length > 500))
                    return BadRequest(new { message = "Kiểm tra số tiền, nguồn và thời điểm thực chi." });
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(drafts[0].PaidAtUtc, BusinessTimeZone()).Date);
                var accounts = drafts.Select(p => p.FinancialAccountId!.Value).ToArray();
                await periods.EnsureOpenAndLockAsync(Company, day, accounts, ct);
                await locks.AcquireAsync(new(Company, day, accounts, [], [], []), ct);
            }

            await CustomerProfiles.Lock(db,Company,ct);
            var receipt = id.HasValue ? await Locked(id.Value, ct) :
                new TradeInReceipt { CompanyId = Company, Number = await NextNumber(ct) };
            if (receipt is null) return NotFound();
            if (id.HasValue && input.Revision != (receipt.Revision ?? Guid.Empty))
                return Conflict(new { message = "Phiếu đã thay đổi. Vui lòng mở lại." });
            var newlyCompleted = !id.HasValue || receipt.Status == TradeInReceiptStatus.InProgress;
            var position = id.HasValue ? await gateway.GetTradeInAsync(receipt.Id, ct) : null;
            var locked = position?.HasHistory == true || receipt.Status != TradeInReceiptStatus.InProgress;
            if (pay && (receipt.Status != TradeInReceiptStatus.InProgress ||
                (position?.Outstanding ?? 0) != input.ExpectedOutstanding))
                return Conflict(new { message = "Trạng thái hoặc số dư đã thay đổi. Mở lại phiếu để đối chiếu." });
            if (input.Intent == "Cancel")
            {
                if (!id.HasValue || locked) return Conflict(new { message = "Không thể hủy phiếu đã khóa." });
                receipt.Status = TradeInReceiptStatus.Cancelled;
            }
            else if (input.Intent == "NotesOnly" || (locked && pay && input.BalanceOnly))
            {
                if (!id.HasValue) return BadRequest();
                receipt.Notes = Clean(input.Notes);
            }
            else
            {
                if (locked || input.BalanceOnly) return Conflict(new { message = "Phiếu đã khóa. Chỉ được sửa ghi chú." });
                var previous = receipt.Lines.ToArray();
                var error = await Populate(receipt, input, Company, ct);
                if (error != null) return BadRequest(new { message = error });
                if (id.HasValue)
                {
                    db.TradeInReceiptLines.RemoveRange(previous);
                    db.TradeInReceiptLines.AddRange(receipt.Lines.Except(previous));
                }
                else db.TradeInReceipts.Add(receipt);
            }
            receipt.Revision = Guid.NewGuid();
            if (pay) receipt.Status = TradeInReceiptStatus.Completed;
            await db.SaveChangesAsync(ct);
            if (pay)
            {
                await gateway.PostTradeInAsync(new(receipt.Id, receipt.CustomerId, receipt.Number, drafts, key,
                    HttpContext.TraceIdentifier), ct);
                if ((await gateway.GetTradeInAsync(receipt.Id, ct)).Outstanding != 0)
                    return Conflict(new { message = "Số tiền chưa khớp. Không ghi chi." });
            }
            if (bot != null && newlyCompleted && receipt.Status == TradeInReceiptStatus.Completed)
                await bot.Trade(receipt, ct);
            await gateway.CompleteDocumentRequestAsync(claim.Id, receipt.Id, ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            var result = await GetById(receipt.Id, ct);
            return id.HasValue ? result : CreatedAtAction(nameof(GetById), new { id = receipt.Id }, ((OkObjectResult)result.Result!).Value);
        }
        catch (ProfileError ex) { return ex.Result(input.CustomerUpdate == null); }
        catch (FinancialServiceException ex)
        {
            var message = ex.Code switch
            {
                FinancialErrorCodes.PeriodClosed => "Kỳ của ngày thực chi đã khóa. Không ghi chi.",
                FinancialErrorCodes.PermissionDenied => "Không có quyền ghi chi hoặc lùi ngày.",
                FinancialErrorCodes.IdempotencyFingerprintConflict => "Mã lưu đã dùng cho nội dung khác. Mở lại phiếu.",
                FinancialErrorCodes.ConcurrencyConflict => "Số dư đã thay đổi. Kiểm tra lại phiếu và số cần chi.",
                FinancialErrorCodes.CrossCompanyReference => "Không tìm thấy nguồn chi trong công ty.",
                _ => "Không thể ghi sổ. Kiểm tra nguồn chi, thời điểm và số dư."
            };
            return Conflict(new { message, code = ex.Code });
        }
        catch (DbUpdateException)
        {
            return Conflict(new { message = "Dữ liệu thay đổi hoặc trùng. Kiểm tra và thử lại." });
        }
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var receipt = await Locked(id, cancellationToken);
        if (receipt is null) return NotFound();
        if (receipt.Status == TradeInReceiptStatus.Completed || (await gateway.GetTradeInAsync(id, cancellationToken)).HasHistory)
            return Conflict(new { message = "Không thể xóa phiếu hoàn tất hoặc đã ghi sổ." });
        db.TradeInReceiptLines.RemoveRange(receipt.Lines);
        db.TradeInReceipts.Remove(receipt);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return NoContent();
    }


    private async Task<string?> Populate(TradeInReceipt receipt, SaveTradeInRequest request, Guid companyId, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Status)) return "Trạng thái phiếu thu không hợp lệ.";
        if (string.IsNullOrWhiteSpace(request.Customer.FullName)) return "Tên khách hàng là bắt buộc.";
        var phone = NormalizePhone(request.Customer.Phone);
        if (phone is null || phone.Length < 9) return "Số điện thoại khách hàng không hợp lệ.";
        if (request.Lines.Count is 0 or > 500) return "Phiếu thu cần từ 1 đến 500 dòng hàng.";

        if (request.Intent != "Desktop" && request.Status != TradeInReceiptStatus.InProgress)
            return "Trạng thái không hợp lệ.";
        var person = request.Customer;
        if (person.FullName.Length > 200 || person.Address?.Length > 500 || phone.Length > 20) return "Thông tin người bán quá dài.";
        var change = request.CustomerUpdate;
        var same = receipt.CustomerId != Guid.Empty && receipt.CustomerId == person.Id;
        var customer = same ? receipt.Customer : person.Id.HasValue
            ? await db.Customers.SingleOrDefaultAsync(c => c.Id == person.Id,cancellationToken) : null;
        if (person.Id.HasValue && customer == null)
            throw new ProfileError("SELLER_INVALID","Không tìm thấy người bán. Hãy tra cứu lại.",409);
        var oldPhone = same && receipt.SellerName != null && NormalizePhone(receipt.SellerPhone) == phone;
        var different = customer != null && NormalizePhone(customer.Phone) != phone;
        var verifiedEdit = same && IdentityAccess && customer != null && change?.ExpectedVersion == CustomerProfiles.Version(customer);
        if (different && !verifiedEdit && (!oldPhone || (request.UpdateCustomer && change == null)) &&
            change?.Fields?.Contains("phone") != true)
            throw new ProfileError("SELLER_PHONE","Số điện thoại không khớp. Chọn cập nhật số hoặc đổi người bán.",409);
        if ((customer == null || different && !oldPhone) && await Matches(phone).AnyAsync(x=>x.Id != person.Id,cancellationToken))
            throw new ProfileError("PHONE_DUPLICATE","Số này đã có hồ sơ. Hãy chọn đúng người bán.",409);
        if (!same && receipt.CustomerId != Guid.Empty &&
            ((receipt.CitizenIdFrontImageDataUrl != null && request.FrontAction == "Keep") ||
             (receipt.CitizenIdBackImageDataUrl != null && request.BackAction == "Keep")))
            return "Cần bỏ ảnh người bán cũ.";
        var previousId = same && receipt.SellerName != null ? Reveal(receipt.SellerCitizenId) : customer?.CitizenId;
        var number = Clean(person.CitizenId);
        var stored = same && receipt.SellerName != null ? previousId : null;
        if (change?.CitizenIdSource == "storedReceipt" && change.Fields?.Contains("citizenId") == true)
        {
            if (stored == null || number != null && number != stored)
                throw new ProfileError("SELLER_INVALID","Không có CCCD đã xác minh trên phiếu của người bán này.",409);
            number = stored;
        }
        if (number != null && (number.Length != 12 || !number.All(char.IsAsciiDigit)))
            throw new ProfileError("IDENTITY_INVALID","Cần nhập đúng 12 chữ số căn cước.");
        if (number != null && ((customer?.CitizenId?.Length == 12 && customer.CitizenId != number && number != stored)
            || (previousId?.Length == 12 && previousId != number)))
            throw new ProfileError("IDENTITY_CONFLICT","Số căn cước khác hồ sơ. Kiểm tra lại người bán.",409);
        if (number != null && number != stored && await db.Customers.AsNoTracking()
                .AnyAsync(c => c.CitizenId == number && c.Id != (person.Id ?? Guid.Empty), cancellationToken))
            throw new ProfileError("IDENTITY_DUPLICATE","Căn cước đã gắn với hồ sơ khác. Đối chiếu lại.",409);
        if (customer == null)
        {
            customer = new Customer { CompanyId = companyId, Code = await NextCustomerCode(cancellationToken),
                FullName = person.FullName.Trim(), Phone = phone };
            db.Customers.Add(customer);
        }
        if (change != null || request.UpdateCustomer)
        {
            change ??= new CustomerUpdate(["fullName", .. Clean(person.Address) != null ? new[] {"address"} : Array.Empty<string>(),
                .. number != null ? new[] {"citizenId"} : Array.Empty<string>()],CustomerProfiles.Version(customer),"typed",true);
            if (change.Fields?.Length>0 && stored is {Length:12} && customer.CitizenId is {Length:12} && stored!=customer.CitizenId)
                throw new ProfileError("IDENTITY_CONFLICT","Căn cước trên phiếu và hồ sơ khác nhau. Cần xác minh lại.",409);
            await UpdateSeller(customer,person.FullName,phone,person.Address,number,change,receipt.Id,false,cancellationToken);
        }
        number ??= previousId;
        receipt.SellerName = person.FullName.Trim();
        receipt.SellerPhone = phone;
        receipt.SellerAddress = Clean(person.Address);
        receipt.SellerCitizenId = Protect(number);
        receipt.SellerCitizenIdTail = number?[^Math.Min(4, number.Length)..];
        try
        {
            receipt.CitizenIdFrontImageDataUrl = ApplyImage(request.FrontAction, receipt.CitizenIdFrontImageDataUrl, request.CitizenIdFrontImageDataUrl);
            receipt.CitizenIdBackImageDataUrl = ApplyImage(request.BackAction, receipt.CitizenIdBackImageDataUrl, request.CitizenIdBackImageDataUrl);
        }
        catch (InvalidDataException ex) { return ex.Message; }
        receipt.CustomerId = customer.Id;
        receipt.Customer = customer;
        receipt.ReceivedAtUtc = request.ReceivedAtUtc.ToUniversalTime();
        receipt.Status = request.Status;
        receipt.Notes = Clean(request.Notes);

        decimal total = 0;
        foreach (var input in request.Lines)
        {
            var productName = Clean(input.ProductName);
            if (productName is null) return "Tên sản phẩm thu là bắt buộc.";
            if (input.Quantity <= 0) return $"Số lượng của {productName} phải lớn hơn 0.";
            if (input.UnitPrice < 0) return $"Giá thu của {productName} không hợp lệ.";
            if (input.Quantity > 1000000 || input.UnitPrice > 1000000000000 ||
                decimal.Round(input.Quantity, 3) != input.Quantity || decimal.Round(input.UnitPrice, 2) != input.UnitPrice ||
                productName.Length > 500 || input.Notes?.Length > 1000 || input.Category?.Length > 50 || input.UnitName?.Length > 30)
                return "Kiểm tra độ dài, số lượng và giá thu.";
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
        if (total > 90000000000000m) return "Giá trị phiếu vượt độ chính xác hỗ trợ.";
        receipt.TotalAmount = total;
        return null;
    }
    private async Task<TradeInDetails> ToDetails(TradeInReceipt receipt, CancellationToken cancellationToken)
    {
        var creatorName = receipt.CreatedByUserId.HasValue
            ? await db.Users.AsNoTracking().Where(x => x.Id == receipt.CreatedByUserId.Value).Select(x => x.FullName).FirstOrDefaultAsync(cancellationToken)
            : null;
        var person = receipt.Customer;
        var seller = new TradeInCustomerItem(person.Id, person.Code, receipt.SellerName ?? person.FullName,
            receipt.SellerPhone ?? person.Phone, receipt.SellerName == null ? person.Address : receipt.SellerAddress,
            Mask(receipt.SellerName == null ? person.CitizenId : receipt.SellerCitizenIdTail));
        var position = await gateway.GetTradeInAsync(receipt.Id, cancellationToken);
        return new TradeInDetails(
            receipt.Id, receipt.Number, seller, receipt.ReceivedAtUtc, receipt.Status,
            receipt.TotalAmount, receipt.Notes, null, null,
            creatorName ?? "Nhân viên", receipt.UpdatedAtUtc,
            receipt.Lines.OrderBy(x => x.CreatedAtUtc).Select(x => new TradeInLineItem(
                x.Id, x.Category, x.ProductName, x.Quantity, x.UnitName, x.UnitPrice, x.LineTotal, x.Notes)).ToList(),
            receipt.Revision ?? Guid.Empty, receipt.CitizenIdFrontImageDataUrl != null, receipt.CitizenIdBackImageDataUrl != null,
            position with { Payments = position.Payments.Select(p => p with { Reference = null, Notes = null }).ToList() });

    }

    private async Task<string> NextNumber(CancellationToken cancellationToken)
    {
        var prefix = $"TH{TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BusinessTimeZone()):yyyyMMdd}-";
        var values = await db.TradeInReceipts.IgnoreQueryFilters().Where(x => x.CompanyId == Company && x.Number.StartsWith(prefix)).Select(x => x.Number).ToListAsync(cancellationToken);
        var next = values.Select(x => int.TryParse(x[prefix.Length..], out var value) ? value : 0).DefaultIfEmpty().Max() + 1;
        return $"{prefix}{next:000}";
    }

    private async Task<string> NextCustomerCode(CancellationToken cancellationToken)
    {
        var codes = await db.Customers.IgnoreQueryFilters().Where(x => x.CompanyId == Company && x.Code.StartsWith("KH")).Select(x => x.Code).ToListAsync(cancellationToken);
        var next = codes.Select(x => int.TryParse(x[2..], out var value) ? value : 0).DefaultIfEmpty().Max() + 1;
        return $"KH{next:000000}";
    }

    private static DateTimeOffset LocalDateStartUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, BusinessTimeZone().GetUtcOffset(local)).ToUniversalTime();
    }
    private static TimeZoneInfo BusinessTimeZone() => TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static string? NormalizePhone(string? value) => CustomerProfiles.Phone(value);
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record TradeInSummary(decimal CompletedValue, decimal TodayValue, int InProgressCount, int CompletedCount);
public sealed record TradeInListItem(Guid Id, string Number, Guid CustomerId, string CustomerName, string? CustomerPhone,
    string? CitizenId, DateTimeOffset ReceivedAtUtc, TradeInReceiptStatus Status, decimal TotalAmount, int LineCount,
    decimal TotalQuantity, IReadOnlyList<string> ProductNames, string CreatedByName, DateTimeOffset UpdatedAtUtc, string? Notes);
public sealed record TradeInCustomerItem(Guid Id, string Code, string FullName, string? Phone, string? Address, string? CitizenId);
public sealed record TradeInDetails(Guid Id, string Number, TradeInCustomerItem Customer, DateTimeOffset ReceivedAtUtc,
    TradeInReceiptStatus Status, decimal TotalAmount, string? Notes, string? CitizenIdFrontImageDataUrl,
    string? CitizenIdBackImageDataUrl, string CreatedByName, DateTimeOffset UpdatedAtUtc, IReadOnlyList<TradeInLineItem> Lines,
    Guid Revision, bool HasFront, bool HasBack, TradeInPosition Position);
public sealed record TradeInLineItem(Guid Id, string Category, string ProductName, decimal Quantity, string UnitName,
    decimal UnitPrice, decimal LineTotal, string? Notes);
public sealed record SaveTradeInCustomerRequest(Guid? Id, string FullName, string? Phone, string? Address, string? CitizenId);
public sealed record SaveTradeInLineRequest(string? Category, string? ProductName, decimal Quantity, string? UnitName,
    decimal UnitPrice, string? Notes);
public sealed record SaveTradeInRequest(SaveTradeInCustomerRequest Customer, DateTimeOffset ReceivedAtUtc,
    TradeInReceiptStatus Status, string? Notes, string? CitizenIdFrontImageDataUrl, string? CitizenIdBackImageDataUrl,
    IReadOnlyList<SaveTradeInLineRequest> Lines, string Intent = "SaveOnly", Guid? Revision = null,
    string FrontAction = "Keep", string BackAction = "Keep", bool UpdateCustomer = false,
    decimal? ExpectedOutstanding = null, IReadOnlyList<FinancialDocumentPaymentDraft>? Payments = null, bool BalanceOnly = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CustomerUpdate? CustomerUpdate = null);
