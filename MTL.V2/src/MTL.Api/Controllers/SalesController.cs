using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/sales")]
public sealed partial class SalesController(
    AppDbContext db,
    ICurrentUser currentUser,
    ILegacyFinancialWriteGuard legacyFinancialWriteGuard,
    IFinancialDocumentPaymentGateway financialPayments,
    IRevenueRecognitionService? revenueRecognition = null,
    IPaymentAdjustmentService? paymentAdjustment = null, StaffBot.BotOutbox? bot = null) : ControllerBase
{
    private IQueryable<SalesInvoice> FilterQuick(IQueryable<SalesInvoice> q, string? key)
    {
        var end = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(end, GetBusinessTimeZone());
        var start = new DateTimeOffset(local.Date, local.Offset).ToUniversalTime();
        var repair = q.Where(x => x.Type == SalesInvoiceType.Repair);
        var balances = CoreBalances();
        var receipts = ReportsController.SalesReceiptMovements(db);
        return key switch
        {
            "sale" => q.Where(x => x.Type == SalesInvoiceType.Sale),
            "missing-phone" => q.Where(x => x.CustomerPhone == null || x.CustomerPhone.Trim() == ""),
            "repair" => repair,
            "received" => repair.Where(x => x.Repairs.Any(m => m.Status == RepairStatus.Received) || (!x.Repairs.Any() && x.RepairStatus == RepairStatus.Received)),
            "late" => repair.Where(x => x.ExpectedReturnAtUtc < start &&
                x.Repairs.Any(m => m.Status == RepairStatus.Received || m.Status == RepairStatus.Diagnosing ||
                 m.Status == RepairStatus.Quoted || m.Status == RepairStatus.AwaitingCustomerApproval ||
                 m.Status == RepairStatus.Repairing || m.Status == RepairStatus.InProgress ||
                 m.Status == RepairStatus.AwaitingParts)),
            "working" => repair.Where(x => x.Repairs.Any(m => m.Status == RepairStatus.Diagnosing || m.Status == RepairStatus.Quoted ||
                m.Status == RepairStatus.AwaitingCustomerApproval || m.Status == RepairStatus.Repairing ||
                m.Status == RepairStatus.InProgress || m.Status == RepairStatus.AwaitingParts || m.Status == RepairStatus.RepairCompleted)),
            "pickup" => repair.Where(x => x.Repairs.Any(m => m.Status == RepairStatus.Stopped ||
                m.Status == RepairStatus.AwaitingPickup || m.Status == RepairStatus.ReadyForReturn)),
            "busy" => repair.Where(x => x.Repairs.Any(m => m.Status != RepairStatus.Delivered && m.Status != RepairStatus.Returned && m.Status != RepairStatus.Cancelled)),
            "completed" => ReportsController.Completed(q),
            "done" => ReportsController.Completed(q).Where(x => (x.DeliveredAtUtc ?? x.InvoiceDateUtc) >= start &&
                (x.DeliveredAtUtc ?? x.InvoiceDateUtc) < end),
            "debt" => financialPayments.IsFinancialCoreWriter
                ? q.Where(x => balances.Any(p => p.Id == x.Id && p.Settled < p.TotalAmount))
                : q.Where(x => x.SalesOrderStatus != SalesOrderStatus.Cancelled && x.SalesOrderStatus != SalesOrderStatus.Returned &&
                    x.RepairStatus != RepairStatus.Cancelled && x.PaidAmount < x.TotalAmount),
            "paid" => financialPayments.IsFinancialCoreWriter
                ? q.Where(x => receipts
                    .Any(a => a.SalesInvoiceId == x.Id &&
                        (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) >= start &&
                        (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) < end))
                : q.Where(x => db.SalesPayments.Any(p => !p.IsScheduled && p.SalesInvoiceId == x.Id && p.PaidAtUtc >= start && p.PaidAtUtc < end)),
            "closed" => q.Where(x => x.RepairStatus == RepairStatus.Cancelled || x.SalesOrderStatus == SalesOrderStatus.Cancelled ||
                x.SalesOrderStatus == SalesOrderStatus.Returned),
            _ => q
        };
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("quick-counts")]
    public async Task<IActionResult> QuickCounts(CancellationToken ct)
    {
        var ids = ArchivedInvoiceIds();
        var all = db.SalesInvoices.AsNoTracking();
        var active = all.Where(x => !ids.Contains(x.Id.ToString()));
        var counts = new Dictionary<string, int>();
        foreach (var key in new[] { "all", "sale", "repair", "received", "working", "pickup", "late", "closed",
            "completed", "done", "paid", "debt", "busy", "missing-phone" })
            counts[key] = await FilterQuick(active, key).CountAsync(ct);
        counts["archived"] = await all.CountAsync(x => ids.Contains(x.Id.ToString()), ct);
        var machines = FilterQuick(active, "repair").SelectMany(x => x.Repairs);
        counts["workingMachines"] = await machines.CountAsync(m => m.Status == RepairStatus.Diagnosing ||
            m.Status == RepairStatus.Quoted || m.Status == RepairStatus.AwaitingCustomerApproval ||
            m.Status == RepairStatus.Repairing || m.Status == RepairStatus.InProgress || m.Status == RepairStatus.AwaitingParts ||
            m.Status == RepairStatus.RepairCompleted, ct);
        counts["waitingMachines"] = await machines.CountAsync(m => m.Status == RepairStatus.Stopped ||
            m.Status == RepairStatus.AwaitingPickup || m.Status == RepairStatus.ReadyForReturn, ct);
        counts["receivedMachines"] = await machines.CountAsync(m => m.Status == RepairStatus.Received, ct);
        return Ok(counts);
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("{id:guid}/activity")]
    public async Task<IActionResult> Activity(Guid id, CancellationToken ct)
    {
        var invoice = db.SalesInvoices.AsNoTracking().Where(x => x.Id == id && x.CompanyId == currentUser.CompanyId);
        if (!await invoice.AnyAsync(ct)) return NotFound();
        var company = currentUser.CompanyId!.Value;
        var machines = await db.RepairOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && x.SalesInvoiceId == id)
            .ToDictionaryAsync(x => x.Id, x => x.DeviceModel, ct);
        var machineIds = machines.Keys.ToArray();
        var steps = await db.RepairStatusHistories.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && machineIds.Contains(x.RepairOrderId))
            .Select(x => new { x.RepairOrderId, x.ChangedAtUtc, x.FromStatus, x.ToStatus, x.Reason,
                Actor = x.CreatedByUserId ?? x.TechnicianUserId }).ToListAsync(ct);
        var changes = await invoice.SelectMany(x => x.StatusHistory)
            .Select(x => new { x.ChangedAtUtc, x.FromStatus, x.ToStatus, x.Reason, x.CreatedByUserId }).ToListAsync(ct);
        var targets = machines.ToDictionary(x => x.Key.ToString(), x => x.Value);
        targets[id.ToString()] = "Phiếu";
        var services = await db.RepairOrderServiceTypes.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && machineIds.Contains(x.RepairOrderId))
            .Select(x => new { x.Id, x.RepairOrderId, x.ServiceType.Name }).ToListAsync(ct);
        foreach (var link in services) targets[link.Id.ToString()] = machines[link.RepairOrderId] + " · " + link.Name;
        var lines = await db.SalesInvoiceLines.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && x.SalesInvoiceId == id && x.Sku != "DICH-VU-SUA-CHUA")
            .Select(x => new { x.Id, x.ProductName }).ToListAsync(ct);
        foreach (var line in lines) targets[line.Id.ToString()] = line.ProductName;
        var keys = targets.Keys.ToArray();
        var logs = await db.AuditLogs.AsNoTracking()
            .Where(x => x.CompanyId == company && x.EntityId != null && keys.Contains(x.EntityId) &&
                (x.EntityType == nameof(SalesInvoice) || x.EntityType == nameof(RepairOrder) ||
                 x.EntityType == nameof(RepairOrderServiceType) || x.EntityType == nameof(SalesInvoiceLine)))
            .Select(x => new { x.EntityId, x.UserId, x.OccurredAtUtc, x.Action, x.ChangesJson }).ToListAsync(ct);
        var actors = steps.Select(x => x.Actor).Concat(changes.Select(x => x.CreatedByUserId)).Concat(logs.Select(x => x.UserId))
            .OfType<Guid>().Distinct().ToArray();
        var names = await db.Users.AsNoTracking().Where(x => actors.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        string Actor(Guid? key) => key.HasValue ? names.GetValueOrDefault(key.Value) ?? "Tài khoản " + key.Value.ToString("N")[..8] : "Chưa ghi nhận người thao tác";
        var events = logs.Select(x => new { x.OccurredAtUtc, x.Action, actor = Actor(x.UserId),
            subject = targets[x.EntityId!], changesJson = PublicChanges(x.Action, x.ChangesJson) })
            .Where(x => x.changesJson != null);
        return Ok(new {
            changes = changes.Select(x => new { x.ChangedAtUtc, x.FromStatus, x.ToStatus, x.Reason, actor = Actor(x.CreatedByUserId) }),
            steps = steps.Select(x => new { x.ChangedAtUtc, x.FromStatus, x.ToStatus, x.Reason, actor = Actor(x.Actor), model = machines[x.RepairOrderId] }),
            events
        });
    }

    private static string? PublicChanges(string action, string? json)
    {
        if (action is "Appointment" or "Archive" or "PaymentSource" or "RepairProductsAdded" or "RepairQuote" or "PostedAdjustment" or "AdminRevision") return json ?? "{}";
        if (action is not ("Modified" or "Added" or "SoftDeleted") || string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var result = new Dictionary<string, object?>();
            foreach (var field in doc.RootElement.EnumerateObject())
            {
                if (field.Name is not ("DeviceModel" or "SerialNumber" or "Accessories" or "DeviceCondition" or
                    "CustomerRequest" or "TechnicianAssessment" or "Notes" or "PrintNotes" or "Amount" or "WarrantyPeriod" or
                    "TotalAmount" or "PaidAmount" or "DiscountAmount" or "UnitPrice" or "Quantity" or "ProductName" or
                    "CustomerName" or "CustomerPhone" or "ExpectedReturnAtUtc" or "PaymentDueDateUtc" or "InvoiceDateUtc")) continue;
                if (field.Value.ValueKind != JsonValueKind.Object || !field.Value.TryGetProperty("New", out var next) ||
                    !field.Value.TryGetProperty("Old", out var prior)) continue;
                if (action == "Modified" && prior.GetRawText() == next.GetRawText()) continue;
                if (action == "Added" && (next.ValueKind == JsonValueKind.Null || next.ToString() == "")) continue;
                result[field.Name] = new { Old = action == "Added" ? (JsonElement?)null : prior, New = next };
            }
            return result.Count == 0 && action != "SoftDeleted" ? null : JsonSerializer.Serialize(result);
        }
        catch (JsonException) { return null; }
    }

    public sealed record Appointment(DateTimeOffset Due, DateTimeOffset Updated);

    [Authorize(Policy = InvoiceEditPolicy)]
    [HttpPut("{id:guid}/appointment")]
    public async Task<IActionResult> SetAppointment(Guid id, Appointment request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var invoice = await db.SalesInvoices.Include(x => x.Repairs).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (invoice == null) return NotFound();
        if (invoice.Type != SalesInvoiceType.Repair || invoice.RepairStatus is RepairStatus.Cancelled or RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Stopped ||
            invoice.UpdatedAtUtc != request.Updated || await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Phiếu đã thay đổi hoặc đã đóng. Vui lòng tải lại." });
        var due = request.Due.ToUniversalTime();
        if (due < invoice.InvoiceDateUtc) return BadRequest(new { message = "Ngày hẹn phải từ ngày tiếp nhận." });
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
        {
            CompanyId = invoice.CompanyId, UserId = currentUser.UserId, Action = "Appointment",
            EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
            ChangesJson = System.Text.Json.JsonSerializer.Serialize(new { previous = invoice.ExpectedReturnAtUtc, due })
        });
        var appointmentChanged = invoice.ExpectedReturnAtUtc != due || invoice.Repairs.Any(r =>
            r.Status is not (RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled) &&
            r.ExpectedReturnAtUtc != due);
        invoice.ExpectedReturnAtUtc = due;
        foreach (var repair in invoice.Repairs.Where(r => r.Status is not (RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled)))
            repair.ExpectedReturnAtUtc = due;
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        if (bot != null && appointmentChanged)
            await bot.Edited(invoice, invoice.UpdatedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture), StaffBot.EditCategory.Appointment, ct);
        await tx.CommitAsync(ct);
        return Ok(new { due });
    }

    internal Guid[]? ExportIds { get; set; }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet]
    public async Task<ActionResult<PagedResult<SalesInvoiceListItem>>> GetAll(
        [FromQuery] string? search,
        [FromQuery] SalesInvoiceType? type,
        [FromQuery] InvoiceStatus? status,
        [FromQuery] Guid? serviceTypeId,
        [FromQuery] string? repairProgress,
        [FromQuery] string? saleMode,
        [FromQuery] string? paymentMethod,
        [FromQuery] Guid? createdByUserId,
        [FromQuery] Guid? paymentAccountId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default,
        [FromQuery] SalesOrderStatus? salesOrderStatus = null,
        [FromQuery] DocumentPaymentStatus? paymentStatus = null,
        [FromQuery] bool outstandingOnly = false,
        [FromQuery] string? debtStatus = null,
        [FromQuery] string? recordView = null,
        [FromQuery] string? quick = null, [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, [FromQuery] Guid? customerId = null, [FromQuery] string? sort = null, [FromQuery] bool asc = false)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, ExportIds == null ? 100 : 500);
        var useFinancialCore = financialPayments.IsFinancialCoreWriter;
        var query = db.SalesInvoices.AsNoTracking();
        if (ExportIds is { Length: > 0 } exportIds) query = query.Where(x => exportIds.Contains(x.Id));
        if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId);
        if (from.HasValue)
        {
            var start = TimeZoneInfo.ConvertTimeToUtc(from.Value.ToDateTime(TimeOnly.MinValue), GetBusinessTimeZone());
            query = query.Where(x => x.InvoiceDateUtc >= start);
        }
        if (to.HasValue)
        {
            var end = TimeZoneInfo.ConvertTimeToUtc(to.Value.ToDateTime(TimeOnly.MaxValue), GetBusinessTimeZone());
            query = query.Where(x => x.InvoiceDateUtc <= end);
        }
        query = FilterQuick(query, quick);
        var archived = ArchivedInvoiceIds();
        query = recordView switch
        {
            "archived" => query.Where(x => archived.Contains(x.Id.ToString())),
            "cancelled" => query.Where(x => x.RepairStatus == RepairStatus.Cancelled || x.SalesOrderStatus == SalesOrderStatus.Cancelled),
            "returned" => query.Where(x => x.Type == SalesInvoiceType.Sale && x.SalesOrderStatus == SalesOrderStatus.Returned),
            "active" => query.Where(x => !archived.Contains(x.Id.ToString())),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var pattern = $"%{term}%";
            var normalizedTerm = NormalizeSearchKeyword(term);
            var hasBusinessDate = TryParseBusinessDate(term, out var dateStartUtc, out var dateEndUtc);
            var hasMoney = TryParseMoneySearch(term, out var money);
            var matchesSale = normalizedTerm.Contains("ban san pham", StringComparison.Ordinal) || normalizedTerm == "ban hang";
            var matchesRepair = normalizedTerm.Contains("sua chua", StringComparison.Ordinal);
            var matchesInstallment = normalizedTerm.Contains("tra gop", StringComparison.Ordinal);
            var matchesDirect = normalizedTerm.Contains("ban tien mat", StringComparison.Ordinal) || normalizedTerm.Contains("ban truc tiep", StringComparison.Ordinal);
            var matchesMixedPayment = normalizedTerm.Contains("tien mat + chuyen khoan", StringComparison.Ordinal);
            var matchesCashPayment = normalizedTerm.Contains("tien mat", StringComparison.Ordinal);
            var matchesBankPayment = normalizedTerm.Contains("chuyen khoan", StringComparison.Ordinal) || normalizedTerm.Contains("banking", StringComparison.Ordinal);
            var matchesUnallocated = normalizedTerm.Contains("chua phan bo", StringComparison.Ordinal);
            var matchesNoBank = normalizedTerm.Contains("khong co chuyen khoan", StringComparison.Ordinal);
            var matchesProcessed = normalizedTerm.Contains("da xu ly", StringComparison.Ordinal);
            var matchesPending = normalizedTerm.Contains("dang xu ly", StringComparison.Ordinal);
            var matchesCancelled = normalizedTerm.Contains("da huy", StringComparison.Ordinal);
            var matchesLegacyCreator = normalizedTerm.Contains("du lieu cu", StringComparison.Ordinal);
            var matchesMissingPhone = normalizedTerm.Contains("chua co so dien thoai", StringComparison.Ordinal);
            var matchesNoServiceTag = normalizedTerm.Contains("chua gan the", StringComparison.Ordinal);
            query = query.Where(x =>
                EF.Functions.ILike(x.Number, pattern) ||
                EF.Functions.ILike(x.CustomerName, pattern) ||
                (x.CustomerPhone != null && x.CustomerPhone.Contains(term)) ||
                (x.Notes != null && EF.Functions.ILike(x.Notes, pattern)) ||
                (x.InstallmentProvider != null && EF.Functions.ILike(x.InstallmentProvider, pattern)) ||
                x.Lines.Any(line =>
                    EF.Functions.ILike(line.ProductName, pattern) ||
                    EF.Functions.ILike(line.Sku, pattern) ||
                    (line.Notes != null && EF.Functions.ILike(line.Notes, pattern))) ||
                x.Repairs.Any(repair =>
                    EF.Functions.ILike(repair.DeviceModel, pattern) ||
                    (repair.SerialNumber != null && EF.Functions.ILike(repair.SerialNumber, pattern)) ||
                    EF.Functions.ILike(repair.CustomerRequest, pattern) ||
                    (repair.Notes != null && EF.Functions.ILike(repair.Notes, pattern))) ||
                x.ServiceTypes.Any(link =>
                    EF.Functions.ILike(link.ServiceType.Name, pattern) ||
                    EF.Functions.ILike(link.ServiceType.Code, pattern)) ||
                (useFinancialCore
                    ? ValidCoreSalesAllocations(db).Any(allocation =>
                        allocation.SalesInvoiceId == x.Id &&
                        ((allocation.Payment.BankReference != null && EF.Functions.ILike(allocation.Payment.BankReference, pattern)) ||
                         EF.Functions.ILike(allocation.Payment.FinancialAccount.Name, pattern) ||
                         EF.Functions.ILike(allocation.Payment.FinancialAccount.BankName, pattern) ||
                         EF.Functions.ILike(allocation.Payment.FinancialAccount.AccountNumber, pattern) ||
                         EF.Functions.ILike(allocation.Payment.FinancialAccount.AccountHolder, pattern)))
                    : x.Payments.Any(payment =>
                        (payment.Reference != null && EF.Functions.ILike(payment.Reference, pattern)) ||
                        (payment.PaymentAccount != null &&
                            (EF.Functions.ILike(payment.PaymentAccount.Name, pattern) ||
                             EF.Functions.ILike(payment.PaymentAccount.BankName, pattern) ||
                             EF.Functions.ILike(payment.PaymentAccount.AccountNumber, pattern) ||
                             EF.Functions.ILike(payment.PaymentAccount.AccountHolder, pattern))))) ||
                (x.InstallmentPaymentAccount != null &&
                    (EF.Functions.ILike(x.InstallmentPaymentAccount.Name, pattern) ||
                     EF.Functions.ILike(x.InstallmentPaymentAccount.BankName, pattern) ||
                     EF.Functions.ILike(x.InstallmentPaymentAccount.AccountNumber, pattern) ||
                     EF.Functions.ILike(x.InstallmentPaymentAccount.AccountHolder, pattern))) ||
                (x.CreatedByUserId.HasValue && db.Users.Any(user =>
                    user.Id == x.CreatedByUserId.Value && EF.Functions.ILike(user.FullName, pattern))) ||
                (matchesLegacyCreator && !x.CreatedByUserId.HasValue) ||
                (matchesMissingPhone && x.CustomerPhone == null) ||
                (matchesNoServiceTag && !x.ServiceTypes.Any()) ||
                (matchesSale && x.Type == SalesInvoiceType.Sale) ||
                (matchesRepair && x.Type == SalesInvoiceType.Repair) ||
                (matchesInstallment && x.IsInstallment) ||
                (matchesDirect && !x.IsInstallment) ||
                (matchesMixedPayment && (useFinancialCore
                    ? ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Payment.Method == FinancialPaymentMethod.Cash) &&
                      ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Payment.Method == FinancialPaymentMethod.BankTransfer)
                    : x.Payments.Any(payment => payment.Amount > 0 && payment.Method == PaymentMethod.Cash) &&
                      x.Payments.Any(payment => payment.Amount > 0 && payment.Method == PaymentMethod.BankTransfer))) ||
                (!matchesMixedPayment && matchesCashPayment && (useFinancialCore
                    ? ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Payment.Method == FinancialPaymentMethod.Cash)
                    : x.Payments.Any(payment => payment.Amount > 0 && payment.Method == PaymentMethod.Cash))) ||
                (!matchesMixedPayment && !matchesNoBank && matchesBankPayment && (useFinancialCore
                    ? ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Payment.Method == FinancialPaymentMethod.BankTransfer)
                    : x.Payments.Any(payment => payment.Amount > 0 && payment.Method == PaymentMethod.BankTransfer))) ||
                (matchesUnallocated && (useFinancialCore
                    ? !ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id)
                    : !x.Payments.Any(payment => payment.Amount > 0))) ||
                (matchesNoBank && (useFinancialCore
                    ? !ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Payment.Method == FinancialPaymentMethod.BankTransfer)
                    : !x.Payments.Any(payment => payment.Amount > 0 && payment.Method == PaymentMethod.BankTransfer))) ||
                (matchesProcessed && (x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned)) ||
                (matchesPending && x.RepairStatus != RepairStatus.Delivered && x.RepairStatus != RepairStatus.Returned && x.RepairStatus != RepairStatus.Cancelled) ||
                (matchesCancelled && x.RepairStatus == RepairStatus.Cancelled) ||
                (hasMoney && (useFinancialCore
                    ? x.TotalAmount == money ||
                      (ValidCoreSalesAllocations(db).Where(allocation => allocation.SalesInvoiceId == x.Id).Sum(allocation => (decimal?)allocation.Amount) ?? 0m) == money ||
                      x.TotalAmount - (ValidCoreSalesAllocations(db).Where(allocation => allocation.SalesInvoiceId == x.Id).Sum(allocation => (decimal?)allocation.Amount) ?? 0m) == money ||
                      ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == x.Id && allocation.Amount == money)
                    : x.TotalAmount == money || x.PaidAmount == money || x.TotalAmount - x.PaidAmount == money ||
                      x.Payments.Any(payment => payment.Amount == money))) ||
                (hasBusinessDate &&
                    ((x.InvoiceDateUtc >= dateStartUtc && x.InvoiceDateUtc < dateEndUtc) ||
                     (x.ExpectedReturnAtUtc.HasValue && x.ExpectedReturnAtUtc.Value >= dateStartUtc && x.ExpectedReturnAtUtc.Value < dateEndUtc) ||
                     (x.UpdatedAtUtc >= dateStartUtc && x.UpdatedAtUtc < dateEndUtc))));
        }

        if (type.HasValue) query = query.Where(x => x.Type == type.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (salesOrderStatus.HasValue) query = query.Where(x => x.SalesOrderStatus == salesOrderStatus.Value);
        if (serviceTypeId.HasValue) query = query.Where(x => x.ServiceTypes.Any(link => link.ServiceTypeId == serviceTypeId.Value));
        if (createdByUserId.HasValue) query = query.Where(x => x.CreatedByUserId == createdByUserId.Value);
        if (string.Equals(saleMode, "installment", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.IsInstallment);
        else if (string.Equals(saleMode, "direct", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => !x.IsInstallment);

        query = await FilterReceiptSourcesAsync(query, useFinancialCore, paymentMethod, paymentAccountId, cancellationToken);

        if (paymentStatus.HasValue)
        {
            if (paymentStatus == DocumentPaymentStatus.Refunded)
            {
                query = query.Where(invoice =>
                    invoice.Status == InvoiceStatus.Refunded ||
                    invoice.SalesOrderStatus == SalesOrderStatus.Returned);
            }
            else if (useFinancialCore)
            {
                var positions = CoreBalances();
                if (paymentStatus == DocumentPaymentStatus.Paid)
                    query = query.Where(x => positions.Any(p => p.Id == x.Id && p.Settled >= p.TotalAmount));
                else if (paymentStatus == DocumentPaymentStatus.PartiallyPaid)
                    query = query.Where(x => positions.Any(p => p.Id == x.Id && p.Settled > 0 && p.Settled < p.TotalAmount));
                else
                    query = query.Where(x => positions.Any(p => p.Id == x.Id && p.Settled == 0 && p.TotalAmount > 0));
            }
            else if (paymentStatus == DocumentPaymentStatus.Paid)
                query = query.Where(invoice => invoice.PaidAmount >= invoice.TotalAmount);
            else if (paymentStatus == DocumentPaymentStatus.PartiallyPaid)
                query = query.Where(invoice => invoice.PaidAmount > 0m && invoice.PaidAmount < invoice.TotalAmount);
            else
                query = query.Where(invoice => invoice.PaidAmount <= 0m);
        }

        if (outstandingOnly || !string.IsNullOrWhiteSpace(debtStatus))
        {
            query = query.Where(invoice =>
                invoice.SalesOrderStatus != SalesOrderStatus.Cancelled &&
                invoice.SalesOrderStatus != SalesOrderStatus.Returned &&
                invoice.RepairStatus != RepairStatus.Cancelled);
            var balances = CoreBalances();
            query = useFinancialCore
                ? query.Where(x => balances.Any(p => p.Id == x.Id && p.Settled < p.TotalAmount))
                : query.Where(invoice => invoice.PaidAmount < invoice.TotalAmount);
            var nowUtc = DateTimeOffset.UtcNow;
            if (string.Equals(debtStatus, "overdue", StringComparison.OrdinalIgnoreCase))
                query = query.Where(invoice => invoice.PaymentDueDateUtc.HasValue && invoice.PaymentDueDateUtc.Value < nowUtc);
            else if (string.Equals(debtStatus, "upcoming", StringComparison.OrdinalIgnoreCase))
                query = query.Where(invoice => invoice.PaymentDueDateUtc.HasValue && invoice.PaymentDueDateUtc.Value >= nowUtc);
            else if (string.Equals(debtStatus, "no-due", StringComparison.OrdinalIgnoreCase))
                query = query.Where(invoice => !invoice.PaymentDueDateUtc.HasValue);
        }

        if (repairProgress == "stopped")
            query = query.Where(x => x.RepairStatus == RepairStatus.Stopped);
        else if (string.Equals(repairProgress, "pending", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.RepairStatus != RepairStatus.Delivered && x.RepairStatus != RepairStatus.Returned && x.RepairStatus != RepairStatus.Cancelled);
        else if (string.Equals(repairProgress, "returned", StringComparison.OrdinalIgnoreCase) || string.Equals(repairProgress, "processed", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned);

        // Both the totals and the paged projection need the same matches. Run the
        // multi-table search once and let PostgreSQL reuse the IDs via = ANY.
        if (!string.IsNullOrWhiteSpace(search))
        {
            // Bound the ID buffer. For very broad searches keep the full SQL predicate
            // so totals and paging still cover every matching invoice.
            const int idBufferLimit = 16_384;
            var matchingIds = await query.Select(x => x.Id).Take(idBufferLimit + 1).ToArrayAsync(cancellationToken);
            if (matchingIds.Length <= idBufferLimit)
                query = db.SalesInvoices.AsNoTracking().Where(x => matchingIds.Contains(x.Id));
        }

        var (total, totals) = ExportIds == null ? await GetSalesTotalsAsync(query, useFinancialCore, cancellationToken)
            : (await query.CountAsync(cancellationToken), new object());
        if (total == 0)
            return Ok(new PagedResult<SalesInvoiceListItem>([], total, page, pageSize) { Totals = totals });

        var amounts = CoreBalances();
        System.Linq.Expressions.Expression<Func<SalesInvoice, decimal>> debt = useFinancialCore
            ? x => amounts.Where(b => b.Id == x.Id).Select(b => b.TotalAmount > b.Settled ? b.TotalAmount - b.Settled : 0m).FirstOrDefault()
            : x => x.TotalAmount > x.PaidAmount ? x.TotalAmount - x.PaidAmount : 0m;
        var ordered = sort switch
        {
            "date" => asc ? query.OrderBy(x => x.InvoiceDateUtc) : query.OrderByDescending(x => x.InvoiceDateUtc),
            "total" => asc ? query.OrderBy(x => x.TotalAmount) : query.OrderByDescending(x => x.TotalAmount),
            "debt" => asc ? query.OrderBy(debt) : query.OrderByDescending(debt),
            _ => asc ? query.OrderBy(x => x.UpdatedAtUtc) : query.OrderByDescending(x => x.UpdatedAtUtc)
        };
        var items = await ordered
            .ThenByDescending(x => x.InvoiceDateUtc)
            .ThenByDescending(x => x.Number).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new SalesInvoiceListItem(
                x.Id,
                x.Number,
                x.Type,
                x.CustomerId,
                x.CustomerName,
                x.CustomerPhone,
                x.InvoiceDateUtc,
                x.Status,
                x.RepairStatus == RepairStatus.Cancelled ? 0m :
                    x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                    ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted)
                        .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m) : x.TotalAmount,
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned ? x.PaidAmount : 0,
                x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned ? x.TotalAmount - x.PaidAmount : x.TotalAmount,
                x.IsInstallment,
                x.PaymentDueDateUtc,
                x.Repairs.OrderBy(repair => repair.CreatedAtUtc).Select(repair => repair.DeviceModel).FirstOrDefault(),
                x.ExpectedReturnAtUtc,
                x.RepairStatus,
                x.Notes ?? x.Lines.OrderBy(line => line.CreatedAtUtc).Select(line => line.ProductName).FirstOrDefault())
            {
                SalesOrderStatus = x.SalesOrderStatus,
                Archived = recordView == "archived" || (recordView != "active" && archived.Contains(x.Id.ToString())),
                RepairWorkflowEnabled = useFinancialCore,
                PaymentStatus = x.PaidAmount >= x.TotalAmount
                    ? x.SalesOrderStatus == SalesOrderStatus.Returned ? DocumentPaymentStatus.Refunded : DocumentPaymentStatus.Paid
                    : x.PaidAmount > 0m ? DocumentPaymentStatus.PartiallyPaid : DocumentPaymentStatus.Unpaid,
                DeliveredAtUtc = x.DeliveredAtUtc,
                CreatedByUserId = x.CreatedByUserId,
                UpdatedByName = db.AuditLogs
                    .Where(log => log.CompanyId == x.CompanyId && log.EntityType == nameof(SalesInvoice)
                        && log.EntityId == x.Id.ToString() && log.Action == nameof(EntityState.Modified))
                    .OrderByDescending(log => log.OccurredAtUtc).ThenByDescending(log => log.Id)
                    .Select(log => db.Users.Where(user => user.Id == log.UserId)
                        .Select(user => user.FullName).FirstOrDefault())
                    .FirstOrDefault(),
                Machines = x.Repairs.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id)
                    .Select(m => new MachineDates(m.DeviceModel, m.RepairStartedAtUtc, m.CompletedAtUtc,
                        m.Status == RepairStatus.Delivered || m.Status == RepairStatus.Returned ? m.DeliveredAtUtc : null, m.Status)).ToList(),
                RepairDeviceCount = x.Repairs.Count,
                RepairPendingCount = x.Repairs.Count(m => m.Status != RepairStatus.Stopped && m.Status != RepairStatus.AwaitingPickup &&
                    m.Status != RepairStatus.ReadyForReturn && m.Status != RepairStatus.Delivered && m.Status != RepairStatus.Returned && m.Status != RepairStatus.Cancelled),
                RepairReadyCount = x.Repairs.Count(m => m.Status == RepairStatus.AwaitingPickup || m.Status == RepairStatus.ReadyForReturn || m.Status == RepairStatus.Stopped),
                RepairReturnedCount = x.Repairs.Count(m => m.Status == RepairStatus.Delivered || m.Status == RepairStatus.Returned),
                ReceivedAmount = x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned ? x.Payments.Where(payment => !payment.IsScheduled).Sum(payment => payment.Amount) : 0,
                ScheduledAmount = x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned ? x.Payments.Where(payment => payment.IsScheduled).Sum(payment => payment.Amount) : 0,
                UpdatedAtUtc = x.UpdatedAtUtc,
                InstallmentProvider = x.InstallmentProvider,
                PaymentSources = x.Payments
                    .Where(payment => payment.Amount > 0)
                    .OrderBy(payment => payment.IsScheduled)
                    .ThenBy(payment => payment.PaidAtUtc)
                    .Select(payment => new SalesPaymentSourceListItem(
                        payment.Method,
                        payment.PaymentAccountId,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.Name,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.BankName,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.AccountNumber,
                        payment.Amount,
                        payment.IsScheduled))
                    .ToList(),
                ServiceTypes = x.ServiceTypes.OrderBy(link => link.ServiceType.DisplayOrder).ThenBy(link => link.ServiceType.Name)
                    .Select(link => new ServiceTypeItem(link.ServiceType.Id, link.ServiceType.Name, link.ServiceType.Code, link.ServiceType.IsActive, link.ServiceType.DisplayOrder)).ToList()
            })
            .ToListAsync(cancellationToken);

        if (useFinancialCore && items.Count > 0)
        {
            var invoiceIds = items.Select(item => item.Id).ToList();
            var actualPayments = await db.PaymentSalesAllocations.AsNoTracking()
                .Where(allocation =>
                    invoiceIds.Contains(allocation.SalesInvoiceId) &&
                    allocation.Status == FinancialRecordStatus.Posted &&
                    allocation.ReversalOfAllocationId == null &&
                    allocation.Payment.Status != PaymentStatus.Reversed &&
                    allocation.Payment.Status != PaymentStatus.Failed &&
                    !db.PaymentSalesAllocations.Any(reversal =>
                        reversal.ReversalOfAllocationId == allocation.Id &&
                        reversal.Status == FinancialRecordStatus.Posted))
                .Select(allocation => new
                {
                    allocation.SalesInvoiceId,
                    allocation.Amount,
                    allocation.EffectiveAtUtc,
                    allocation.Payment.Method,
                    allocation.Payment.FinancialAccountId,
                    AccountName = allocation.Payment.FinancialAccount.Name,
                    allocation.Payment.FinancialAccount.BankName,
                    allocation.Payment.FinancialAccount.AccountNumber
                })
                .ToListAsync(cancellationToken);
            var schedules = await db.PaymentSchedules.AsNoTracking()
                .Where(schedule =>
                    invoiceIds.Contains(schedule.SalesInvoiceId) &&
                    schedule.Status == PaymentScheduleStatus.Pending &&
                    schedule.ActualPaymentId == null)
                .Select(schedule => new
                {
                    schedule.SalesInvoiceId,
                    schedule.ExpectedAmount,
                    schedule.ExpectedFinancialAccountId,
                    AccountName = schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.Name,
                    BankName = schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.BankName,
                    AccountNumber = schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.AccountNumber
                })
                .ToListAsync(cancellationToken);
            var actualByInvoice = actualPayments.GroupBy(payment => payment.SalesInvoiceId)
                .ToDictionary(group => group.Key, group => group.ToList());
            var schedulesByInvoice = schedules.GroupBy(schedule => schedule.SalesInvoiceId)
                .ToDictionary(group => group.Key, group => group.ToList());

            items = items.Select(item =>
            {
                actualByInvoice.TryGetValue(item.Id, out var actual);
                schedulesByInvoice.TryGetValue(item.Id, out var expected);
                actual ??= [];
                expected ??= [];
                var settled = item.RepairStatus is RepairStatus.Stopped or RepairStatus.Returned or RepairStatus.Cancelled ? item.PaidAmount : actual.Sum(payment => payment.Amount);
                var scheduled = expected.Sum(payment => payment.ExpectedAmount);
                const bool showFinancials = true;
                var sources = actual.Select(payment => new SalesPaymentSourceListItem(
                        payment.Method == FinancialPaymentMethod.Cash ? PaymentMethod.Cash : PaymentMethod.BankTransfer,
                        payment.Method == FinancialPaymentMethod.Cash ? null : payment.FinancialAccountId,
                        payment.Method == FinancialPaymentMethod.Cash ? null : payment.AccountName,
                        payment.Method == FinancialPaymentMethod.Cash ? null : payment.BankName,
                        payment.Method == FinancialPaymentMethod.Cash ? null : payment.AccountNumber,
                        payment.Amount,
                        false))
                    .Concat(expected.Select(schedule => new SalesPaymentSourceListItem(
                        PaymentMethod.BankTransfer,
                        schedule.ExpectedFinancialAccountId,
                        schedule.AccountName,
                        schedule.BankName,
                        schedule.AccountNumber,
                        schedule.ExpectedAmount,
                        true)))
                    .ToList();
                return item with
                {
                    PaidAmount = item.SalesOrderStatus == SalesOrderStatus.Returned ? 0m : showFinancials ? settled : 0m,
                    OutstandingAmount = item.SalesOrderStatus is SalesOrderStatus.Returned or SalesOrderStatus.Cancelled ? 0m : showFinancials ? Math.Max(0m, item.TotalAmount - settled) : item.TotalAmount,
                    ReceivedAmount = item.SalesOrderStatus == SalesOrderStatus.Returned ? 0m : showFinancials ? settled : 0m,
                    ScheduledAmount = showFinancials ? scheduled : 0m,
                    PaymentStatus = item.SalesOrderStatus == SalesOrderStatus.Returned
                        ? DocumentPaymentStatus.Refunded
                        : settled >= item.TotalAmount
                        ? DocumentPaymentStatus.Paid
                        : settled > 0m ? DocumentPaymentStatus.PartiallyPaid : DocumentPaymentStatus.Unpaid,
                    PaymentSources = sources
                };
            }).ToList();
        }

        var customerIds = items.Where(x => x.CustomerId.HasValue).Select(x => x.CustomerId!.Value).Distinct().ToList();
        if (customerIds.Count > 0)
        {
            var customerStats = await db.Customers.AsNoTracking()
                .Where(x => customerIds.Contains(x.Id))
                .Select(x => new
                {
                    x.Id,
                    x.TotalSpent,
                    InvoiceCount = db.SalesInvoices.Count(invoice => invoice.CustomerId == x.Id)
                })
                .ToDictionaryAsync(x => x.Id, cancellationToken);

            items = items.Select(item => item.CustomerId.HasValue && customerStats.TryGetValue(item.CustomerId.Value, out var stats)
                ? item with { CustomerTotalSpent = stats.TotalSpent, CustomerInvoiceCount = stats.InvoiceCount }
                : item).ToList();
        }

        var creatorIds = items.Where(x => x.CreatedByUserId.HasValue).Select(x => x.CreatedByUserId!.Value).Distinct().ToList();
        if (creatorIds.Count > 0)
        {
            var creatorNames = await db.Users.AsNoTracking()
                .Where(x => creatorIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.FullName, cancellationToken);

            items = items.Select(item => item.CreatedByUserId.HasValue && creatorNames.TryGetValue(item.CreatedByUserId.Value, out var creatorName)
                ? item with { CreatedByName = creatorName }
                : item).ToList();
        }

        return Ok(new PagedResult<SalesInvoiceListItem>(items, total, page, pageSize) { Totals = totals });
    }

    private async Task<(int Count, object Totals)> GetSalesTotalsAsync(
        IQueryable<SalesInvoice> query, bool useFinancialCore, CancellationToken cancellationToken)
    {
        var allocations = ValidCoreSalesAllocations(db);
        var rows = query.Select(x => new
        {
            Returned = x.SalesOrderStatus == SalesOrderStatus.Returned,
            Total = x.RepairStatus == RepairStatus.Cancelled || x.SalesOrderStatus == SalesOrderStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                    ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted)
                        .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m)
                    : x.TotalAmount,
            Paid = useFinancialCore && x.RepairStatus != RepairStatus.Stopped &&
                x.RepairStatus != RepairStatus.Returned && x.RepairStatus != RepairStatus.Cancelled
                ? (allocations.Where(a => a.SalesInvoiceId == x.Id).Sum(a => (decimal?)a.Amount) ?? 0m)
                : x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Delivered ||
                    x.RepairStatus == RepairStatus.Returned ? x.PaidAmount : 0m,
            LegacyOutstanding = x.SalesOrderStatus == SalesOrderStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned
                ? x.TotalAmount - x.PaidAmount : x.TotalAmount
        });

        var result = await rows.GroupBy(x => 1).Select(g => new
        {
            Count = g.Count(),
            Total = g.Sum(x => x.Total),
            Paid = g.Sum(x => useFinancialCore && x.Returned ? 0m : x.Paid),
            Outstanding = g.Sum(x => !useFinancialCore ? x.LegacyOutstanding :
                x.Returned || x.Total <= x.Paid ? 0m : x.Total - x.Paid)
        }).SingleOrDefaultAsync(cancellationToken);

        return (result?.Count ?? 0, new
        {
            totalAmount = result?.Total ?? 0m,
            paidAmount = result?.Paid ?? 0m,
            outstandingAmount = result?.Outstanding ?? 0m
        });
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("filter-options")]
    public async Task<ActionResult<SalesFilterOptions>> GetFilterOptions(CancellationToken cancellationToken)
    {
        var creatorIds = await db.SalesInvoices.AsNoTracking()
            .Where(invoice => invoice.CreatedByUserId.HasValue)
            .Select(invoice => invoice.CreatedByUserId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        var creators = await db.Users.AsNoTracking()
            .Where(user => creatorIds.Contains(user.Id))
            .OrderBy(user => user.FullName)
            .Select(user => new SalesCreatorFilterItem(user.Id, user.FullName))
            .ToListAsync(cancellationToken);
        var paymentAccounts = await db.PaymentAccounts.AsNoTracking()
            .Where(account => account.AccountType != FinancialAccountType.Cash)
            .OrderByDescending(account => account.IsActive)
            .ThenBy(account => account.DisplayOrder)
            .ThenBy(account => account.Name)
            .Select(account => new PaymentAccountItem(
                account.Id,
                account.Name,
                account.BankName,
                account.AccountNumber,
                account.AccountHolder,
                account.IsActive,
                account.DisplayOrder))
            .ToListAsync(cancellationToken);

        return Ok(new SalesFilterOptions(creators, paymentAccounts));
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("summary")]
    public async Task<ActionResult<SalesSummary>> GetSummary(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var localNow = TimeZoneInfo.ConvertTime(now, GetBusinessTimeZone());
        var localStart = new DateTimeOffset(localNow.Date, localNow.Offset);
        var utcStart = localStart.ToUniversalTime();
        var utcEnd = now;

        var archived = ArchivedInvoiceIds();
        var active = db.SalesInvoices.AsNoTracking().Where(x => !archived.Contains(x.Id.ToString()));
        var activeIds = active.Select(x => x.Id);
        var invoiceTotalToday = await FilterQuick(active, "completed")
            .Where(x => (x.DeliveredAtUtc ?? x.InvoiceDateUtc) >= utcStart && (x.DeliveredAtUtc ?? x.InvoiceDateUtc) < utcEnd)
            .SumAsync(x => (decimal?)(x.RepairStatus == RepairStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted)
                    .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m) : x.TotalAmount), cancellationToken) ?? 0;
        decimal collectedToday;
        decimal outstanding;
        if (financialPayments.IsFinancialCoreWriter)
        {
            collectedToday = await ReportsController.SalesReceiptMovements(db).Where(a => activeIds.Contains(a.SalesInvoiceId))
                .Where(a => (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) >= utcStart &&
                    (a.ReversalOfAllocationId == null ? a.Payment.PaidAtUtc : a.EffectiveAtUtc) < utcEnd)
                .SumAsync(a => a.ReversalOfAllocationId == null ? a.Amount : -a.Amount, cancellationToken);
            var positions = await CoreBalances().Where(p => activeIds.Contains(p.Id) && p.Settled < p.TotalAmount)
                .ToListAsync(cancellationToken);
            outstanding = positions.Sum(position => Math.Max(0m, position.TotalAmount - position.Settled));
        }
        else
        {
            collectedToday = await db.SalesPayments
                .Where(x => !x.IsScheduled && activeIds.Contains(x.SalesInvoiceId) && x.PaidAtUtc >= utcStart && x.PaidAtUtc < utcEnd)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;
            outstanding = await FilterQuick(active, "debt")
                .SumAsync(x => (decimal?)(x.TotalAmount - x.PaidAmount), cancellationToken) ?? 0m;
        }
        var machines = FilterQuick(active, "repair").SelectMany(x => x.Repairs);
        var activeRepairs = await machines.CountAsync(m => m.Status != RepairStatus.Delivered && m.Status != RepairStatus.Returned && m.Status != RepairStatus.Cancelled, cancellationToken);
        var readyForReturnRepairs = await machines.CountAsync(m => m.Status == RepairStatus.Stopped ||
            m.Status == RepairStatus.AwaitingPickup || m.Status == RepairStatus.ReadyForReturn, cancellationToken);

        return Ok(new SalesSummary(invoiceTotalToday, collectedToday, outstanding, activeRepairs, readyForReturnRepairs));
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SalesInvoiceDetails>> GetById(Guid id, CancellationToken cancellationToken, [FromQuery] bool printA4 = false)
    {
        var invoice = await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Lines)
            .Include(x => x.Discounts)
            .Include(x => x.Payments).ThenInclude(x => x.PaymentAccount)
            .Include(x => x.InstallmentPaymentAccount)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .Include(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        var details = await ToDetailsAsync(invoice, cancellationToken);
        if (!printA4 && details.Type == SalesInvoiceType.Sale && QuotesOn)
        {
            var quoteId = await db.QuoteConversions.AsNoTracking().Where(c => c.InvoiceId == id)
                .Select(c => (Guid?)c.QuoteId).SingleOrDefaultAsync(cancellationToken);
            if (quoteId.HasValue) details = details with { SourceQuoteId = quoteId };
        }
        if (printA4 && details.Type == SalesInvoiceType.Sale)
            details = details with { SaleA4 = Printing.SalePrintModel.Create(details, includeLogo: false) };
        else if (printA4 && Printing.PrintForms.IsHandover(details))
            details = details with { SaleA4 = Printing.SalePrintModel.CreateHandover(details, includeLogo: false) };
        return Ok(details);
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost]
    public async Task<ActionResult<SalesInvoiceDetails>> Create(
        CreateSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        return await CreateSaleDocument(request, cancellationToken);
    }

    // Quote conversion owns the outer transaction. Both entry points execute the same
    // inventory, validation, notification and financial command.
    private async Task<ActionResult<SalesInvoiceDetails>> CreateSaleDocument(
        CreateSalesInvoiceRequest request, CancellationToken cancellationToken, QuoteConversion? conversion = null)
    {
        if (ContactError(request) is { } contactIssue) return BadRequest(new { message = contactIssue });
        if (request.RepairStatus == RepairStatus.Stopped || GetRepairRequests(request).Any(r => r.Status == RepairStatus.Stopped))
            return BadRequest(new { message = "Dùng chức năng ngừng sửa để xử lý tiền và ghi lịch sử." });
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        if (!financialPayments.IsFinancialCoreWriter &&
            (request.IsInstallment || request.Payments.Any(item => item.Amount > 0m)))
        {
            var financialEffectiveAtUtc = request.Payments
                .Where(item => item.Amount > 0m)
                .Select(item => item.PaidAtUtc ?? request.InvoiceDateUtc ?? DateTimeOffset.UtcNow)
                .Append(request.PaymentDueDateUtc ?? request.InvoiceDateUtc ?? DateTimeOffset.UtcNow)
                .Max()
                .ToUniversalTime();
            var writeDecision = legacyFinancialWriteGuard.Check(financialEffectiveAtUtc, "lưu thanh toán hóa đơn");
            if (!writeDecision.IsAllowed)
                return Conflict(new { message = writeDecision.Message, code = writeDecision.Code });
        }

        var financialIdempotencyKey = conversion is null ? GetFinancialIdempotencyKey() : $"quote-{conversion.Id:N}";
        if ((financialPayments.IsFinancialCoreWriter || request.DeferContact) && financialIdempotencyKey is null)
        {
            return BadRequest(new
            {
                message = "Yêu cầu tạo hóa đơn cần Idempotency-Key. Hãy tải lại trang và thử lưu lần nữa.",
                code = "idempotency_key_required"
            });
        }

        await EnsureDefaultServiceTypesAsync(companyId, cancellationToken);
        await EnsureDefaultInstallmentProvidersAsync(companyId, cancellationToken);
        var activeServiceTypes = await db.ServiceTypes.Where(x => x.IsActive).ToDictionaryAsync(x => x.Id, cancellationToken);
        var defaultRepairTurnaroundDays = await db.Companies.AsNoTracking()
            .Where(x => x.Id == companyId)
            .Select(x => x.DefaultRepairTurnaroundDays)
            .SingleAsync(cancellationToken);
        var selectedInvoiceServiceTypeIds = new HashSet<Guid>();
        if (!request.DeferContact && (string.IsNullOrWhiteSpace(request.CustomerName) || string.IsNullOrWhiteSpace(request.CustomerPhone)))
            return BadRequest(new { message = "Tên và số điện thoại khách hàng là bắt buộc." });

        var normalizedPhone = request.DeferContact ? "" : NormalizePhone(request.CustomerPhone);
        if (!request.DeferContact && normalizedPhone.Length < 8)
            return BadRequest(new { message = "Số điện thoại khách hàng không hợp lệ." });

        var installmentProviderName = Clean(request.InstallmentProvider);
        if (request.IsInstallment)
        {
            if (installmentProviderName is null)
                return BadRequest(new { message = "Hóa đơn trả góp cần chọn đơn vị trả góp." });
            installmentProviderName = await db.InstallmentProviders
                .Where(x => x.IsActive && x.Name == installmentProviderName)
                .Select(x => x.Name)
                .SingleOrDefaultAsync(cancellationToken);
            if (installmentProviderName is null)
                return BadRequest(new { message = "Đơn vị trả góp không tồn tại hoặc đã bị tắt." });
        }

        var intake = request.Type == SalesInvoiceType.Repair && IsIntake(financialIdempotencyKey);
        if (intake)
        {
            var machines = GetRepairRequests(request);
            if (machines.Any(m => m.Id is null || m.Id == Guid.Empty) || machines.Select(m => m.Id).Distinct().Count() != machines.Count)
                return BadRequest(new { message = "Mã máy tiếp nhận không hợp lệ." });
            if (!request.DeferContact && !request.CustomerId.HasValue && !User.HasClaim("permission", Permissions.CustomersManage)) return Forbid();
        }
        var (customer, customerError) = request.DeferContact ? ((Customer?)null, (string?)null) : await ResolveCustomerAsync(request.CustomerId, normalizedPhone, cancellationToken);
        if (customerError is not null) return BadRequest(new { message = customerError });

        await using var transaction = conversion is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (conversion == null && request.Type == SalesInvoiceType.Sale && db.Database.IsNpgsql())
            await LockSalesKey($"sale-create:{companyId}", cancellationToken);
        Guid? legacyIntakeId = null;
        if ((intake || request.DeferContact) && !financialPayments.IsFinancialCoreWriter)
        {
            legacyIntakeId = Guid.NewGuid();
            var replay = await ClaimLegacyIntake(request, financialIdempotencyKey!, companyId, legacyIntakeId.Value, cancellationToken);
            if (replay is not null) return replay;
        }
        FinancialDocumentRequestClaim? documentClaim = null;
        if (financialPayments.IsFinancialCoreWriter)
        {
            documentClaim = await financialPayments.BeginDocumentRequestAsync(
                "sales-create",
                financialIdempotencyKey!,
                request,
                cancellationToken);
            if (documentClaim.IsReplay)
            {
                if (transaction == null) return Conflict(new { message = "Khóa tạo hóa đơn đã tồn tại." });
                await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await GetById(documentClaim.ResourceId!.Value, cancellationToken);
            }
        }
        if (intake && !request.DeferContact && !request.CustomerId.HasValue)
        {
            // Two counters may finish intake for the same new phone at the same time.
            var phoneLock = $"{companyId:N}:intake-customer:{normalizedPhone}";
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({phoneLock}, 0))", cancellationToken);
            if (customer is not null || await db.Customers.AnyAsync(c => c.Phone == normalizedPhone, cancellationToken))
                return Conflict(new { message = "Số điện thoại đã có hồ sơ. Hãy quay lại bước Khách hàng và chọn đúng người." });
        }
        if (!request.DeferContact && customer is null)
        {
            await CustomerProfiles.Lock(db, companyId, cancellationToken);
            if (await CustomerProfiles.Matches(db,normalizedPhone).AnyAsync(cancellationToken))
                return Conflict(new { message = "Số này vừa có hồ sơ. Tra cứu lại khách hàng." });
            customer = new Customer
            {
                CompanyId = companyId,
                Code = await NextCustomerCode(cancellationToken),
                FullName = request.CustomerName.Trim(),
                Phone = normalizedPhone,
                Email = Clean(request.CustomerEmail),
                Address = Clean(request.CustomerAddress),
                Notes = Clean(request.CustomerNotes)
            };
            db.Customers.Add(customer);
        }

        var now = DateTimeOffset.UtcNow;
        var invoiceDate = (request.InvoiceDateUtc ?? now).ToUniversalTime();
        SalesOrderStatus? requestedSalesOrderStatus = request.Type == SalesInvoiceType.Sale
            ? request.SalesOrderStatus ?? SalesOrderStatus.Delivered
            : null;
        if (requestedSalesOrderStatus is SalesOrderStatus.Cancelled or SalesOrderStatus.Returned)
            return BadRequest(new { message = "Hóa đơn mới không thể bắt đầu ở trạng thái đã hủy hoặc đã trả hàng." });
        if (request.SaleWizard)
        {
            if (request.Type != SalesInvoiceType.Sale || request.SalesOrderStatus == null || (!request.DeferContact && request.CustomerId == null) ||
                request.Lines.Count == 0 || request.Lines.Any(x => x.LineId != null || x.SerialNumbers?.Count > 0))
                return BadRequest(new { message = "Kiểm tra khách, giỏ hàng và trạng thái giao." });
            if (request.ReserveInventory && !CanPerform(Permissions.SalesReserve, Permissions.InventoryManage)) return Forbid();
            var stockError = await CheckSaleStockAsync(request, null, cancellationToken);
            if (stockError != null) return Conflict(new { message = stockError });
        }
        var postSaleInventoryOnCreate = requestedSalesOrderStatus == SalesOrderStatus.Delivered;
        var invoice = new SalesInvoice
        {
            CompanyId = companyId,
            Number = await NextInvoiceNumber(request.Type, now, cancellationToken),
            Type = request.Type,
            CustomerId = customer?.Id,
            CustomerName = ContactName(request),
            CustomerPhone = customer?.Phone,
            CustomerEmail = Clean(request.CustomerEmail) ?? customer?.Email,
            CustomerAddress = Clean(request.CustomerAddress) ?? customer?.Address,
            InvoiceDateUtc = invoiceDate,
            SalesOrderStatus = requestedSalesOrderStatus,
            ConfirmedAtUtc = requestedSalesOrderStatus is SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery or SalesOrderStatus.Delivered ? invoiceDate : null,
            DeliveredAtUtc = postSaleInventoryOnCreate ? invoiceDate : null,
            ExpectedReturnAtUtc = request.Type == SalesInvoiceType.Repair ? (request.ExpectedReturnAtUtc?.ToUniversalTime() ?? invoiceDate.AddDays(defaultRepairTurnaroundDays)) : null,
            RepairStatus = request.Type == SalesInvoiceType.Repair ? NormalizeProcessingStatus(request.RepairStatus) : null,
            IsInstallment = request.IsInstallment,
            InstallmentProvider = installmentProviderName,
            InstallmentReference = Clean(request.InstallmentReference),
            InstallmentPaymentAccountId = request.IsInstallment ? request.InstallmentPaymentAccountId : null,
            PaymentDueDateUtc = request.PaymentDueDateUtc?.ToUniversalTime(),
            DeliveryDebtReason = Clean(request.DeliveryDebtReason),
            Notes = Clean(request.Notes),
            PrintNotes = Clean(request.PrintNotes)
        };

        if (legacyIntakeId.HasValue) invoice.Id = legacyIntakeId.Value;
        if (!TryAddServiceTypeIds(request.ServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out var serviceTypeError))
            return BadRequest(new { message = serviceTypeError });

        if (request.Type == SalesInvoiceType.Repair)
        {
            var repairRequests = GetRepairRequests(request);
            if (repairRequests.Count == 0)
                return BadRequest(new { message = "Phiếu tiếp nhận cần ít nhất một máy sửa chữa." });

            foreach (var repairRequest in repairRequests)
            {
                if (string.IsNullOrWhiteSpace(repairRequest.DeviceModel))
                    return BadRequest(new { message = "Mỗi máy cần có model." });
                var repairServices = GetRepairServices(repairRequest);
                if (repairServices.Any(x => x.Amount < 0))
                    return BadRequest(new { message = $"Giá dịch vụ cho máy {repairRequest.DeviceModel} không hợp lệ." });
                var repairServiceTypeIds = repairServices.Select(x => x.ServiceTypeId).Distinct().ToList();
                if (repairServiceTypeIds.Count > 0 && !TryAddServiceTypeIds(repairServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out serviceTypeError))
                    return BadRequest(new { message = serviceTypeError });

                var repairTotal = repairServices.Sum(x => x.Amount);
                var repairStatus = NormalizeProcessingStatus(repairRequest.Status ?? invoice.RepairStatus);
                var repair = new RepairOrder
                {
                    CompanyId = companyId,
                    SalesInvoiceId = invoice.Id,
                    DeviceModel = repairRequest.DeviceModel.Trim(),
                    SerialNumber = Clean(repairRequest.SerialNumber),
                    Accessories = Clean(repairRequest.Accessories),
                    DeviceCondition = Clean(repairRequest.DeviceCondition) ?? string.Empty,
                    CustomerRequest = Clean(repairRequest.CustomerRequest) ?? string.Empty,
                    TechnicianAssessment = Clean(repairRequest.TechnicianAssessment),
                    EstimatedCost = repairTotal,
                    ExpectedReturnAtUtc = invoice.ExpectedReturnAtUtc,
                    Status = repairStatus,
                    TechnicianUserId = currentUser.UserId,
                    ReceivedAtUtc = invoiceDate,
                    Notes = Clean(repairRequest.Notes)
                };
                // Fresh UUIDs from the intake draft preserve machine identity even for identical models.
                if (intake) repair.Id = repairRequest.Id!.Value;
                repair.StatusHistory.Add(new RepairStatusHistory
                {
                    CompanyId = companyId,
                    ToStatus = repairStatus,
                    ChangedAtUtc = invoiceDate,
                    TechnicianUserId = currentUser.UserId,
                    Reason = "Tiếp nhận thiết bị"
                });
                foreach (var service in repairServices)
                    repair.ServiceTypes.Add(new RepairOrderServiceType { CompanyId = companyId, ServiceTypeId = service.ServiceTypeId, Notes = Clean(service.Notes), WarrantyPeriod = Clean(service.WarrantyPeriod) ?? "3 tháng", Amount = service.Amount });
                invoice.Repairs.Add(repair);
                invoice.Lines.Add(new SalesInvoiceLine
                {
                    CompanyId = companyId,
                    ProductName = $"Sửa chữa {repairRequest.DeviceModel.Trim()}",
                    Sku = "DICH-VU-SUA-CHUA",
                    Quantity = 1,
                    UnitName = "Dịch vụ",
                    WarrantyPeriod = "Không BH",
                    UnitPrice = repairTotal,
                    LineTotal = repairTotal,
                    Notes = Clean(repairRequest.DeviceCondition)
                });
            }
            if (invoice.Repairs.Select(r => r.Status).Distinct().Skip(1).Any())
                invoice.RepairStatus = ResolveAggregateRepairStatus(invoice.Repairs);
        }
        if (request.Type == SalesInvoiceType.Sale && request.Lines.Count == 0)
            return BadRequest(new { message = "Hóa đơn cần ít nhất một sản phẩm." });

        if (request.Lines.Count > 0)
        {
            var requestedProductIds = request.Lines.Where(x => x.ProductId.HasValue).Select(x => x.ProductId!.Value).Distinct().ToList();
            var products = await db.Products.Where(x => requestedProductIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
            foreach (var lineRequest in request.Lines)
            {
                if (lineRequest.Quantity <= 0 || lineRequest.UnitPrice < 0)
                    return BadRequest(new { message = "Số lượng hoặc đơn giá không hợp lệ." });

                Product? product = null;
                if (lineRequest.ProductId.HasValue && !products.TryGetValue(lineRequest.ProductId.Value, out product))
                    return BadRequest(new { message = "Có sản phẩm không còn tồn tại trong hệ thống." });
                if (product is null && string.IsNullOrWhiteSpace(lineRequest.ProductName))
                    return BadRequest(new { message = "Tên dòng dịch vụ/sản phẩm không được để trống." });
                if (product?.TrackInventory == true && product.StockQuantity < lineRequest.Quantity)
                    return BadRequest(new { message = $"Sản phẩm {product.Name} chỉ còn {product.StockQuantity:n0}." });

                var lineDiscount = Math.Clamp(lineRequest.DiscountAmount, 0, lineRequest.Quantity * lineRequest.UnitPrice);
                var line = new SalesInvoiceLine
                {
                    CompanyId = companyId,
                    ProductId = product?.Id,
                    Sku = product?.Sku ?? "DICH-VU",
                    ProductName = product?.Name ?? lineRequest.ProductName!.Trim(),
                    Quantity = lineRequest.Quantity,
                    UnitName = product?.Unit ?? lineRequest.UnitName?.Trim() ?? "Cái",
                    WarrantyPeriod = Clean(lineRequest.WarrantyPeriod) ?? "3 tháng",
                    UnitPrice = lineRequest.UnitPrice,
                    DiscountAmount = lineDiscount,
                    LineTotal = SalePricing.LineNet(lineRequest.Quantity, lineRequest.UnitPrice, lineDiscount),
                    Notes = Clean(lineRequest.Notes)
                };
                invoice.Lines.Add(line);

                var lineServiceTypeIds = lineRequest.ServiceTypeIds?.Distinct().ToList() ?? [];
                if (lineServiceTypeIds.Count == 0 && product is not null)
                {
                    var automaticCode = DetectProductServiceTypeCode(product.Name, product.CategoryName);
                    var automaticType = activeServiceTypes.Values.FirstOrDefault(x => x.Code == automaticCode);
                    if (automaticType is not null) lineServiceTypeIds.Add(automaticType.Id);
                }
                if (!TryAddServiceTypeIds(lineServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out serviceTypeError))
                    return BadRequest(new { message = serviceTypeError });

                if (product?.TrackInventory == true && postSaleInventoryOnCreate)
                {
                    product.StockQuantity -= lineRequest.Quantity;
                    if (product.StockQuantity <= 0) product.Availability = ProductAvailability.OutOfStock;
                    db.StockMovements.Add(new StockMovement
                    {
                        CompanyId = companyId,
                        ProductId = product.Id,
                        Type = StockMovementType.Sale,
                        Quantity = -lineRequest.Quantity,
                        UnitCost = product.CostPrice,
                        ReferenceType = nameof(SalesInvoice),
                        ReferenceId = invoice.Id,
                        Notes = invoice.Number,
                        OccurredAtUtc = invoice.InvoiceDateUtc
                    });
                }
            }
        }

        if (postSaleInventoryOnCreate)
            invoice.InventoryPostedAtUtc = invoiceDate;

        foreach (var serviceTypeId in selectedInvoiceServiceTypeIds)
            invoice.ServiceTypes.Add(new SalesInvoiceServiceType { CompanyId = companyId, ServiceTypeId = serviceTypeId });

        invoice.Subtotal = invoice.Lines.Sum(x => x.LineTotal);
        var discountError = await ApplyDiscountsAsync(invoice, request, now, cancellationToken);
        if (discountError is not null) return BadRequest(new { message = discountError });
        if (request.SaleWizard && request.ExpectedRepairTotal is decimal expected && invoice.TotalAmount != expected)
            return Conflict(new { message = "Tổng tiền đã thay đổi. Kiểm tra lại giá và ưu đãi." });

        if (invoice.IsInstallment && request.Payments.Any(x => x.Amount > 0 && x.Method != PaymentMethod.Cash))
            return BadRequest(new { message = "Hóa đơn trả góp chỉ nhập khoản tiền mặt khách trả trước. Phần còn lại được tự động phân bổ vào tài khoản ngân hàng đã chọn." });

        var paymentAccountIds = request.Payments.Where(x => x.Method == PaymentMethod.BankTransfer && x.PaymentAccountId.HasValue).Select(x => x.PaymentAccountId!.Value).Distinct().ToList();
        var paymentAccounts = await db.PaymentAccounts.Where(x => paymentAccountIds.Contains(x.Id) && x.IsActive && x.AccountType != FinancialAccountType.Cash).ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var paymentRequest in request.Payments)
        {
            if (paymentRequest.Amount <= 0) continue;
            PaymentAccount? account = null;
            if (paymentRequest.Method == PaymentMethod.BankTransfer)
            {
                if (!paymentRequest.PaymentAccountId.HasValue || !paymentAccounts.TryGetValue(paymentRequest.PaymentAccountId.Value, out account))
                    return BadRequest(new { message = "Mỗi khoản chuyển khoản phải chọn tài khoản ngân hàng nhận tiền." });
            }
            if (!financialPayments.IsFinancialCoreWriter)
            {
                invoice.Payments.Add(new SalesPayment
                {
                    CompanyId = companyId,
                    Method = paymentRequest.Method,
                    PaymentAccountId = account?.Id,
                    PaymentAccount = account,
                    Amount = paymentRequest.Amount,
                    PaidAtUtc = (paymentRequest.PaidAtUtc ?? invoice.InvoiceDateUtc).ToUniversalTime(),
                    IsScheduled = false,
                    Reference = Clean(paymentRequest.Reference),
                    Notes = Clean(paymentRequest.Notes)
                });
            }
        }

        var immediatePaymentTotal = request.Payments.Where(x => x.Amount > 0m).Sum(x => x.Amount);
        invoice.PaidAmount = financialPayments.IsFinancialCoreWriter ? 0m : invoice.Payments.Sum(x => x.Amount);
        if (immediatePaymentTotal > invoice.TotalAmount)
            return BadRequest(new { message = "Số tiền đã nhận không được lớn hơn tổng hóa đơn." });
        var saleDeliveredWithOutstanding = invoice.Type == SalesInvoiceType.Sale &&
            invoice.SalesOrderStatus == SalesOrderStatus.Delivered &&
            immediatePaymentTotal < invoice.TotalAmount;
        var requiresImmediateSettlement = (invoice.Type == SalesInvoiceType.Sale &&
                invoice.SalesOrderStatus == SalesOrderStatus.Delivered &&
                request.SettlementMode == SalesSettlementMode.FullPayment) ||
            invoice.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned;
        if (requiresImmediateSettlement && !invoice.IsInstallment && immediatePaymentTotal != invoice.TotalAmount)
            return BadRequest(new { message = "Thanh toán trực tiếp phải được phân bổ đủ 100% giá trị hóa đơn." });
        if (request.SettlementMode == SalesSettlementMode.PayLater && immediatePaymentTotal > 0m)
            return BadRequest(new { message = "Hình thức thanh toán sau không được kèm khoản thu tại thời điểm tạo hóa đơn." });
        if (request.SettlementMode is SalesSettlementMode.Deposit or SalesSettlementMode.PartialPayment && immediatePaymentTotal <= 0m)
            return BadRequest(new { message = "Hãy nhập số tiền thực nhận cho khoản cọc hoặc thanh toán một phần." });
        if (request.DeferContact && saleDeliveredWithOutstanding)
            return BadRequest(new { message = "Bổ sung SĐT trước khi giao hàng còn nợ." });
        if (saleDeliveredWithOutstanding && !invoice.IsInstallment)
        {
            if (!CanDeliverWithDebt())
                return Forbid();
            if (invoice.PaymentDueDateUtc is null)
                return BadRequest(new { message = "Giao hàng còn công nợ cần ngày đến hạn thanh toán." });
            if (string.IsNullOrWhiteSpace(invoice.DeliveryDebtReason))
                return BadRequest(new { message = "Giao hàng còn công nợ cần lý do được ghi vào nhật ký kiểm toán." });
        }
        if (invoice.IsInstallment && immediatePaymentTotal <= 0)
            return BadRequest(new { message = "Hóa đơn trả góp cần nhập số tiền mặt khách trả trước." });
        if (invoice.IsInstallment && immediatePaymentTotal >= invoice.TotalAmount)
            return BadRequest(new { message = "Tiền trả trước phải nhỏ hơn tổng hóa đơn trả góp." });
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount)
        {
            if (!invoice.InstallmentPaymentAccountId.HasValue)
                return BadRequest(new { message = "Hóa đơn trả góp cần chọn tài khoản ngân hàng sẽ nhận tiền góp." });
            invoice.InstallmentPaymentAccount = await db.PaymentAccounts.SingleOrDefaultAsync(
                x => x.Id == invoice.InstallmentPaymentAccountId.Value && x.IsActive && x.AccountType != FinancialAccountType.Cash,
                cancellationToken);
            if (invoice.InstallmentPaymentAccount is null)
                return BadRequest(new { message = "Tài khoản ngân hàng nhận tiền góp không còn hoạt động." });
        }
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount && invoice.PaymentDueDateUtc is null)
            return BadRequest(new { message = "Hóa đơn trả góp cần ngày dự kiến nhận phần tiền còn lại." });
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount && !financialPayments.IsFinancialCoreWriter)
        {
            var scheduledAmount = invoice.TotalAmount - immediatePaymentTotal;
            invoice.Payments.Add(new SalesPayment
            {
                CompanyId = companyId,
                Method = PaymentMethod.BankTransfer,
                PaymentAccountId = invoice.InstallmentPaymentAccountId,
                PaymentAccount = invoice.InstallmentPaymentAccount,
                Amount = scheduledAmount,
                PaidAtUtc = invoice.PaymentDueDateUtc!.Value,
                IsScheduled = true,
                Reference = Clean(invoice.InstallmentReference),
                Notes = string.IsNullOrWhiteSpace(invoice.InstallmentProvider)
                    ? "Khoản tiền góp dự kiến"
                    : $"Đơn vị trả góp: {invoice.InstallmentProvider}"
            });
            invoice.PaidAmount += scheduledAmount;
        }
        invoice.Status = ResolveStatus(invoice.TotalAmount, immediatePaymentTotal);

        if (customer != null && IsRevenueEligible(invoice))
        {
            customer.TotalSpent += invoice.TotalAmount;
            customer.LastPurchaseAtUtc = invoice.DeliveredAtUtc ?? invoice.InvoiceDateUtc;
        }
        if (invoice.Type == SalesInvoiceType.Sale && invoice.SalesOrderStatus.HasValue)
            invoice.StatusHistory.Add(new SalesStatusHistory
            {
                CompanyId = companyId,
                ToStatus = invoice.SalesOrderStatus.Value,
                ChangedAtUtc = invoice.SalesOrderStatus == SalesOrderStatus.Delivered ? invoice.DeliveredAtUtc ?? invoiceDate : invoiceDate,
                Reason = invoice.SalesOrderStatus == SalesOrderStatus.Delivered ? "Tạo và bàn giao đơn bán hàng" : "Tạo đơn bán hàng"
            });
        db.SalesInvoices.Add(invoice);
        await db.SaveChangesAsync(cancellationToken);

        if (invoice.Type == SalesInvoiceType.Sale && request.ReserveInventory && invoice.SalesOrderStatus != SalesOrderStatus.Delivered)
            await ReserveAllProductLinesAsync(invoice, invoiceDate, "Giữ hàng khi tạo đơn", cancellationToken);

        if (financialPayments.IsFinancialCoreWriter)
        {
            var state = await financialPayments.PostSalesAsync(
                new FinancialSalesPaymentRequest(
                    invoice.Id,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    invoice.Number,
                    invoice.Type == SalesInvoiceType.Repair
                        ? FinancialBusinessSource.Repair
                        : FinancialBusinessSource.Sale,
                    invoice.IsInstallment || invoice.SalesOrderStatus != SalesOrderStatus.Delivered
                        ? FinancialPaymentPurpose.Deposit
                        : FinancialPaymentPurpose.ImmediatePayment,
                    request.Payments
                        .Where(item => item.Amount > 0m)
                        .Select(ToFinancialDraft)
                        .ToList(),
                    financialIdempotencyKey!,
                    HttpContext.TraceIdentifier),
                cancellationToken);
            await ReplaceCoreInstallmentScheduleAsync(
                invoice,
                installmentProviderName,
                state.SettledAmount,
                cancellationToken);
            invoice.PaidAmount = state.SettledAmount;
            invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
            await db.SaveChangesAsync(cancellationToken);
        }
        if (invoice.Type == SalesInvoiceType.Sale && invoice.SalesOrderStatus == SalesOrderStatus.Delivered)
            await RecognizeSaleRevenueAsync(invoice, invoice.DeliveredAtUtc ?? invoiceDate, financialIdempotencyKey!, cancellationToken);
        if (documentClaim is not null)
            await financialPayments.CompleteDocumentRequestAsync(documentClaim.Id, invoice.Id, cancellationToken);
        if (VoiceCommit != null && (!intake || !await VoiceCommit.Complete(db, invoice.Id, cancellationToken)))
            return Conflict(new { message="Nháp đã thay đổi hoặc hết hạn." });
        if (bot != null && VoiceCommit?.Zalo != true)
            await bot.Invoice(invoice, invoice.Type == SalesInvoiceType.Repair ? "Intake" : "Sale", cancellationToken);
        if (conversion != null)
        {
            conversion.InvoiceId = invoice.Id;
            db.QuoteConversions.Add(conversion);
            await db.SaveChangesAsync(cancellationToken);
            return Ok(new { invoiceId = invoice.Id, invoice.Number });
        }
        await transaction!.CommitAsync(cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = invoice.Id }, await ToDetailsAsync(invoice, cancellationToken));
    }

    [Authorize]
    [HttpPost("{id:guid}/confirm")]
    public async Task<ActionResult<SalesInvoiceDetails>> Confirm(
        Guid id,
        ConfirmSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanPerform(Permissions.SalesConfirm, Permissions.SalesManage)) return Forbid();
        var key = GetFinancialIdempotencyKey();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Nghiệp vụ xác nhận đơn chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        if (key is null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sales-confirm:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var invoice = await db.SalesInvoices.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.Type == SalesInvoiceType.Sale && invoice.SalesOrderStatus is SalesOrderStatus.Delivered or SalesOrderStatus.Returned or SalesOrderStatus.Cancelled)
        {
            return Conflict(new
            {
                message = "Đơn đã bàn giao/đóng không được sửa trực tiếp. Hãy dùng nghiệp vụ trả hàng, điều chỉnh hoặc hoàn tiền riêng.",
                code = "closed_sales_order_is_immutable"
            });
        }
        if (invoice.Type != SalesInvoiceType.Sale)
            return BadRequest(new { message = "Chỉ hóa đơn bán hàng sử dụng nghiệp vụ xác nhận đơn." });
        if (invoice.SalesOrderStatus != SalesOrderStatus.Draft)
            return Conflict(new { message = "Chỉ đơn nháp mới có thể xác nhận.", code = "invalid_sales_transition" });

        var confirmedAtUtc = (request.ConfirmedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        TransitionSalesStatus(invoice, SalesOrderStatus.Confirmed, confirmedAtUtc, request.Reason ?? "Xác nhận đơn bán hàng");
        invoice.ConfirmedAtUtc = confirmedAtUtc;
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null) await bot.Invoice(invoice, "Sale", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    [Authorize]
    [HttpPost("{id:guid}/reserve")]
    public async Task<ActionResult<SalesInvoiceDetails>> Reserve(
        Guid id,
        ReserveSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanPerform(Permissions.SalesReserve, Permissions.InventoryManage)) return Forbid();
        var key = GetFinancialIdempotencyKey();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Nghiệp vụ giữ hàng chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        if (key is null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sales-reserve:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .Include(item => item.Lines)
            .Include(item => item.InventoryReservations)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.Type != SalesInvoiceType.Sale || invoice.SalesOrderStatus is not (SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery))
            return Conflict(new { message = "Đơn phải được xác nhận và chưa bàn giao trước khi giữ hàng.", code = "invalid_sales_transition" });

        var reservedAtUtc = (request.ReservedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var requestedLines = request.Lines?.ToDictionary(item => item.SalesInvoiceLineId) ?? [];
        foreach (var existing in invoice.InventoryReservations.Where(item => item.Status == SalesReservationStatus.Active))
        {
            existing.Status = SalesReservationStatus.Released;
            existing.ReleasedAtUtc = reservedAtUtc;
            existing.Reason = "Thay thế lần giữ hàng";
            if (existing.ProductSerialId.HasValue)
            {
                var existingSerial = await db.ProductSerials.SingleAsync(item => item.Id == existing.ProductSerialId.Value, cancellationToken);
                if (existingSerial.Status == ProductSerialStatus.Reserved)
                {
                    existingSerial.Status = ProductSerialStatus.InStock;
                    existingSerial.SalesInvoiceLineId = null;
                }
            }
        }

        foreach (var line in invoice.Lines.Where(item => item.ProductId.HasValue))
        {
            var input = requestedLines.GetValueOrDefault(line.Id);
            var quantity = input?.Quantity ?? line.Quantity;
            if (quantity <= 0m || quantity > line.Quantity)
                return BadRequest(new { message = $"Số lượng giữ cho {line.ProductName} không hợp lệ." });

            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {line.ProductId!.Value} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (!product.TrackInventory) continue;
            var reservedElsewhere = await db.SalesInventoryReservations
                .Where(item => item.ProductId == product.Id && item.SalesInvoiceId != invoice.Id && item.Status == SalesReservationStatus.Active)
                .SumAsync(item => item.Quantity, cancellationToken);
            if (product.StockQuantity - reservedElsewhere < quantity)
                return Conflict(new { message = $"Sản phẩm {product.Name} không đủ số lượng khả dụng để giữ hàng.", code = "insufficient_available_stock" });

            var serialNumbers = NormalizeSerialNumbers(input?.SerialNumbers);
            if (serialNumbers.Count > 0)
            {
                if (quantity != decimal.Truncate(quantity) || serialNumbers.Count != (int)quantity)
                    return BadRequest(new { message = $"Số serial của {product.Name} phải bằng số lượng giữ." });
                var serials = await db.ProductSerials
                    .Where(item => item.ProductId == product.Id && serialNumbers.Contains(item.SerialNumber))
                    .ToListAsync(cancellationToken);
                if (serials.Count != serialNumbers.Count || serials.Any(item => item.Status != ProductSerialStatus.InStock))
                    return Conflict(new { message = $"Có serial của {product.Name} không còn sẵn trong kho.", code = "serial_not_available" });
                foreach (var serial in serials)
                {
                    serial.Status = ProductSerialStatus.Reserved;
                    serial.SalesInvoiceLineId = line.Id;
                    var reservation = NewReservation(invoice, line, 1m, reservedAtUtc, request.Reason, serial.Id);
                    invoice.InventoryReservations.Add(reservation);
                    db.Entry(reservation).State = EntityState.Added;
                }
            }
            else
            {
                var reservation = NewReservation(invoice, line, quantity, reservedAtUtc, request.Reason, null);
                invoice.InventoryReservations.Add(reservation);
                db.Entry(reservation).State = EntityState.Added;
            }
        }

        TransitionSalesStatus(invoice, SalesOrderStatus.AwaitingDelivery, reservedAtUtc, request.Reason ?? "Giữ hàng chờ bàn giao");
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    [Authorize]
    [HttpPost("{id:guid}/deliver")]
    public async Task<ActionResult<SalesInvoiceDetails>> Deliver(
        Guid id,
        DeliverSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanPerform(Permissions.SalesDeliver, Permissions.InventoryManage)) return Forbid();
        var key = GetFinancialIdempotencyKey();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Nghiệp vụ bàn giao chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        if (key is null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sales-deliver:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(item => item.Lines)
            .Include(item => item.InventoryReservations)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        if (request.ConcurrencyToken.HasValue && (request.ConcurrencyToken != invoice.ConcurrencyToken ||
            await ArchivedInvoiceIds().ContainsAsync(id.ToString(), cancellationToken)))
            return Conflict(new { message = "Phiếu đã thay đổi hoặc đã lưu trữ. Mở lại để kiểm tra." });
        if (invoice.Type != SalesInvoiceType.Sale || invoice.SalesOrderStatus is not (SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery))
            return Conflict(new { message = "Chỉ đơn đã xác nhận và chưa bàn giao mới có thể xuất kho.", code = "invalid_sales_transition" });

        var deliveredAtUtc = (request.DeliveredAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var paymentState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
        var beforeDelivery = paymentState;
        var newPayments = request.Payments?.Where(item => item.Amount > 0m).ToList() ?? [];
        if (newPayments.Count > 0 && paymentState.SettledAmount + newPayments.Sum(item => item.Amount) > invoice.TotalAmount)
            return Conflict(new { message = "Khoản thu khi bàn giao vượt số tiền còn phải thu.", code = "payment_exceeds_outstanding" });
        if (newPayments.Count > 0)
        {
            paymentState = await financialPayments.PostSalesAsync(
                new FinancialSalesPaymentRequest(
                    invoice.Id,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    invoice.Number,
                    FinancialBusinessSource.Sale,
                    FinancialPaymentPurpose.ImmediatePayment,
                    newPayments.Select(ToFinancialDraft).ToList(),
                    $"{key}:payment",
                    HttpContext.TraceIdentifier),
                cancellationToken);
        }

        var outstanding = invoice.SalesOrderStatus == SalesOrderStatus.Returned
            ? 0m
            : Math.Max(0m, invoice.TotalAmount - paymentState.SettledAmount);
        if (outstanding > 0 && MissingContact(invoice))
            return BadRequest(new { message = "Cần bổ sung SĐT trước khi giao hàng còn nợ." });
        if (outstanding > 0m)
        {
            if (!CanDeliverWithDebt()) return Forbid();
            if (request.PaymentDueDateUtc is null)
                return BadRequest(new { message = "Bàn giao còn công nợ cần ngày đến hạn thanh toán." });
            if (string.IsNullOrWhiteSpace(request.DebtReason))
                return BadRequest(new { message = "Bàn giao còn công nợ cần lý do phê duyệt." });
            invoice.PaymentDueDateUtc = request.PaymentDueDateUtc.Value.ToUniversalTime();
            invoice.DeliveryDebtReason = request.DebtReason.Trim();
        }

        if (request.Lines != null && (request.Lines.Select(x => x.SalesInvoiceLineId).Distinct().Count() != request.Lines.Count ||
            request.Lines.Any(x => !invoice.Lines.Any(line => line.Id == x.SalesInvoiceLineId))))
            return BadRequest(new { message = "Danh sách dòng bàn giao không khớp." });
        var deliveryLines = request.Lines?.ToDictionary(item => item.SalesInvoiceLineId) ?? [];
        foreach (var line in invoice.Lines.Where(item => item.ProductId.HasValue))
        {
            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {line.ProductId!.Value} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (!product.TrackInventory) continue;
            var reservedElsewhere = await db.SalesInventoryReservations
                .Where(item => item.ProductId == product.Id && item.SalesInvoiceId != invoice.Id && item.Status == SalesReservationStatus.Active)
                .SumAsync(item => item.Quantity, cancellationToken);
            if (product.StockQuantity - reservedElsewhere < line.Quantity)
                return Conflict(new { message = $"Sản phẩm {product.Name} không đủ tồn khả dụng để bàn giao.", code = "insufficient_available_stock" });

            var serialNumbers = NormalizeSerialNumbers(deliveryLines.GetValueOrDefault(line.Id)?.SerialNumbers);
            var reservedSerialIds = invoice.InventoryReservations
                .Where(item => item.SalesInvoiceLineId == line.Id && item.Status == SalesReservationStatus.Active && item.ProductSerialId.HasValue)
                .Select(item => item.ProductSerialId!.Value)
                .ToList();
            var hasSerialInventory = await db.ProductSerials.AnyAsync(item =>
                item.ProductId == product.Id &&
                (item.Status == ProductSerialStatus.InStock || item.Status == ProductSerialStatus.Reserved),
                cancellationToken);
            List<ProductSerial> serials = [];
            if (serialNumbers.Count > 0)
            {
                serials = await db.ProductSerials.Where(item => item.ProductId == product.Id && serialNumbers.Contains(item.SerialNumber)).ToListAsync(cancellationToken);
            }
            else if (reservedSerialIds.Count > 0)
            {
                serials = await db.ProductSerials.Where(item => reservedSerialIds.Contains(item.Id)).ToListAsync(cancellationToken);
            }
            if (request.ConcurrencyToken.HasValue && !hasSerialInventory &&
                (serialNumbers.Count > 0 || await db.ProductSerials.AnyAsync(item => item.ProductId == product.Id, cancellationToken)))
                return Conflict(new { message = $"Kiểm tra lại serial của {product.Name} trước khi giao." });
            if (hasSerialInventory)
            {
                if (line.Quantity != decimal.Truncate(line.Quantity) || serials.Count != (int)line.Quantity)
                    return BadRequest(new { message = $"Hãy chọn đủ serial để bàn giao {product.Name}." });
                if (serials.Any(item => item.Status != ProductSerialStatus.InStock && !(item.Status == ProductSerialStatus.Reserved && reservedSerialIds.Contains(item.Id))))
                    return Conflict(new { message = $"Có serial của {product.Name} không còn hợp lệ để bàn giao.", code = "serial_not_available" });
                foreach (var serial in serials)
                {
                    serial.Status = ProductSerialStatus.Sold;
                    serial.SalesInvoiceLineId = line.Id;
                    serial.SoldAtUtc = deliveredAtUtc;
                }
                line.SerialNumbersJson = JsonSerializer.Serialize(serials.Select(item => item.SerialNumber).OrderBy(item => item));
            }

            product.StockQuantity -= line.Quantity;
            product.Availability = product.StockQuantity > 0m ? ProductAvailability.InStock : ProductAvailability.OutOfStock;
            product.ConcurrencyToken = Guid.NewGuid();
            db.StockMovements.Add(new StockMovement
            {
                CompanyId = invoice.CompanyId,
                ProductId = product.Id,
                Type = StockMovementType.Sale,
                Quantity = -line.Quantity,
                UnitCost = product.CostPrice,
                ReferenceType = nameof(SalesInvoice),
                ReferenceId = invoice.Id,
                Notes = invoice.Number,
                OccurredAtUtc = deliveredAtUtc
            });
        }

        foreach (var reservation in invoice.InventoryReservations.Where(item => item.Status == SalesReservationStatus.Active))
        {
            reservation.Status = SalesReservationStatus.Fulfilled;
            reservation.FulfilledAtUtc = deliveredAtUtc;
        }
        invoice.InventoryPostedAtUtc = deliveredAtUtc;
        invoice.DeliveredAtUtc = deliveredAtUtc;
        invoice.PaidAmount = paymentState.SettledAmount;
        invoice.Status = ResolveStatus(invoice.TotalAmount, paymentState.SettledAmount);
        TransitionSalesStatus(invoice, SalesOrderStatus.Delivered, deliveredAtUtc, outstanding > 0m ? invoice.DeliveryDebtReason! : "Bàn giao và xuất kho");
        await db.SaveChangesAsync(cancellationToken);
        await RecognizeSaleRevenueAsync(invoice, deliveredAtUtc, key, cancellationToken);

        if (invoice.CustomerId.HasValue)
        {
            var customer = await db.Customers.SingleAsync(item => item.Id == invoice.CustomerId.Value, cancellationToken);
            customer.TotalSpent += invoice.TotalAmount;
            customer.LastPurchaseAtUtc = deliveredAtUtc;
            await db.SaveChangesAsync(cancellationToken);
        }
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null && newPayments.Count > 0)
            await bot.Invoice(invoice, "Payment", cancellationToken, beforeDelivery);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("{id:guid}/financial-summary")]
    public async Task<ActionResult<SalesFinancialSummary>> GetFinancialSummary(Guid id, CancellationToken cancellationToken)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        var paymentState = await financialPayments.GetSalesAsync(id, cancellationToken);
        var revenueEvents = await db.RevenueEvents.AsNoTracking()
            .Where(item => item.SalesInvoiceId == id)
            .Select(item => new { item.EventType, item.Amount })
            .ToListAsync(cancellationToken);
        var revenue = FinancialInvariantCalculator.CalculateRevenue(
            revenueEvents.Where(item => item.EventType == RevenueEventType.Recognition).Sum(item => item.Amount),
            revenueEvents.Where(item => item.EventType == RevenueEventType.Adjustment).Sum(item => item.Amount),
            revenueEvents.Where(item => item.EventType == RevenueEventType.Reversal).Sum(item => item.Amount));
        var netTotal = await NetTotalAsync(invoice, cancellationToken);
        var outstanding = invoice.SalesOrderStatus == SalesOrderStatus.Cancelled ? 0m : Math.Max(0m, netTotal - paymentState.SettledAmount);
        return Ok(new SalesFinancialSummary(
            invoice.Id,
            netTotal,
            paymentState.SettledAmount,
            outstanding,
            paymentState.ScheduledAmount,
            revenue,
            invoice.SalesOrderStatus == SalesOrderStatus.Returned
                ? DocumentPaymentStatus.Refunded
                : ResolvePaymentStatus(netTotal, paymentState.SettledAmount),
            invoice.SalesOrderStatus,
            invoice.DeliveredAtUtc,
            invoice.PaymentDueDateUtc));
    }

    [Authorize(Policy = InvoiceEditPolicy)]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<SalesInvoiceDetails>> Update(
        Guid id,
        CreateSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.RepairStatus == RepairStatus.Stopped || GetRepairRequests(request).Any(r => r.Status == RepairStatus.Stopped))
            return BadRequest(new { message = "Dùng chức năng ngừng sửa để xử lý tiền và ghi lịch sử." });
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        await EnsureDefaultServiceTypesAsync(companyId, cancellationToken);
        await EnsureDefaultInstallmentProvidersAsync(companyId, cancellationToken);
        if (request.SaleWizard) return await UpdatePendingSaleAsync(id, request, cancellationToken);
        var activeServiceTypes = await db.ServiceTypes.Where(x => x.IsActive).ToDictionaryAsync(x => x.Id, cancellationToken);
        var defaultRepairTurnaroundDays = await db.Companies.AsNoTracking()
            .Where(x => x.Id == companyId)
            .Select(x => x.DefaultRepairTurnaroundDays)
            .SingleAsync(cancellationToken);
        var selectedInvoiceServiceTypeIds = new HashSet<Guid>();
        var invoice = await db.SalesInvoices
            .Include(x => x.Lines)
            .Include(x => x.InventoryReservations)
            .Include(x => x.Discounts)
            .Include(x => x.Payments)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes)
            .Include(x => x.ServiceTypes)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        if (ContactError(request, invoice) is { } contactIssue) return BadRequest(new { message = contactIssue });
        if (await ArchivedInvoiceIds().ContainsAsync(id.ToString(), cancellationToken))
            return Conflict(new { message = "Không sửa phiếu đã lưu trữ." });
        var previousPaidForBot = invoice.PaidAmount;
        if (!financialPayments.IsFinancialCoreWriter && invoice.Payments.Count != 0 && request.Payments.Count == 0)
            return Conflict(new { message = "Phiếu đã có thanh toán trên sổ cũ. Hãy kiểm tra lịch sử trước khi sửa để tránh mất khoản thu." });
        var wasReady = invoice.RepairStatus is RepairStatus.ReadyForReturn or RepairStatus.AwaitingPickup;
        // Mobile intake edits must never fall through to the legacy delete/rebuild path.
        if (request.IntakeEdit && (!financialPayments.IsFinancialCoreWriter || invoice.Type != SalesInvoiceType.Repair ||
            request.RepairEditToken == null || request.ExpectedRepairTotal == null || request.Payments.Count != 0))
            return Conflict(new { message = "Không thể cập nhật an toàn. Hãy mở lại phiếu và kiểm tra quyền chỉnh sửa." });
        if (invoice.RepairStatus is RepairStatus.Stopped or RepairStatus.Cancelled ||
            (invoice.RepairStatus == RepairStatus.Returned && await db.RepairStatusHistories.AnyAsync(h => h.RepairOrder.SalesInvoiceId == invoice.Id && h.ToStatus == RepairStatus.Stopped, cancellationToken)))
            return Conflict(new { message = "Phiếu đã ngừng sửa hoặc hủy, không thể sửa báo giá." });
        var financialIdempotencyKey = GetFinancialIdempotencyKey();
        if (financialPayments.IsFinancialCoreWriter && financialIdempotencyKey is null)
        {
            return BadRequest(new
            {
                message = "Yêu cầu cập nhật hóa đơn cần Idempotency-Key. Hãy tải lại trang và thử lưu lần nữa.",
                code = "idempotency_key_required"
            });
        }
        FinancialDocumentPaymentState? existingCoreState = null;
        if (financialPayments.IsFinancialCoreWriter)
        {
            existingCoreState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
            var hasPostedBusinessOperation =
                invoice.InventoryPostedAtUtc.HasValue ||
                invoice.RevenueRecognizedAtUtc.HasValue ||
                invoice.SalesOrderStatus is SalesOrderStatus.Delivered or SalesOrderStatus.Returned or SalesOrderStatus.Cancelled ||
                (invoice.Type == SalesInvoiceType.Repair && (invoice.RepairStatus is not (null or RepairStatus.Received) || invoice.Repairs.Any(x => x.Status != RepairStatus.Received) || request.RepairEditToken.HasValue));
            if (existingCoreState.SettledAmount > 0m || hasPostedBusinessOperation)
                return await UpdatePostedSalesOperationsAsync(invoice, request, existingCoreState, financialIdempotencyKey!, cancellationToken);
        }
        var financialEffectiveAtUtc = request.Payments
            .Where(item => item.Amount > 0m)
            .Select(item => item.PaidAtUtc ?? request.InvoiceDateUtc ?? invoice.InvoiceDateUtc)
            .Append(request.PaymentDueDateUtc ?? request.InvoiceDateUtc ?? invoice.InvoiceDateUtc)
            .Max()
            .ToUniversalTime();
        if (!financialPayments.IsFinancialCoreWriter)
        {
            var writeDecision = legacyFinancialWriteGuard.Check(financialEffectiveAtUtc, "cập nhật hóa đơn bằng luồng cũ");
            if (!writeDecision.IsAllowed)
                return Conflict(new { message = writeDecision.Message, code = writeDecision.Code });
        }
        if (request.Type != invoice.Type)
            return BadRequest(new { message = "Không thể đổi loại hóa đơn sau khi đã tạo." });
        if (!request.DeferContact && (string.IsNullOrWhiteSpace(request.CustomerName) || string.IsNullOrWhiteSpace(request.CustomerPhone)))
            return BadRequest(new { message = "Tên và số điện thoại khách hàng là bắt buộc." });
        var normalizedPhone = request.DeferContact ? "" : NormalizePhone(request.CustomerPhone);
        if (!request.DeferContact && normalizedPhone.Length < 8) return BadRequest(new { message = "Số điện thoại khách hàng không hợp lệ." });

        var installmentProviderName = Clean(request.InstallmentProvider);
        if (request.IsInstallment)
        {
            if (installmentProviderName is null)
                return BadRequest(new { message = "Hóa đơn trả góp cần chọn đơn vị trả góp." });
            installmentProviderName = await db.InstallmentProviders
                .Where(x => x.IsActive && x.Name == installmentProviderName)
                .Select(x => x.Name)
                .SingleOrDefaultAsync(cancellationToken);
            if (installmentProviderName is null)
                return BadRequest(new { message = "Đơn vị trả góp không tồn tại hoặc đã bị tắt." });
        }

        var (customer, customerError) = request.DeferContact ? ((Customer?)null, (string?)null) : await ResolveCustomerAsync(request.CustomerId, normalizedPhone, cancellationToken);
        if (customerError is not null) return BadRequest(new { message = customerError });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        FinancialDocumentRequestClaim? documentClaim = null;
        if (financialPayments.IsFinancialCoreWriter)
        {
            documentClaim = await financialPayments.BeginDocumentRequestAsync(
                $"sales-update:{invoice.Id:N}",
                financialIdempotencyKey!,
                request,
                cancellationToken);
            if (documentClaim.IsReplay)
            {
                await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await GetById(documentClaim.ResourceId!.Value, cancellationToken);
            }
        }
        if (financialPayments.IsFinancialCoreWriter && invoice.Type == SalesInvoiceType.Repair &&
            !await LockRepairEditAsync(invoice, request, cancellationToken))
            return Conflict(new { message = "Phiếu vừa được cập nhật. Hãy mở lại phiếu trước khi lưu." });
        var editStamp = bot == null ? null : new StaffBot.InvoiceEditStamp(invoice);
        var oldTotal = invoice.TotalAmount;
        var oldWasProcessed = IsRevenueEligible(invoice);
        var oldCustomer = invoice.CustomerId.HasValue
            ? await db.Customers.SingleOrDefaultAsync(x => x.Id == invoice.CustomerId.Value, cancellationToken)
            : null;
        if (!request.DeferContact && customer is null)
        {
            await CustomerProfiles.Lock(db, companyId, cancellationToken);
            if (await CustomerProfiles.Matches(db,normalizedPhone).AnyAsync(cancellationToken))
                return Conflict(new { message = "Số này vừa có hồ sơ. Tra cứu lại khách hàng." });
            customer = new Customer
            {
                CompanyId = companyId,
                Code = await NextCustomerCode(cancellationToken),
                FullName = request.CustomerName.Trim(),
                Phone = normalizedPhone,
                Email = Clean(request.CustomerEmail),
                Address = Clean(request.CustomerAddress),
                Notes = Clean(request.CustomerNotes)
            };
            db.Customers.Add(customer);
        }

        var oldProductLines = invoice.Lines.Where(x => x.ProductId.HasValue).ToList();
        var oldProductIds = oldProductLines.Select(x => x.ProductId!.Value).Distinct().ToList();
        var oldProducts = await db.Products.Where(x => oldProductIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var oldMovements = await db.StockMovements.Where(x =>
            x.ReferenceType == nameof(SalesInvoice) && x.ReferenceId == invoice.Id && x.Type == StockMovementType.Sale)
            .ToListAsync(cancellationToken);
        foreach (var oldMovement in oldMovements)
        {
            if (oldProducts.TryGetValue(oldMovement.ProductId, out var product) && product.TrackInventory)
            {
                product.StockQuantity += Math.Abs(oldMovement.Quantity);
                if (product.StockQuantity > 0) product.Availability = ProductAvailability.InStock;
            }
        }
        foreach (var reservation in invoice.InventoryReservations.Where(item => item.Status == SalesReservationStatus.Active))
        {
            reservation.Status = SalesReservationStatus.Released;
            reservation.ReleasedAtUtc = DateTimeOffset.UtcNow;
            reservation.Reason = "Giải phóng do chỉnh sửa đơn hàng";
            if (!reservation.ProductSerialId.HasValue) continue;
            var serial = await db.ProductSerials.SingleOrDefaultAsync(
                item => item.Id == reservation.ProductSerialId.Value,
                cancellationToken);
            if (serial?.Status == ProductSerialStatus.Reserved)
            {
                serial.Status = ProductSerialStatus.InStock;
                serial.SalesInvoiceLineId = null;
            }
        }
        var customerId = customer?.Id;
        var oldCustomerId = oldCustomer?.Id;
        db.StockMovements.RemoveRange(oldMovements);
        db.SalesInvoiceLines.RemoveRange(invoice.Lines);
        await RestoreVoucherUsageAsync(invoice, cancellationToken);
        db.SalesDiscountLines.RemoveRange(invoice.Discounts);
        if (!financialPayments.IsFinancialCoreWriter)
            db.SalesPayments.RemoveRange(invoice.Payments);
        db.SalesInvoiceServiceTypes.RemoveRange(invoice.ServiceTypes);
        db.RepairOrderServiceTypes.RemoveRange(invoice.Repairs.SelectMany(x => x.ServiceTypes));
        invoice.Lines.Clear();
        invoice.Discounts.Clear();
        if (!financialPayments.IsFinancialCoreWriter)
            invoice.Payments.Clear();
        invoice.ServiceTypes.Clear();
        if (invoice.Repairs.Count > 0) db.RepairOrders.RemoveRange(invoice.Repairs);
        invoice.Repairs.Clear();
        // Persist soft deletes first so replacing a service link does not violate the filtered unique indexes.
        await db.SaveChangesAsync(cancellationToken);
        // Start the rebuild with a clean relationship snapshot. Otherwise EF can classify new repair-service
        // links as orphans because the previous required children were removed in the same tracked graph.
        db.ChangeTracker.Clear();
        invoice = await db.SalesInvoices.SingleAsync(x => x.Id == id, cancellationToken);
        customer = customerId == null ? null : await db.Customers.SingleAsync(x => x.Id == customerId, cancellationToken);
        oldCustomer = oldCustomerId switch
        {
            null => null,
            var value when value == customerId => customer,
            var value => await db.Customers.SingleOrDefaultAsync(x => x.Id == value, cancellationToken)
        };
        invoice.CustomerId = customer?.Id;
        invoice.CustomerName = ContactName(request);
        invoice.CustomerPhone = customer?.Phone;
        invoice.CustomerEmail = Clean(request.CustomerEmail) ?? customer?.Email;
        invoice.CustomerAddress = Clean(request.CustomerAddress) ?? customer?.Address;
        invoice.InvoiceDateUtc = (request.InvoiceDateUtc ?? invoice.InvoiceDateUtc).ToUniversalTime();
        invoice.ExpectedReturnAtUtc = request.Type == SalesInvoiceType.Repair
            ? request.ExpectedReturnAtUtc?.ToUniversalTime() ?? invoice.ExpectedReturnAtUtc ?? invoice.InvoiceDateUtc.AddDays(defaultRepairTurnaroundDays)
            : null;
        invoice.RepairStatus = request.Type == SalesInvoiceType.Repair
            ? NormalizeProcessingStatus(request.RepairStatus ?? invoice.RepairStatus)
            : null;
        invoice.IsInstallment = request.IsInstallment;
        invoice.InstallmentProvider = installmentProviderName;
        invoice.InstallmentReference = Clean(request.InstallmentReference);
        invoice.InstallmentPaymentAccountId = request.IsInstallment ? request.InstallmentPaymentAccountId : null;
        invoice.InstallmentPaymentAccount = null;
        invoice.PaymentDueDateUtc = request.PaymentDueDateUtc?.ToUniversalTime();
        invoice.Notes = Clean(request.Notes);
        invoice.PrintNotes = Clean(request.PrintNotes);
        invoice.PromotionId = null;
        invoice.PromotionName = null;
        invoice.PromotionDiscountAmount = 0;
        invoice.VoucherId = null;
        invoice.VoucherCode = null;
        invoice.VoucherDiscountAmount = 0;

        if (!TryAddServiceTypeIds(request.ServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out var serviceTypeError))
            return BadRequest(new { message = serviceTypeError });

        var rebuiltSubtotal = 0m;
        if (request.Type == SalesInvoiceType.Repair)
        {
            var repairRequests = GetRepairRequests(request);
            if (repairRequests.Count == 0)
                return BadRequest(new { message = "Phiếu tiếp nhận cần ít nhất một máy sửa chữa." });
            foreach (var repairRequest in repairRequests)
            {
                if (string.IsNullOrWhiteSpace(repairRequest.DeviceModel))
                    return BadRequest(new { message = "Mỗi máy cần có model." });
                var repairServices = GetRepairServices(repairRequest);
                if (repairServices.Any(x => x.Amount < 0))
                    return BadRequest(new { message = $"Giá dịch vụ cho máy {repairRequest.DeviceModel} không hợp lệ." });
                var repairServiceTypeIds = repairServices.Select(x => x.ServiceTypeId).Distinct().ToList();
                if (repairServiceTypeIds.Count > 0 && !TryAddServiceTypeIds(repairServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out serviceTypeError))
                    return BadRequest(new { message = serviceTypeError });
                var repairTotal = repairServices.Sum(x => x.Amount);
                rebuiltSubtotal += repairTotal;
                var repairStatus = invoice.RepairStatus ?? RepairStatus.Received;
                var repair = new RepairOrder
                {
                    CompanyId = companyId,
                    SalesInvoiceId = invoice.Id,
                    DeviceModel = repairRequest.DeviceModel.Trim(),
                    SerialNumber = Clean(repairRequest.SerialNumber),
                    Accessories = Clean(repairRequest.Accessories),
                    DeviceCondition = Clean(repairRequest.DeviceCondition) ?? string.Empty,
                    CustomerRequest = Clean(repairRequest.CustomerRequest) ?? string.Empty,
                    TechnicianAssessment = Clean(repairRequest.TechnicianAssessment),
                    EstimatedCost = repairTotal,
                    ExpectedReturnAtUtc = repairRequest.ExpectedReturnAtUtc?.ToUniversalTime() ?? invoice.ExpectedReturnAtUtc,
                    Status = repairStatus,
                    ReceivedAtUtc = invoice.InvoiceDateUtc,
                    Notes = Clean(repairRequest.Notes)
                };
                repair.StatusHistory.Add(new RepairStatusHistory
                {
                    CompanyId = companyId,
                    ToStatus = repairStatus,
                    ChangedAtUtc = invoice.InvoiceDateUtc,
                    Reason = "Cập nhật thông tin tiếp nhận"
                });
                foreach (var service in repairServices)
                    db.RepairOrderServiceTypes.Add(new RepairOrderServiceType
                    {
                        CompanyId = companyId,
                        RepairOrderId = repair.Id,
                        ServiceTypeId = service.ServiceTypeId,
                        Notes = Clean(service.Notes),
                        WarrantyPeriod = Clean(service.WarrantyPeriod) ?? "3 tháng",
                        Amount = service.Amount
                    });
                db.RepairOrders.Add(repair);
                db.SalesInvoiceLines.Add(new SalesInvoiceLine
                {
                    CompanyId = companyId,
                    SalesInvoiceId = invoice.Id,
                    ProductName = $"Sửa chữa {repairRequest.DeviceModel.Trim()}",
                    Sku = "DICH-VU-SUA-CHUA",
                    Quantity = 1,
                    UnitName = "Dịch vụ",
                    WarrantyPeriod = "Không BH",
                    UnitPrice = repairTotal,
                    LineTotal = repairTotal,
                    Notes = Clean(repairRequest.DeviceCondition)
                });
            }
        }
        if (request.Type == SalesInvoiceType.Sale && request.Lines.Count == 0)
            return BadRequest(new { message = "Hóa đơn cần ít nhất một sản phẩm hoặc dịch vụ." });

        if (request.Lines.Count > 0)
        {
            var requestedProductIds = request.Lines.Where(x => x.ProductId.HasValue).Select(x => x.ProductId!.Value).Distinct().ToList();
            var products = await db.Products.Where(x => requestedProductIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
            foreach (var lineRequest in request.Lines)
            {
                if (lineRequest.Quantity <= 0 || lineRequest.UnitPrice < 0)
                    return BadRequest(new { message = "Số lượng hoặc đơn giá không hợp lệ." });
                Product? product = null;
                if (lineRequest.ProductId.HasValue && !products.TryGetValue(lineRequest.ProductId.Value, out product))
                    return BadRequest(new { message = "Có sản phẩm không còn tồn tại trong hệ thống." });
                if (product is null && string.IsNullOrWhiteSpace(lineRequest.ProductName))
                    return BadRequest(new { message = "Tên dòng dịch vụ/sản phẩm không được để trống." });
                if (product?.TrackInventory == true && product.StockQuantity < lineRequest.Quantity)
                    return BadRequest(new { message = $"Sản phẩm {product.Name} chỉ còn {product.StockQuantity:n0}." });
                var lineDiscount = Math.Clamp(lineRequest.DiscountAmount, 0, lineRequest.Quantity * lineRequest.UnitPrice);
                rebuiltSubtotal += lineRequest.Quantity * lineRequest.UnitPrice - lineDiscount;
                db.SalesInvoiceLines.Add(new SalesInvoiceLine
                {
                    CompanyId = companyId,
                    SalesInvoiceId = invoice.Id,
                    ProductId = product?.Id,
                    Sku = product?.Sku ?? "DICH-VU",
                    ProductName = product?.Name ?? lineRequest.ProductName!.Trim(),
                    Quantity = lineRequest.Quantity,
                    UnitName = product?.Unit ?? lineRequest.UnitName?.Trim() ?? "Cái",
                    WarrantyPeriod = Clean(lineRequest.WarrantyPeriod) ?? "3 tháng",
                    UnitPrice = lineRequest.UnitPrice,
                    DiscountAmount = lineDiscount,
                    LineTotal = SalePricing.LineNet(lineRequest.Quantity, lineRequest.UnitPrice, lineDiscount),
                    Notes = Clean(lineRequest.Notes)
                });
                var lineServiceTypeIds = lineRequest.ServiceTypeIds?.Distinct().ToList() ?? [];
                if (lineServiceTypeIds.Count == 0 && product is not null)
                {
                    var automaticCode = DetectProductServiceTypeCode(product.Name, product.CategoryName);
                    var automaticType = activeServiceTypes.Values.FirstOrDefault(x => x.Code == automaticCode);
                    if (automaticType is not null) lineServiceTypeIds.Add(automaticType.Id);
                }
                if (!TryAddServiceTypeIds(lineServiceTypeIds, activeServiceTypes, selectedInvoiceServiceTypeIds, out serviceTypeError))
                    return BadRequest(new { message = serviceTypeError });
                if (product?.TrackInventory == true && invoice.SalesOrderStatus == SalesOrderStatus.Delivered)
                {
                    product.StockQuantity -= lineRequest.Quantity;
                    if (product.StockQuantity <= 0) product.Availability = ProductAvailability.OutOfStock;
                    db.StockMovements.Add(new StockMovement
                    {
                        CompanyId = companyId,
                        ProductId = product.Id,
                        Type = StockMovementType.Sale,
                        Quantity = -lineRequest.Quantity,
                        UnitCost = product.CostPrice,
                        ReferenceType = nameof(SalesInvoice),
                        ReferenceId = invoice.Id,
                        Notes = invoice.Number,
                        OccurredAtUtc = invoice.InvoiceDateUtc
                    });
                }
            }
        }

        foreach (var serviceTypeId in selectedInvoiceServiceTypeIds)
            db.SalesInvoiceServiceTypes.Add(new SalesInvoiceServiceType
            {
                CompanyId = companyId,
                SalesInvoiceId = invoice.Id,
                ServiceTypeId = serviceTypeId
            });

        if (invoice.Type == SalesInvoiceType.Repair) invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.Subtotal = rebuiltSubtotal;
        var now = DateTimeOffset.UtcNow;
        var discountError = await ApplyDiscountsAsync(invoice, request, now, cancellationToken);
        if (discountError is not null) return BadRequest(new { message = discountError });

        if (invoice.IsInstallment && request.Payments.Any(x => x.Amount > 0 && x.Method != PaymentMethod.Cash))
            return BadRequest(new { message = "Hóa đơn trả góp chỉ nhập khoản tiền mặt khách trả trước. Phần còn lại được tự động phân bổ vào tài khoản ngân hàng đã chọn." });

        var paymentAccountIds = request.Payments.Where(x => x.Method == PaymentMethod.BankTransfer && x.PaymentAccountId.HasValue).Select(x => x.PaymentAccountId!.Value).Distinct().ToList();
        var paymentAccounts = await db.PaymentAccounts.Where(x => paymentAccountIds.Contains(x.Id) && x.IsActive && x.AccountType != FinancialAccountType.Cash).ToDictionaryAsync(x => x.Id, cancellationToken);
        var immediatePaymentTotal = 0m;
        foreach (var paymentRequest in request.Payments.Where(x => x.Amount > 0))
        {
            PaymentAccount? account = null;
            if (paymentRequest.Method == PaymentMethod.BankTransfer)
            {
                if (!paymentRequest.PaymentAccountId.HasValue || !paymentAccounts.TryGetValue(paymentRequest.PaymentAccountId.Value, out account))
                    return BadRequest(new { message = "Mỗi khoản chuyển khoản phải chọn tài khoản ngân hàng nhận tiền." });
            }
            if (!financialPayments.IsFinancialCoreWriter)
            {
                db.SalesPayments.Add(new SalesPayment
                {
                    CompanyId = companyId,
                    SalesInvoiceId = invoice.Id,
                    Method = paymentRequest.Method,
                    PaymentAccountId = account?.Id,
                    PaymentAccount = account,
                    Amount = paymentRequest.Amount,
                    PaidAtUtc = (paymentRequest.PaidAtUtc ?? invoice.InvoiceDateUtc).ToUniversalTime(),
                    IsScheduled = false,
                    Reference = Clean(paymentRequest.Reference),
                    Notes = Clean(paymentRequest.Notes)
                });
            }
            immediatePaymentTotal += paymentRequest.Amount;
        }
        invoice.PaidAmount = financialPayments.IsFinancialCoreWriter ? 0m : immediatePaymentTotal;
        if (immediatePaymentTotal > invoice.TotalAmount)
            return BadRequest(new { message = "Số tiền đã nhận không được lớn hơn tổng hóa đơn." });
        if (request.DeferContact && IsRevenueEligible(invoice) && immediatePaymentTotal < invoice.TotalAmount)
            return BadRequest(new { message = "Cần bổ sung SĐT trước khi ghi nợ." });
        var requiresImmediateSettlement = (invoice.Type == SalesInvoiceType.Sale &&
                (invoice.SalesOrderStatus is null or SalesOrderStatus.Delivered) &&
                request.SettlementMode == SalesSettlementMode.FullPayment) ||
            invoice.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned;
        if (requiresImmediateSettlement && !invoice.IsInstallment && immediatePaymentTotal != invoice.TotalAmount)
            return BadRequest(new { message = "Thanh toán trực tiếp phải được phân bổ đủ 100% giá trị hóa đơn." });
        if (invoice.IsInstallment && immediatePaymentTotal <= 0)
            return BadRequest(new { message = "Hóa đơn trả góp cần nhập số tiền mặt khách trả trước." });
        if (invoice.IsInstallment && immediatePaymentTotal >= invoice.TotalAmount)
            return BadRequest(new { message = "Tiền trả trước phải nhỏ hơn tổng hóa đơn trả góp." });
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount)
        {
            if (!invoice.InstallmentPaymentAccountId.HasValue)
                return BadRequest(new { message = "Hóa đơn trả góp cần chọn tài khoản ngân hàng sẽ nhận tiền góp." });
            invoice.InstallmentPaymentAccount = await db.PaymentAccounts.SingleOrDefaultAsync(
                x => x.Id == invoice.InstallmentPaymentAccountId.Value && x.IsActive && x.AccountType != FinancialAccountType.Cash,
                cancellationToken);
            if (invoice.InstallmentPaymentAccount is null)
                return BadRequest(new { message = "Tài khoản ngân hàng nhận tiền góp không còn hoạt động." });
        }
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount && invoice.PaymentDueDateUtc is null)
            return BadRequest(new { message = "Hóa đơn trả góp cần ngày dự kiến nhận phần tiền còn lại." });
        if (invoice.IsInstallment && immediatePaymentTotal < invoice.TotalAmount && !financialPayments.IsFinancialCoreWriter)
        {
            var scheduledAmount = invoice.TotalAmount - immediatePaymentTotal;
            db.SalesPayments.Add(new SalesPayment
            {
                CompanyId = companyId,
                SalesInvoiceId = invoice.Id,
                Method = PaymentMethod.BankTransfer,
                PaymentAccountId = invoice.InstallmentPaymentAccountId,
                PaymentAccount = invoice.InstallmentPaymentAccount,
                Amount = scheduledAmount,
                PaidAtUtc = invoice.PaymentDueDateUtc!.Value,
                IsScheduled = true,
                Reference = Clean(invoice.InstallmentReference),
                Notes = string.IsNullOrWhiteSpace(invoice.InstallmentProvider)
                    ? "Khoản tiền góp dự kiến"
                    : $"Đơn vị trả góp: {invoice.InstallmentProvider}"
            });
            invoice.PaidAmount += scheduledAmount;
        }
        invoice.Status = ResolveStatus(invoice.TotalAmount, immediatePaymentTotal);

        var newContribution = IsRevenueEligible(invoice) ? invoice.TotalAmount : 0;
        var oldContribution = oldWasProcessed ? oldTotal : 0;
        if (customer != null && oldCustomer?.Id == customer.Id)
            customer.TotalSpent = Math.Max(0, customer.TotalSpent - oldContribution) + newContribution;
        else
        {
            if (oldCustomer is not null) oldCustomer.TotalSpent = Math.Max(0, oldCustomer.TotalSpent - oldContribution);
            if (customer != null) customer.TotalSpent += newContribution;
        }
        if (customer != null && IsRevenueEligible(invoice)) customer.LastPurchaseAtUtc = invoice.DeliveredAtUtc ?? invoice.InvoiceDateUtc;
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        if (financialPayments.IsFinancialCoreWriter)
        {
            var state = await financialPayments.PostSalesAsync(
                new FinancialSalesPaymentRequest(
                    invoice.Id,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    invoice.Number,
                    invoice.Type == SalesInvoiceType.Repair
                        ? FinancialBusinessSource.Repair
                        : FinancialBusinessSource.Sale,
                    invoice.IsInstallment || invoice.SalesOrderStatus is not (null or SalesOrderStatus.Delivered)
                        ? FinancialPaymentPurpose.Deposit
                        : FinancialPaymentPurpose.ImmediatePayment,
                    request.Payments
                        .Where(item => item.Amount > 0m)
                        .Select(ToFinancialDraft)
                        .ToList(),
                    financialIdempotencyKey ?? $"sales-update-no-payment:{invoice.Id:N}",
                    HttpContext.TraceIdentifier),
                cancellationToken);
            await ReplaceCoreInstallmentScheduleAsync(
                invoice,
                installmentProviderName,
                state.SettledAmount,
                cancellationToken);
            invoice.PaidAmount = state.SettledAmount;
            invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
            await db.SaveChangesAsync(cancellationToken);
        }
        if (invoice.Type == SalesInvoiceType.Repair && request.ExpectedRepairTotal.HasValue && request.ExpectedRepairTotal != invoice.TotalAmount)
            return Conflict(new { message = "Tổng tiền chưa khớp. Phiếu chưa được lưu." });
        if (documentClaim is not null)
            await financialPayments.CompleteDocumentRequestAsync(documentClaim.Id, invoice.Id, cancellationToken);
        if (bot != null && !wasReady && invoice.RepairStatus is (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn))
            await bot.Invoice(invoice, "Ready", cancellationToken, selection: invoice.Repairs.Select(r => r.Id));
        if (bot != null && invoice.PaidAmount > previousPaidForBot)
            await bot.Invoice(invoice, "Payment", cancellationToken, existingCoreState);
        else if (bot != null && editStamp != null && editStamp.Change(invoice) is { } edit &&
            (wasReady || invoice.RepairStatus is not (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn)))
            await bot.Edited(invoice, documentClaim?.Id.ToString() ?? invoice.UpdatedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture),
                edit, cancellationToken, editStamp.Paid);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        var refreshed = await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Lines)
            .Include(x => x.Discounts)
            .Include(x => x.Payments).ThenInclude(x => x.PaymentAccount)
            .Include(x => x.InstallmentPaymentAccount)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .Include(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .SingleAsync(x => x.Id == id, cancellationToken);
        return Ok(await ToDetailsAsync(refreshed, cancellationToken));
    }

    private async Task<ActionResult<SalesInvoiceDetails>> UpdatePostedSalesOperationsAsync(
        SalesInvoice invoice,
        CreateSalesInvoiceRequest request,
        FinancialDocumentPaymentState state,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (invoice.Type != SalesInvoiceType.Repair || request.Type != invoice.Type)
        {
            return Conflict(new
            {
                message = "Hóa đơn bán hàng đã ghi sổ chỉ được thay đổi qua nghiệp vụ điều chỉnh riêng.",
                code = "posted_financial_records_are_immutable"
            });
        }

        var requestedPayments = request.Payments.Where(item => item.Amount > 0m).Sum(item => item.Amount);
        var requestedRepairs = GetRepairRequests(request);
        if (request.CustomerId != invoice.CustomerId ||
            request.IsInstallment != invoice.IsInstallment ||
            (requestedPayments != 0m && requestedPayments < state.SettledAmount) ||
            requestedRepairs.Count < invoice.Repairs.Count)
        {
            return Conflict(new
            {
                message = "Không thể thay đổi khách hàng, xóa máy đã tiếp nhận, hình thức trả góp hoặc giảm khoản đã thu trên phiếu này.",
                code = "posted_financial_shape_changed"
            });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync(
            $"sales-update:{invoice.Id:N}",
            idempotencyKey,
            request,
            cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(claim.ResourceId!.Value, cancellationToken);
        }

        if (!await LockRepairEditAsync(invoice, request, cancellationToken))
            return Conflict(new { message = "Phiếu vừa được cập nhật. Hãy mở lại phiếu để kiểm tra trước khi lưu." });
        state = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
        var beforeEditPayment = state;
        var editStamp = bot == null ? null : new StaffBot.InvoiceEditStamp(invoice);
        var wasReady = invoice.RepairStatus is RepairStatus.ReadyForReturn or RepairStatus.AwaitingPickup;
        var quoteError = await UpdateRepairQuoteAsync(invoice, request, state, cancellationToken);
        if (quoteError != null) return Conflict(new { message = quoteError, code = "repair_quote_conflict" });
        var additionalPayments = GetAdditionalRepairPayments(request.Payments, state.Items);
        var additionalAmount = additionalPayments.Sum(item => item.Amount);
        if (state.SettledAmount + additionalAmount > invoice.TotalAmount)
        {
            return Conflict(new
            {
                message = "Khoản thu mới vượt số tiền còn phải thu của phiếu sửa chữa.",
                code = "payment_exceeds_outstanding"
            });
        }
        if (additionalPayments.Count > 0)
        {
            state = await financialPayments.PostSalesAsync(
                new FinancialSalesPaymentRequest(
                    invoice.Id,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    invoice.Number,
                    FinancialBusinessSource.Repair,
                    FinancialPaymentPurpose.DebtCollection,
                    additionalPayments.Select(ToFinancialDraft).ToList(),
                    $"{idempotencyKey}:payment",
                    HttpContext.TraceIdentifier),
                cancellationToken);
            invoice.PaidAmount = state.SettledAmount;
            invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
        }

        invoice.ConcurrencyToken = Guid.NewGuid();
        // Legacy single-machine clients submit workflow status along with the quote.
        if (invoice.Repairs.Count == 1 && request.RepairEditToken == null &&
            request.RepairStatus is { } target && target != invoice.RepairStatus &&
            invoice.RepairStatus is not (RepairStatus.Delivered or RepairStatus.Returned))
        {
            invoice.RepairStatus = NormalizeProcessingStatus(target);
            TransitionRepairStatus(invoice.Repairs.Single(), target, DateTimeOffset.UtcNow, "Cập nhật phiếu", currentUser.UserId);
        }
        if (invoice.Repairs.Count > 1)
            invoice.RepairStatus = ResolveAggregateRepairStatus(invoice.Repairs);
        if (User.IsInRole(SystemRoles.Administrator) && request.InvoiceDateUtc is {} revisedDate)
        {
            if (revisedDate > DateTimeOffset.UtcNow) return BadRequest(new { message = "Ngày lập không hợp lệ." });
            invoice.InvoiceDateUtc = revisedDate.ToUniversalTime();
        }
        var dueChanged = request.ExpectedReturnAtUtc != invoice.ExpectedReturnAtUtc;
        invoice.ExpectedReturnAtUtc = request.ExpectedReturnAtUtc?.ToUniversalTime() ?? invoice.ExpectedReturnAtUtc;
        invoice.Notes = Clean(request.Notes);
        invoice.PrintNotes = Clean(request.PrintNotes);
        foreach (var repair in invoice.Repairs)
        {
            if (repair.Status is RepairStatus.Delivered or RepairStatus.Returned || request.ExpectedReturnAtUtc == null || (request.IntakeEdit && !dueChanged)) continue;
            repair.ExpectedReturnAtUtc = invoice.ExpectedReturnAtUtc;
        }
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        var saved = await db.SalesInvoices.AsNoTracking().Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes)
            .SingleAsync(x => x.Id == invoice.Id, cancellationToken);
        if (saved.Repairs.Count != requestedRepairs.Count || saved.TotalAmount != invoice.TotalAmount || saved.Notes != invoice.Notes ||
            requestedRepairs.Any(input => !saved.Repairs.Any(machine =>
                (input.Id == null || machine.Id == input.Id) && MatchesQuote(machine, GetRepairServices(input)))))
            return Conflict(new { message = "Dữ liệu sau khi lưu chưa khớp. Đã hủy thay đổi, vui lòng kiểm tra lại phiếu." });
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null && !wasReady && invoice.RepairStatus is (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn))
            await bot.Invoice(invoice, "Ready", cancellationToken, selection: invoice.Repairs.Select(r => r.Id));
        if (bot != null && additionalAmount > 0)
            await bot.Invoice(invoice, "Payment", cancellationToken, beforeEditPayment);
        else if (bot != null && editStamp != null && editStamp.Change(invoice) is { } edit &&
            (wasReady || invoice.RepairStatus is not (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn)))
            await bot.Edited(invoice, claim.Id.ToString(), edit, cancellationToken, beforeEditPayment.SettledAmount);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetById(invoice.Id, cancellationToken);
    }

    private static List<CreateSalesPaymentRequest> GetAdditionalRepairPayments(
        IReadOnlyList<CreateSalesPaymentRequest> requestedPayments,
        IReadOnlyList<FinancialDocumentPaymentItem> existingItems)
    {
        if (requestedPayments.Count == 0) return [];
        var existing = existingItems
            .Where(item => !item.IsScheduled && !item.IsRefund)
            .GroupBy(item =>
            {
                var method = ToLegacyPaymentMethod(item.Method);
                return (Method: method, FinancialAccountId: method == PaymentMethod.BankTransfer ? item.FinancialAccountId : null);
            })
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Amount));
        var result = new List<CreateSalesPaymentRequest>();
        foreach (var requested in requestedPayments.Where(item => item.Amount > 0m))
        {
            var accountId = requested.Method == PaymentMethod.BankTransfer ? requested.PaymentAccountId : null;
            var key = (requested.Method, accountId);
            var covered = Math.Min(requested.Amount, existing.GetValueOrDefault(key));
            if (covered > 0m) existing[key] -= covered;
            var additional = requested.Amount - covered;
            if (additional > 0m) result.Add(requested with { Amount = additional });
        }

        if (existing.Values.Any(amount => amount > 0m))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Các khoản thanh toán đã ghi sổ phải được giữ nguyên khi cập nhật phiếu sửa chữa.");
        }
        return result;
    }

    private static PaymentMethod ToLegacyPaymentMethod(FinancialPaymentMethod method) => method switch
    {
        FinancialPaymentMethod.Cash => PaymentMethod.Cash,
        FinancialPaymentMethod.BankTransfer => PaymentMethod.BankTransfer,
        _ => throw new FinancialServiceException(
            FinancialErrorCodes.ValidationFailed,
            "Phương thức thanh toán hiện có không thể cập nhật từ biểu mẫu phiếu sửa chữa.")
    };

    [Authorize]
    [HttpPost("{id:guid}/repairs/diagnose")]
    public Task<ActionResult<SalesInvoiceDetails>> DiagnoseRepair(
        Guid id,
        RepairWorkflowRequest request,
        CancellationToken cancellationToken) =>
        TransitionRepairAsync(id, request, RepairStatus.Diagnosing, Permissions.RepairDiagnose, cancellationToken);

    [Authorize]
    [HttpPost("{id:guid}/repairs/quote")]
    public Task<ActionResult<SalesInvoiceDetails>> QuoteRepair(
        Guid id,
        RepairWorkflowRequest request,
        CancellationToken cancellationToken) =>
        TransitionRepairAsync(id, request, RepairStatus.AwaitingCustomerApproval, Permissions.RepairQuote, cancellationToken);

    [Authorize]
    [HttpPost("{id:guid}/repairs/approve")]
    public Task<ActionResult<SalesInvoiceDetails>> ApproveRepair(
        Guid id,
        RepairWorkflowRequest request,
        CancellationToken cancellationToken) =>
        TransitionRepairAsync(id, request, RepairStatus.Repairing, Permissions.RepairApprove, cancellationToken);

    [Authorize]
    [HttpPost("{id:guid}/repairs/complete")]
    public Task<ActionResult<SalesInvoiceDetails>> CompleteRepair(
        Guid id,
        RepairWorkflowRequest request,
        CancellationToken cancellationToken) =>
        TransitionRepairAsync(id, request, RepairStatus.AwaitingPickup, Permissions.RepairComplete, cancellationToken);

    [Authorize]
    [HttpPost("{id:guid}/repairs/start")]
    public Task<ActionResult<SalesInvoiceDetails>> StartRepair(Guid id, RepairWorkflowRequest request, CancellationToken ct) =>
        TransitionRepairAsync(id, request, RepairStatus.InProgress, Permissions.RepairDiagnose, ct);

    [Authorize(Policy = InvoiceEditPolicy)]
    [HttpPost("{id:guid}/repairs/note")]
    public Task<ActionResult<SalesInvoiceDetails>> AddRepairNote(Guid id, RepairWorkflowRequest request, CancellationToken ct) =>
        TransitionRepairAsync(id, request, null, Permissions.SalesManage, ct);

    private async Task<ActionResult<SalesInvoiceDetails>> TransitionRepairAsync(
        Guid id,
        RepairWorkflowRequest request,
        RepairStatus? target,
        string permission,
        CancellationToken cancellationToken)
    {
        if (!CanPerform(permission, Permissions.SalesManage)) return Forbid();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Quy trình sửa chữa mới chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        var key = GetFinancialIdempotencyKey();
        if (key is null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (request.Reason?.Trim().Length > 1000 || (target is null && string.IsNullOrWhiteSpace(request.Reason)))
            return BadRequest(new { message = "Ghi chú cần có nội dung và tối đa 1.000 ký tự." });
        var claim = await financialPayments.BeginDocumentRequestAsync($"repair-{target?.ToString() ?? "note"}:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(item => item.Repairs).ThenInclude(item => item.StatusHistory)
            .SingleOrDefaultAsync(cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.Type != SalesInvoiceType.Repair)
            return BadRequest(new { message = "Chứng từ không phải phiếu sửa chữa." });

        if (await ArchivedInvoiceIds().ContainsAsync(id.ToString(), cancellationToken))
            return Conflict(new { message = "Không sửa phiếu đã lưu trữ." });
        var selectedIds = request.RepairOrderIds?.Distinct().ToHashSet() ?? [];
        var repairs = selectedIds.Count == 0
            ? invoice.Repairs.ToList()
            : invoice.Repairs.Where(item => selectedIds.Contains(item.Id)).ToList();
        if (repairs.Count == 0 || (selectedIds.Count > 0 && repairs.Count != selectedIds.Count))
            return BadRequest(new { message = "Danh sách máy sửa chữa không hợp lệ." });

        var effectiveAtUtc = (request.EffectiveAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        foreach (var repair in repairs)
        {
            if (target is null)
            {
                if (repair.Status is not (RepairStatus.Diagnosing or RepairStatus.Quoted or RepairStatus.AwaitingCustomerApproval
                    or RepairStatus.InProgress or RepairStatus.Repairing or RepairStatus.AwaitingParts or RepairStatus.RepairCompleted))
                    return Conflict(new { message = "Máy không còn ở giai đoạn đang sửa. Hãy tải lại phiếu." });
                db.RepairStatusHistories.Add(new RepairStatusHistory
                {
                    CompanyId = repair.CompanyId, RepairOrderId = repair.Id,
                    FromStatus = repair.Status, ToStatus = repair.Status,
                    ChangedAtUtc = DateTimeOffset.UtcNow, TechnicianUserId = currentUser.UserId, Reason = request.Reason!.Trim()
                });
                continue;
            }
            if (!CanTransitionRepair(repair.Status, target.Value))
                return Conflict(new { message = $"Máy {repair.DeviceModel} không thể chuyển từ {repair.Status} sang {target}.", code = "invalid_repair_transition" });
            if (!string.IsNullOrWhiteSpace(request.TechnicianAssessment))
                repair.TechnicianAssessment = request.TechnicianAssessment.Trim();
            TransitionRepairStatus(repair, target.Value, effectiveAtUtc, request.Reason, currentUser.UserId);
        }

        if (target.HasValue) invoice.RepairStatus = ResolveAggregateRepairStatus(invoice.Repairs);
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null && target is (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn))
            await bot.Invoice(invoice, "Ready", cancellationToken, selection: repairs.Select(r => r.Id), effective: effectiveAtUtc);
        else if (bot != null)
            await bot.Edited(invoice, claim.Id.ToString(), target == null ? StaffBot.EditCategory.Note : StaffBot.EditCategory.Status,
                cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    [Authorize]
    [HttpPost("{id:guid}/repairs/deliver")]
    public async Task<ActionResult<SalesInvoiceDetails>> DeliverRepair(
        Guid id,
        DeliverRepairRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanPerform(Permissions.RepairDeliver, Permissions.SalesManage)) return Forbid();
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Nghiệp vụ trả máy chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        var key = GetFinancialIdempotencyKey();
        if (key is null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"repair-deliver:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(item => item.Repairs).ThenInclude(item => item.StatusHistory)
            .SingleOrDefaultAsync(cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.Type != SalesInvoiceType.Repair)
            return BadRequest(new { message = "Chứng từ không phải phiếu sửa chữa." });
        if (invoice.DeliveredAtUtc.HasValue || invoice.CancelledAtUtc.HasValue ||
            invoice.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled ||
            (request.ConcurrencyToken.HasValue && request.ConcurrencyToken != invoice.ConcurrencyToken) ||
            await ArchivedInvoiceIds().ContainsAsync(id.ToString(), cancellationToken))
            return Conflict(new { message = "Phiếu đã thay đổi hoặc đã đóng. Vui lòng tải lại." });

        var pending = invoice.Repairs.Where(r => r.Status is not (RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled)).ToList();
        var ids = request.RepairOrderIds?.ToHashSet();
        if (ids != null && (ids.Count == 0 || ids.Count != request.RepairOrderIds!.Count ||
            !ids.IsSubsetOf(invoice.Repairs.Select(r => r.Id))))
            return BadRequest(new { message = "Danh sách máy bàn giao không hợp lệ." });
        var selected = ids == null ? pending : pending.Where(r => ids.Contains(r.Id)).ToList();
        if (selected.Count == 0 || (ids != null && selected.Count != ids.Count) ||
            selected.Any(r => r.DeliveredAtUtc.HasValue || r.Status is not (RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn or RepairStatus.Stopped)))
            return Conflict(new { message = "Chỉ bàn giao máy đang chờ khách nhận.", code = "invalid_repair_transition" });

        var now = DateTimeOffset.UtcNow;
        var deliveredAtUtc = (request.DeliveredAtUtc ?? now).ToUniversalTime();
        if (deliveredAtUtc > now)
            return BadRequest(new { message = "Ngày giờ trả máy không được ở tương lai." });
        // The picker has minute precision. Staff may also have recorded completion late.
        var receivedAtUtc = selected.Max(r => r.ReceivedAtUtc);
        if (deliveredAtUtc < receivedAtUtc)
        {
            if (deliveredAtUtc.UtcTicks / TimeSpan.TicksPerMinute != receivedAtUtc.UtcTicks / TimeSpan.TicksPerMinute || receivedAtUtc > now)
                return BadRequest(new { message = "Ngày giờ trả máy không được trước lúc tiếp nhận máy." });
            deliveredAtUtc = receivedAtUtc;
        }

        var finalDelivery = selected.Count == pending.Count;
        if (!finalDelivery && (request.PaymentDueDateUtc.HasValue || Clean(request.DebtReason) != null))
            return BadRequest(new { message = "Chỉ ghi nợ khi bàn giao máy cuối cùng." });
        if (request.Payments?.Any(x => x.PaidAtUtc > DateTimeOffset.UtcNow) == true)
            return BadRequest(new { message = "Ngày thanh toán không được ở tương lai." });
        if (request.Reason?.Trim().Length > 1000 || request.Payments?.Any(p => p.Amount <= 0m) == true)
            return BadRequest(new { message = "Kiểm tra ghi chú bàn giao và số tiền thu." });

        var netTotal = await NetTotalAsync(invoice, cancellationToken);
        var paymentState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
        var beforePickup = paymentState;
        var payments = request.Payments?.Where(item => item.Amount > 0m).ToList() ?? [];
        var paymentAmount = payments.Sum(item => item.Amount);
        if (paymentAmount > 0 && paymentState.SettledAmount + paymentAmount > netTotal)
            return BadRequest(new { message = "Khoản thu vượt số tiền còn phải thu của phiếu sửa chữa." });
        var remaining = netTotal - paymentState.SettledAmount - paymentAmount;
        if (MissingContact(invoice))
        {
            if (invoice.Repairs.Count > 1 && ids == null)
                return BadRequest(new { message = "Chọn rõ các máy cần bàn giao." });
            if (!request.RecipientVerified || request.ConcurrencyToken == null)
                return BadRequest(new { message = "Bổ sung SĐT hoặc xác nhận đã đối chiếu người nhận, máy và phiếu." });
            if (finalDelivery && remaining > 0)
                return BadRequest(new { message = "Không thể ghi nợ khi chưa có SĐT." });
            db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog {
                CompanyId = invoice.CompanyId, EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
                UserId = currentUser.UserId, Action = "PickupWithoutPhone",
                ChangesJson = JsonSerializer.Serialize(new { request.RecipientVerified, machines = selected.Select(x => x.Id) })
            });
        }
        if (finalDelivery)
        {
            var error = await IssueRepairProductsAsync(invoice, request, cancellationToken);
            if (error != null) return Conflict(new { message = error });
        }
        if (finalDelivery && remaining > 0m)
        {
            if (!CanDeliverRepairWithDebt()) return Forbid();
            if (!request.PaymentDueDateUtc.HasValue)
                return BadRequest(new { message = "Trả máy còn công nợ cần ngày đến hạn thanh toán." });
            if (string.IsNullOrWhiteSpace(request.DebtReason))
                return BadRequest(new { message = "Trả máy còn công nợ cần lý do phê duyệt." });
        }

        if (payments.Count > 0)
        {
            paymentState = await financialPayments.PostSalesAsync(
                new FinancialSalesPaymentRequest(
                    invoice.Id,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    invoice.Number,
                    FinancialBusinessSource.Repair,
                    finalDelivery ? FinancialPaymentPurpose.ImmediatePayment : FinancialPaymentPurpose.Deposit,
                    payments.Select(ToFinancialDraft).ToList(),
                    $"{key}:payment",
                    HttpContext.TraceIdentifier),
                cancellationToken);
        }

        foreach (var repair in selected)
        {
            var target = repair.Status == RepairStatus.Stopped ? RepairStatus.Returned : RepairStatus.Delivered;
            TransitionRepairStatus(repair, target, deliveredAtUtc, MissingContact(invoice)
                ? Clean(request.Reason) ?? "Đã đối chiếu người nhận, máy và phiếu khi thiếu SĐT."
                : Clean(request.Reason) ?? "Bàn giao thiết bị cho khách", currentUser.UserId);
        }
        invoice.RepairStatus = ResolveAggregateRepairStatus(invoice.Repairs);
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (finalDelivery || paymentAmount > 0)
        {
            invoice.PaidAmount = paymentState.SettledAmount;
            invoice.Status = ResolveStatus(netTotal, paymentState.SettledAmount);
        }
        if (finalDelivery)
        {
            // A previous batch may have been handed over later than the one just entered.
            deliveredAtUtc = invoice.Repairs.Max(r => r.DeliveredAtUtc) ?? deliveredAtUtc;
            invoice.DeliveredAtUtc = deliveredAtUtc;
            invoice.PaymentDueDateUtc = remaining > 0m ? request.PaymentDueDateUtc?.ToUniversalTime() : null;
            invoice.DeliveryDebtReason = remaining > 0m ? Clean(request.DebtReason) : null;
            await RecognizeRepairRevenueAsync(invoice, deliveredAtUtc, key, cancellationToken);
            if (netTotal > 0 && invoice.CustomerId.HasValue)
            {
                var customer = await db.Customers.SingleOrDefaultAsync(item => item.Id == invoice.CustomerId.Value, cancellationToken);
                if (customer is not null)
                {
                    customer.TotalSpent += netTotal;
                    if (customer.LastPurchaseAtUtc is null || customer.LastPurchaseAtUtc < deliveredAtUtc)
                        customer.LastPurchaseAtUtc = deliveredAtUtc;
                }
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null)
            await bot.Invoice(invoice, "Pickup", cancellationToken, beforePickup, selected.Select(r => r.Id), deliveredAtUtc, netTotal);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }


    private async Task RefundInvoiceAsync(SalesInvoice invoice, ReturnSalesInvoiceRequest request, decimal refundAmount,
        CreditNote creditNote, DateTimeOffset returnedAtUtc, string reason, string key, CancellationToken cancellationToken)
    {
        var refundAccountId = await ResolveRefundAccountAsync(request.Method, request.PaymentAccountId, cancellationToken);
        var allocations = await db.PaymentSalesAllocations
            .AsNoTracking()
            .Where(item =>
                item.SalesInvoiceId == invoice.Id &&
                item.Status == FinancialRecordStatus.Posted &&
                item.ReversalOfAllocationId == null &&
                item.Payment.Status != PaymentStatus.Reversed &&
                item.Payment.Status != PaymentStatus.Failed &&
                !db.PaymentSalesAllocations.Any(reversal =>
                    reversal.ReversalOfAllocationId == item.Id &&
                    reversal.Status == FinancialRecordStatus.Posted))
            .GroupBy(item => item.PaymentId)
            .Select(group => new { PaymentId = group.Key, Amount = group.Sum(item => item.Amount) })
            .OrderBy(item => item.PaymentId)
            .ToListAsync(cancellationToken);
        var remainingRefund = refundAmount;
        var refundIndex = 0;
        foreach (var allocation in allocations)
        {
            if (remainingRefund <= 0m) break;
            var alreadyRefunded = await db.PaymentRefunds
                .Where(item =>
                    item.OriginalPaymentId == allocation.PaymentId &&
                    item.RefundPayment.Status != PaymentStatus.Reversed &&
                    item.RefundPayment.Status != PaymentStatus.Failed)
                .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
            var originalAmount = await db.FinancialPayments
                .Where(item => item.Id == allocation.PaymentId)
                .Select(item => item.Amount)
                .SingleAsync(cancellationToken);
            var amount = Math.Min(remainingRefund, Math.Min(allocation.Amount, Math.Max(0m, originalAmount - alreadyRefunded)));
            if (amount <= 0m) continue;

            var refundCommand = new RefundPaymentCommand(
                allocation.PaymentId,
                $"HT-{invoice.Number}-{++refundIndex:00}",
                refundAccountId,
                amount,
                request.Method == PaymentMethod.Cash ? FinancialPaymentMethod.Cash : FinancialPaymentMethod.BankTransfer,
                RefundSource.DocumentOverpayment,
                returnedAtUtc,
                reason,
                creditNote.Id,
                Clean(request.BankReference),
                $"Hoàn tiền {invoice.Number}");
            await paymentAdjustment!.RefundAsync(
                BuildFinancialCommandContext(invoice, "sales-return-refund", $"{key}:refund:{allocation.PaymentId:N}", returnedAtUtc, refundCommand),
                refundCommand,
                cancellationToken);
            remainingRefund -= amount;
        }
        if (remainingRefund > 0m)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.RefundExceedsRefundable,
                "Không thể đối chiếu đủ số tiền cần hoàn với các khoản thu gốc của hóa đơn.");
        }
    }

    private sealed class CoreBalance
    {
        public Guid Id { get; init; }
        public decimal TotalAmount { get; init; }
        public decimal Settled { get; init; }
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("customer/{customerId:guid}/balance")]
    public async Task<IActionResult> CustomerBalance(Guid customerId, CancellationToken ct)
    {
        var invoices = db.SalesInvoices.Where(x => x.CustomerId == customerId);
        var ids = invoices.Select(x => x.Id);
        var debt = financialPayments.IsFinancialCoreWriter
            ? await CoreBalances().Where(x => ids.Contains(x.Id) && x.TotalAmount > x.Settled)
                .SumAsync(x => x.TotalAmount - x.Settled, ct)
            : await invoices.Where(x => x.TotalAmount > x.PaidAmount && x.SalesOrderStatus != SalesOrderStatus.Cancelled &&
                x.SalesOrderStatus != SalesOrderStatus.Returned && x.RepairStatus != RepairStatus.Cancelled)
                .SumAsync(x => x.TotalAmount - x.PaidAmount, ct);
        return Ok(new { count = await invoices.CountAsync(ct), debt });
    }

    private IQueryable<CoreBalance> CoreBalances()
    {
        return db.SalesInvoices.AsNoTracking()
                .Where(invoice =>
                    invoice.SalesOrderStatus != SalesOrderStatus.Cancelled &&
                    invoice.SalesOrderStatus != SalesOrderStatus.Returned &&
                    invoice.RepairStatus != RepairStatus.Cancelled)
                .Select(invoice => new CoreBalance
                {
                    Id = invoice.Id,
                    TotalAmount = invoice.RepairStatus == RepairStatus.Stopped || invoice.RepairStatus == RepairStatus.Returned
                        ? invoice.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == invoice.Id && c.Status == FinancialAdjustmentStatus.Posted)
                            .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m) : invoice.TotalAmount,
                    Settled = invoice.RepairStatus == RepairStatus.Stopped || invoice.RepairStatus == RepairStatus.Returned ? invoice.PaidAmount : db.PaymentSalesAllocations
                        .Where(allocation =>
                            allocation.SalesInvoiceId == invoice.Id &&
                            allocation.Status == FinancialRecordStatus.Posted &&
                            allocation.ReversalOfAllocationId == null &&
                            allocation.Payment.Status != PaymentStatus.Reversed &&
                            allocation.Payment.Status != PaymentStatus.Failed &&
                            !db.PaymentSalesAllocations.Any(reversal =>
                                reversal.ReversalOfAllocationId == allocation.Id &&
                                reversal.Status == FinancialRecordStatus.Posted))
                        .Sum(allocation => (decimal?)allocation.Amount) ?? 0m
                });
    }

    private async Task<decimal> NetTotalAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        if (invoice.RepairStatus == RepairStatus.Cancelled) return 0m;
        if (invoice.RepairStatus is not (RepairStatus.Stopped or RepairStatus.Returned)) return invoice.TotalAmount;
        var credit = await db.CreditNotes.Where(c => c.SalesInvoiceId == invoice.Id && c.Status == FinancialAdjustmentStatus.Posted)
            .SumAsync(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount), cancellationToken) ?? 0m;
        return Math.Max(0m, invoice.TotalAmount - credit);
    }

    [Authorize]
    [HttpPost("{id:guid}/repairs/stop")]
    public async Task<ActionResult<SalesInvoiceDetails>> StopRepair(Guid id, StopRepairRequest request, CancellationToken cancellationToken)
    {
        if (!CanPerform(Permissions.RepairCancel, Permissions.SalesManage)) return Forbid();
        var key = GetFinancialIdempotencyKey();
        var reason = Clean(request.Reason);
        if (!financialPayments.IsFinancialCoreWriter || key is null || reason is null || reason.Length > 350 ||
            request.Fee < 0 || decimal.Truncate(request.Fee) != request.Fee)
            return BadRequest(new { message = "Cần Financial Core, mã yêu cầu, lý do và phí kiểm tra hợp lệ." });
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"repair-stop:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }
        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")

            .Include(i => i.InventoryReservations)
            .Include(i => i.Discounts)
            .Include(i => i.Lines)
            .Include(i => i.Repairs).ThenInclude(i => i.StatusHistory)
            .SingleOrDefaultAsync(cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.ConcurrencyToken != request.ConcurrencyToken || invoice.Type != SalesInvoiceType.Repair ||
            invoice.Repairs.Count == 0 || invoice.DeliveredAtUtc.HasValue || invoice.CancelledAtUtc.HasValue ||
            invoice.Repairs.Any(r => r.Status is RepairStatus.Stopped or RepairStatus.Cancelled or RepairStatus.Delivered or RepairStatus.Returned) ||
            invoice.InventoryPostedAtUtc.HasValue || invoice.Lines.Any(l => l.ProductId.HasValue) ||
            invoice.InventoryReservations.Any(r => r.Status == SalesReservationStatus.Active) ||
            await db.RevenueEvents.AnyAsync(e => e.SalesInvoiceId == id, cancellationToken) ||
            await db.CreditNotes.AnyAsync(c => c.SalesInvoiceId == id, cancellationToken))
            return Conflict(new { message = "Kiểm tra lại phiên bản phiếu, hàng hóa, bàn giao và điều chỉnh đã ghi sổ trước khi ngừng sửa." });
        var state = await financialPayments.GetSalesAsync(id, cancellationToken);
        if (request.Fee > invoice.TotalAmount || state.SettledAmount > invoice.TotalAmount ||
            request.ExpectedPaid != state.SettledAmount || (request.Cancel && request.Fee != 0))
            return Conflict(new { message = "Số tiền đã thay đổi hoặc phí kiểm tra vượt giá trị phiếu." });
        var refund = Math.Max(0m, state.SettledAmount - request.Fee);
        if (state.SettledAmount > 0 && !CanPerformExact(Permissions.FinancialAdjustmentsApprove)) return Forbid();
        if (refund > 0 && !CanPerformExact(Permissions.PaymentsRefund)) return Forbid();
        if (refund > 0 && (paymentAdjustment is null || request.Method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer) ||
            (request.Method == PaymentMethod.BankTransfer && (!request.PaymentAccountId.HasValue || Clean(request.BankReference) is null))))
            return BadRequest(new { message = "Kiểm tra phương thức, tài khoản và mã giao dịch hoàn tiền." });
        var now = DateTimeOffset.UtcNow;
        if (invoice.TotalAmount > request.Fee)
        {
            var note = new CreditNote
            {
                CompanyId = invoice.CompanyId, Number = $"CN-{invoice.Number}", SalesInvoiceId = id,
                Amount = invoice.TotalAmount - request.Fee, EffectiveAtUtc = now, PostedAtUtc = now,
                Status = FinancialAdjustmentStatus.Posted, ApprovedByUserId = currentUser.UserId!.Value, Reason = reason
            };
            db.CreditNotes.Add(note);
            await db.SaveChangesAsync(cancellationToken);
            if (refund > 0)
                await RefundInvoiceAsync(invoice, new ReturnSalesInvoiceRequest(now, request.Method, request.PaymentAccountId,
                    request.BankReference, reason, request.ConcurrencyToken), refund, note, now, reason, key, cancellationToken);
        }
        await financialPayments.ReplacePendingSalesScheduleAsync(null, id, cancellationToken);
        await RestoreVoucherUsageAsync(invoice, cancellationToken);
        var target = request.Cancel ? RepairStatus.Cancelled : RepairStatus.Stopped;
        foreach (var repair in invoice.Repairs)
        {
            TransitionRepairStatus(repair, target, now, $"{reason} · Phí kiểm tra cả phiếu {request.Fee:0} đ · Hoàn {refund:0} đ", currentUser.UserId);
            if (request.Cancel) repair.DeliveredAtUtc = now;
        }
        invoice.RepairStatus = target;
        invoice.PaymentDueDateUtc = null;
        invoice.PaidAmount = state.SettledAmount - refund;
        invoice.Status = request.Cancel ? InvoiceStatus.Cancelled : ResolveStatus(request.Fee, invoice.PaidAmount);
        if (request.Cancel) invoice.CancelledAtUtc = invoice.DeliveredAtUtc = now;
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, cancellationToken);
        if (bot != null && request.Cancel) await bot.Invoice(invoice, "Cancel", cancellationToken);
        else if (bot != null)
            await bot.Edited(invoice, claim.Id.ToString(), StaffBot.EditCategory.Status, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    [Authorize]
    [HttpPost("{id:guid}/return")]
    public async Task<ActionResult<SalesInvoiceDetails>> ReturnSale(
        Guid id,
        ReturnSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanPerformExact(Permissions.PaymentsRefund) ||
            !CanPerformExact(Permissions.FinancialAdjustmentsApprove) ||
            !CanPerform(Permissions.InventoryManage, Permissions.SalesManage))
        {
            return Forbid();
        }
        if (!financialPayments.IsFinancialCoreWriter)
            return Conflict(new { message = "Nghiệp vụ trả hàng chỉ hoạt động trên Financial Core.", code = "financial_core_required" });
        if (paymentAdjustment is null || revenueRecognition is null)
            return Problem("Dịch vụ hoàn tiền hoặc đảo doanh thu chưa được cấu hình.");

        var reason = Clean(request.Reason);
        if (reason is null)
            return BadRequest(new { message = "Trả hàng cần lý do để lưu nhật ký kiểm toán." });
        var key = GetFinancialIdempotencyKey();
        if (key is null)
            return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sales-return:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(claim.ResourceId ?? id, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(item => item.Lines)
            .Include(item => item.Discounts)
            .Include(item => item.StatusHistory)
            .SingleOrDefaultAsync(cancellationToken);
        if (invoice is null) return NotFound();
        if (invoice.Type != SalesInvoiceType.Sale)
            return BadRequest(new { message = "Chỉ hóa đơn bán hàng sử dụng nghiệp vụ trả hàng." });
        if (invoice.SalesOrderStatus == SalesOrderStatus.Returned)
        {
            await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }
        if (invoice.SalesOrderStatus != SalesOrderStatus.Delivered || !invoice.InventoryPostedAtUtc.HasValue)
            return Conflict(new { message = "Chỉ hóa đơn đã bàn giao và xuất kho mới có thể trả hàng.", code = "invalid_sales_transition" });
        if (request.ConcurrencyToken != invoice.ConcurrencyToken)
            return Conflict(new { message = "Hóa đơn đã được người khác cập nhật. Hãy tải lại trước khi trả hàng.", code = "concurrency_conflict" });
        if (await db.CreditNotes.AnyAsync(item =>
                item.SalesInvoiceId == invoice.Id &&
                item.Status == FinancialAdjustmentStatus.Posted &&
                item.ReversalOfCreditNoteId == null,
                cancellationToken))
        {
            return Conflict(new { message = "Hóa đơn đã có credit note đang hiệu lực và cần đối soát trước khi trả hàng.", code = "active_credit_note_exists" });
        }

        var returnedAtUtc = (request.ReturnedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var actorUserId = currentUser.UserId ?? throw new UnauthorizedAccessException();
        var paymentState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
        var creditNote = new CreditNote
        {
            CompanyId = invoice.CompanyId,
            Number = $"CN-{invoice.Number}",
            SalesInvoiceId = invoice.Id,
            Amount = invoice.TotalAmount,
            EffectiveAtUtc = returnedAtUtc,
            PostedAtUtc = DateTimeOffset.UtcNow,
            Status = FinancialAdjustmentStatus.Posted,
            ApprovedByUserId = actorUserId,
            Reason = reason
        };
        db.CreditNotes.Add(creditNote);
        await db.SaveChangesAsync(cancellationToken);

        var activeRevenueEvents = await db.RevenueEvents
            .Where(item =>
                item.SalesInvoiceId == invoice.Id &&
                item.Status == FinancialRecordStatus.Posted &&
                item.EventType != RevenueEventType.Reversal)
            .OrderBy(item => item.RevenueDateUtc)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        for (var index = 0; index < activeRevenueEvents.Count; index++)
        {
            var command = new ReverseRevenueCommand(activeRevenueEvents[index].Id, returnedAtUtc, reason);
            await revenueRecognition.ReverseAsync(
                BuildFinancialCommandContext(invoice, "sales-return-revenue", $"{key}:revenue:{index}", returnedAtUtc, command),
                command,
                cancellationToken);
        }

        if (paymentState.SettledAmount > 0m)
        {
            await RefundInvoiceAsync(invoice, request, paymentState.SettledAmount, creditNote, returnedAtUtc, reason, key, cancellationToken);
        }

        await financialPayments.ReplacePendingSalesScheduleAsync(null, invoice.Id, cancellationToken);
        foreach (var line in invoice.Lines.Where(item => item.ProductId.HasValue))
        {
            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {line.ProductId!.Value} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (!product.TrackInventory) continue;

            product.StockQuantity += line.Quantity;
            product.Availability = ProductAvailability.InStock;
            product.ConcurrencyToken = Guid.NewGuid();
            db.StockMovements.Add(new StockMovement
            {
                CompanyId = invoice.CompanyId,
                ProductId = product.Id,
                Type = StockMovementType.ReturnIn,
                Quantity = line.Quantity,
                UnitCost = product.CostPrice,
                ReferenceType = nameof(SalesInvoice),
                ReferenceId = invoice.Id,
                Notes = $"Trả hàng {invoice.Number}: {reason}",
                OccurredAtUtc = returnedAtUtc
            });

            var serialNumbers = DeserializeSerialNumbers(line.SerialNumbersJson);
            if (serialNumbers.Count == 0) continue;
            var serials = await db.ProductSerials
                .Where(item => item.ProductId == product.Id && serialNumbers.Contains(item.SerialNumber))
                .ToListAsync(cancellationToken);
            if (serials.Count != serialNumbers.Count || serials.Any(item =>
                    item.Status != ProductSerialStatus.Sold || item.SalesInvoiceLineId != line.Id))
            {
                return Conflict(new { message = $"Serial của {line.ProductName} không còn khớp với hóa đơn; cần đối soát kho trước khi trả hàng.", code = "serial_return_conflict" });
            }
            foreach (var serial in serials)
            {
                serial.Status = ProductSerialStatus.InStock;
                serial.SalesInvoiceLineId = null;
                serial.SoldAtUtc = null;
            }
        }

        await RestoreVoucherUsageAsync(invoice, cancellationToken);
        if (invoice.CustomerId.HasValue)
        {
            var customer = await db.Customers.SingleOrDefaultAsync(item => item.Id == invoice.CustomerId.Value, cancellationToken);
            if (customer is not null)
            {
                customer.TotalSpent = Math.Max(0m, customer.TotalSpent - invoice.TotalAmount);
                customer.LastPurchaseAtUtc = await db.SalesInvoices
                    .Where(item =>
                        item.Id != invoice.Id &&
                        item.CustomerId == customer.Id &&
                        ((item.Type == SalesInvoiceType.Sale && item.SalesOrderStatus == SalesOrderStatus.Delivered) ||
                         (item.Type == SalesInvoiceType.Repair && item.RepairStatus == RepairStatus.Delivered)))
                    .MaxAsync(item => (DateTimeOffset?)(item.DeliveredAtUtc ?? item.InvoiceDateUtc), cancellationToken);
            }
        }

        TransitionSalesStatus(invoice, SalesOrderStatus.Returned, returnedAtUtc, reason);
        invoice.Status = InvoiceStatus.Refunded;
        invoice.ReturnedAtUtc = returnedAtUtc;
        invoice.PaymentDueDateUtc = null;
        invoice.DeliveryDebtReason = null;
        invoice.PaidAmount = 0m;
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    private enum RevenueHistory { None, FullyReversed, Unresolved }

    private async Task<RevenueHistory> GetRevenueHistoryAsync(Guid id, CancellationToken ct)
    {
        // The original becomes Reversed, but its counter-entry remains Posted for reporting.
        var events = await db.RevenueEvents.AsNoTracking().Where(e => e.SalesInvoiceId == id)
            .Select(e => new { e.Id, e.EventType, e.Status, e.ReversalOfRevenueEventId, e.Amount, e.RepairOrderId })
            .ToListAsync(ct);
        if (events.Count == 0) return RevenueHistory.None;
        var originals = events.Where(e => e.EventType != RevenueEventType.Reversal).ToDictionary(e => e.Id);
        foreach (var entry in events.Where(e => e.EventType == RevenueEventType.Reversal))
        {
            if (entry.Status != FinancialRecordStatus.Posted ||
                entry.ReversalOfRevenueEventId is not Guid originalId ||
                !originals.Remove(originalId, out var original) || original.Status != FinancialRecordStatus.Reversed ||
                original.Amount != entry.Amount ||
                original.RepairOrderId != entry.RepairOrderId)
                return RevenueHistory.Unresolved;
        }
        return originals.Count == 0 ? RevenueHistory.FullyReversed : RevenueHistory.Unresolved;
    }

    private async Task<ConflictObjectResult?> CheckCancellationAsync(
        SalesInvoice invoice, RevenueHistory history, CancellationToken ct)
    {
        if (invoice.InventoryPostedAtUtc.HasValue || invoice.DeliveredAtUtc.HasValue || invoice.ReturnedAtUtc.HasValue ||
            invoice.SalesOrderStatus is SalesOrderStatus.Delivered or SalesOrderStatus.Returned ||
            invoice.Status == InvoiceStatus.Refunded)
            return Conflict(new { message = "Chứng từ đã bàn giao hoặc xuất kho. Hãy dùng nghiệp vụ trả hàng/hoàn tiền thay cho hủy.", code = "return_workflow_required" });
        if (invoice.RevenueRecognizedAtUtc.HasValue || history == RevenueHistory.Unresolved)
            return Conflict(new { message = "Doanh thu chưa được đảo đầy đủ. Hãy kiểm tra lại lịch sử bàn giao và doanh thu trước khi hủy.", code = "revenue_reversal_required" });
        if (await db.StockMovements.Where(m => m.ReferenceId == invoice.Id && m.ReferenceType == nameof(SalesInvoice) &&
                (m.Type == StockMovementType.Sale || m.Type == StockMovementType.ReturnIn))
            .GroupBy(m => m.ProductId).AnyAsync(g => g.Sum(m => m.Quantity) != 0m, ct))
            return Conflict(new { message = "Số lượng xuất và hoàn kho chưa khớp. Hãy đối soát kho trước khi hủy.", code = "stock_reconciliation_required" });
        return null;
    }

    [Authorize]
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<SalesInvoiceDetails>> Cancel(
        Guid id,
        CancelSalesInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (!financialPayments.IsFinancialCoreWriter)
        {
            return Conflict(new
            {
                message = "Nghiệp vụ hủy chứng từ chỉ hoạt động trên Financial Core.",
                code = "financial_core_required"
            });
        }

        var reason = Clean(request.Reason);
        if (reason is null)
            return BadRequest(new { message = "Hủy chứng từ cần lý do để lưu nhật ký kiểm toán." });
        var key = GetFinancialIdempotencyKey();
        if (key is null)
            return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await financialPayments.BeginDocumentRequestAsync($"sales-cancel:{id:N}", key, request, cancellationToken);
        if (claim.IsReplay)
        {
            await transaction.CommitAsync(cancellationToken);
            return await GetById(claim.ResourceId!.Value, cancellationToken);
        }

        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(item => item.InventoryReservations)
            .Include(item => item.Discounts)
            .Include(item => item.StatusHistory)
            .Include(item => item.Repairs).ThenInclude(item => item.StatusHistory)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (invoice is null) return NotFound();

        if (invoice.RepairStatus == RepairStatus.Stopped) return Conflict(new { message = "Hãy bàn giao máy đã ngừng sửa." });
        if (invoice.Repairs.Any(r => r.DeliveredAtUtc.HasValue || r.Status is RepairStatus.Delivered or RepairStatus.Returned))
            return Conflict(new { message = "Không thể hủy phiếu đã bàn giao máy." });
        var cancelPermission = invoice.Type == SalesInvoiceType.Repair
            ? Permissions.RepairCancel
            : Permissions.SalesCancel;
        if (!CanPerform(cancelPermission, Permissions.SalesManage)) return Forbid();

        var alreadyCancelled = invoice.Type == SalesInvoiceType.Repair
            ? invoice.RepairStatus == RepairStatus.Cancelled
            : invoice.SalesOrderStatus == SalesOrderStatus.Cancelled;
        if (alreadyCancelled)
        {
            await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await GetById(id, cancellationToken);
        }

        var paymentState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
        if (paymentState.SettledAmount > 0m)
        {
            return Conflict(new
            {
                message = "Chứng từ đã phát sinh tiền thực thu. Hãy xử lý credit note và hoàn/đảo giao dịch trước khi hủy.",
                code = "financial_refund_required"
            });
        }
        var history = await GetRevenueHistoryAsync(id, cancellationToken);
        var blocked = await CheckCancellationAsync(invoice, history, cancellationToken);
        if (blocked != null) return blocked;
        var wasDraft = invoice.SalesOrderStatus == SalesOrderStatus.Draft || invoice.Status == InvoiceStatus.Draft;
        await ApplyCancellationAsync(invoice, (request.CancelledAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(), reason, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await financialPayments.CompleteDocumentRequestAsync(claim.Id, invoice.Id, cancellationToken);
        if (bot != null && !wasDraft) await bot.Invoice(invoice, "Cancel", cancellationToken, effective: invoice.CancelledAtUtc);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetById(id, cancellationToken);
    }

    private async Task ApplyCancellationAsync(SalesInvoice invoice, DateTimeOffset cancelledAtUtc, string reason, CancellationToken cancellationToken)
    {
        foreach (var reservation in invoice.InventoryReservations.Where(item => item.Status == SalesReservationStatus.Active))
        {
            reservation.Status = SalesReservationStatus.Released;
            reservation.ReleasedAtUtc = cancelledAtUtc;
            reservation.Reason = reason;
            if (!reservation.ProductSerialId.HasValue) continue;
            var serial = await db.ProductSerials.SingleOrDefaultAsync(
                item => item.Id == reservation.ProductSerialId.Value,
                cancellationToken);
            if (serial?.Status == ProductSerialStatus.Reserved)
            {
                serial.Status = ProductSerialStatus.InStock;
                serial.SalesInvoiceLineId = null;
            }
        }

        await financialPayments.ReplacePendingSalesScheduleAsync(null, invoice.Id, cancellationToken);
        await RestoreVoucherUsageAsync(invoice, cancellationToken);
        if (invoice.Type == SalesInvoiceType.Repair)
        {
            foreach (var repair in invoice.Repairs.Where(item => item.Status != RepairStatus.Cancelled))
                TransitionRepairStatus(repair, RepairStatus.Cancelled, cancelledAtUtc, reason, currentUser.UserId);
            invoice.RepairStatus = RepairStatus.Cancelled;
        }
        else
        {
            TransitionSalesStatus(invoice, SalesOrderStatus.Cancelled, cancelledAtUtc, reason);
        }

        invoice.Status = InvoiceStatus.Cancelled;
        invoice.CancelledAtUtc = cancelledAtUtc;
        invoice.PaymentDueDateUtc = null;
        invoice.DeliveryDebtReason = null;
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    private IQueryable<string?> ArchivedInvoiceIds() => db.AuditLogs
        .Where(log => log.CompanyId == currentUser.CompanyId && log.EntityType == nameof(SalesInvoice)
            && log.Action == "Archive" && log.EntityId != null)
        .Select(log => log.EntityId);

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id
            && x.CompanyId == currentUser.CompanyId, cancellationToken);
        if (invoice is null) return NotFound();
        var closed = invoice.Type == SalesInvoiceType.Repair
            ? invoice.RepairStatus == RepairStatus.Cancelled
            : invoice.SalesOrderStatus is SalesOrderStatus.Returned or SalesOrderStatus.Cancelled;
        if (!closed) return Conflict(new { message = "Chỉ lưu trữ phiếu đã hủy hoặc đơn đã trả hàng." });
        await MarkArchivedAsync(invoice, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task MarkArchivedAsync(SalesInvoice invoice, CancellationToken ct)
    {
        if (await ArchivedInvoiceIds().ContainsAsync(invoice.Id.ToString(), ct)) return;
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
        {
            CompanyId = invoice.CompanyId, UserId = currentUser.UserId, Action = "Archive",
            EntityType = nameof(SalesInvoice), EntityId = invoice.Id.ToString(), ChangesJson = "{}"
        });
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(x => x.Lines)
            .Include(x => x.InventoryReservations)
            .Include(x => x.Discounts)
            .Include(x => x.Payments)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes)
            .Include(x => x.ServiceTypes)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        if (financialPayments.IsFinancialCoreWriter)
        {
            var state = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
            if (state.Items.Count > 0 || state.SettledAmount > 0m || (invoice.Type == SalesInvoiceType.Repair &&
                (invoice.RepairStatus != RepairStatus.Received || invoice.Repairs.Any(r => r.Status != RepairStatus.Received || r.DeliveredAtUtc.HasValue))))
            {
                return Conflict(new
                {
                    message = "Không thể xóa hóa đơn đã có giao dịch hoặc lịch thanh toán Financial Core. Hãy hủy/đảo nghiệp vụ tài chính trước.",
                    code = "financial_records_exist"
                });
            }
            var history = await GetRevenueHistoryAsync(id, cancellationToken);
            var blocked = await CheckCancellationAsync(invoice, history, cancellationToken);
            if (blocked != null) return blocked;

            // Preserve both sides of prior postings. Reopening already returned the stock.
            if (history == RevenueHistory.FullyReversed || await db.StockMovements.AnyAsync(m =>
                m.ReferenceId == id && m.ReferenceType == nameof(SalesInvoice), cancellationToken))
            {
                if (invoice.Type != SalesInvoiceType.Sale)
                    return Conflict(new { message = "Phiếu sửa chữa có lịch sử kho hoặc doanh thu. Hãy kiểm tra bàn giao trước khi hủy." });
                if (!User.IsInRole(SystemRoles.Administrator)) return Forbid();
                var key = GetFinancialIdempotencyKey();
                if (key == null) return BadRequest(new { message = "Yêu cầu cần Idempotency-Key.", code = "idempotency_key_required" });
                var claim = await financialPayments.BeginDocumentRequestAsync($"sales-delete:{id:N}", key, new { id }, cancellationToken);
                if (!claim.IsReplay)
                {
                    if (invoice.SalesOrderStatus != SalesOrderStatus.Cancelled)
                        await ApplyCancellationAsync(invoice, DateTimeOffset.UtcNow, "Xóa phiếu nhập nhầm", cancellationToken);
                    await MarkArchivedAsync(invoice, cancellationToken);
                    await db.SaveChangesAsync(cancellationToken);
                    await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, cancellationToken);
                }
                await transaction.CommitAsync(cancellationToken);
                return NoContent();
            }
            if (invoice.SalesOrderStatus == SalesOrderStatus.Cancelled)
                return Conflict(new { message = "Phiếu đã hủy. Hãy chọn Lưu trữ phiếu." });
        }
        else
        {
            var writeDecision = legacyFinancialWriteGuard.Check(DateTimeOffset.UtcNow, "xóa hóa đơn bằng luồng cũ");
            if (!writeDecision.IsAllowed)
                return Conflict(new { message = writeDecision.Message, code = writeDecision.Code });
        }

        var movements = await db.StockMovements.Where(x =>
                x.ReferenceType == nameof(SalesInvoice) &&
                x.ReferenceId == invoice.Id &&
                x.Type == StockMovementType.Sale)
            .ToListAsync(cancellationToken);
        var productIds = movements.Select(x => x.ProductId).Distinct().ToList();
        var products = await db.Products.Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var movement in movements)
        {
            if (products.TryGetValue(movement.ProductId, out var product) && product.TrackInventory)
            {
                product.StockQuantity += Math.Abs(movement.Quantity);
                if (product.StockQuantity > 0) product.Availability = ProductAvailability.InStock;
            }
        }
        db.StockMovements.RemoveRange(movements);
        foreach (var reservation in invoice.InventoryReservations.Where(item => item.Status == SalesReservationStatus.Active))
        {
            reservation.Status = SalesReservationStatus.Released;
            reservation.ReleasedAtUtc = DateTimeOffset.UtcNow;
            reservation.Reason = "Giải phóng do xóa đơn hàng";
            if (!reservation.ProductSerialId.HasValue) continue;
            var serial = await db.ProductSerials.SingleOrDefaultAsync(
                item => item.Id == reservation.ProductSerialId.Value,
                cancellationToken);
            if (serial?.Status == ProductSerialStatus.Reserved)
            {
                serial.Status = ProductSerialStatus.InStock;
                serial.SalesInvoiceLineId = null;
            }
        }
        await RestoreVoucherUsageAsync(invoice, cancellationToken);
        if (invoice.CustomerId.HasValue)
        {
            var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == invoice.CustomerId.Value, cancellationToken);
            if (customer is not null && IsRevenueEligible(invoice)) customer.TotalSpent = Math.Max(0, customer.TotalSpent - invoice.TotalAmount);
        }
        db.SalesInvoiceLines.RemoveRange(invoice.Lines);
        db.SalesDiscountLines.RemoveRange(invoice.Discounts);
        if (!financialPayments.IsFinancialCoreWriter)
            db.SalesPayments.RemoveRange(invoice.Payments);
        db.SalesInvoiceServiceTypes.RemoveRange(invoice.ServiceTypes);
        if (invoice.Repairs.Count > 0) db.RepairOrders.RemoveRange(invoice.Repairs);
        if (await db.QuoteConversions.AnyAsync(c => c.InvoiceId == id, cancellationToken))
            return Conflict(new { message = "Hóa đơn từ báo giá chỉ được hủy hoặc lưu trữ." });
        db.SalesInvoices.Remove(invoice);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = InvoiceEditPolicy)]
    [HttpPost("{id:guid}/payments")]
    public async Task<ActionResult<SalesInvoiceDetails>> AddPayment(
        Guid id,
        AddSalesPaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (currentUser.CompanyId is not Guid company || currentUser.UserId is not Guid actor ||
            !CanPerformExact(Permissions.PaymentsPost)) return Forbid();
        if (request.Method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer) ||
            request.Amount != decimal.Truncate(request.Amount) || request.Amount <= 0)
            return BadRequest(new { message = "Kiểm tra số tiền và phương thức thanh toán." });
        var now = DateTimeOffset.UtcNow;
        var paymentEffectiveAtUtc = (request.PaidAtUtc ?? now).ToUniversalTime();
        if (paymentEffectiveAtUtc == default || paymentEffectiveAtUtc > now)
            return BadRequest(new { message = "Kiểm tra thời điểm thu tiền." });
        var zone = GetBusinessTimeZone();
        if (TimeZoneInfo.ConvertTime(paymentEffectiveAtUtc, zone).Date < TimeZoneInfo.ConvertTime(now, zone).Date &&
            !CanPerformExact(Permissions.PaymentsBackdate)) return Forbid();

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} AND \"CompanyId\" = {company} FOR UPDATE")
            .Include(x => x.Lines)
            .Include(x => x.Discounts)
            .Include(x => x.Payments).ThenInclude(x => x.PaymentAccount)
            .Include(x => x.Repairs).ThenInclude(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .Include(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (invoice is null) return NotFound();
        var netTotal = await NetTotalAsync(invoice, cancellationToken);
        if (BlocksReceipt(invoice) || await ArchivedInvoiceIds().ContainsAsync(id.ToString(), cancellationToken))
            return Conflict(new { message = "Trạng thái phiếu không cho phép thu thêm." });
        FinancialDocumentPaymentState? coreState = null;
        if (financialPayments.IsFinancialCoreWriter)
        {
            coreState = await financialPayments.GetSalesAsync(invoice.Id, cancellationToken);
            if (GetFinancialIdempotencyKey() is null)
            {
                return BadRequest(new
                {
                    message = "Yêu cầu ghi nhận thanh toán cần Idempotency-Key. Hãy tải lại trang và thử lần nữa.",
                    code = "idempotency_key_required"
                });
            }
        }
        else
        {
            var writeDecision = legacyFinancialWriteGuard.Check(paymentEffectiveAtUtc, "thu thêm tiền hóa đơn");
            if (!writeDecision.IsAllowed)
                return Conflict(new { message = writeDecision.Message, code = writeDecision.Code });
        }

        if (!financialPayments.IsFinancialCoreWriter && request.Amount > netTotal - invoice.PaidAmount)
            return BadRequest(new { message = "Số tiền thu vượt quá công nợ." });

        PaymentAccount? account = null;
        if (request.Method == PaymentMethod.BankTransfer)
        {
            if (!request.PaymentAccountId.HasValue) return BadRequest(new { message = "Hãy chọn tài khoản ngân hàng nhận tiền." });
            account = await db.PaymentAccounts.SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == request.PaymentAccountId && x.IsActive && x.AccountType == FinancialAccountType.Bank && x.Currency == "VND", cancellationToken);
            if (account is null) return BadRequest(new { message = "Tài khoản ngân hàng không hợp lệ." });
        }

        if (financialPayments.IsFinancialCoreWriter)
        {
            try
            {
                var claim = await financialPayments.BeginDocumentRequestAsync($"sales-payment:{id:N}:{actor:N}",
                    GetFinancialIdempotencyKey()!, request, cancellationToken);
                if (claim.IsReplay)
                {
                    await tx.CommitAsync(cancellationToken);
                    db.ChangeTracker.Clear();
                    return await GetById(id, cancellationToken);
                }
                var state = await financialPayments.PostSalesAsync(
                    new FinancialSalesPaymentRequest(
                        invoice.Id,
                        invoice.CustomerId,
                        invoice.CustomerName,
                        invoice.Number,
                        invoice.Type == SalesInvoiceType.Repair
                            ? FinancialBusinessSource.Repair
                            : FinancialBusinessSource.Sale,
                        FinancialPaymentPurpose.DebtCollection,
                        [ToFinancialDraft(new CreateSalesPaymentRequest(
                            request.Method,
                            request.PaymentAccountId,
                            request.Amount,
                            paymentEffectiveAtUtc,
                            request.Reference,
                            request.Notes))],
                        GetFinancialIdempotencyKey()!,
                        HttpContext.TraceIdentifier),
                    cancellationToken);
                if (state.SettledAmount > netTotal)
                    return Conflict(new { message = "Số tiền thu vượt quá công nợ." });
                invoice.ConcurrencyToken = Guid.NewGuid();
                invoice.PaidAmount = state.SettledAmount;
                invoice.Status = ResolveStatus(netTotal, state.SettledAmount);
                await db.SaveChangesAsync(cancellationToken);
                if (bot != null) await bot.Invoice(invoice, "Payment", cancellationToken, coreState, net: netTotal);
                await financialPayments.CompleteDocumentRequestAsync(claim.Id, id, cancellationToken);
            }
            catch (FinancialServiceException)
            {
                return Conflict(new { message = "Kiểm tra khoản thu, quyền và kỳ chốt quỹ.", code = "receipt_conflict" });
            }
            await tx.CommitAsync(cancellationToken);
            return Ok(await ToDetailsAsync(invoice, cancellationToken));
        }

        var payment = new SalesPayment
        {
            CompanyId = invoice.CompanyId,
            SalesInvoiceId = invoice.Id,
            Method = request.Method,
            PaymentAccountId = account?.Id,
            PaymentAccount = account,
            Amount = request.Amount,
            PaidAtUtc = paymentEffectiveAtUtc,
            IsScheduled = false,
            Reference = Clean(request.Reference),
            Notes = Clean(request.Notes)
        };
        invoice.Payments.Add(payment);
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.PaidAmount += payment.Amount;
        invoice.Status = ResolveStatus(netTotal, invoice.PaidAmount);
        await db.SaveChangesAsync(cancellationToken);
        if (bot != null) await bot.Invoice(invoice, "Payment", cancellationToken, net: netTotal, legacyPayment: payment.Id);
        await tx.CommitAsync(cancellationToken);
        return Ok(await ToDetailsAsync(invoice, cancellationToken));
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("payment-accounts")]
    public async Task<ActionResult<IReadOnlyList<PaymentAccountItem>>> GetPaymentAccounts(CancellationToken cancellationToken) =>
        Ok(await db.PaymentAccounts.AsNoTracking().Where(x => x.AccountType != FinancialAccountType.Cash).OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
            .Select(x => new PaymentAccountItem(x.Id, x.Name, x.BankName, x.AccountNumber, x.AccountHolder, x.IsActive, x.DisplayOrder))
            .ToListAsync(cancellationToken));

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("payment-accounts")]
    public async Task<ActionResult<PaymentAccountItem>> CreatePaymentAccount(SavePaymentAccountRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.BankName) || string.IsNullOrWhiteSpace(request.AccountNumber))
            return BadRequest(new { message = "Tên tài khoản, ngân hàng và số tài khoản là bắt buộc." });
        var account = new PaymentAccount
        {
            CompanyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException(),
            Name = request.Name.Trim(),
            BankName = request.BankName.Trim(),
            AccountNumber = request.AccountNumber.Trim(),
            AccountHolder = request.AccountHolder?.Trim() ?? string.Empty,
            IsActive = request.IsActive,
            DisplayOrder = request.DisplayOrder
        };
        db.PaymentAccounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new PaymentAccountItem(account.Id, account.Name, account.BankName, account.AccountNumber, account.AccountHolder, account.IsActive, account.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPut("payment-accounts/{id:guid}")]
    public async Task<ActionResult<PaymentAccountItem>> UpdatePaymentAccount(Guid id, SavePaymentAccountRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.BankName) || string.IsNullOrWhiteSpace(request.AccountNumber))
            return BadRequest(new { message = "Tên tài khoản, ngân hàng và số tài khoản là bắt buộc." });
        var account = await db.PaymentAccounts.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (account is null) return NotFound();
        if (account.AccountType == FinancialAccountType.Cash)
            return Conflict(new { message = "Quỹ tiền mặt do Financial Core quản lý và không thể sửa từ danh mục banking." });
        account.Name = request.Name.Trim();
        account.BankName = request.BankName.Trim();
        account.AccountNumber = request.AccountNumber.Trim();
        account.AccountHolder = request.AccountHolder?.Trim() ?? string.Empty;
        account.IsActive = request.IsActive;
        account.DisplayOrder = request.DisplayOrder;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new PaymentAccountItem(account.Id, account.Name, account.BankName, account.AccountNumber, account.AccountHolder, account.IsActive, account.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("payment-accounts/{id:guid}")]
    public async Task<IActionResult> DeletePaymentAccount(Guid id, CancellationToken cancellationToken)
    {
        var account = await db.PaymentAccounts.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (account is null) return NotFound();
        if (account.AccountType == FinancialAccountType.Cash)
            return Conflict(new { message = "Quỹ tiền mặt do Financial Core quản lý và không thể xóa từ danh mục banking." });
        var isReferenced = await db.FinancialPayments.AnyAsync(payment => payment.FinancialAccountId == id, cancellationToken) ||
            await db.PaymentSchedules.AnyAsync(schedule => schedule.ExpectedFinancialAccountId == id, cancellationToken) ||
            await db.FinancialLedgerEntries.AnyAsync(entry => entry.FinancialAccountId == id, cancellationToken);
        if (isReferenced)
            return Conflict(new { message = "Tài khoản đã có giao dịch tài chính. Hãy ngừng hoạt động thay vì xóa để giữ lịch sử đối soát." });
        db.PaymentAccounts.Remove(account);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("installment-providers")]
    public async Task<ActionResult<IReadOnlyList<InstallmentProviderItem>>> GetInstallmentProviders(CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        await EnsureDefaultInstallmentProvidersAsync(companyId, cancellationToken);
        return Ok(await db.InstallmentProviders.AsNoTracking()
            .OrderByDescending(x => x.IsActive).ThenBy(x => x.DisplayOrder).ThenBy(x => x.Name)
            .Select(x => new InstallmentProviderItem(x.Id, x.Name, x.Code, x.IsActive, x.DisplayOrder))
            .ToListAsync(cancellationToken));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("installment-providers")]
    public async Task<ActionResult<InstallmentProviderItem>> CreateInstallmentProvider(SaveInstallmentProviderRequest request, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var name = Clean(request.Name);
        var code = NormalizeServiceTypeCode(request.Code ?? request.Name);
        if (name is null || code.Length == 0) return BadRequest(new { message = "Tên đơn vị trả góp là bắt buộc." });
        if (await db.InstallmentProviders.AnyAsync(x => x.Code == code, cancellationToken))
            return Conflict(new { message = "Mã đơn vị trả góp đã tồn tại." });
        var provider = new InstallmentProvider
        {
            CompanyId = companyId,
            Name = name,
            Code = code,
            IsActive = request.IsActive,
            DisplayOrder = request.DisplayOrder
        };
        db.InstallmentProviders.Add(provider);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new InstallmentProviderItem(provider.Id, provider.Name, provider.Code, provider.IsActive, provider.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPut("installment-providers/{id:guid}")]
    public async Task<ActionResult<InstallmentProviderItem>> UpdateInstallmentProvider(Guid id, SaveInstallmentProviderRequest request, CancellationToken cancellationToken)
    {
        var name = Clean(request.Name);
        var code = NormalizeServiceTypeCode(request.Code ?? request.Name);
        if (name is null || code.Length == 0) return BadRequest(new { message = "Tên đơn vị trả góp là bắt buộc." });
        if (await db.InstallmentProviders.AnyAsync(x => x.Id != id && x.Code == code, cancellationToken))
            return Conflict(new { message = "Mã đơn vị trả góp đã tồn tại." });
        var provider = await db.InstallmentProviders.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (provider is null) return NotFound();
        provider.Name = name;
        provider.Code = code;
        provider.IsActive = request.IsActive;
        provider.DisplayOrder = request.DisplayOrder;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new InstallmentProviderItem(provider.Id, provider.Name, provider.Code, provider.IsActive, provider.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("installment-providers/{id:guid}")]
    public async Task<IActionResult> DeleteInstallmentProvider(Guid id, CancellationToken cancellationToken)
    {
        var provider = await db.InstallmentProviders.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (provider is null) return NotFound();
        db.InstallmentProviders.Remove(provider);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("service-types")]
    public async Task<ActionResult<IReadOnlyList<ServiceTypeItem>>> GetServiceTypes(CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        await EnsureDefaultServiceTypesAsync(companyId, cancellationToken);
        return Ok(await db.ServiceTypes.AsNoTracking()
            .OrderByDescending(x => x.IsActive).ThenBy(x => x.DisplayOrder).ThenBy(x => x.Name)
            .Select(x => new ServiceTypeItem(x.Id, x.Name, x.Code, x.IsActive, x.DisplayOrder))
            .ToListAsync(cancellationToken));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("service-types")]
    public async Task<ActionResult<ServiceTypeItem>> CreateServiceType(SaveServiceTypeRequest request, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var name = Clean(request.Name);
        var code = NormalizeServiceTypeCode(request.Code ?? request.Name);
        if (name is null || code.Length == 0) return BadRequest(new { message = "Tên loại dịch vụ là bắt buộc." });
        if (await db.ServiceTypes.AnyAsync(x => x.Code == code, cancellationToken))
            return Conflict(new { message = "Mã loại dịch vụ đã tồn tại." });
        var serviceType = new ServiceType { CompanyId = companyId, Name = name, Code = code, IsActive = request.IsActive, DisplayOrder = request.DisplayOrder };
        db.ServiceTypes.Add(serviceType);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new ServiceTypeItem(serviceType.Id, serviceType.Name, serviceType.Code, serviceType.IsActive, serviceType.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPut("service-types/{id:guid}")]
    public async Task<ActionResult<ServiceTypeItem>> UpdateServiceType(Guid id, SaveServiceTypeRequest request, CancellationToken cancellationToken)
    {
        var name = Clean(request.Name);
        var code = NormalizeServiceTypeCode(request.Code ?? request.Name);
        if (name is null || code.Length == 0) return BadRequest(new { message = "Tên loại dịch vụ là bắt buộc." });
        if (await db.ServiceTypes.AnyAsync(x => x.Id != id && x.Code == code, cancellationToken))
            return Conflict(new { message = "Mã loại dịch vụ đã tồn tại." });
        var serviceType = await db.ServiceTypes.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (serviceType is null) return NotFound();
        serviceType.Name = name;
        serviceType.Code = code;
        serviceType.IsActive = request.IsActive;
        serviceType.DisplayOrder = request.DisplayOrder;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new ServiceTypeItem(serviceType.Id, serviceType.Name, serviceType.Code, serviceType.IsActive, serviceType.DisplayOrder));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("service-types/{id:guid}")]
    public async Task<IActionResult> DeleteServiceType(Guid id, CancellationToken cancellationToken)
    {
        var serviceType = await db.ServiceTypes.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (serviceType is null) return NotFound();
        var isUsed = await db.SalesInvoiceServiceTypes.AnyAsync(x => x.ServiceTypeId == id, cancellationToken)
            || await db.RepairOrderServiceTypes.AnyAsync(x => x.ServiceTypeId == id, cancellationToken);
        if (isUsed) return BadRequest(new { message = "Loại dịch vụ đã được dùng trên hóa đơn. Hãy chuyển sang trạng thái tắt thay vì xóa." });
        db.ServiceTypes.Remove(serviceType);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("promotions")]
    public async Task<ActionResult<IReadOnlyList<PromotionItem>>> GetPromotions(CancellationToken cancellationToken) =>
        Ok(await db.Promotions.AsNoTracking().OrderByDescending(x => x.IsActive).ThenBy(x => x.Name)
            .Select(x => new PromotionItem(x.Id, x.Name, x.Description, x.DiscountType, x.Value, x.MinimumOrderAmount, x.MaximumDiscountAmount, x.StartsAtUtc, x.EndsAtUtc, x.IsActive))
            .ToListAsync(cancellationToken));

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("promotions")]
    public async Task<ActionResult<PromotionItem>> CreatePromotion(SavePromotionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Value < 0)
            return BadRequest(new { message = "Tên chương trình không được để trống và giá trị khuyến mãi không được âm." });
        var promotion = new Promotion
        {
            CompanyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException(),
            Name = request.Name.Trim(),
            Description = Clean(request.Description),
            DiscountType = request.DiscountType,
            Value = request.Value,
            MinimumOrderAmount = Math.Max(0, request.MinimumOrderAmount),
            MaximumDiscountAmount = request.MaximumDiscountAmount,
            StartsAtUtc = request.StartsAtUtc,
            EndsAtUtc = request.EndsAtUtc,
            IsActive = request.IsActive
        };
        db.Promotions.Add(promotion);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new PromotionItem(promotion.Id, promotion.Name, promotion.Description, promotion.DiscountType, promotion.Value, promotion.MinimumOrderAmount, promotion.MaximumDiscountAmount, promotion.StartsAtUtc, promotion.EndsAtUtc, promotion.IsActive));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPut("promotions/{id:guid}")]
    public async Task<ActionResult<PromotionItem>> UpdatePromotion(Guid id, SavePromotionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Value < 0)
            return BadRequest(new { message = "Tên chương trình không được để trống và giá trị khuyến mãi không được âm." });
        if (request.StartsAtUtc.HasValue && request.EndsAtUtc.HasValue && request.EndsAtUtc < request.StartsAtUtc)
            return BadRequest(new { message = "Ngày kết thúc phải sau ngày bắt đầu." });
        var promotion = await db.Promotions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (promotion is null) return NotFound();
        promotion.Name = request.Name.Trim();
        promotion.Description = Clean(request.Description);
        promotion.DiscountType = request.DiscountType;
        promotion.Value = request.Value;
        promotion.MinimumOrderAmount = Math.Max(0, request.MinimumOrderAmount);
        promotion.MaximumDiscountAmount = request.MaximumDiscountAmount;
        promotion.StartsAtUtc = request.StartsAtUtc;
        promotion.EndsAtUtc = request.EndsAtUtc;
        promotion.IsActive = request.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new PromotionItem(promotion.Id, promotion.Name, promotion.Description, promotion.DiscountType, promotion.Value, promotion.MinimumOrderAmount, promotion.MaximumDiscountAmount, promotion.StartsAtUtc, promotion.EndsAtUtc, promotion.IsActive));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("promotions/{id:guid}")]
    public async Task<IActionResult> DeletePromotion(Guid id, CancellationToken cancellationToken)
    {
        var promotion = await db.Promotions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (promotion is null) return NotFound();
        db.Promotions.Remove(promotion);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("vouchers")]
    public async Task<ActionResult<IReadOnlyList<VoucherItem>>> GetVouchers(CancellationToken cancellationToken) =>
        Ok(await db.Vouchers.AsNoTracking().OrderByDescending(x => x.IsActive).ThenBy(x => x.Code)
            .Select(x => new VoucherItem(x.Id, x.Code, x.Name, x.DiscountType, x.Value, x.MinimumOrderAmount, x.MaximumDiscountAmount, x.StartsAtUtc, x.EndsAtUtc, x.UsageLimit, x.UsedCount, x.IsActive))
            .ToListAsync(cancellationToken));

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("vouchers/validate")]
    public async Task<ActionResult<VoucherValidationResult>> ValidateVoucher([FromQuery] string code, [FromQuery] decimal subtotal, CancellationToken cancellationToken)
    {
        var result = await FindValidVoucher(code, subtotal, DateTimeOffset.UtcNow, cancellationToken);
        if (result.Error is not null) return BadRequest(new { message = result.Error });
        var voucher = result.Voucher!;
        return Ok(new VoucherValidationResult(voucher.Id, voucher.Code, voucher.Name, CalculateDiscount(voucher.DiscountType, voucher.Value, voucher.MaximumDiscountAmount, subtotal)));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPost("vouchers")]
    public async Task<ActionResult<VoucherItem>> CreateVoucher(SaveVoucherRequest request, CancellationToken cancellationToken)
    {
        var code = request.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(request.Name) || request.Value <= 0)
            return BadRequest(new { message = "Mã, tên và giá trị voucher không hợp lệ." });
        if (await db.Vouchers.AnyAsync(x => x.Code == code, cancellationToken))
            return Conflict(new { message = "Mã voucher đã tồn tại." });
        var voucher = new Voucher
        {
            CompanyId = currentUser.CompanyId ?? throw new UnauthorizedAccessException(),
            Code = code,
            Name = request.Name.Trim(),
            DiscountType = request.DiscountType,
            Value = request.Value,
            MinimumOrderAmount = Math.Max(0, request.MinimumOrderAmount),
            MaximumDiscountAmount = request.MaximumDiscountAmount,
            StartsAtUtc = request.StartsAtUtc,
            EndsAtUtc = request.EndsAtUtc,
            UsageLimit = request.UsageLimit,
            IsActive = request.IsActive
        };
        db.Vouchers.Add(voucher);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new VoucherItem(voucher.Id, voucher.Code, voucher.Name, voucher.DiscountType, voucher.Value, voucher.MinimumOrderAmount, voucher.MaximumDiscountAmount, voucher.StartsAtUtc, voucher.EndsAtUtc, voucher.UsageLimit, voucher.UsedCount, voucher.IsActive));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpPut("vouchers/{id:guid}")]
    public async Task<ActionResult<VoucherItem>> UpdateVoucher(Guid id, SaveVoucherRequest request, CancellationToken cancellationToken)
    {
        var code = request.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(request.Name) || request.Value <= 0)
            return BadRequest(new { message = "Mã, tên và giá trị voucher không hợp lệ." });
        if (request.StartsAtUtc.HasValue && request.EndsAtUtc.HasValue && request.EndsAtUtc < request.StartsAtUtc)
            return BadRequest(new { message = "Ngày kết thúc phải sau ngày bắt đầu." });
        if (await db.Vouchers.AnyAsync(x => x.Code == code && x.Id != id, cancellationToken))
            return Conflict(new { message = "Mã voucher đã tồn tại." });
        var voucher = await db.Vouchers.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (voucher is null) return NotFound();
        voucher.Code = code;
        voucher.Name = request.Name.Trim();
        voucher.DiscountType = request.DiscountType;
        voucher.Value = request.Value;
        voucher.MinimumOrderAmount = Math.Max(0, request.MinimumOrderAmount);
        voucher.MaximumDiscountAmount = request.MaximumDiscountAmount;
        voucher.StartsAtUtc = request.StartsAtUtc;
        voucher.EndsAtUtc = request.EndsAtUtc;
        voucher.UsageLimit = request.UsageLimit;
        voucher.IsActive = request.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new VoucherItem(voucher.Id, voucher.Code, voucher.Name, voucher.DiscountType, voucher.Value, voucher.MinimumOrderAmount, voucher.MaximumDiscountAmount, voucher.StartsAtUtc, voucher.EndsAtUtc, voucher.UsageLimit, voucher.UsedCount, voucher.IsActive));
    }

    [Authorize(Policy = Permissions.SalesManage)]
    [HttpDelete("vouchers/{id:guid}")]
    public async Task<IActionResult> DeleteVoucher(Guid id, CancellationToken cancellationToken)
    {
        var voucher = await db.Vouchers.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (voucher is null) return NotFound();
        db.Vouchers.Remove(voucher);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task EnsureDefaultServiceTypesAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var defaults = new (string Name, string Code, int Order)[]
        {
            ("Laptop", "LAPTOP", 10),
            ("PC", "PC", 20),
            ("Vệ sinh", "VE-SINH", 30),
            ("Sửa Mainboard", "SUA-MAINBOARD", 40),
            ("Thay LCD", "THAY-LCD", 50),
            ("Thay Phím", "THAY-PHIM", 60),
            ("Thay Loa", "THAY-LOA", 70)
        };
        var existingCodes = await db.ServiceTypes.Select(x => x.Code).ToListAsync(cancellationToken);
        var missing = defaults.Where(item => !existingCodes.Contains(item.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count == 0) return;
        db.ServiceTypes.AddRange(missing.Select(item => new ServiceType
        {
            CompanyId = companyId,
            Name = item.Name,
            Code = item.Code,
            IsActive = true,
            DisplayOrder = item.Order
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureDefaultInstallmentProvidersAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var defaults = new (string Name, string Code, int Order)[]
        {
            ("HD Saison", "HD-SAISON", 10),
            ("Home Credit", "HOME-CREDIT", 20),
            ("FE Credit", "FE-CREDIT", 30),
            ("Mirae Asset Finance", "MIRAE-ASSET", 40),
            ("Shinhan Finance", "SHINHAN-FINANCE", 50),
            ("JACCS", "JACCS", 60),
            ("Trả góp nội bộ", "NOI-BO", 70)
        };
        var existingCodes = await db.InstallmentProviders.IgnoreQueryFilters()
            .Where(x => x.CompanyId == companyId)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);
        var missing = defaults.Where(item => !existingCodes.Contains(item.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count == 0) return;
        db.InstallmentProviders.AddRange(missing.Select(item => new InstallmentProvider
        {
            CompanyId = companyId,
            Name = item.Name,
            Code = item.Code,
            IsActive = true,
            DisplayOrder = item.Order
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static IReadOnlyList<CreateRepairOrderRequest> GetRepairRequests(CreateSalesInvoiceRequest request)
    {
        if (request.Repairs is { Count: > 0 }) return request.Repairs;
        return request.Repair is null ? [] : [request.Repair];
    }

    private static IReadOnlyList<CreateRepairServiceRequest> GetRepairServices(CreateRepairOrderRequest request)
    {
        if (request.Services is { Count: > 0 })
            return request.Services
                .GroupBy(x => x.ServiceTypeId)
                .Select(group => new CreateRepairServiceRequest(
                    group.Key,
                    group.Sum(x => x.Amount),
                    group.Select(x => Clean(x.Notes)).FirstOrDefault(x => x is not null),
                    group.Select(x => Clean(x.WarrantyPeriod)).FirstOrDefault(x => x is not null) ?? "3 tháng"))
                .ToList();

        var legacyIds = request.ServiceTypeIds?.Distinct().ToList() ?? [];
        return legacyIds.Select((id, index) => new CreateRepairServiceRequest(id, index == 0 ? request.EstimatedCost : 0, null, "3 tháng")).ToList();
    }

    private static bool TryAddServiceTypeIds(
        IEnumerable<Guid>? requestedIds,
        IReadOnlyDictionary<Guid, ServiceType> activeServiceTypes,
        ISet<Guid> selectedIds,
        out string? error)
    {
        foreach (var id in requestedIds ?? [])
        {
            if (!activeServiceTypes.ContainsKey(id))
            {
                error = "Có loại dịch vụ không tồn tại hoặc đã bị tắt.";
                return false;
            }
            selectedIds.Add(id);
        }
        error = null;
        return true;
    }

    private static string? DetectProductServiceTypeCode(string productName, string? categoryName)
    {
        var normalized = $" {NormalizeSearchText(categoryName)} {NormalizeSearchText(productName)} ";
        if (normalized.Contains(" LAPTOP ") || normalized.Contains(" MAY TINH XACH TAY ") || normalized.Contains(" NOTEBOOK ")) return "LAPTOP";
        if (normalized.Contains(" PC ") || normalized.Contains(" DESKTOP ") || normalized.Contains(" MAY TINH DE BAN ") || normalized.Contains(" FULL BO ")) return "PC";
        return null;
    }

    private static string NormalizeSearchText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Trim().ToUpperInvariant().Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.IsLetterOrDigit(character) ? character : ' ');
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string NormalizeServiceTypeCode(string value) => NormalizeSearchText(value).Replace(' ', '-');

    private async Task<string?> ApplyDiscountsAsync(
        SalesInvoice invoice,
        CreateSalesInvoiceRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        invoice.PromotionId = null;
        invoice.PromotionName = null;
        invoice.PromotionDiscountAmount = 0;
        invoice.VoucherId = null;
        invoice.VoucherCode = null;
        invoice.VoucherDiscountAmount = 0;
        invoice.DiscountAmount = 0;

        var requestedDiscounts = request.Discounts?.ToList() ?? [];
        if (requestedDiscounts.Count == 0)
        {
            if (request.PromotionId.HasValue)
                requestedDiscounts.Add(new CreateSalesDiscountRequest(SalesDiscountSource.Promotion, request.PromotionId, null, null, 0, null));
            if (request.ManualDiscountAmount > 0)
                requestedDiscounts.Add(new CreateSalesDiscountRequest(SalesDiscountSource.Manual, null, null, request.ManualDiscountName, request.ManualDiscountAmount, null));
            if (!string.IsNullOrWhiteSpace(request.VoucherCode))
                requestedDiscounts.Add(new CreateSalesDiscountRequest(SalesDiscountSource.Voucher, null, request.VoucherCode, null, 0, null));
        }

        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction != null)
            foreach (var code in requestedDiscounts.Where(d => d.Source == SalesDiscountSource.Voucher)
                .Select(d => d.VoucherCode?.Trim().ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal))
                await LockSalesKey($"voucher:{invoice.CompanyId}:{code}", cancellationToken);
        var seenPromotions = new HashSet<Guid>();
        var seenVouchers = new HashSet<Guid>();
        var remaining = invoice.Subtotal;
        foreach (var discountRequest in requestedDiscounts)
        {
            if (remaining <= 0 && discountRequest.Source != SalesDiscountSource.Promotion) continue;
            var isGift = false;
            string name;
            string? code = null;
            Guid? promotionId = null;
            Guid? voucherId = null;
            decimal amount;

            switch (discountRequest.Source)
            {
                case SalesDiscountSource.Promotion:
                    {
                        if (!discountRequest.PromotionId.HasValue)
                            return "Dòng khuyến mãi chưa chọn chương trình.";
                        var promotion = await db.Promotions.SingleOrDefaultAsync(
                            x => x.Id == discountRequest.PromotionId.Value && x.IsActive,
                            cancellationToken);
                        if (promotion is null || !IsAvailable(promotion.StartsAtUtc, promotion.EndsAtUtc, now) || invoice.Subtotal < promotion.MinimumOrderAmount)
                            return "Có chương trình khuyến mãi không còn hợp lệ cho hóa đơn này.";
                        if (!seenPromotions.Add(promotion.Id))
                            return $"Khuyến mãi {promotion.Name} đã được thêm trùng.";
                        isGift = promotion.Value == 0m;
                        if (remaining <= 0 && !isGift) continue;
                        promotionId = promotion.Id;
                        name = promotion.Name;
                        amount = CalculateDiscount(promotion.DiscountType, promotion.Value, promotion.MaximumDiscountAmount, invoice.Subtotal);
                        invoice.PromotionId ??= promotion.Id;
                        invoice.PromotionName = JoinDiscountNames(invoice.PromotionName, promotion.Name);
                        break;
                    }
                case SalesDiscountSource.Voucher:
                    {
                        if (string.IsNullOrWhiteSpace(discountRequest.VoucherCode))
                            return "Dòng voucher chưa có mã.";
                        var voucherResult = await FindValidVoucher(discountRequest.VoucherCode, invoice.Subtotal, now, cancellationToken);
                        if (voucherResult.Error is not null) return voucherResult.Error;
                        var voucher = voucherResult.Voucher!;
                        if (!seenVouchers.Add(voucher.Id))
                            return $"Voucher {voucher.Code} đã được thêm trùng.";
                        voucherId = voucher.Id;
                        code = voucher.Code;
                        name = voucher.Name;
                        amount = CalculateDiscount(voucher.DiscountType, voucher.Value, voucher.MaximumDiscountAmount, invoice.Subtotal);
                        voucher.UsedCount++;
                        invoice.VoucherId ??= voucher.Id;
                        invoice.VoucherCode = JoinDiscountNames(invoice.VoucherCode, voucher.Code);
                        break;
                    }
                case SalesDiscountSource.Manual:
                    {
                        if (discountRequest.Amount <= 0)
                            return "Số tiền giảm nhập tay phải lớn hơn 0.";
                        name = Clean(discountRequest.Name) ?? "Giảm giá nhập tay";
                        amount = discountRequest.Amount;
                        invoice.PromotionName = JoinDiscountNames(invoice.PromotionName, name);
                        break;
                    }
                default:
                    return "Loại giảm giá không hợp lệ.";
            }

            amount = SalePricing.CapDiscount(remaining, amount);
            if (amount <= 0 && !isGift) continue;
            var discount = new SalesDiscountLine
            {
                CompanyId = invoice.CompanyId,
                SalesInvoiceId = invoice.Id,
                Source = discountRequest.Source,
                PromotionId = promotionId,
                VoucherId = voucherId,
                Name = name,
                Code = code,
                Amount = amount,
                Notes = Clean(discountRequest.Notes)
            };
            db.SalesDiscountLines.Add(discount);
            if (!invoice.Discounts.Contains(discount)) invoice.Discounts.Add(discount);
            if (discountRequest.Source == SalesDiscountSource.Voucher)
                invoice.VoucherDiscountAmount += amount;
            else
                invoice.PromotionDiscountAmount += amount;
            invoice.DiscountAmount += amount;
            remaining -= amount;
        }

        invoice.TotalAmount = Math.Max(0, invoice.Subtotal - invoice.DiscountAmount + invoice.TaxAmount);
        return null;
    }

    private async Task RestoreVoucherUsageAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        var voucherIds = invoice.Discounts
            .Where(x => x.Source == SalesDiscountSource.Voucher && x.VoucherId.HasValue)
            .Select(x => x.VoucherId!.Value)
            .Distinct()
            .ToList();
        if (voucherIds.Count == 0 && invoice.VoucherId.HasValue) voucherIds.Add(invoice.VoucherId.Value);
        if (voucherIds.Count == 0) return;
        var vouchers = await db.Vouchers.IgnoreQueryFilters()
            .Where(x => voucherIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        foreach (var voucher in vouchers)
            if (voucher.UsedCount > 0) voucher.UsedCount--;
    }

    private async Task<string> NextInvoiceNumber(SalesInvoiceType type, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var localNow = TimeZoneInfo.ConvertTime(now, GetBusinessTimeZone());
        var prefix = $"{(type == SalesInvoiceType.Repair ? "SC" : "HD")}{localNow:yyyyMMdd}-";
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction != null)
            await LockSalesKey($"document:{currentUser.CompanyId}:{prefix}", cancellationToken);
        var last = await db.SalesInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == currentUser.CompanyId && x.Number.StartsWith(prefix))
            .OrderByDescending(x => x.Number.Length).ThenByDescending(x => x.Number)
            .Select(x => x.Number)
            .FirstOrDefaultAsync(cancellationToken);
        var next = last is not null && int.TryParse(last[prefix.Length..], out var parsed) ? parsed + 1 : 1;
        return $"{prefix}{next:000}";
    }

    private async Task<string> NextCustomerCode(CancellationToken cancellationToken)
    {
        var codes = await db.Customers.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == currentUser.CompanyId && x.Code.StartsWith("KH"))
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);
        var nextNumber = codes
            .Select(code => int.TryParse(code.AsSpan(2), out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;
        return $"KH{nextNumber:000000}";
    }

    private async Task<(Customer? Customer, string? Error)> ResolveCustomerAsync(
        Guid? customerId,
        string normalizedPhone,
        CancellationToken cancellationToken)
    {
        if (customerId.HasValue)
        {
            var selectedCustomer = await db.Customers.SingleOrDefaultAsync(x => x.Id == customerId.Value, cancellationToken);
            if (selectedCustomer is null)
                return (null, "Hồ sơ khách hàng đã chọn không còn tồn tại.");
            if (NormalizePhone(selectedCustomer.Phone ?? string.Empty) != normalizedPhone)
                return (null, "Số điện thoại không khớp với hồ sơ khách hàng đã chọn. Hãy tra cứu lại khách hàng.");
            return (selectedCustomer, null);
        }

        var matches = await CustomerProfiles.Matches(db, normalizedPhone)
            .OrderByDescending(x => x.TotalSpent)
            .ThenByDescending(x => x.UpdatedAtUtc)
            .Take(2)
            .ToListAsync(cancellationToken);
        if (matches.Count > 1)
            return (null, "Số điện thoại này có nhiều hồ sơ khách hàng. Hãy chọn đúng một hồ sơ trước khi lưu.");
        return (matches.SingleOrDefault(), null);
    }

    private async Task<(Voucher? Voucher, string? Error)> FindValidVoucher(string code, decimal subtotal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var voucher = await db.Vouchers.SingleOrDefaultAsync(x => x.Code == normalized, cancellationToken);
        if (voucher != null && db.Database.CurrentTransaction != null && db.Entry(voucher).State == EntityState.Unchanged)
            await db.Entry(voucher).ReloadAsync(cancellationToken);
        if (voucher is null || !voucher.IsActive) return (null, "Mã voucher không tồn tại hoặc đã tắt.");
        if (!IsAvailable(voucher.StartsAtUtc, voucher.EndsAtUtc, now)) return (null, "Mã voucher chưa đến thời gian sử dụng hoặc đã hết hạn.");
        if (voucher.UsageLimit.HasValue && voucher.UsedCount >= voucher.UsageLimit.Value) return (null, "Mã voucher đã hết lượt sử dụng.");
        if (subtotal < voucher.MinimumOrderAmount) return (null, $"Hóa đơn chưa đạt giá trị tối thiểu {voucher.MinimumOrderAmount:n0} đ.");
        return (voucher, null);
    }

    private static InvoiceStatus ResolveStatus(decimal total, decimal paid) => paid >= total
        ? InvoiceStatus.Paid
        : paid > 0 ? InvoiceStatus.PartiallyPaid : InvoiceStatus.Confirmed;

    private static DocumentPaymentStatus ResolvePaymentStatus(decimal total, decimal paid) => paid >= total
        ? DocumentPaymentStatus.Paid
        : paid > 0m ? DocumentPaymentStatus.PartiallyPaid : DocumentPaymentStatus.Unpaid;

    private bool CanPerform(string permission, string compatibilityPermission) =>
        User.IsInRole(SystemRoles.Administrator) ||
        User.IsInRole(SystemRoles.Manager) ||
        User.HasClaim("permission", permission) ||
        User.HasClaim("permission", compatibilityPermission);

    private bool CanPerformExact(string permission) =>
        User.IsInRole(SystemRoles.Administrator) ||
        User.HasClaim("permission", permission);

    private bool CanDeliverWithDebt() =>
        User.IsInRole(SystemRoles.Administrator) ||
        User.IsInRole(SystemRoles.Manager) ||
        User.HasClaim("permission", Permissions.SalesDeliverWithDebt);

    private bool CanDeliverRepairWithDebt() =>
        User.IsInRole(SystemRoles.Administrator) ||
        User.IsInRole(SystemRoles.Manager) ||
        User.HasClaim("permission", Permissions.RepairDeliverWithDebt);

    private void TransitionSalesStatus(
        SalesInvoice invoice,
        SalesOrderStatus target,
        DateTimeOffset changedAtUtc,
        string? reason)
    {
        var current = invoice.SalesOrderStatus;
        if (current == target) return;
        invoice.SalesOrderStatus = target;
        invoice.ConcurrencyToken = Guid.NewGuid();
        var history = new SalesStatusHistory
        {
            CompanyId = invoice.CompanyId,
            FromStatus = current,
            ToStatus = target,
            ChangedAtUtc = changedAtUtc,
            Reason = Clean(reason)
        };
        invoice.StatusHistory.Add(history);
        db.Entry(history).State = EntityState.Added;
    }

    private static bool CanTransitionRepair(RepairStatus current, RepairStatus target) => target switch
    {
        RepairStatus.InProgress => current is RepairStatus.Received or RepairStatus.Diagnosing,
        RepairStatus.Diagnosing => current is RepairStatus.Received or RepairStatus.Diagnosing,
        RepairStatus.AwaitingCustomerApproval => current is RepairStatus.Diagnosing or RepairStatus.Quoted or RepairStatus.AwaitingCustomerApproval,
        RepairStatus.Repairing => current is RepairStatus.Quoted or RepairStatus.AwaitingCustomerApproval or RepairStatus.Repairing or RepairStatus.InProgress or RepairStatus.AwaitingParts,
        RepairStatus.AwaitingPickup => current is RepairStatus.Repairing or RepairStatus.InProgress or RepairStatus.AwaitingParts or RepairStatus.RepairCompleted or RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn,
        RepairStatus.Delivered => current is RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn,
        _ => false
    };

    private void TransitionRepairStatus(
        RepairOrder repair,
        RepairStatus target,
        DateTimeOffset changedAtUtc,
        string? reason,
        Guid? technicianUserId)
    {
        var current = repair.Status;
        if (current == target) return;
        repair.Status = target;
        repair.TechnicianUserId = technicianUserId ?? repair.TechnicianUserId;
        repair.ConcurrencyToken = Guid.NewGuid();
        repair.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (target == RepairStatus.InProgress) repair.RepairStartedAtUtc ??= changedAtUtc;
        if (target == RepairStatus.Diagnosing) repair.DiagnosedAtUtc = changedAtUtc;
        if (target == RepairStatus.AwaitingCustomerApproval) repair.QuotedAtUtc = changedAtUtc;
        if (target == RepairStatus.Repairing)
        {
            repair.CustomerApprovedAtUtc = changedAtUtc;
            repair.RepairStartedAtUtc ??= changedAtUtc;
        }
        if (target == RepairStatus.AwaitingPickup) repair.CompletedAtUtc = changedAtUtc;
        if (target is RepairStatus.Delivered or RepairStatus.Returned) repair.DeliveredAtUtc = changedAtUtc;
        var history = new RepairStatusHistory
        {
            CompanyId = repair.CompanyId,
            FromStatus = current,
            ToStatus = target,
            ChangedAtUtc = changedAtUtc,
            TechnicianUserId = technicianUserId,
            Reason = Clean(reason)
        };
        repair.StatusHistory.Add(history);
        db.Entry(history).State = EntityState.Added;
    }

    private static RepairStatus ResolveAggregateRepairStatus(IEnumerable<RepairOrder> repairs)
    {
        var statuses = repairs.Select(item => item.Status).ToList();
        if (statuses.Count == 0) return RepairStatus.Received;
        statuses.RemoveAll(status => status == RepairStatus.Cancelled);
        if (statuses.Count == 0) return RepairStatus.Cancelled;
        if (statuses.All(status => status == RepairStatus.Returned)) return RepairStatus.Returned;
        statuses.RemoveAll(status => status is RepairStatus.Delivered or RepairStatus.Returned);
        if (statuses.Count == 0) return RepairStatus.Delivered;
        if (statuses.All(status => status == RepairStatus.Stopped)) return RepairStatus.Stopped;
        if (statuses[0] is RepairStatus.Quoted or RepairStatus.AwaitingParts or RepairStatus.RepairCompleted &&
            statuses.All(status => status == statuses[0])) return statuses[0];
        if (statuses.Contains(RepairStatus.Stopped)) return RepairStatus.AwaitingPickup;
        if (statuses.Any(item => item is RepairStatus.AwaitingPickup or RepairStatus.ReadyForReturn)) return RepairStatus.AwaitingPickup;
        if (statuses.Any(item => item is RepairStatus.Repairing or RepairStatus.InProgress or RepairStatus.AwaitingParts or RepairStatus.RepairCompleted)) return RepairStatus.Repairing;
        if (statuses.Any(item => item is RepairStatus.Quoted or RepairStatus.AwaitingCustomerApproval)) return RepairStatus.AwaitingCustomerApproval;
        if (statuses.Any(item => item == RepairStatus.Diagnosing)) return RepairStatus.Diagnosing;
        return RepairStatus.Received;
    }

    private static SalesInventoryReservation NewReservation(
        SalesInvoice invoice,
        SalesInvoiceLine line,
        decimal quantity,
        DateTimeOffset reservedAtUtc,
        string? reason,
        Guid? productSerialId) =>
        new()
        {
            CompanyId = invoice.CompanyId,
            SalesInvoiceId = invoice.Id,
            SalesInvoiceLineId = line.Id,
            ProductId = line.ProductId!.Value,
            ProductSerialId = productSerialId,
            Quantity = quantity,
            ReservedAtUtc = reservedAtUtc,
            Reason = Clean(reason)
        };

    private static List<string> NormalizeSerialNumbers(IEnumerable<string>? serialNumbers) =>
        (serialNumbers ?? [])
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string> DeserializeSerialNumbers(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return NormalizeSerialNumbers(JsonSerializer.Deserialize<List<string>>(json));
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private FinancialCommandContext BuildFinancialCommandContext(
        SalesInvoice invoice,
        string scope,
        string idempotencyKey,
        DateTimeOffset effectiveAtUtc,
        object command)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command))));
        return new FinancialCommandContext(
            invoice.CompanyId,
            currentUser.UserId ?? throw new UnauthorizedAccessException(),
            scope,
            idempotencyKey,
            fingerprint,
            effectiveAtUtc,
            HttpContext.TraceIdentifier);
    }

    private async Task<Guid> ResolveRefundAccountAsync(
        PaymentMethod method,
        Guid? requestedAccountId,
        CancellationToken cancellationToken)
    {
        if (method == PaymentMethod.Cash)
        {
            var cashAccounts = await db.PaymentAccounts
                .Where(item => item.IsActive && item.AccountType == FinancialAccountType.Cash)
                .Select(item => item.Id)
                .Take(2)
                .ToListAsync(cancellationToken);
            if (cashAccounts.Count != 1)
                throw new FinancialServiceException(FinancialErrorCodes.ResourceStateInvalid, "Cần đúng một quỹ tiền mặt đang hoạt động để hoàn tiền.");
            return cashAccounts[0];
        }

        if (!requestedAccountId.HasValue || !await db.PaymentAccounts.AnyAsync(item =>
                item.Id == requestedAccountId.Value &&
                item.IsActive &&
                item.AccountType != FinancialAccountType.Cash,
                cancellationToken))
        {
            throw new FinancialServiceException(FinancialErrorCodes.CrossCompanyReference, "Tài khoản hoàn tiền không tồn tại hoặc đã ngừng hoạt động.");
        }
        return requestedAccountId.Value;
    }

    private async Task ReserveAllProductLinesAsync(
        SalesInvoice invoice,
        DateTimeOffset reservedAtUtc,
        string reason,
        CancellationToken cancellationToken)
    {
        var productLines = invoice.Lines.Where(line => line.ProductId.HasValue).ToList();
        foreach (var line in productLines)
        {
            var product = await db.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {line.ProductId!.Value} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (!product.TrackInventory) continue;
            var reservedElsewhere = await db.SalesInventoryReservations
                .Where(item => item.ProductId == product.Id &&
                    item.SalesInvoiceId != invoice.Id &&
                    item.Status == SalesReservationStatus.Active)
                .SumAsync(item => item.Quantity, cancellationToken);
            if (product.StockQuantity - reservedElsewhere < line.Quantity)
            {
                throw new FinancialServiceException(
                    FinancialErrorCodes.ValidationFailed,
                    $"Sản phẩm {product.Name} không đủ số lượng khả dụng để giữ hàng.");
            }

            var reservation = new SalesInventoryReservation
            {
                CompanyId = invoice.CompanyId,
                SalesInvoiceLineId = line.Id,
                ProductId = product.Id,
                Quantity = line.Quantity,
                ReservedAtUtc = reservedAtUtc,
                Reason = reason
            };
            invoice.InventoryReservations.Add(reservation);
            db.Entry(reservation).State = EntityState.Added;
        }

        if (invoice.SalesOrderStatus != SalesOrderStatus.AwaitingDelivery)
        {
            var previous = invoice.SalesOrderStatus;
            invoice.SalesOrderStatus = SalesOrderStatus.AwaitingDelivery;
            var history = new SalesStatusHistory
            {
                CompanyId = invoice.CompanyId,
                FromStatus = previous,
                ToStatus = SalesOrderStatus.AwaitingDelivery,
                ChangedAtUtc = reservedAtUtc,
                Reason = reason
            };
            invoice.StatusHistory.Add(history);
            db.Entry(history).State = EntityState.Added;
        }
        invoice.ConcurrencyToken = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RecognizeSaleRevenueAsync(
        SalesInvoice invoice,
        DateTimeOffset deliveredAtUtc,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!financialPayments.IsFinancialCoreWriter) return;
        if (revenueRecognition is null)
            throw new InvalidOperationException("Revenue recognition service is required by the Financial Core writer.");
        if (await db.RevenueEvents.AnyAsync(item =>
                item.SalesInvoiceId == invoice.Id &&
                item.RepairOrderId == null &&
                item.EventType == RevenueEventType.Recognition &&
                item.Status == FinancialRecordStatus.Posted,
                cancellationToken))
        {
            return;
        }

        var actorUserId = currentUser.UserId ?? throw new UnauthorizedAccessException();
        var command = new RecognizeRevenueCommand(
            invoice.Id,
            null,
            invoice.TotalAmount,
            deliveredAtUtc,
            "Ghi nhận doanh thu khi bàn giao hàng");
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command))));
        await revenueRecognition.RecognizeAsync(
            new FinancialCommandContext(
                invoice.CompanyId,
                actorUserId,
                "sales-delivery-revenue",
                $"{idempotencyKey}:revenue",
                fingerprint,
                deliveredAtUtc,
                HttpContext.TraceIdentifier),
            command,
            cancellationToken);
        invoice.RevenueRecognizedAtUtc = deliveredAtUtc;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RecognizeRepairRevenueAsync(
        SalesInvoice invoice,
        DateTimeOffset deliveredAtUtc,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!financialPayments.IsFinancialCoreWriter) return;
        if (revenueRecognition is null)
            throw new InvalidOperationException("Revenue recognition service is required by the Financial Core writer.");
        var repairs = invoice.Repairs.OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id).ToList();
        var postedRepairIds = await db.RevenueEvents
            .Where(item => item.SalesInvoiceId == invoice.Id &&
                item.RepairOrderId.HasValue &&
                item.EventType == RevenueEventType.Recognition &&
                item.Status == FinancialRecordStatus.Posted)
            .Select(item => item.RepairOrderId!.Value)
            .ToListAsync(cancellationToken);
        if (postedRepairIds.Count > 0)
        {
            if (postedRepairIds.Count == repairs.Count)
            {
                invoice.RevenueRecognizedAtUtc ??= deliveredAtUtc;
                return;
            }
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Phiếu sửa chữa đang có dữ liệu doanh thu dở dang và cần đối soát trước khi bàn giao.");
        }

        var netTotal = await NetTotalAsync(invoice, cancellationToken);
        var basisTotal = repairs.Sum(item => Math.Max(0m, item.EstimatedCost));
        var remaining = netTotal;
        for (var index = 0; index < repairs.Count; index++)
        {
            var repair = repairs[index];
            var amount = index == repairs.Count - 1
                ? remaining
                : basisTotal > 0m
                    ? Math.Round(netTotal * Math.Max(0m, repair.EstimatedCost) / basisTotal, 2, MidpointRounding.AwayFromZero)
                    : Math.Round(netTotal / repairs.Count, 2, MidpointRounding.AwayFromZero);
            remaining -= amount;
            if (amount <= 0m) continue;
            var command = new RecognizeRevenueCommand(
                invoice.Id,
                repair.Id,
                amount,
                deliveredAtUtc,
                $"Ghi nhận doanh thu khi bàn giao {repair.DeviceModel}");
            var fingerprint = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command))));
            await revenueRecognition.RecognizeAsync(
                new FinancialCommandContext(
                    invoice.CompanyId,
                    currentUser.UserId ?? throw new UnauthorizedAccessException(),
                    $"repair-delivery-revenue:{repair.Id:N}",
                    $"{idempotencyKey}:revenue:{repair.Id:N}",
                    fingerprint,
                    deliveredAtUtc,
                    HttpContext.TraceIdentifier),
                command,
                cancellationToken);
        }
        invoice.RevenueRecognizedAtUtc = deliveredAtUtc;
    }

    private string? GetFinancialIdempotencyKey()
    {
        if (HttpContext?.Request.Headers.TryGetValue("Idempotency-Key", out var values) != true)
            return null;
        var value = values.FirstOrDefault()?.Trim();
        return string.IsNullOrWhiteSpace(value) || value.Length > 150 ? null : value;
    }

    private static FinancialDocumentPaymentDraft ToFinancialDraft(CreateSalesPaymentRequest request) =>
        new(
            request.Method == PaymentMethod.Cash
                ? FinancialPaymentMethod.Cash
                : FinancialPaymentMethod.BankTransfer,
            request.PaymentAccountId,
            request.Amount,
            (request.PaidAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            Clean(request.Reference),
            Clean(request.Notes));

    internal static IQueryable<PaymentSalesAllocation> ValidCoreSalesAllocations(AppDbContext db) =>
        db.PaymentSalesAllocations.AsNoTracking().Where(allocation =>
            allocation.Status == FinancialRecordStatus.Posted &&
            allocation.ReversalOfAllocationId == null &&
            allocation.Payment.Status != PaymentStatus.Reversed &&
            allocation.Payment.Status != PaymentStatus.Failed &&
            !db.PaymentSalesAllocations.Any(reversal =>
                reversal.ReversalOfAllocationId == allocation.Id &&
                reversal.Status == FinancialRecordStatus.Posted));

    private async Task ReplaceCoreInstallmentScheduleAsync(
        SalesInvoice invoice,
        string? installmentProviderName,
        decimal settledAmount,
        CancellationToken cancellationToken)
    {
        FinancialSalesScheduleRequest? schedule = null;
        var scheduledAmount = invoice.TotalAmount - settledAmount;
        if (invoice.IsInstallment && scheduledAmount > 0m)
        {
            var providerId = string.IsNullOrWhiteSpace(installmentProviderName)
                ? null
                : await db.InstallmentProviders
                    .Where(item => item.IsActive && item.Name == installmentProviderName)
                    .Select(item => (Guid?)item.Id)
                    .SingleOrDefaultAsync(cancellationToken);
            schedule = new FinancialSalesScheduleRequest(
                invoice.Id,
                invoice.CustomerId,
                providerId,
                invoice.InstallmentPaymentAccountId
                    ?? throw new InvalidOperationException("Installment financial account is required."),
                scheduledAmount,
                invoice.PaymentDueDateUtc
                    ?? throw new InvalidOperationException("Installment due date is required."),
                string.IsNullOrWhiteSpace(installmentProviderName)
                    ? "Khoản tiền góp dự kiến"
                    : $"Đơn vị trả góp: {installmentProviderName}");
        }

        await financialPayments.ReplacePendingSalesScheduleAsync(
            schedule,
            invoice.Id,
            cancellationToken);
    }

    private static decimal CalculateDiscount(DiscountType type, decimal value, decimal? maximum, decimal subtotal)
    {
        var discount = type == DiscountType.Percentage ? subtotal * value / 100m : value;
        if (maximum.HasValue) discount = Math.Min(discount, maximum.Value);
        return Math.Clamp(discount, 0, subtotal);
    }

    private static bool IsAvailable(DateTimeOffset? startsAt, DateTimeOffset? endsAt, DateTimeOffset now) =>
        (!startsAt.HasValue || startsAt <= now) && (!endsAt.HasValue || endsAt >= now);

    private static string NormalizePhone(string value) => CustomerProfiles.Phone(value) ?? "";
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string JoinDiscountNames(string? current, string next) => string.IsNullOrWhiteSpace(current) ? next : $"{current} + {next}";
    private static RepairStatus NormalizeProcessingStatus(RepairStatus? status) => status ?? RepairStatus.Received;
    private static bool IsProcessed(SalesInvoice invoice) => IsRevenueEligible(invoice);
    private static bool IsRevenueEligible(SalesInvoice invoice) =>
        invoice.Type == SalesInvoiceType.Sale
            ? invoice.SalesOrderStatus is null or SalesOrderStatus.Delivered
            : invoice.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned;
    private static TimeZoneInfo GetBusinessTimeZone() => TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static bool TryParseBusinessDate(string value, out DateTimeOffset startUtc, out DateTimeOffset endUtc)
    {
        var formats = new[] { "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "yyyy-M-d", "yyyy-MM-dd" };
        if (!DateTime.TryParseExact(value.Trim(), formats, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.AllowWhiteSpaces, out var date))
        {
            startUtc = default;
            endUtc = default;
            return false;
        }

        var localStart = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, GetBusinessTimeZone()), TimeSpan.Zero);
        endUtc = startUtc.AddDays(1);
        return true;
    }

    private static bool TryParseMoneySearch(string value, out decimal amount)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Any(character =>
                !char.IsDigit(character) && !char.IsWhiteSpace(character) && character is not '.' and not ',' and not 'đ' and not 'Đ' and not '₫'))
        {
            amount = default;
            return false;
        }

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out amount);
    }

    private static string NormalizeSearchKeyword(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(character));
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private async Task<SalesInvoiceDetails> ToDetailsAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == invoice.CompanyId, cancellationToken);
        var issuer = invoice.CreatedByUserId.HasValue
            ? await db.Users.AsNoTracking().Where(x => x.Id == invoice.CreatedByUserId.Value)
                .Select(x => new InvoiceIssuerItem(x.Id, x.FullName, x.Email))
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        if (issuer is null && currentUser.UserId.HasValue)
        {
            issuer = await db.Users.AsNoTracking().Where(x => x.Id == currentUser.UserId.Value)
                .Select(x => new InvoiceIssuerItem(x.Id, x.FullName, x.Email))
                .SingleOrDefaultAsync(cancellationToken);
        }
        issuer ??= new InvoiceIssuerItem(null, "Nhân viên", null);

        var discounts = invoice.Discounts
            .OrderBy(x => x.CreatedAtUtc)
            .Select(x => new SalesDiscountItem(x.Id, x.Source, x.PromotionId, x.VoucherId, x.Name, x.Code, x.Amount, x.Notes))
            .ToList();
        if (discounts.Count == 0)
        {
            if (invoice.PromotionDiscountAmount > 0)
                discounts.Add(new SalesDiscountItem(Guid.Empty, SalesDiscountSource.Promotion, invoice.PromotionId, null, invoice.PromotionName ?? "Khuyến mãi", null, invoice.PromotionDiscountAmount, null));
            if (invoice.VoucherDiscountAmount > 0)
                discounts.Add(new SalesDiscountItem(Guid.Empty, SalesDiscountSource.Voucher, null, invoice.VoucherId, invoice.VoucherCode ?? "Voucher", invoice.VoucherCode, invoice.VoucherDiscountAmount, null));
        }

        var serviceTypes = await db.SalesInvoiceServiceTypes.AsNoTracking()
            .Where(x => x.SalesInvoiceId == invoice.Id)
            .OrderBy(x => x.ServiceType.DisplayOrder).ThenBy(x => x.ServiceType.Name)
            .Select(x => new ServiceTypeItem(x.ServiceType.Id, x.ServiceType.Name, x.ServiceType.Code, x.ServiceType.IsActive, x.ServiceType.DisplayOrder))
            .ToListAsync(cancellationToken);
        var repairs = await db.RepairOrders.AsNoTracking()
            .Where(x => x.SalesInvoiceId == invoice.Id)
            .Include(x => x.ServiceTypes).ThenInclude(x => x.ServiceType)
            .Include(x => x.StatusHistory)
            .OrderBy(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        var actorIds = repairs.SelectMany(x => x.StatusHistory).Where(x => x.TechnicianUserId.HasValue)
            .Select(x => x.TechnicianUserId!.Value).Distinct().ToList();
        var actorNames = actorIds.Count == 0 ? new Dictionary<Guid, string>() :
            await db.Users.AsNoTracking().Where(x => actorIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.FullName, cancellationToken);
        var repairItems = repairs.Select(repair => new RepairOrderItem(
            repair.DeviceModel,
            repair.SerialNumber,
            repair.Accessories,
            repair.DeviceCondition,
            repair.CustomerRequest,
            repair.TechnicianAssessment,
            repair.EstimatedCost,
            repair.ExpectedReturnAtUtc,
            repair.Status,
            repair.Notes)
        {
            Id = repair.Id,
            TechnicianUserId = repair.TechnicianUserId,
            ReceivedAtUtc = repair.ReceivedAtUtc,
            DiagnosedAtUtc = repair.DiagnosedAtUtc,
            QuotedAtUtc = repair.QuotedAtUtc,
            CustomerApprovedAtUtc = repair.CustomerApprovedAtUtc,
            RepairStartedAtUtc = repair.RepairStartedAtUtc,
            CompletedAtUtc = repair.CompletedAtUtc,
            DeliveredAtUtc = repair.DeliveredAtUtc,
            ConcurrencyToken = repair.ConcurrencyToken,
            StatusHistory = repair.StatusHistory.OrderBy(item => item.ChangedAtUtc)
                .Select(item => new RepairStatusHistoryItem(item.FromStatus, item.ToStatus, item.ChangedAtUtc, item.TechnicianUserId, item.Reason,
                    item.TechnicianUserId is Guid actor ? actorNames.GetValueOrDefault(actor) : null))
                .ToList(),
            ServiceTypes = repair.ServiceTypes.OrderBy(x => x.ServiceType.DisplayOrder).ThenBy(x => x.ServiceType.Name)
                .Select(x => new ServiceTypeItem(x.ServiceType.Id, x.ServiceType.Name, x.ServiceType.Code, x.ServiceType.IsActive, x.ServiceType.DisplayOrder)).ToList(),
            Services = repair.ServiceTypes.OrderBy(x => x.ServiceType.DisplayOrder).ThenBy(x => x.ServiceType.Name)
                .Select(x => new RepairServiceItem(x.ServiceType.Id, x.ServiceType.Name, x.ServiceType.Code, x.Amount, x.Notes, x.WarrantyPeriod)).ToList()
        }).ToList();

        var corePaymentState = financialPayments.IsFinancialCoreWriter
            ? await financialPayments.GetSalesAsync(invoice.Id, cancellationToken)
            : null;
        var netTotal = await NetTotalAsync(invoice, cancellationToken);
        var selectedPaidAmount = corePaymentState?.SettledAmount ?? invoice.PaidAmount;
        var refundedAmount = corePaymentState?.Items.Where(item => item.IsRefund).Sum(item => item.Amount) ?? 0m;
        var paymentItems = corePaymentState is null
            ? invoice.Payments.OrderBy(x => x.PaidAtUtc)
                .Select(x => new SalesPaymentItem(x.Id, x.Method, x.PaymentAccountId, x.PaymentAccount?.Name, x.Amount, x.PaidAtUtc, x.IsScheduled, x.Reference, x.Notes, false) { BankName = x.PaymentAccount?.BankName })
                .ToList()
            : corePaymentState.Items
                .OrderBy(item => item.EffectiveAtUtc)
                .Select(item => new SalesPaymentItem(
                    item.Id,
                    item.Method == FinancialPaymentMethod.Cash ? PaymentMethod.Cash : PaymentMethod.BankTransfer,
                    item.Method == FinancialPaymentMethod.Cash ? null : item.FinancialAccountId,
                    item.Method == FinancialPaymentMethod.Cash ? null : item.FinancialAccountName,
                    item.Amount,
                    item.EffectiveAtUtc,
                    item.IsScheduled,
                    item.Reference,
                    item.Notes,
                    item.IsRefund) { BankName = item.BankName })
                .ToList();

        var reservedLines = invoice.Type == SalesInvoiceType.Sale && invoice.SalesOrderStatus is SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery
            ? await db.SalesInventoryReservations.Where(r => r.SalesInvoiceId == invoice.Id && r.Status == SalesReservationStatus.Active)
                .Select(r => r.SalesInvoiceLineId).Distinct().ToListAsync(cancellationToken) : [];
        return new SalesInvoiceDetails(
            invoice.Id,
            invoice.Number,
            invoice.Type,
            invoice.CustomerId,
            invoice.CustomerName,
            invoice.CustomerPhone,
            invoice.CustomerEmail,
            invoice.CustomerAddress,
            invoice.InvoiceDateUtc,
            invoice.Status,
            invoice.Subtotal,
            invoice.DiscountAmount,
            invoice.PromotionId,
            invoice.PromotionName,
            invoice.PromotionDiscountAmount,
            invoice.VoucherCode,
            invoice.VoucherDiscountAmount,
            netTotal,
            selectedPaidAmount,
            invoice.SalesOrderStatus is SalesOrderStatus.Returned or SalesOrderStatus.Cancelled ? 0m : Math.Max(0m, netTotal - selectedPaidAmount),
            invoice.IsInstallment,
            invoice.InstallmentProvider,
            invoice.InstallmentReference,
            invoice.PaymentDueDateUtc,
            invoice.Notes ?? invoice.Lines.OrderBy(x => x.CreatedAtUtc).Select(x => x.ProductName).FirstOrDefault(),
            new InvoiceCompanyItem(company.Name, company.TaxCode, company.Address, company.Phone, company.Email, company.Website, company.LogoDataUrl),
            issuer,
            discounts,
            invoice.Lines.OrderBy(x => x.CreatedAtUtc).Select(x => new SalesInvoiceLineItem(x.Id, x.ProductId, x.Sku, x.ProductName, x.Quantity, x.UnitName, x.UnitPrice, x.DiscountAmount, x.LineTotal, x.Notes) { WarrantyPeriod = x.WarrantyPeriod, SerialNumbers = DeserializeSerialNumbers(x.SerialNumbersJson), Reserved = reservedLines.Contains(x.Id) }).ToList(),
            paymentItems,
            repairItems.FirstOrDefault())
        {
            SalesOrderStatus = invoice.SalesOrderStatus,
            PaymentStatus = invoice.SalesOrderStatus == SalesOrderStatus.Returned
                ? DocumentPaymentStatus.Refunded
                : selectedPaidAmount >= netTotal
                ? DocumentPaymentStatus.Paid
                : selectedPaidAmount > 0m ? DocumentPaymentStatus.PartiallyPaid : DocumentPaymentStatus.Unpaid,
            ConfirmedAtUtc = invoice.ConfirmedAtUtc,
            DeliveredAtUtc = invoice.DeliveredAtUtc,
            ReturnedAtUtc = invoice.ReturnedAtUtc,
            RefundedAmount = refundedAmount,
            InventoryPostedAtUtc = invoice.InventoryPostedAtUtc,
            RevenueRecognizedAtUtc = invoice.RevenueRecognizedAtUtc,
            ArchiveOnDelete = invoice.Type == SalesInvoiceType.Sale && corePaymentState != null &&
                invoice.SalesOrderStatus is SalesOrderStatus.Draft or SalesOrderStatus.Confirmed or SalesOrderStatus.AwaitingDelivery &&
                (await db.RevenueEvents.AnyAsync(e => e.SalesInvoiceId == invoice.Id, cancellationToken) ||
                 await db.StockMovements.AnyAsync(m => m.ReferenceId == invoice.Id && m.ReferenceType == nameof(SalesInvoice), cancellationToken)),
            DeliveryDebtReason = invoice.DeliveryDebtReason,
            ConcurrencyToken = invoice.ConcurrencyToken,
            InstallmentPaymentAccountId = invoice.InstallmentPaymentAccountId,
            InstallmentPaymentAccountName = invoice.InstallmentPaymentAccount?.Name,
            RepairStatus = invoice.RepairStatus,
            RepairWorkflowEnabled = financialPayments.IsFinancialCoreWriter,
            SaleWizardEnabled = invoice.Type == SalesInvoiceType.Sale && financialPayments.IsFinancialCoreWriter,
            Archived = await ArchivedInvoiceIds().ContainsAsync(invoice.Id.ToString(), cancellationToken),
            TaxAmount = invoice.TaxAmount,
            ExpectedReturnAtUtc = invoice.ExpectedReturnAtUtc,
            PrintNotes = invoice.PrintNotes,
            Repairs = repairItems,
            ServiceTypes = serviceTypes
        };
    }
}

