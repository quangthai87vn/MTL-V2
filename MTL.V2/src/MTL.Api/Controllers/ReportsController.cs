using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Infrastructure.Persistence;
using LegacyPaymentMethod = MTL.Domain.Sales.PaymentMethod;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize(Policy = Permissions.ReportsRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class ReportsController(
    AppDbContext db,
    IFinancialDocumentPaymentGateway financialPayments) : ControllerBase
{
    [HttpGet("filter-options")]
    public async Task<ActionResult<RevenueReportFilterOptions>> GetFilterOptions(CancellationToken cancellationToken)
    {
        var creatorIds = await ActiveInvoices()
            .Where(invoice => invoice.CreatedByUserId.HasValue)
            .Select(invoice => invoice.CreatedByUserId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        var creators = await db.Users.AsNoTracking()
            .Where(user => creatorIds.Contains(user.Id))
            .OrderBy(user => user.FullName)
            .Select(user => new RevenueReportCreatorOption(user.Id, user.FullName))
            .ToListAsync(cancellationToken);
        var admin = User?.IsInRole(SystemRoles.Administrator) == true;
        var accounts = await db.PaymentAccounts.AsNoTracking()
            .Where(account => account.AccountType != FinancialAccountType.Cash)
            .OrderByDescending(account => account.IsActive)
            .ThenBy(account => account.DisplayOrder)
            .ThenBy(account => account.BankName)
            .ThenBy(account => account.Name)
            .Select(account => new RevenueReportPaymentAccountOption(
                account.Id,
                account.Name,
                account.BankName,
                admin ? account.AccountNumber : "",
                admin ? account.AccountHolder : "",
                account.IsActive))
            .ToListAsync(cancellationToken);

        return Ok(new RevenueReportFilterOptions(creators, accounts));
    }

    [HttpGet("revenue")]
    public async Task<ActionResult<RevenueReportResponse>> GetRevenue(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] string? groupBy,
        [FromQuery] SalesInvoiceType? type,
        [FromQuery] string? paymentSource,
        [FromQuery] Guid? paymentAccountId,
        [FromQuery] Guid? createdByUserId,
        CancellationToken cancellationToken,
        [FromQuery] string? compare = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var timeZone = GetBusinessTimeZone();
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var defaultFrom = new DateOnly(today.Year, today.Month, 1);

        if (!TryParseDate(from, defaultFrom, out var fromDate) || !TryParseDate(to, today, out var toDate))
            return BadRequest(new { message = "Ngày báo cáo phải theo định dạng yyyy-MM-dd." });
        if (fromDate.Year < 1900 || toDate.Year > 9998 || toDate < fromDate || toDate.DayNumber - fromDate.DayNumber > 3660)
            return BadRequest(new { message = "Ngày kết thúc phải lớn hơn hoặc bằng ngày bắt đầu." });

        var grouping = ParseGrouping(groupBy);
        if (grouping is null)
            return BadRequest(new { message = "Cấp thời gian chỉ nhận day, month hoặc year." });

        var source = ParsePaymentSource(paymentSource);
        if (source is null)
            return BadRequest(new { message = "Nguồn tiền chỉ nhận all, cash, bank hoặc mixed." });

        var periods = BuildPeriods(fromDate, toDate, grouping.Value);
        if (periods.Count > 400)
            return BadRequest(new { message = "Khoảng báo cáo có quá nhiều điểm. Hãy chuyển sang nhóm theo tháng hoặc năm." });

        var fromUtc = ToUtcStart(fromDate, timeZone);
        var toUtcExclusive = ToUtcStart(toDate.AddDays(1), timeZone);
        var dayCount = toDate.DayNumber - fromDate.DayNumber + 1;
        var year = string.Equals(compare?.Trim(), "year", StringComparison.OrdinalIgnoreCase);
        var previousToDate = year ? toDate.AddYears(-1) : fromDate.AddDays(-1);
        var previousFromDate = year ? fromDate.AddYears(-1) : fromDate.AddDays(-dayCount);
        var previousFromUtc = ToUtcStart(previousFromDate, timeZone);
        var previousToUtcExclusive = ToUtcStart(previousToDate.AddDays(1), timeZone);

        var scheduleEnd = toUtcExclusive;
        if (toDate >= today)
        {
            var remaining = toUtcExclusive - localNow.ToUniversalTime();
            toUtcExclusive -= remaining;
            if (toDate == today) previousToUtcExclusive -= remaining;
        }

        var useFinancialCore = financialPayments.IsFinancialCoreWriter;
        var activeIds = ActiveInvoices().Select(x => x.Id);
        var filtered = ApplyInvoiceFilters(ActiveInvoices(), type, source.Value, paymentAccountId, createdByUserId, db, useFinancialCore);
        var allocations = ValidCoreSalesAllocations(db);
        var balances = filtered.Select(x => new
        {
            Invoice = x,
            Date = x.DeliveredAtUtc ?? x.InvoiceDateUtc,
            Total = x.RepairStatus == RepairStatus.Cancelled ? 0m :
                x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                    ? x.TotalAmount - (db.CreditNotes.Where(c => c.SalesInvoiceId == x.Id && c.Status == FinancialAdjustmentStatus.Posted && c.EffectiveAtUtc < toUtcExclusive)
                        .Sum(c => (decimal?)(c.ReversalOfCreditNoteId == null ? c.Amount : -c.Amount)) ?? 0m)
                    : x.TotalAmount,
            Settled = !useFinancialCore || x.RepairStatus == RepairStatus.Stopped || x.RepairStatus == RepairStatus.Returned
                ? x.PaidAmount
                : allocations.Where(a => a.SalesInvoiceId == x.Id).Sum(a => (decimal?)a.Amount) ?? 0m
        });

        // Sales summary measures current debt across all delivery dates.
        var debts = balances.Where(x => x.Invoice.SalesOrderStatus != SalesOrderStatus.Cancelled &&
                x.Invoice.SalesOrderStatus != SalesOrderStatus.Returned && x.Invoice.RepairStatus != RepairStatus.Cancelled)
            .Select(x => (useFinancialCore ? x.Total : x.Invoice.TotalAmount) - x.Settled);
        var outstandingAmount = await debts.Where(amount => amount > 0m).SumAsync(cancellationToken);

        var currentIds = CompletedInvoices(fromUtc, toUtcExclusive).Select(x => x.Id);
        var previousIds = CompletedInvoices(previousFromUtc, previousToUtcExclusive).Select(x => x.Id);
        var previousInvoiceRevenue = await balances.Where(x => previousIds.Contains(x.Invoice.Id))
            .SumAsync(x => (decimal?)x.Total, cancellationToken) ?? 0m;
        var delivered = await balances.Where(x => currentIds.Contains(x.Invoice.Id))
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.Invoice.Id)
            .Select(x => new { x.Invoice.Id, x.Date, x.Total })
            .ToListAsync(cancellationToken);
        var pageIds = delivered.Skip((int)Math.Min(int.MaxValue, (long)(page - 1) * pageSize))
            .Take(pageSize).Select(x => x.Id).ToList();
        var currentInvoices = await (
            from row in balances
            let invoice = row.Invoice
            where pageIds.Contains(invoice.Id)
            orderby row.Date descending, invoice.Id descending
            select new ReportInvoiceRow(
                invoice.Id,
                invoice.Number,
                invoice.Type,
                invoice.CustomerName,
                invoice.InvoiceDateUtc,
                row.Total,
                row.Settled,
                invoice.CreatedByUserId,
                !useFinancialCore
                    ? invoice.Payments.Where(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.Cash)
                        .Sum(payment => (decimal?)payment.Amount) ?? 0
                    : 0,
                !useFinancialCore
                    ? invoice.Payments.Where(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.BankTransfer)
                        .Sum(payment => (decimal?)payment.Amount) ?? 0
                    : 0))
            .ToListAsync(cancellationToken);

        if (useFinancialCore && currentInvoices.Count > 0)
        {
            var invoiceIds = currentInvoices.Select(invoice => invoice.Id).ToList();
            var receipts = await ValidCoreSalesAllocations(db)
                .Where(allocation => invoiceIds.Contains(allocation.SalesInvoiceId))
                .GroupBy(allocation => new { allocation.SalesInvoiceId, allocation.Payment.Method })
                .Select(group => new
                {
                    group.Key.SalesInvoiceId,
                    group.Key.Method,
                    Amount = group.Sum(allocation => allocation.Amount)
                })
                .ToListAsync(cancellationToken);
            var receiptMap = receipts.ToDictionary(
                row => (row.SalesInvoiceId, row.Method),
                row => row.Amount);
            currentInvoices = currentInvoices.Select(invoice => invoice with
            {
                CashReceived = receiptMap.GetValueOrDefault((invoice.Id, FinancialPaymentMethod.Cash)),
                BankReceived = receiptMap.GetValueOrDefault((invoice.Id, FinancialPaymentMethod.BankTransfer))
            }).ToList();
        }

        List<ReportPaymentRow> currentPayments;
        List<ReportPaymentRow> scheduledPayments;
        decimal previousCollected;
        if (useFinancialCore)
        {
            var paymentBase = ApplyCorePaymentFilters(
                SalesReceiptMovements(db).Where(a => activeIds.Contains(a.SalesInvoiceId)),
                type,
                source.Value,
                paymentAccountId,
                createdByUserId,
                db)
                // Preserve the original receipt and record its reversal on the effective day.
                .Select(a => new
                {
                    Allocation = a,
                    Date = a.ReversalOfAllocationId.HasValue ? a.EffectiveAtUtc : a.Payment.PaidAtUtc,
                    Amount = a.ReversalOfAllocationId.HasValue ? -a.Amount : a.Amount
                });
            var scheduledBase = ApplyCoreScheduleFilters(
                db.PaymentSchedules.AsNoTracking().Where(schedule =>
                    activeIds.Contains(schedule.SalesInvoiceId) && schedule.Status == PaymentScheduleStatus.Pending &&
                    schedule.ActualPaymentId == null &&
                    schedule.ExpectedAmount > 0),
                type,
                source.Value,
                paymentAccountId,
                createdByUserId);

            currentPayments = await paymentBase
                .Where(movement => movement.Date >= fromUtc && movement.Date < toUtcExclusive)
                .Select(movement => new ReportPaymentRow(
                    movement.Allocation.SalesInvoiceId,
                    movement.Allocation.SalesInvoice.Number,
                    movement.Allocation.Payment.Method == FinancialPaymentMethod.Cash ? LegacyPaymentMethod.Cash : LegacyPaymentMethod.BankTransfer,
                    movement.Allocation.Payment.FinancialAccountId,
                    movement.Allocation.Payment.FinancialAccount.Name,
                    movement.Allocation.Payment.FinancialAccount.BankName,
                    movement.Allocation.Payment.FinancialAccount.AccountNumber,
                    movement.Allocation.Payment.FinancialAccount.AccountHolder,
                    movement.Amount,
                    movement.Date,
                    false))
                .ToListAsync(cancellationToken);
            scheduledPayments = source == RevenuePaymentSource.Cash
                ? []
                : await scheduledBase
                    .Where(schedule => schedule.ExpectedAtUtc >= fromUtc && schedule.ExpectedAtUtc < scheduleEnd)
                    .Select(schedule => new ReportPaymentRow(
                        schedule.SalesInvoiceId,
                        schedule.SalesInvoice.Number,
                        LegacyPaymentMethod.BankTransfer,
                        schedule.ExpectedFinancialAccountId,
                        schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.Name,
                        schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.BankName,
                        schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.AccountNumber,
                        schedule.ExpectedFinancialAccount == null ? null : schedule.ExpectedFinancialAccount.AccountHolder,
                        schedule.ExpectedAmount,
                        schedule.ExpectedAtUtc,
                        true))
                    .ToListAsync(cancellationToken);
            previousCollected = await paymentBase
                .Where(movement => movement.Date >= previousFromUtc && movement.Date < previousToUtcExclusive)
                .SumAsync(movement => (decimal?)movement.Amount, cancellationToken) ?? 0;
        }
        else
        {
            var paymentBase = ApplyLegacyPaymentFilters(
                db.SalesPayments.AsNoTracking().Where(payment => activeIds.Contains(payment.SalesInvoiceId) &&
                    !payment.IsScheduled),
                type,
                source.Value,
                paymentAccountId,
                createdByUserId);
            var scheduledBase = ApplyLegacyPaymentFilters(
                db.SalesPayments.AsNoTracking().Where(payment => activeIds.Contains(payment.SalesInvoiceId) &&
                    payment.IsScheduled &&
                    payment.Amount > 0),
                type,
                source.Value,
                paymentAccountId,
                createdByUserId);

            currentPayments = await paymentBase
                .Where(payment => payment.PaidAtUtc >= fromUtc && payment.PaidAtUtc < toUtcExclusive)
                .Select(payment => new ReportPaymentRow(
                    payment.SalesInvoiceId,
                    payment.SalesInvoice.Number,
                    payment.Method,
                    payment.PaymentAccountId,
                    payment.PaymentAccount == null ? null : payment.PaymentAccount.Name,
                    payment.PaymentAccount == null ? null : payment.PaymentAccount.BankName,
                    payment.PaymentAccount == null ? null : payment.PaymentAccount.AccountNumber,
                    payment.PaymentAccount == null ? null : payment.PaymentAccount.AccountHolder,
                    payment.Amount,
                    payment.PaidAtUtc,
                    false))
                .ToListAsync(cancellationToken);
            scheduledPayments = source == RevenuePaymentSource.Cash
                ? []
                : await scheduledBase
                    .Where(payment => payment.PaidAtUtc >= fromUtc && payment.PaidAtUtc < toUtcExclusive)
                    .Select(payment => new ReportPaymentRow(
                        payment.SalesInvoiceId,
                        payment.SalesInvoice.Number,
                        payment.Method,
                        payment.PaymentAccountId,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.Name,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.BankName,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.AccountNumber,
                        payment.PaymentAccount == null ? null : payment.PaymentAccount.AccountHolder,
                        payment.Amount,
                        payment.PaidAtUtc,
                        true))
                    .ToListAsync(cancellationToken);
            previousCollected = await paymentBase
                .Where(payment => payment.PaidAtUtc >= previousFromUtc && payment.PaidAtUtc < previousToUtcExclusive)
                .SumAsync(payment => (decimal?)payment.Amount, cancellationToken) ?? 0;
        }

        var creatorIds = currentInvoices
            .Where(invoice => invoice.CreatedByUserId.HasValue)
            .Select(invoice => invoice.CreatedByUserId!.Value)
            .Distinct()
            .ToList();
        var creatorNames = creatorIds.Count == 0
            ? []
            : await db.Users.AsNoTracking()
                .Where(user => creatorIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.FullName, cancellationToken);

        var bucketMap = periods.ToDictionary(
            period => period.BucketStart,
            period => new RevenueBucketAccumulator(period.Start, period.End, period.Label));
        foreach (var invoice in delivered)
        {
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(invoice.Date, timeZone).DateTime);
            bucketMap[GetPeriodStart(localDate, grouping.Value)].InvoiceRevenue += invoice.Total;
            bucketMap[GetPeriodStart(localDate, grouping.Value)].InvoiceCount++;
        }
        foreach (var payment in currentPayments)
        {
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(payment.PaidAtUtc, timeZone).DateTime);
            var bucket = bucketMap[GetPeriodStart(localDate, grouping.Value)];
            bucket.CollectedAmount += payment.Amount;
            if (payment.Method == LegacyPaymentMethod.Cash) bucket.CashAmount += payment.Amount;
            if (payment.Method == LegacyPaymentMethod.BankTransfer) bucket.BankAmount += payment.Amount;
        }
        foreach (var payment in scheduledPayments)
        {
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(payment.PaidAtUtc, timeZone).DateTime);
            bucketMap[GetPeriodStart(localDate, grouping.Value)].ScheduledAmount += payment.Amount;
        }

        var timeline = periods.Select(period => bucketMap[period.BucketStart].ToItem()).ToList();
        var invoiceRevenue = delivered.Sum(invoice => invoice.Total);
        var collectedAmount = currentPayments.Sum(payment => payment.Amount);
        var scheduledAmount = scheduledPayments.Sum(payment => payment.Amount);
        var invoiceCount = delivered.Count;
        var summary = new RevenueReportSummary(
            invoiceRevenue,
            collectedAmount,
            scheduledAmount,
            outstandingAmount,
            invoiceCount,
            invoiceCount == 0 ? 0 : invoiceRevenue / invoiceCount,
            previousInvoiceRevenue,
            previousCollected,
            PercentChange(invoiceRevenue, previousInvoiceRevenue),
            PercentChange(collectedAmount, previousCollected));

        var actualTotal = currentPayments.Sum(payment => payment.Amount);
        var paymentSources = new[]
        {
            BuildSource("cash", "Tiền mặt", currentPayments.Where(payment => payment.Method == LegacyPaymentMethod.Cash), actualTotal),
            BuildSource("bank", "Chuyển khoản", currentPayments.Where(payment => payment.Method == LegacyPaymentMethod.BankTransfer), actualTotal)
        };

        var banking = BuildBanking(currentPayments, scheduledPayments);
        if (User?.IsInRole(SystemRoles.Administrator) != true)
            banking = banking.Select(x => x with { AccountNumber=null, AccountHolder=null }).ToList();
        var invoices = currentInvoices.Select(invoice => new RevenueReportInvoiceItem(
            invoice.Id,
            invoice.Number,
            invoice.Type,
            invoice.CustomerName,
            invoice.InvoiceDateUtc,
            invoice.TotalAmount,
            invoice.Settled,
            Math.Max(0, invoice.TotalAmount - invoice.Settled),
            PaymentLabel(invoice.CashReceived, invoice.BankReceived),
            invoice.CreatedByUserId.HasValue && creatorNames.TryGetValue(invoice.CreatedByUserId.Value, out var creatorName)
                ? creatorName
                : "Dữ liệu cũ"))
            .ToList();

        return Ok(new RevenueReportResponse(
            fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            grouping.Value.ToString(),
            summary,
            timeline,
            paymentSources,
            banking,
            invoices,
            DateTimeOffset.UtcNow) { InvoicePage = page, InvoicePageSize = pageSize });
    }

    private static IQueryable<SalesInvoice> ApplyInvoiceFilters(
        IQueryable<SalesInvoice> query,
        SalesInvoiceType? type,
        RevenuePaymentSource source,
        Guid? paymentAccountId,
        Guid? createdByUserId,
        AppDbContext db,
        bool useFinancialCore)
    {
        if (type.HasValue) query = query.Where(invoice => invoice.Type == type.Value);
        if (createdByUserId.HasValue) query = query.Where(invoice => invoice.CreatedByUserId == createdByUserId.Value);
        if (useFinancialCore)
        {
            if (paymentAccountId.HasValue)
                query = query.Where(invoice => ValidCoreSalesAllocations(db).Any(allocation =>
                    allocation.SalesInvoiceId == invoice.Id &&
                    allocation.Payment.Method == FinancialPaymentMethod.BankTransfer &&
                    allocation.Payment.FinancialAccountId == paymentAccountId.Value));
            query = source switch
            {
                RevenuePaymentSource.Cash => query.Where(invoice => ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == invoice.Id && allocation.Payment.Method == FinancialPaymentMethod.Cash)),
                RevenuePaymentSource.Bank => query.Where(invoice => ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == invoice.Id && allocation.Payment.Method == FinancialPaymentMethod.BankTransfer)),
                RevenuePaymentSource.Mixed => query.Where(invoice =>
                    ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == invoice.Id && allocation.Payment.Method == FinancialPaymentMethod.Cash) &&
                    ValidCoreSalesAllocations(db).Any(allocation => allocation.SalesInvoiceId == invoice.Id && allocation.Payment.Method == FinancialPaymentMethod.BankTransfer)),
                _ => query
            };
        }
        else
        {
            if (paymentAccountId.HasValue)
                query = query.Where(invoice => invoice.Payments.Any(payment =>
                    !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.BankTransfer &&
                    payment.PaymentAccountId == paymentAccountId.Value));
            query = source switch
            {
                RevenuePaymentSource.Cash => query.Where(invoice => invoice.Payments.Any(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.Cash)),
                RevenuePaymentSource.Bank => query.Where(invoice => invoice.Payments.Any(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.BankTransfer)),
                RevenuePaymentSource.Mixed => query.Where(invoice =>
                    invoice.Payments.Any(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.Cash) &&
                    invoice.Payments.Any(payment => !payment.IsScheduled && payment.Amount > 0 && payment.Method == LegacyPaymentMethod.BankTransfer)),
                _ => query
            };
        }
        return query;
    }

    private static IQueryable<SalesPayment> ApplyLegacyPaymentFilters(
        IQueryable<SalesPayment> query,
        SalesInvoiceType? type,
        RevenuePaymentSource source,
        Guid? paymentAccountId,
        Guid? createdByUserId)
    {
        if (type.HasValue) query = query.Where(payment => payment.SalesInvoice.Type == type.Value);
        if (createdByUserId.HasValue) query = query.Where(payment => payment.SalesInvoice.CreatedByUserId == createdByUserId.Value);
        if (paymentAccountId.HasValue) query = query.Where(payment => payment.PaymentAccountId == paymentAccountId.Value);
        query = source switch
        {
            RevenuePaymentSource.Cash => query.Where(payment => payment.Method == LegacyPaymentMethod.Cash),
            RevenuePaymentSource.Bank => query.Where(payment => payment.Method == LegacyPaymentMethod.BankTransfer),
            RevenuePaymentSource.Mixed => query.Where(payment =>
                payment.SalesInvoice.Payments.Any(item => !item.IsScheduled && item.Amount > 0 && item.Method == LegacyPaymentMethod.Cash) &&
                payment.SalesInvoice.Payments.Any(item => !item.IsScheduled && item.Amount > 0 && item.Method == LegacyPaymentMethod.BankTransfer)),
            _ => query
        };
        return query;
    }

    private static IQueryable<PaymentSalesAllocation> ValidCoreSalesAllocations(AppDbContext db) =>
        db.PaymentSalesAllocations.AsNoTracking().Where(allocation =>
            allocation.Status == FinancialRecordStatus.Posted &&
            allocation.ReversalOfAllocationId == null &&
            allocation.Payment.Status != PaymentStatus.Reversed &&
            allocation.Payment.Status != PaymentStatus.Failed &&
            !db.PaymentSalesAllocations.Any(reversal =>
                reversal.ReversalOfAllocationId == allocation.Id &&
                reversal.Status == FinancialRecordStatus.Posted));

    internal static IQueryable<PaymentSalesAllocation> SalesReceiptMovements(AppDbContext db) =>
        db.PaymentSalesAllocations.AsNoTracking().Where(a =>
            (a.ReversalOfAllocationId.HasValue ? a.Payment.Direction == PaymentDirection.Outbound :
                a.Payment.Direction == PaymentDirection.Inbound) &&
            a.Status == FinancialRecordStatus.Posted && a.Payment.Status != PaymentStatus.Failed);


    private static IQueryable<PaymentSalesAllocation> ApplyCorePaymentFilters(
        IQueryable<PaymentSalesAllocation> query,
        SalesInvoiceType? type,
        RevenuePaymentSource source,
        Guid? paymentAccountId,
        Guid? createdByUserId,
        AppDbContext db)
    {
        if (type.HasValue) query = query.Where(allocation => allocation.SalesInvoice.Type == type.Value);
        if (createdByUserId.HasValue) query = query.Where(allocation => allocation.SalesInvoice.CreatedByUserId == createdByUserId.Value);
        if (paymentAccountId.HasValue) query = query.Where(allocation => allocation.Payment.FinancialAccountId == paymentAccountId.Value);
        query = source switch
        {
            RevenuePaymentSource.Cash => query.Where(allocation => allocation.Payment.Method == FinancialPaymentMethod.Cash),
            RevenuePaymentSource.Bank => query.Where(allocation => allocation.Payment.Method == FinancialPaymentMethod.BankTransfer),
            RevenuePaymentSource.Mixed => query.Where(allocation =>
                ValidCoreSalesAllocations(db).Any(item => item.SalesInvoiceId == allocation.SalesInvoiceId && item.Payment.Method == FinancialPaymentMethod.Cash) &&
                ValidCoreSalesAllocations(db).Any(item => item.SalesInvoiceId == allocation.SalesInvoiceId && item.Payment.Method == FinancialPaymentMethod.BankTransfer)),
            _ => query
        };
        return query;
    }

    private static IQueryable<PaymentSchedule> ApplyCoreScheduleFilters(
        IQueryable<PaymentSchedule> query,
        SalesInvoiceType? type,
        RevenuePaymentSource source,
        Guid? paymentAccountId,
        Guid? createdByUserId)
    {
        if (type.HasValue) query = query.Where(schedule => schedule.SalesInvoice.Type == type.Value);
        if (createdByUserId.HasValue) query = query.Where(schedule => schedule.SalesInvoice.CreatedByUserId == createdByUserId.Value);
        if (paymentAccountId.HasValue) query = query.Where(schedule => schedule.ExpectedFinancialAccountId == paymentAccountId.Value);
        if (source == RevenuePaymentSource.Cash) query = query.Where(_ => false);
        return query;
    }

    private static IReadOnlyList<RevenueReportBankingItem> BuildBanking(
        IReadOnlyList<ReportPaymentRow> actualPayments,
        IReadOnlyList<ReportPaymentRow> scheduledPayments)
    {
        var actualBanking = actualPayments.Where(payment => payment.Method == LegacyPaymentMethod.BankTransfer).ToList();
        var total = actualBanking.Sum(payment => payment.Amount);
        return actualBanking.Concat(scheduledPayments.Where(payment => payment.Method == LegacyPaymentMethod.BankTransfer))
            .GroupBy(payment => payment.PaymentAccountId?.ToString() ?? $"legacy:{payment.BankName}:{payment.AccountNumber}")
            .Select(group =>
            {
                var sample = group.First();
                var actual = group.Where(payment => !payment.IsScheduled).Sum(payment => payment.Amount);
                var scheduled = group.Where(payment => payment.IsScheduled).Sum(payment => payment.Amount);
                return new RevenueReportBankingItem(
                    sample.PaymentAccountId,
                    sample.PaymentAccountName ?? "Tài khoản chưa xác định",
                    sample.BankName ?? "Banking",
                    sample.AccountNumber,
                    sample.AccountHolder,
                    actual,
                    scheduled,
                    group.Count(payment => !payment.IsScheduled),
                    total == 0 ? 0 : actual / total * 100);
            })
            .OrderByDescending(item => item.ActualAmount)
            .ThenByDescending(item => item.ScheduledAmount)
            .ToList();
    }

    private static RevenueReportPaymentSourceItem BuildSource(
        string key,
        string label,
        IEnumerable<ReportPaymentRow> payments,
        decimal total)
    {
        var rows = payments.ToList();
        var amount = rows.Sum(payment => payment.Amount);
        return new RevenueReportPaymentSourceItem(key, label, amount, rows.Count, total == 0 ? 0 : amount / total * 100);
    }

    private static decimal? PercentChange(decimal current, decimal previous) => previous == 0
        ? null
        : (current - previous) / Math.Abs(previous) * 100;

    private static string PaymentLabel(decimal cash, decimal bank) => cash > 0 && bank > 0
        ? "Tiền mặt + chuyển khoản"
        : cash > 0 ? "Tiền mặt" : bank > 0 ? "Chuyển khoản" : "Chưa ghi nhận";

    private static RevenuePaymentSource? ParsePaymentSource(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "all" => RevenuePaymentSource.All,
        "cash" => RevenuePaymentSource.Cash,
        "bank" => RevenuePaymentSource.Bank,
        "mixed" => RevenuePaymentSource.Mixed,
        _ => null
    };

    private static RevenueReportGrouping? ParseGrouping(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "day" => RevenueReportGrouping.Day,
        "month" => RevenueReportGrouping.Month,
        "year" => RevenueReportGrouping.Year,
        _ => null
    };

    private static bool TryParseDate(string? value, DateOnly fallback, out DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            date = fallback;
            return true;
        }
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    internal static DateTimeOffset ToUtcStart(DateOnly date, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, timeZone), TimeSpan.Zero);
    }

    internal static TimeZoneInfo GetBusinessTimeZone() => TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static List<ReportPeriod> BuildPeriods(DateOnly from, DateOnly to, RevenueReportGrouping grouping)
    {
        var periods = new List<ReportPeriod>();
        var cursor = GetPeriodStart(from, grouping);
        while (cursor <= to)
        {
            var next = grouping switch
            {
                RevenueReportGrouping.Day => cursor.AddDays(1),
                RevenueReportGrouping.Month => cursor.AddMonths(1),
                _ => cursor.AddYears(1)
            };
            var start = DateOnly.FromDayNumber(Math.Max(cursor.DayNumber, from.DayNumber));
            var end = DateOnly.FromDayNumber(Math.Min(next.AddDays(-1).DayNumber, to.DayNumber));
            periods.Add(new ReportPeriod(cursor, start, end, PeriodLabel(cursor, grouping)));
            cursor = next;
        }
        return periods;
    }

    private static DateOnly GetPeriodStart(DateOnly date, RevenueReportGrouping grouping) => grouping switch
    {
        RevenueReportGrouping.Day => date,
        RevenueReportGrouping.Month => new DateOnly(date.Year, date.Month, 1),
        _ => new DateOnly(date.Year, 1, 1)
    };

    private static string PeriodLabel(DateOnly date, RevenueReportGrouping grouping) => grouping switch
    {
        RevenueReportGrouping.Day => date.ToString("dd/MM", CultureInfo.InvariantCulture),
        RevenueReportGrouping.Month => date.ToString("MM/yyyy", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy", CultureInfo.InvariantCulture)
    };

    private enum RevenuePaymentSource { All, Cash, Bank, Mixed }
    private enum RevenueReportGrouping { Day, Month, Year }
    private sealed record ReportPeriod(DateOnly BucketStart, DateOnly Start, DateOnly End, string Label);
    private sealed record ReportInvoiceRow(Guid Id, string Number, SalesInvoiceType Type, string CustomerName, DateTimeOffset InvoiceDateUtc, decimal TotalAmount, decimal Settled, Guid? CreatedByUserId, decimal CashReceived, decimal BankReceived);
    private sealed record ReportPaymentRow(Guid SalesInvoiceId, string InvoiceNumber, LegacyPaymentMethod Method, Guid? PaymentAccountId, string? PaymentAccountName, string? BankName, string? AccountNumber, string? AccountHolder, decimal Amount, DateTimeOffset PaidAtUtc, bool IsScheduled);

    private sealed class RevenueBucketAccumulator(DateOnly start, DateOnly end, string label)
    {
        public decimal InvoiceRevenue { get; set; }
        public decimal CollectedAmount { get; set; }
        public decimal CashAmount { get; set; }
        public decimal BankAmount { get; set; }
        public decimal ScheduledAmount { get; set; }
        public int InvoiceCount { get; set; }

        public RevenueReportTimelineItem ToItem() => new(
            label,
            start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            InvoiceRevenue,
            CollectedAmount,
            CashAmount,
            BankAmount,
            ScheduledAmount,
            InvoiceCount);
    }
}