public sealed record SalesSummary(decimal InvoiceTotalToday, decimal CollectedToday, decimal Outstanding, int ActiveRepairs, int ReadyForReturnRepairs);
public sealed record SalesInvoiceListItem(Guid Id, string Number, SalesInvoiceType Type, Guid? CustomerId, string CustomerName, string? CustomerPhone, DateTimeOffset InvoiceDateUtc, InvoiceStatus Status, decimal TotalAmount, decimal PaidAmount, decimal OutstandingAmount, bool IsInstallment, DateTimeOffset? PaymentDueDateUtc, string? RepairDeviceModel, DateTimeOffset? ExpectedReturnAtUtc, RepairStatus? RepairStatus, string? Notes)
{
    public SalesOrderStatus? SalesOrderStatus { get; init; }
    public DocumentPaymentStatus PaymentStatus { get; init; }
    public DateTimeOffset? DeliveredAtUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public string CreatedByName { get; init; } = "Dữ liệu cũ";
    public string? UpdatedByName { get; init; }
    public decimal ReceivedAmount { get; init; }
    public decimal ScheduledAmount { get; init; }
    public decimal CustomerTotalSpent { get; init; }
    public int CustomerInvoiceCount { get; init; }
    public bool Archived { get; init; }
    public bool RepairWorkflowEnabled { get; init; }
    public IReadOnlyList<MachineDates> Machines { get; init; } = [];
    public int RepairDeviceCount { get; init; }
    public int RepairPendingCount { get; init; }
    public int RepairReadyCount { get; init; }
    public int RepairReturnedCount { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public string? InstallmentProvider { get; init; }
    public IReadOnlyList<SalesPaymentSourceListItem> PaymentSources { get; init; } = [];
    public IReadOnlyList<ServiceTypeItem> ServiceTypes { get; init; } = [];
}
public sealed record MachineDates(string Model, DateTimeOffset? RepairStartedAtUtc, DateTimeOffset? CompletedAtUtc, DateTimeOffset? DeliveredAtUtc, RepairStatus Status);
public sealed record SalesPaymentSourceListItem(PaymentMethod Method, Guid? PaymentAccountId, string? PaymentAccountName, string? BankName, string? AccountNumber, decimal Amount, bool IsScheduled);
public sealed record SalesCreatorFilterItem(Guid Id, string Name);
public sealed record SalesFilterOptions(IReadOnlyList<SalesCreatorFilterItem> Creators, IReadOnlyList<PaymentAccountItem> PaymentAccounts);
public sealed record SalesInvoiceDetails(Guid Id, string Number, SalesInvoiceType Type, Guid? CustomerId, string CustomerName, string? CustomerPhone, string? CustomerEmail, string? CustomerAddress, DateTimeOffset InvoiceDateUtc, InvoiceStatus Status, decimal Subtotal, decimal DiscountAmount, Guid? PromotionId, string? PromotionName, decimal PromotionDiscountAmount, string? VoucherCode, decimal VoucherDiscountAmount, decimal TotalAmount, decimal PaidAmount, decimal OutstandingAmount, bool IsInstallment, string? InstallmentProvider, string? InstallmentReference, DateTimeOffset? PaymentDueDateUtc, string? Notes, InvoiceCompanyItem Company, InvoiceIssuerItem Issuer, IReadOnlyList<SalesDiscountItem> Discounts, IReadOnlyList<SalesInvoiceLineItem> Lines, IReadOnlyList<SalesPaymentItem> Payments, RepairOrderItem? Repair)
{
    public SalesOrderStatus? SalesOrderStatus { get; init; }
    public DocumentPaymentStatus PaymentStatus { get; init; }
    public DateTimeOffset? ConfirmedAtUtc { get; init; }
    public DateTimeOffset? DeliveredAtUtc { get; init; }
    public DateTimeOffset? ReturnedAtUtc { get; init; }
    public DateTimeOffset? InventoryPostedAtUtc { get; init; }
    public DateTimeOffset? RevenueRecognizedAtUtc { get; init; }
    public bool ArchiveOnDelete { get; init; }
    public decimal RefundedAmount { get; init; }
    public bool RepairWorkflowEnabled { get; init; }
    public bool SaleWizardEnabled { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MTL.Printing.SaleA4? SaleA4 { get; init; }
    public bool Archived { get; init; }
    public decimal TaxAmount { get; init; }
    public int RepairDeviceCount => Repairs.Count;
    public int RepairReadyCount => Repairs.Count(m => m.Status is MTL.Domain.Sales.RepairStatus.AwaitingPickup
        or MTL.Domain.Sales.RepairStatus.ReadyForReturn or MTL.Domain.Sales.RepairStatus.Stopped);
    public Guid? SourceQuoteId { get; init; }
    public int RepairReturnedCount => Repairs.Count(m => m.Status is MTL.Domain.Sales.RepairStatus.Delivered or MTL.Domain.Sales.RepairStatus.Returned);
    public int RepairPendingCount => Repairs.Count(m => m.Status != MTL.Domain.Sales.RepairStatus.Cancelled) - RepairReadyCount - RepairReturnedCount;
    public string? DeliveryDebtReason { get; init; }
    public Guid ConcurrencyToken { get; init; }
    public Guid? InstallmentPaymentAccountId { get; init; }
    public string? InstallmentPaymentAccountName { get; init; }
    public RepairStatus? RepairStatus { get; init; }
    public DateTimeOffset? ExpectedReturnAtUtc { get; init; }
    public string? PrintNotes { get; init; }
    public IReadOnlyList<RepairOrderItem> Repairs { get; init; } = [];
    public IReadOnlyList<ServiceTypeItem> ServiceTypes { get; init; } = [];
}
public sealed record SalesDiscountItem(Guid Id, SalesDiscountSource Source, Guid? PromotionId, Guid? VoucherId, string Name, string? Code, decimal Amount, string? Notes);
public sealed record SalesInvoiceLineItem(Guid Id, Guid? ProductId, string Sku, string ProductName, decimal Quantity, string UnitName, decimal UnitPrice, decimal DiscountAmount, decimal LineTotal, string? Notes)
{
    public string WarrantyPeriod { get; init; } = string.Empty;
    public IReadOnlyList<string> SerialNumbers { get; init; } = [];
    public bool Reserved { get; init; }
}
public sealed record SalesPaymentItem(Guid Id, PaymentMethod Method, Guid? PaymentAccountId, string? PaymentAccountName, decimal Amount, DateTimeOffset PaidAtUtc, bool IsScheduled, string? Reference, string? Notes, bool IsRefund = false)
{
    public string? BankName { get; init; }
}
public sealed record RepairOrderItem(string DeviceModel, string? SerialNumber, string? Accessories, string DeviceCondition, string CustomerRequest, string? TechnicianAssessment, decimal EstimatedCost, DateTimeOffset? ExpectedReturnAtUtc, RepairStatus Status, string? Notes)
{
    public Guid Id { get; init; }
    public Guid? TechnicianUserId { get; init; }
    public DateTimeOffset ReceivedAtUtc { get; init; }
    public DateTimeOffset? DiagnosedAtUtc { get; init; }
    public DateTimeOffset? QuotedAtUtc { get; init; }
    public DateTimeOffset? CustomerApprovedAtUtc { get; init; }
    public DateTimeOffset? RepairStartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public DateTimeOffset? DeliveredAtUtc { get; init; }
    public Guid ConcurrencyToken { get; init; }
    public IReadOnlyList<ServiceTypeItem> ServiceTypes { get; init; } = [];
    public IReadOnlyList<RepairServiceItem> Services { get; init; } = [];
    public IReadOnlyList<RepairStatusHistoryItem> StatusHistory { get; init; } = [];
}
public sealed record RepairStatusHistoryItem(RepairStatus? FromStatus, RepairStatus ToStatus, DateTimeOffset ChangedAtUtc, Guid? TechnicianUserId, string? Reason, string? ActorName = null);
public sealed record InvoiceCompanyItem(string Name, string? TaxCode, string? Address, string? Phone, string? Email, string? Website, string? LogoDataUrl);
public sealed record InvoiceIssuerItem(Guid? Id, string Name, string? Email);

public sealed record CreateSalesInvoiceRequest(SalesInvoiceType Type, string CustomerName, string CustomerPhone, string? CustomerEmail, string? CustomerAddress, string? CustomerNotes, DateTimeOffset? InvoiceDateUtc, IReadOnlyList<CreateSalesInvoiceLineRequest> Lines, Guid? PromotionId, string? ManualDiscountName, decimal ManualDiscountAmount, string? VoucherCode, IReadOnlyList<CreateSalesPaymentRequest> Payments, bool IsInstallment, string? InstallmentProvider, string? InstallmentReference, DateTimeOffset? PaymentDueDateUtc, CreateRepairOrderRequest? Repair, string? Notes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeferContact { get; init; }
    public Guid? CustomerId { get; init; }
    public IReadOnlyList<CreateSalesDiscountRequest>? Discounts { get; init; }
    public Guid? InstallmentPaymentAccountId { get; init; }
    public string? AdjustmentReason { get; init; }
    public decimal? ConfirmedExcess { get; init; }
    public Guid? RepairEditToken { get; init; }
    public bool IntakeEdit { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SaleWizard { get; init; }
    public decimal? ExpectedRepairTotal { get; init; }
    public IReadOnlyList<CreateRepairOrderRequest>? Repairs { get; init; }
    public IReadOnlyList<Guid>? ServiceTypeIds { get; init; }
    public RepairStatus? RepairStatus { get; init; }
    public DateTimeOffset? ExpectedReturnAtUtc { get; init; }
    public string? PrintNotes { get; init; }
    public SalesOrderStatus? SalesOrderStatus { get; init; }
    public SalesSettlementMode SettlementMode { get; init; } = SalesSettlementMode.FullPayment;
    public bool ReserveInventory { get; init; }
    public string? DeliveryDebtReason { get; init; }
}
public sealed record CreateSalesInvoiceLineRequest(Guid? ProductId, string? ProductName, decimal Quantity, string? UnitName, decimal UnitPrice, decimal DiscountAmount, string? Notes)
{
    public Guid? LineId { get; init; }
    public IReadOnlyList<string>? SerialNumbers { get; init; }
    public string? WarrantyPeriod { get; init; }
    public IReadOnlyList<Guid>? ServiceTypeIds { get; init; }
}
public sealed record CreateSalesDiscountRequest(SalesDiscountSource Source, Guid? PromotionId, string? VoucherCode, string? Name, decimal Amount, string? Notes);
public sealed record CreateSalesPaymentRequest(PaymentMethod Method, Guid? PaymentAccountId, decimal Amount, DateTimeOffset? PaidAtUtc, string? Reference, string? Notes);
public sealed record CreateRepairOrderRequest(string DeviceModel, string? SerialNumber, string? Accessories, string? DeviceCondition, string? CustomerRequest, string? TechnicianAssessment, decimal EstimatedCost, DateTimeOffset? ExpectedReturnAtUtc, string? Notes)
{
    public IReadOnlyList<Guid>? ServiceTypeIds { get; init; }
    public Guid? Id { get; init; }
    public IReadOnlyList<CreateRepairServiceRequest>? Services { get; init; }
    public Guid? NewMachineId { get; init; }
    public RepairStatus? Status { get; init; }
}
public sealed record CreateRepairServiceRequest(Guid ServiceTypeId, decimal Amount, string? Notes, string? WarrantyPeriod);
public sealed record AddSalesPaymentRequest(PaymentMethod Method, Guid? PaymentAccountId, decimal Amount, DateTimeOffset? PaidAtUtc, string? Reference, string? Notes);

public enum SalesSettlementMode
{
    FullPayment,
    Deposit,
    PartialPayment,
    PayLater
}

public enum DocumentPaymentStatus
{
    Unpaid,
    PartiallyPaid,
    Paid,
    Refunded
}

public sealed record ConfirmSalesInvoiceRequest(DateTimeOffset? ConfirmedAtUtc, string? Reason);
public sealed record ReserveSalesInvoiceRequest(IReadOnlyList<ReserveSalesLineRequest>? Lines, DateTimeOffset? ReservedAtUtc, string? Reason);
public sealed record ReserveSalesLineRequest(Guid SalesInvoiceLineId, decimal? Quantity, IReadOnlyList<string>? SerialNumbers);
public sealed record DeliverSalesInvoiceRequest(
    DateTimeOffset? DeliveredAtUtc,
    IReadOnlyList<DeliverSalesLineRequest>? Lines,
    IReadOnlyList<CreateSalesPaymentRequest>? Payments,
    DateTimeOffset? PaymentDueDateUtc,
    string? DebtReason)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ConcurrencyToken { get; init; }
}
public sealed record DeliverSalesLineRequest(Guid SalesInvoiceLineId, IReadOnlyList<string>? SerialNumbers);
public sealed record RepairWorkflowRequest(
    IReadOnlyList<Guid>? RepairOrderIds,
    DateTimeOffset? EffectiveAtUtc,
    string? TechnicianAssessment,
    string? Reason);
public sealed record DeliverRepairRequest(
    DateTimeOffset? DeliveredAtUtc,
    IReadOnlyList<CreateSalesPaymentRequest>? Payments,
    DateTimeOffset? PaymentDueDateUtc,
    string? DebtReason,
    string? Reason,
    IReadOnlyList<Guid>? RepairOrderIds = null,
    Guid? ConcurrencyToken = null,
    IReadOnlyList<DeliverSalesLineRequest>? ProductLines = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecipientVerified { get; init; }
}
public sealed record CancelSalesInvoiceRequest(DateTimeOffset? CancelledAtUtc, string? Reason);
public sealed record StopRepairRequest(decimal Fee, decimal ExpectedPaid, string Reason, PaymentMethod Method,
    Guid? PaymentAccountId, string? BankReference, Guid ConcurrencyToken, bool Cancel = false);
public sealed record ReturnSalesInvoiceRequest(
    DateTimeOffset? ReturnedAtUtc,
    PaymentMethod Method,
    Guid? PaymentAccountId,
    string? BankReference,
    string? Reason,
    Guid ConcurrencyToken);
public sealed record SalesFinancialSummary(
    Guid SalesInvoiceId,
    decimal DocumentTotal,
    decimal PaidAmount,
    decimal OutstandingAmount,
    decimal ScheduledAmount,
    decimal RecognizedRevenue,
    DocumentPaymentStatus PaymentStatus,
    SalesOrderStatus? BusinessStatus,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? PaymentDueDateUtc);

public sealed record PaymentAccountItem(Guid Id, string Name, string BankName, string AccountNumber, string AccountHolder, bool IsActive, int DisplayOrder);
public sealed record SavePaymentAccountRequest(string Name, string BankName, string AccountNumber, string? AccountHolder, bool IsActive = true, int DisplayOrder = 0);
public sealed record InstallmentProviderItem(Guid Id, string Name, string Code, bool IsActive, int DisplayOrder);
public sealed record SaveInstallmentProviderRequest(string Name, string? Code, bool IsActive = true, int DisplayOrder = 0);
public sealed record PromotionItem(Guid Id, string Name, string? Description, DiscountType DiscountType, decimal Value, decimal MinimumOrderAmount, decimal? MaximumDiscountAmount, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc, bool IsActive);
public sealed record SavePromotionRequest(string Name, string? Description, DiscountType DiscountType, decimal Value, decimal MinimumOrderAmount, decimal? MaximumDiscountAmount, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc, bool IsActive = true);
public sealed record VoucherItem(Guid Id, string Code, string Name, DiscountType DiscountType, decimal Value, decimal MinimumOrderAmount, decimal? MaximumDiscountAmount, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc, int? UsageLimit, int UsedCount, bool IsActive);
public sealed record SaveVoucherRequest(string Code, string Name, DiscountType DiscountType, decimal Value, decimal MinimumOrderAmount, decimal? MaximumDiscountAmount, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc, int? UsageLimit, bool IsActive = true);
public sealed record VoucherValidationResult(Guid Id, string Code, string Name, decimal DiscountAmount);
public sealed record ServiceTypeItem(Guid Id, string Name, string Code, bool IsActive, int DisplayOrder);
public sealed record RepairServiceItem(Guid Id, string Name, string Code, decimal Amount, string? Notes, string WarrantyPeriod);
public sealed record SaveServiceTypeRequest(string Name, string? Code, bool IsActive = true, int DisplayOrder = 0);