public sealed record RevenueReportFilterOptions(
    IReadOnlyList<RevenueReportCreatorOption> Creators,
    IReadOnlyList<RevenueReportPaymentAccountOption> PaymentAccounts);
public sealed record RevenueReportCreatorOption(Guid Id, string Name);
public sealed record RevenueReportPaymentAccountOption(Guid Id, string Name, string BankName, string AccountNumber, string AccountHolder, bool IsActive);
public sealed record RevenueReportResponse(
    string From,
    string To,
    string GroupBy,
    RevenueReportSummary Summary,
    IReadOnlyList<RevenueReportTimelineItem> Timeline,
    IReadOnlyList<RevenueReportPaymentSourceItem> PaymentSources,
    IReadOnlyList<RevenueReportBankingItem> Banking,
    IReadOnlyList<RevenueReportInvoiceItem> Invoices,
    DateTimeOffset GeneratedAtUtc)
{
    public int InvoicePage { get; init; }
    public int InvoicePageSize { get; init; }
}
public sealed record RevenueReportSummary(
    decimal InvoiceRevenue,
    decimal CollectedAmount,
    decimal ScheduledAmount,
    decimal OutstandingAmount,
    int InvoiceCount,
    decimal AverageInvoiceValue,
    decimal PreviousInvoiceRevenue,
    decimal PreviousCollectedAmount,
    decimal? RevenueChangePercent,
    decimal? CollectedChangePercent);
public sealed record RevenueReportTimelineItem(
    string Label,
    string From,
    string To,
    decimal InvoiceRevenue,
    decimal CollectedAmount,
    decimal CashAmount,
    decimal BankAmount,
    decimal ScheduledAmount,
    int InvoiceCount);
public sealed record RevenueReportPaymentSourceItem(string Key, string Label, decimal Amount, int TransactionCount, decimal Share);
public sealed record RevenueReportBankingItem(Guid? PaymentAccountId, string Name, string BankName, string? AccountNumber, string? AccountHolder, decimal ActualAmount, decimal ScheduledAmount, int TransactionCount, decimal Share);
public sealed record RevenueReportInvoiceItem(Guid Id, string Number, SalesInvoiceType Type, string CustomerName, DateTimeOffset InvoiceDateUtc, decimal TotalAmount, decimal CollectedAmount, decimal OutstandingAmount, string PaymentSource, string CreatedByName);
