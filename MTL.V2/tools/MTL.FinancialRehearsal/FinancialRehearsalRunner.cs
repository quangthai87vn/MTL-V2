using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Auditing;
using MTL.Domain.Finance;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Npgsql;

namespace MTL.FinancialRehearsal;

public sealed class FinancialRehearsalRunner
{
    private const int BatchSize = 250;
    private static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private readonly string connectionString;
    private readonly FinancialRehearsalManifest manifest;
    private readonly NpgsqlConnectionStringBuilder connectionBuilder;
    private readonly FinancialBackfillTarget target;
    private readonly string? expectedProductionDatabase;

    public FinancialRehearsalRunner(string connectionString, FinancialRehearsalManifest manifest)
        : this(connectionString, manifest, FinancialBackfillTarget.IsolatedCopy, null)
    {
    }

    public FinancialRehearsalRunner(
        string connectionString,
        FinancialRehearsalManifest manifest,
        FinancialBackfillTarget target,
        string? expectedProductionDatabase)
    {
        this.connectionString = connectionString;
        this.manifest = manifest;
        this.target = target;
        this.expectedProductionDatabase = expectedProductionDatabase;
        connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString);
        var databaseName = connectionBuilder.Database ?? string.Empty;
        if (target == FinancialBackfillTarget.IsolatedCopy)
        {
            EnsureIsolatedDatabaseName(databaseName);
        }
        else
        {
            EnsureProductionDatabaseName(databaseName, expectedProductionDatabase);
        }
    }

    public async Task<FinancialRehearsalExecutionReport> RunAsync(
        bool apply,
        bool confirmTarget,
        CancellationToken cancellationToken,
        string? approvedSourceFingerprint = null,
        bool confirmLegacyWriter = false)
    {
        if (apply && !confirmTarget)
        {
            throw new InvalidOperationException(
                target == FinancialBackfillTarget.Production
                    ? "--apply production yêu cầu cả --confirm-production-read và --confirm-production-backfill."
                    : "--apply chỉ được dùng cùng --confirm-isolated-copy trên database rehearsal/test.");
        }
        if (target == FinancialBackfillTarget.Production && !confirmTarget)
        {
            throw new InvalidOperationException(
                "Đọc production yêu cầu --confirm-production-read và tên database chính xác.");
        }
        if (target == FinancialBackfillTarget.Production && apply && !confirmLegacyWriter)
        {
            throw new InvalidOperationException(
                "Backfill production chỉ được chạy khi operator xác nhận Financial Core writer vẫn là Legacy.");
        }

        await using var db = CreateDbContext();
        await using var transaction = apply
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        if (transaction is not null)
        {
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(5571872048033);",
                cancellationToken);
        }

        var appliedMigrations = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (!appliedMigrations.Any(item => item.EndsWith("_AddFinancialCoreFoundation", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "Database chưa có migration AddFinancialCoreFoundation.");
        }
        if (target == FinancialBackfillTarget.Production)
        {
            await EnsureProductionPreconditionsAsync(db, appliedMigrations, cancellationToken);
        }

        var snapshot = await LoadSnapshotAsync(db, cancellationToken);
        var (plans, blockers) = BuildPlan(snapshot);
        var summary = BuildSummary(plans);
        var sourceFingerprint = BuildSourceFingerprint(plans, snapshot.StaleP03Keys);
        var counts = new ApplyCounts();

        if (apply)
        {
            if (blockers.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Manifest còn {blockers.Count} blocker: {string.Join(" | ", blockers.Take(10))}");
            }
            if (target == FinancialBackfillTarget.Production &&
                !string.Equals(sourceFingerprint, approvedSourceFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Fingerprint production không khớp dry-run đã phê duyệt; không ghi dữ liệu.");
            }

            counts = await ApplyAsync(db, snapshot, plans, cancellationToken);
            await transaction!.CommitAsync(cancellationToken);
        }

        var reconciliation = await BuildReconciliationAsync(cancellationToken);
        return new FinancialRehearsalExecutionReport(
            manifest.BatchId,
            connectionBuilder.Database!,
            apply,
            DateTimeOffset.UtcNow,
            sourceFingerprint,
            summary,
            plans
                .Where(item => item.Classification != LegacyFinancialDataClassification.Verified)
                .OrderBy(item => item.Classification)
                .ThenBy(item => item.EffectiveAtUtc)
                .Take(500)
                .ToList(),
            counts.Payments,
            counts.Allocations,
            counts.LedgerEntries,
            counts.Schedules,
            counts.Decisions,
            snapshot.StaleP03Keys.Count,
            counts.PaymentsRetired,
            counts.AllocationsRetired,
            counts.LedgerEntriesRetired,
            counts.SchedulesRetired,
            counts.DecisionsRetired,
            blockers,
            reconciliation);
    }

    private async Task EnsureProductionPreconditionsAsync(
        AppDbContext db,
        IEnumerable<string> appliedMigrations,
        CancellationToken cancellationToken)
    {
        var allowedLatestMigrations = new HashSet<string>(StringComparer.Ordinal)
        {
            "20261202051944_AddFinancialCoreFoundation",
            "20261205091803_AddP1SalesWorkflow",
            "20261205093731_AddP1RepairWorkflow"
        };
        // These migrations only add MarketingEntries, role claims, a Google client ID, lookup indexes and Zalo integration tables.
        // Still require a recognized financial schema and reject any other newer migration.
        var latestMigration = appliedMigrations.LastOrDefault(id => id is not
            ("20261207120000_Marketing" or "20261207121000_MarketingRoleClaims" or
             "20261212110000_GoogleContactsClientId" or "20261212153000_CustomerLookupIndexes" or
             "20261212154500_SalesInvoiceActivityIndex" or
             "20261213090000_ZaloOrderNotifications"));
        if (latestMigration is null || !allowedLatestMigrations.Contains(latestMigration))
        {
            throw new InvalidOperationException(
                $"Production migration phải thuộc tập schema Financial Core/P1 đã duyệt; hiện tại là {latestMigration ?? "không xác định"}.");
        }

        var hasCanonicalWriterData =
            await db.IdempotencyRequests.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.FinancialPayments.IgnoreQueryFilters().AnyAsync(
                item => item.CompanyId == manifest.CompanyId &&
                    (item.CorrelationId == null || !item.CorrelationId.StartsWith("P03:")),
                cancellationToken) ||
            await db.InternalTransfers.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.RevenueEvents.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.PaymentRefunds.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.CreditNotes.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.WriteOffs.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.DocumentOffsets.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.FinanceReceivables.IgnoreQueryFilters().AnyAsync(cancellationToken) ||
            await db.FinanceDisbursements.IgnoreQueryFilters().AnyAsync(cancellationToken);
        if (hasCanonicalWriterData)
        {
            throw new InvalidOperationException(
                "Production đã có dữ liệu Financial Core writer ngoài backfill P03; backfill bị chặn.");
        }
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new AppDbContext(options, new ToolCurrentUser(manifest.CompanyId));
    }

    private async Task<RehearsalSnapshot> LoadSnapshotAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var companyExists = await db.Companies
            .IgnoreQueryFilters()
            .AnyAsync(item => item.Id == manifest.CompanyId, cancellationToken);
        if (!companyExists)
        {
            throw new InvalidOperationException($"Không tìm thấy CompanyId {manifest.CompanyId}.");
        }

        var accounts = await db.PaymentAccounts
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId && !item.IsDeleted)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var sales = await db.SalesPayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                (item.IsScheduled || item.PaidAtUtc <= manifest.AsOfUtc.ToUniversalTime()))
            .Select(item => new LegacyRow(
                LegacyFinancialSource.SalesPayment,
                item.Id,
                item.SalesInvoiceId,
                item.PaymentAccountId,
                item.Method,
                item.Amount,
                item.PaidAtUtc,
                item.IsScheduled,
                item.Reference,
                item.Notes,
                item.SalesInvoice.CustomerId,
                null,
                item.SalesInvoice.Type))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var purchases = await db.PurchasePayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                item.PaidAtUtc <= manifest.AsOfUtc.ToUniversalTime())
            .Select(item => new LegacyRow(
                LegacyFinancialSource.PurchasePayment,
                item.Id,
                item.PurchaseInvoiceId,
                item.PaymentAccountId,
                item.Method,
                item.Amount,
                item.PaidAtUtc,
                false,
                null,
                item.Notes,
                null,
                item.PurchaseInvoice.SupplierId,
                null))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var legacyRows = new List<LegacyRow>(sales.Count + purchases.Count);
        legacyRows.AddRange(sales);
        legacyRows.AddRange(purchases);
        var (staleP03Keys, p03IdentifierBlockers) = await FindStaleP03KeysAsync(
            db,
            cancellationToken);
        return new RehearsalSnapshot(accounts, legacyRows, staleP03Keys, p03IdentifierBlockers);
    }

    private async Task<(IReadOnlyCollection<P03BackfillKey> StaleKeys, IReadOnlyCollection<string> Blockers)>
        FindStaleP03KeysAsync(
            AppDbContext db,
            CancellationToken cancellationToken)
    {
        var activeSalesIds = await db.SalesPayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId && !item.IsDeleted)
            .AsNoTracking()
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var activePurchaseIds = await db.PurchasePayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId && !item.IsDeleted)
            .AsNoTracking()
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var activeKeys = activeSalesIds
            .Select(item => new P03BackfillKey(LegacyFinancialSource.SalesPayment, item))
            .Concat(activePurchaseIds.Select(item =>
                new P03BackfillKey(LegacyFinancialSource.PurchasePayment, item)))
            .ToHashSet();
        var canonicalKeys = new HashSet<P03BackfillKey>();
        var blockers = new List<string>();

        var decisions = await db.LegacyFinancialDecisions
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                item.BatchId == manifest.BatchId)
            .Select(item => new { item.Id, item.Source, item.LegacyRecordId })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        foreach (var decision in decisions)
        {
            var key = new P03BackfillKey(decision.Source, decision.LegacyRecordId);
            if (decision.Id != DeterministicGuid($"p03:decision:{key.Source}:{key.LegacyRecordId:N}"))
            {
                blockers.Add($"LegacyFinancialDecision P03 không có ID xác định: {decision.Id:N}");
                continue;
            }

            canonicalKeys.Add(key);
        }

        var correlationPrefix = $"P03:{manifest.BatchId}:";
        var payments = await db.FinancialPayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                item.CorrelationId != null &&
                item.CorrelationId.StartsWith(correlationPrefix))
            .Select(item => new { item.Id, CorrelationId = item.CorrelationId! })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        foreach (var payment in payments)
        {
            if (TryParseP03Correlation(payment.CorrelationId, correlationPrefix, out var key) &&
                payment.Id == DeterministicGuid($"p03:payment:{key.Source}:{key.LegacyRecordId:N}"))
            {
                canonicalKeys.Add(key);
            }
            else
            {
                blockers.Add($"Payment P03 không hợp lệ hoặc không có ID xác định: {payment.Id:N}");
            }
        }

        var schedulePrefix = $"Backfill {manifest.BatchId}; legacy SalesPayment ";
        var schedules = await db.PaymentSchedules
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                item.Notes != null &&
                item.Notes.StartsWith(schedulePrefix))
            .Select(item => new { item.Id, Notes = item.Notes! })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        foreach (var schedule in schedules)
        {
            if (TryParseP03Schedule(schedule.Notes, schedulePrefix, out var key) &&
                schedule.Id == DeterministicGuid($"p03:schedule:{key.Source}:{key.LegacyRecordId:N}"))
            {
                canonicalKeys.Add(key);
            }
            else
            {
                blockers.Add($"PaymentSchedule P03 không hợp lệ hoặc không có ID xác định: {schedule.Id:N}");
            }
        }

        return (
            canonicalKeys
                .Where(item => !activeKeys.Contains(item))
                .OrderBy(item => item.Source)
                .ThenBy(item => item.LegacyRecordId)
                .ToArray(),
            blockers);
    }

    private (List<RehearsalCandidatePlan> Plans, List<string> Blockers) BuildPlan(
        RehearsalSnapshot snapshot)
    {
        var blockers = ValidateManifest(snapshot);
        blockers.AddRange(snapshot.P03IdentifierBlockers);
        var accountIds = snapshot.Accounts.Select(item => item.Id)
            .Concat(manifest.Accounts.Select(item => item.Id))
            .ToHashSet();
        var mappings = manifest.PaymentMappings
            .GroupBy(item => (item.Source, item.Method))
            .ToDictionary(item => item.Key, item => item.Single());
        var exclusions = manifest.Exclusions
            .GroupBy(item => (item.Source, item.LegacyRecordId))
            .ToDictionary(item => item.Key, item => item.Single());
        var plans = new List<RehearsalCandidatePlan>(snapshot.LegacyRows.Count);

        foreach (var row in snapshot.LegacyRows)
        {
            exclusions.TryGetValue((row.Source, row.Id), out var exclusion);
            mappings.TryGetValue((row.Source, row.Method), out var mapping);
            var resolvedAccountId = row.PaymentAccountId ?? mapping?.FinancialAccountId;
            var classification = exclusion is not null
                ? LegacyFinancialDataClassification.Excluded
                : row.Amount <= 0m
                    ? LegacyFinancialDataClassification.Invalid
                    : row.IsScheduled
                        ? LegacyFinancialDataClassification.Scheduled
                        : resolvedAccountId.HasValue && accountIds.Contains(resolvedAccountId.Value)
                            ? LegacyFinancialDataClassification.Verified
                            : LegacyFinancialDataClassification.NeedsReview;
            var reason = classification switch
            {
                LegacyFinancialDataClassification.Verified =>
                    mapping is null
                        ? "Legacy row đã có tài khoản tài chính hợp lệ."
                        : $"Được map theo {mapping.EvidenceReference}: {mapping.Reason}",
                LegacyFinancialDataClassification.Scheduled =>
                    "Khoản dự kiến sẽ được chuyển sang PaymentSchedule, không tạo cashflow.",
                LegacyFinancialDataClassification.Excluded =>
                    $"Loại theo {exclusion!.EvidenceReference}: {exclusion.Reason}",
                LegacyFinancialDataClassification.Invalid => "Số tiền không dương và chưa có quyết định loại được duyệt.",
                _ => "Thiếu mapping tài khoản tài chính được phê duyệt."
            };
            plans.Add(new RehearsalCandidatePlan(
                row.Source,
                row.Id,
                row.DocumentId,
                resolvedAccountId,
                row.Amount,
                row.EffectiveAtUtc,
                row.IsScheduled,
                classification,
                reason));
        }

        var needsReview = plans.Count(item => item.Classification == LegacyFinancialDataClassification.NeedsReview);
        var invalid = plans.Count(item => item.Classification == LegacyFinancialDataClassification.Invalid);
        if (needsReview > 0)
        {
            blockers.Add($"Có {needsReview} giao dịch thiếu mapping tài khoản được phê duyệt.");
        }

        if (invalid > 0)
        {
            blockers.Add($"Có {invalid} giao dịch không hợp lệ chưa có quyết định exclusion.");
        }

        var scheduledWithoutCustomer = snapshot.LegacyRows.Count(row =>
            row.IsScheduled && row.CustomerId is null &&
            !exclusions.ContainsKey((row.Source, row.Id)));
        if (scheduledWithoutCustomer > 0)
        {
            blockers.Add($"Có {scheduledWithoutCustomer} khoản dự kiến thiếu khách hàng để tạo PaymentSchedule.");
        }

        return (plans, blockers);
    }

    private List<string> ValidateManifest(RehearsalSnapshot snapshot)
    {
        var blockers = new List<string>();
        if (string.IsNullOrWhiteSpace(manifest.BatchId) || manifest.BatchId.Length > 80)
        {
            blockers.Add("BatchId bắt buộc và tối đa 80 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(manifest.ReconciliationApprovalReference))
        {
            blockers.Add("Thiếu ReconciliationApprovalReference toàn hệ thống.");
        }

        if (manifest.AsOfUtc < manifest.CutoverEffectiveAtUtc)
        {
            blockers.Add("AsOfUtc phải bằng hoặc sau CutoverEffectiveAtUtc.");
        }

        AddDuplicateBlocker(
            manifest.Accounts.Select(item => item.Id),
            "account resolution",
            blockers);
        AddDuplicateBlocker(
            manifest.PaymentMappings.Select(item => (item.Source, item.Method)),
            "payment mapping",
            blockers);
        AddDuplicateBlocker(
            manifest.Exclusions.Select(item => (item.Source, item.LegacyRecordId)),
            "exclusion",
            blockers);

        var manifestAccountIds = manifest.Accounts.Select(item => item.Id).ToHashSet();
        foreach (var existing in snapshot.Accounts.Where(item => item.IsActive))
        {
            if (!manifestAccountIds.Contains(existing.Id))
            {
                blockers.Add($"Tài khoản active '{existing.Name}' chưa có account resolution.");
            }
        }

        var existingIds = snapshot.Accounts.Select(item => item.Id).ToHashSet();
        foreach (var account in manifest.Accounts)
        {
            if (!existingIds.Contains(account.Id) && !account.CreateIfMissing)
            {
                blockers.Add($"Tài khoản {account.Id} chưa tồn tại và CreateIfMissing=false.");
            }

            if (string.IsNullOrWhiteSpace(account.Code) ||
                string.IsNullOrWhiteSpace(account.Name) ||
                string.IsNullOrWhiteSpace(account.Currency) ||
                string.IsNullOrWhiteSpace(account.ReconciliationReference) ||
                string.IsNullOrWhiteSpace(account.EvidenceReference))
            {
                blockers.Add($"Account resolution {account.Id} thiếu mã, tên, tiền tệ hoặc bằng chứng.");
            }

            if (!account.OpeningBalance.HasValue)
            {
                blockers.Add($"Tài khoản {account.Name} chưa có số dư đầu kỳ được đối soát.");
            }

            if (account.LedgerStartAtUtc > account.CutoverAtUtc)
            {
                blockers.Add($"LedgerStartAtUtc của tài khoản {account.Name} nằm sau CutoverAtUtc.");
            }

            if (account.CutoverAtUtc != manifest.CutoverEffectiveAtUtc)
            {
                blockers.Add($"CutoverAtUtc của tài khoản {account.Name} không khớp cutover toàn hệ thống.");
            }
        }

        foreach (var mapping in manifest.PaymentMappings)
        {
            if (!manifestAccountIds.Contains(mapping.FinancialAccountId) ||
                string.IsNullOrWhiteSpace(mapping.Reason) ||
                string.IsNullOrWhiteSpace(mapping.EvidenceReference))
            {
                blockers.Add($"Mapping {mapping.Source}/{mapping.Method} thiếu account resolution hoặc bằng chứng.");
            }
        }

        foreach (var exclusion in manifest.Exclusions)
        {
            if (string.IsNullOrWhiteSpace(exclusion.Reason) ||
                string.IsNullOrWhiteSpace(exclusion.EvidenceReference))
            {
                blockers.Add($"Exclusion {exclusion.Source}/{exclusion.LegacyRecordId} thiếu lý do hoặc bằng chứng.");
            }

            if (!snapshot.LegacyRows.Any(item =>
                    item.Source == exclusion.Source && item.Id == exclusion.LegacyRecordId))
            {
                blockers.Add($"Exclusion {exclusion.Source}/{exclusion.LegacyRecordId} không khớp dữ liệu nguồn.");
            }
        }

        return blockers;
    }

    private async Task<ApplyCounts> ApplyAsync(
        AppDbContext db,
        RehearsalSnapshot snapshot,
        IReadOnlyCollection<RehearsalCandidatePlan> plans,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var counts = await RetireStaleP03GraphAsync(
            db,
            snapshot.StaleP03Keys,
            now,
            cancellationToken);
        await ApplyAccountsAsync(db, snapshot, now, cancellationToken);
        var decisions = await ApplyDecisionsAsync(db, snapshot, plans, now, cancellationToken);
        var periods = await EnsurePeriodsAsync(db, plans, now, cancellationToken);
        var inserted = await ApplyPaymentsAndSchedulesAsync(
            db,
            snapshot,
            plans,
            periods,
            now,
            cancellationToken);
        counts.Payments = inserted.Payments;
        counts.Allocations = inserted.Allocations;
        counts.LedgerEntries = inserted.LedgerEntries;
        counts.Schedules = inserted.Schedules;
        counts.Decisions = decisions;
        return counts;
    }

    private async Task<ApplyCounts> RetireStaleP03GraphAsync(
        AppDbContext db,
        IReadOnlyCollection<P03BackfillKey> staleKeys,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var counts = new ApplyCounts();
        foreach (var chunk in staleKeys.Chunk(BatchSize))
        {
            var paymentIds = chunk
                .Select(item => DeterministicGuid($"p03:payment:{item.Source}:{item.LegacyRecordId:N}"))
                .ToArray();
            var scheduleIds = chunk
                .Select(item => DeterministicGuid($"p03:schedule:{item.Source}:{item.LegacyRecordId:N}"))
                .ToArray();
            var decisionIds = chunk
                .Select(item => DeterministicGuid($"p03:decision:{item.Source}:{item.LegacyRecordId:N}"))
                .ToArray();
            var salesAllocationIds = await db.PaymentSalesAllocations
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    paymentIds.Contains(item.PaymentId))
                .Select(item => item.Id)
                .ToArrayAsync(cancellationToken);

            counts.AllocationsRetired += await db.PaymentRepairAllocationDetails
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    salesAllocationIds.Contains(item.PaymentSalesAllocationId))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.AllocationsRetired += await db.PaymentSalesAllocations
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    paymentIds.Contains(item.PaymentId))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.AllocationsRetired += await db.PaymentPurchaseAllocations
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    paymentIds.Contains(item.PaymentId))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.AllocationsRetired += await db.PaymentTradeInAllocations
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    paymentIds.Contains(item.PaymentId))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.LedgerEntriesRetired += await db.FinancialLedgerEntries
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    item.PaymentId.HasValue &&
                    paymentIds.Contains(item.PaymentId.Value))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.PaymentsRetired += await db.FinancialPayments
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    paymentIds.Contains(item.Id) &&
                    item.CorrelationId != null &&
                    item.CorrelationId.StartsWith($"P03:{manifest.BatchId}:"))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.SchedulesRetired += await db.PaymentSchedules
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    scheduleIds.Contains(item.Id) &&
                    item.Notes != null &&
                    item.Notes.StartsWith($"Backfill {manifest.BatchId}; legacy "))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);
            counts.DecisionsRetired += await db.LegacyFinancialDecisions
                .IgnoreQueryFilters()
                .Where(item => item.CompanyId == manifest.CompanyId &&
                    !item.IsDeleted &&
                    decisionIds.Contains(item.Id) &&
                    item.BatchId == manifest.BatchId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.IsDeleted, true)
                    .SetProperty(item => item.DeletedAtUtc, now)
                    .SetProperty(item => item.UpdatedAtUtc, now), cancellationToken);

            foreach (var key in chunk)
            {
                db.AuditLogs.Add(new AuditLog
                {
                    CompanyId = manifest.CompanyId,
                    Action = "P03BackfillGraphRetired",
                    EntityType = "P03BackfillGraph",
                    EntityId = $"{key.Source}:{key.LegacyRecordId:N}",
                    ChangesJson = JsonSerializer.Serialize(new
                    {
                        manifest.BatchId,
                        key.Source,
                        key.LegacyRecordId,
                        Reason = "Legacy source row is no longer active during approved incremental reconciliation."
                    }),
                    OccurredAtUtc = now
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        return counts;
    }

    private async Task ApplyAccountsAsync(
        AppDbContext db,
        RehearsalSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await db.PaymentAccounts
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId && !item.IsDeleted)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        foreach (var resolution in manifest.Accounts)
        {
            if (!existing.TryGetValue(resolution.Id, out var account))
            {
                account = new PaymentAccount
                {
                    Id = resolution.Id,
                    CompanyId = manifest.CompanyId,
                    BankName = string.Empty,
                    AccountNumber = string.Empty,
                    AccountHolder = string.Empty,
                    IsActive = true,
                    CreatedAtUtc = now
                };
                db.PaymentAccounts.Add(account);
            }

            account.Code = resolution.Code.Trim();
            account.Name = resolution.Name.Trim();
            account.AccountType = resolution.AccountType;
            account.Currency = resolution.Currency.Trim().ToUpperInvariant();
            account.OpeningBalance = resolution.OpeningBalance!.Value;
            account.LedgerStartAtUtc = resolution.LedgerStartAtUtc.ToUniversalTime();
            account.CutoverAtUtc = resolution.CutoverAtUtc.ToUniversalTime();
            account.ReconciliationReference = resolution.ReconciliationReference.Trim();
            account.ConcurrencyToken = Guid.NewGuid();
            account.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    private async Task<int> ApplyDecisionsAsync(
        AppDbContext db,
        RehearsalSnapshot snapshot,
        IReadOnlyCollection<RehearsalCandidatePlan> plans,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await db.LegacyFinancialDecisions
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId && !item.IsDeleted)
            .ToDictionaryAsync(item => (item.Source, item.LegacyRecordId), cancellationToken);
        var rows = snapshot.LegacyRows.ToDictionary(item => (item.Source, item.Id));
        var mappings = manifest.PaymentMappings.ToDictionary(item => (item.Source, item.Method));
        var exclusions = manifest.Exclusions.ToDictionary(item => (item.Source, item.LegacyRecordId));
        var inserted = 0;

        foreach (var chunk in plans
                     .Where(item => item.Classification is
                         LegacyFinancialDataClassification.Verified or
                         LegacyFinancialDataClassification.Excluded)
                     .Chunk(BatchSize))
        {
            foreach (var plan in chunk)
            {
                var key = (plan.Source, plan.LegacyRecordId);
                var decisionType = plan.Classification == LegacyFinancialDataClassification.Excluded
                    ? LegacyFinancialDecisionType.Exclude
                    : LegacyFinancialDecisionType.MapToFinancialAccount;
                var financialAccountId = decisionType == LegacyFinancialDecisionType.MapToFinancialAccount
                    ? plan.ResolvedFinancialAccountId
                    : null;
                mappings.TryGetValue((plan.Source, rows[key].Method), out var mapping);
                var reason = exclusions.TryGetValue(key, out var exclusion)
                    ? exclusion.Reason
                    : mapping is not null
                        ? mapping.Reason
                        : "Legacy row đã có FinancialAccountId hợp lệ trước backfill.";
                var evidence = exclusion?.EvidenceReference ??
                    (mapping?.EvidenceReference ?? manifest.ReconciliationApprovalReference);

                if (existing.TryGetValue(key, out var current))
                {
                    if (current.DecisionType != decisionType ||
                        current.FinancialAccountId != financialAccountId ||
                        !string.Equals(current.EvidenceReference, evidence, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"Quyết định legacy {plan.Source}/{plan.LegacyRecordId} đã tồn tại với nội dung khác.");
                    }

                    continue;
                }

                db.LegacyFinancialDecisions.Add(new LegacyFinancialDecision
                {
                    Id = DeterministicGuid($"p03:decision:{plan.Source}:{plan.LegacyRecordId:N}"),
                    CompanyId = manifest.CompanyId,
                    BatchId = manifest.BatchId,
                    Source = plan.Source,
                    LegacyRecordId = plan.LegacyRecordId,
                    DecisionType = decisionType,
                    FinancialAccountId = financialAccountId,
                    Reason = reason.Trim(),
                    EvidenceReference = evidence.Trim(),
                    ApprovedAtUtc = now,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                inserted++;
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        return inserted;
    }

    private async Task<Dictionary<DateOnly, Guid>> EnsurePeriodsAsync(
        AppDbContext db,
        IReadOnlyCollection<RehearsalCandidatePlan> plans,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var dates = plans
            .Where(item => item.Classification == LegacyFinancialDataClassification.Verified && !item.IsScheduled)
            .Select(item => ToBusinessDate(item.EffectiveAtUtc))
            .Distinct()
            .OrderBy(item => item)
            .ToArray();
        var existing = await db.FinancialPeriods
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId &&
                !item.IsDeleted &&
                item.Scope == FinancialPeriodScope.Company &&
                item.FinancialAccountId == null &&
                dates.Contains(item.BusinessDate))
            .ToDictionaryAsync(item => item.BusinessDate, item => item.Id, cancellationToken);
        foreach (var date in dates.Where(item => !existing.ContainsKey(item)))
        {
            var id = DeterministicGuid($"p03:period:{manifest.CompanyId:N}:{date:yyyyMMdd}");
            db.FinancialPeriods.Add(new FinancialPeriod
            {
                Id = id,
                CompanyId = manifest.CompanyId,
                Scope = FinancialPeriodScope.Company,
                BusinessDate = date,
                Status = FinancialPeriodStatus.Open,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            existing.Add(date, id);
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return existing;
    }

    private async Task<ApplyCounts> ApplyPaymentsAndSchedulesAsync(
        AppDbContext db,
        RehearsalSnapshot snapshot,
        IReadOnlyCollection<RehearsalCandidatePlan> plans,
        IReadOnlyDictionary<DateOnly, Guid> periods,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var counts = new ApplyCounts();
        var rows = snapshot.LegacyRows.ToDictionary(item => (item.Source, item.Id));
        var existingPaymentIds = await db.FinancialPayments
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId)
            .Select(item => item.Id)
            .ToHashSetAsync(cancellationToken);
        var existingScheduleIds = await db.PaymentSchedules
            .IgnoreQueryFilters()
            .Where(item => item.CompanyId == manifest.CompanyId)
            .Select(item => item.Id)
            .ToHashSetAsync(cancellationToken);

        foreach (var chunk in plans
                     .Where(item => item.Classification is
                         LegacyFinancialDataClassification.Verified or
                         LegacyFinancialDataClassification.Scheduled)
                     .Chunk(BatchSize))
        {
            foreach (var plan in chunk)
            {
                var row = rows[(plan.Source, plan.LegacyRecordId)];
                if (plan.Classification == LegacyFinancialDataClassification.Scheduled)
                {
                    var scheduleId = DeterministicGuid($"p03:schedule:{plan.Source}:{plan.LegacyRecordId:N}");
                    if (existingScheduleIds.Add(scheduleId))
                    {
                        db.PaymentSchedules.Add(new PaymentSchedule
                        {
                            Id = scheduleId,
                            CompanyId = manifest.CompanyId,
                            SalesInvoiceId = row.DocumentId,
                            PayerKind = FinancialPartyKind.Customer,
                            CustomerId = row.CustomerId,
                            ExpectedFinancialAccountId = plan.ResolvedFinancialAccountId,
                            Purpose = FinancialPaymentPurpose.Other,
                            ExpectedMethod = MapMethod(row.Method),
                            ExpectedAmount = row.Amount,
                            ExpectedAtUtc = row.EffectiveAtUtc,
                            Status = PaymentScheduleStatus.Pending,
                            Notes = $"Backfill {manifest.BatchId}; legacy SalesPayment {row.Id:N}.",
                            CreatedAtUtc = now,
                            UpdatedAtUtc = now
                        });
                        counts.Schedules++;
                    }

                    continue;
                }

                var paymentId = DeterministicGuid($"p03:payment:{plan.Source}:{plan.LegacyRecordId:N}");
                if (!existingPaymentIds.Add(paymentId))
                {
                    continue;
                }

                var inbound = row.Source == LegacyFinancialSource.SalesPayment;
                var partyKind = inbound
                    ? row.CustomerId.HasValue ? FinancialPartyKind.Customer : FinancialPartyKind.Other
                    : row.SupplierId.HasValue ? FinancialPartyKind.Supplier : FinancialPartyKind.Other;
                var payment = new Payment
                {
                    Id = paymentId,
                    CompanyId = manifest.CompanyId,
                    Number = $"BF-{(inbound ? "S" : "P")}-{row.Id:N}",
                    Kind = inbound ? PaymentKind.Receipt : PaymentKind.Disbursement,
                    Direction = inbound ? PaymentDirection.Inbound : PaymentDirection.Outbound,
                    BusinessSource = inbound
                        ? row.InvoiceType == SalesInvoiceType.Repair
                            ? FinancialBusinessSource.Repair
                            : FinancialBusinessSource.Sale
                        : FinancialBusinessSource.Purchase,
                    Purpose = FinancialPaymentPurpose.Other,
                    Method = MapMethod(row.Method),
                    Status = PaymentStatus.Posted,
                    PartyKind = partyKind,
                    CustomerId = partyKind == FinancialPartyKind.Customer ? row.CustomerId : null,
                    SupplierId = partyKind == FinancialPartyKind.Supplier ? row.SupplierId : null,
                    CounterpartyName = partyKind == FinancialPartyKind.Other
                        ? inbound ? "Legacy customer not identified" : "Legacy supplier not identified"
                        : null,
                    FinancialAccountId = plan.ResolvedFinancialAccountId!.Value,
                    Amount = row.Amount,
                    Currency = "VND",
                    PaidAtUtc = row.EffectiveAtUtc,
                    EnteredAtUtc = now,
                    PostedAtUtc = now,
                    BankReference = row.Reference,
                    Notes = $"Backfill {manifest.BatchId}; legacy {row.Source} {row.Id:N}. {row.Notes}".Trim(),
                    CorrelationId = $"P03:{manifest.BatchId}:{row.Source}:{row.Id:N}",
                    DataQualityStatus = FinancialDataQualityStatus.Verified,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.FinancialPayments.Add(payment);

                if (inbound)
                {
                    db.PaymentSalesAllocations.Add(new PaymentSalesAllocation
                    {
                        Id = DeterministicGuid($"p03:allocation:sales:{row.Id:N}"),
                        CompanyId = manifest.CompanyId,
                        PaymentId = paymentId,
                        SalesInvoiceId = row.DocumentId,
                        Amount = row.Amount,
                        Purpose = FinancialAllocationPurpose.Settlement,
                        Status = FinancialRecordStatus.Posted,
                        EffectiveAtUtc = row.EffectiveAtUtc,
                        EnteredAtUtc = now,
                        PostedAtUtc = now,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    });
                }
                else
                {
                    db.PaymentPurchaseAllocations.Add(new PaymentPurchaseAllocation
                    {
                        Id = DeterministicGuid($"p03:allocation:purchase:{row.Id:N}"),
                        CompanyId = manifest.CompanyId,
                        PaymentId = paymentId,
                        PurchaseInvoiceId = row.DocumentId,
                        Amount = row.Amount,
                        Purpose = FinancialAllocationPurpose.Settlement,
                        Status = FinancialRecordStatus.Posted,
                        EffectiveAtUtc = row.EffectiveAtUtc,
                        EnteredAtUtc = now,
                        PostedAtUtc = now,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    });
                }

                var businessDate = ToBusinessDate(row.EffectiveAtUtc);
                db.FinancialLedgerEntries.Add(new FinancialLedgerEntry
                {
                    Id = DeterministicGuid($"p03:ledger:{row.Source}:{row.Id:N}"),
                    CompanyId = manifest.CompanyId,
                    FinancialAccountId = plan.ResolvedFinancialAccountId.Value,
                    FinancialPeriodId = periods[businessDate],
                    TransactionGroupId = DeterministicGuid($"p03:group:{row.Source}:{row.Id:N}"),
                    SignedAmount = inbound ? row.Amount : -row.Amount,
                    Currency = "VND",
                    EntryType = inbound
                        ? FinancialLedgerEntryType.Receipt
                        : FinancialLedgerEntryType.Disbursement,
                    Status = FinancialRecordStatus.Posted,
                    EffectiveAtUtc = row.EffectiveAtUtc,
                    EnteredAtUtc = now,
                    PostedAtUtc = now,
                    PaymentId = paymentId,
                    Reason = $"Backfill {manifest.BatchId}; legacy {row.Source} {row.Id:N}.",
                    DataQualityStatus = FinancialDataQualityStatus.Verified,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                counts.Payments++;
                counts.Allocations++;
                counts.LedgerEntries++;
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        return counts;
    }

    private async Task<FinancialReconciliationReport> BuildReconciliationAsync(
        CancellationToken cancellationToken)
    {
        await using var db = CreateDbContext();
        var options = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.DualCompare,
            WriteMode = FinancialWriteMode.Legacy,
            CutoverEffectiveAtUtc = manifest.CutoverEffectiveAtUtc.ToUniversalTime(),
            ReconciliationApprovalReference = manifest.ReconciliationApprovalReference
        });
        var readService = new FinancialReadService(db, options);
        var reconciliation = new FinancialReconciliationService(
            db,
            readService,
            new ToolFinancialClock(),
            options);
        return await reconciliation.BuildReportAsync(manifest.AsOfUtc.ToUniversalTime(), cancellationToken);
    }

    private static RehearsalPlanSummary BuildSummary(IReadOnlyCollection<RehearsalCandidatePlan> plans)
    {
        var verified = plans.Where(item => item.Classification == LegacyFinancialDataClassification.Verified).ToList();
        var scheduled = plans.Where(item => item.Classification == LegacyFinancialDataClassification.Scheduled).ToList();
        var excluded = plans.Where(item => item.Classification == LegacyFinancialDataClassification.Excluded).ToList();
        var review = plans.Where(item => item.Classification == LegacyFinancialDataClassification.NeedsReview).ToList();
        var invalid = plans.Where(item => item.Classification == LegacyFinancialDataClassification.Invalid).ToList();
        return new RehearsalPlanSummary(
            verified.Count,
            verified.Sum(item => item.Amount),
            scheduled.Count,
            scheduled.Sum(item => item.Amount),
            excluded.Count,
            excluded.Sum(item => item.Amount),
            review.Count,
            review.Sum(item => item.Amount),
            invalid.Count,
            invalid.Sum(item => item.Amount));
    }

    private string BuildSourceFingerprint(
        IReadOnlyCollection<RehearsalCandidatePlan> plans,
        IReadOnlyCollection<P03BackfillKey> staleP03Keys)
    {
        var builder = new StringBuilder();
        builder.AppendLine(connectionBuilder.Database);
        builder.AppendLine(manifest.BatchId);
        builder.AppendLine(manifest.CompanyId.ToString("N"));
        builder.AppendLine(manifest.AsOfUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        builder.AppendLine(manifest.CutoverEffectiveAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        builder.AppendLine(manifest.ReconciliationApprovalReference);

        foreach (var account in manifest.Accounts.OrderBy(item => item.Id))
        {
            builder.Append("account|")
                .Append(account.Id.ToString("N")).Append('|')
                .Append(account.CreateIfMissing).Append('|')
                .Append(account.Code).Append('|')
                .Append(account.Name).Append('|')
                .Append(account.AccountType).Append('|')
                .Append(account.Currency).Append('|')
                .Append(account.OpeningBalance?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(account.LedgerStartAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)).Append('|')
                .Append(account.CutoverAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)).Append('|')
                .Append(account.ReconciliationReference).Append('|')
                .AppendLine(account.EvidenceReference);
        }

        foreach (var mapping in manifest.PaymentMappings.OrderBy(item => item.Source).ThenBy(item => item.Method))
        {
            builder.Append("mapping|")
                .Append(mapping.Source).Append('|')
                .Append(mapping.Method).Append('|')
                .Append(mapping.FinancialAccountId.ToString("N")).Append('|')
                .Append(mapping.Reason).Append('|')
                .AppendLine(mapping.EvidenceReference);
        }

        foreach (var exclusion in manifest.Exclusions.OrderBy(item => item.Source).ThenBy(item => item.LegacyRecordId))
        {
            builder.Append("exclusion|")
                .Append(exclusion.Source).Append('|')
                .Append(exclusion.LegacyRecordId.ToString("N")).Append('|')
                .Append(exclusion.Reason).Append('|')
                .AppendLine(exclusion.EvidenceReference);
        }

        foreach (var plan in plans.OrderBy(item => item.Source).ThenBy(item => item.LegacyRecordId))
        {
            builder.Append("plan|")
                .Append(plan.Source).Append('|')
                .Append(plan.LegacyRecordId.ToString("N")).Append('|')
                .Append(plan.DocumentId.ToString("N")).Append('|')
                .Append(plan.ResolvedFinancialAccountId?.ToString("N")).Append('|')
                .Append(plan.Amount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(plan.EffectiveAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)).Append('|')
                .Append(plan.IsScheduled).Append('|')
                .Append(plan.Classification).Append('|')
                .AppendLine(plan.Reason);
        }

        foreach (var stale in staleP03Keys.OrderBy(item => item.Source).ThenBy(item => item.LegacyRecordId))
        {
            builder.Append("stale-p03|")
                .Append(stale.Source).Append('|')
                .AppendLine(stale.LegacyRecordId.ToString("N"));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static void AddDuplicateBlocker<T>(
        IEnumerable<T> values,
        string label,
        ICollection<string> blockers)
        where T : notnull
    {
        var duplicates = values.GroupBy(item => item).Count(group => group.Count() > 1);
        if (duplicates > 0)
        {
            blockers.Add($"Manifest có {duplicates} {label} bị trùng.");
        }
    }

    private static FinancialPaymentMethod MapMethod(PaymentMethod method) => method switch
    {
        PaymentMethod.Cash => FinancialPaymentMethod.Cash,
        PaymentMethod.BankTransfer => FinancialPaymentMethod.BankTransfer,
        _ => FinancialPaymentMethod.Other
    };

    private static DateOnly ToBusinessDate(DateTimeOffset timestamp) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, BusinessTimeZone).DateTime);

    private static Guid DeterministicGuid(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        Span<byte> guidBytes = stackalloc byte[16];
        bytes.AsSpan(0, 16).CopyTo(guidBytes);
        guidBytes[7] = (byte)((guidBytes[7] & 0x0f) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3f) | 0x80);
        return new Guid(guidBytes);
    }

    private static bool TryParseP03Correlation(
        string value,
        string prefix,
        out P03BackfillKey key)
    {
        key = default!;
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var suffix = value[prefix.Length..];
        var separator = suffix.IndexOf(':');
        if (separator <= 0 ||
            !Enum.TryParse<LegacyFinancialSource>(suffix[..separator], out var source) ||
            !Guid.TryParseExact(suffix[(separator + 1)..], "N", out var legacyRecordId))
        {
            return false;
        }

        key = new P03BackfillKey(source, legacyRecordId);
        return true;
    }

    private static bool TryParseP03Schedule(
        string value,
        string prefix,
        out P03BackfillKey key)
    {
        key = default!;
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var legacyId = value[prefix.Length..].TrimEnd('.');
        if (!Guid.TryParseExact(legacyId, "N", out var legacyRecordId))
        {
            return false;
        }

        key = new P03BackfillKey(LegacyFinancialSource.SalesPayment, legacyRecordId);
        return true;
    }

    private static void EnsureIsolatedDatabaseName(string databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName) ||
            (!databaseName.Contains("rehearsal", StringComparison.OrdinalIgnoreCase) &&
             !databaseName.Contains("test", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Financial rehearsal chỉ chạy trên database có tên chứa 'rehearsal' hoặc 'test'.");
        }
    }

    private static void EnsureProductionDatabaseName(string databaseName, string? expectedDatabaseName)
    {
        if (string.IsNullOrWhiteSpace(expectedDatabaseName) ||
            !string.Equals(databaseName, expectedDatabaseName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Tên database production không khớp --expected-database; thao tác bị chặn.");
        }
        if (databaseName.Contains("rehearsal", StringComparison.OrdinalIgnoreCase) ||
            databaseName.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Target production không được trỏ tới database rehearsal/test.");
        }
    }

    private sealed record RehearsalSnapshot(
        IReadOnlyCollection<PaymentAccount> Accounts,
        IReadOnlyCollection<LegacyRow> LegacyRows,
        IReadOnlyCollection<P03BackfillKey> StaleP03Keys,
        IReadOnlyCollection<string> P03IdentifierBlockers);

    private sealed record P03BackfillKey(
        LegacyFinancialSource Source,
        Guid LegacyRecordId);

    private sealed record LegacyRow(
        LegacyFinancialSource Source,
        Guid Id,
        Guid DocumentId,
        Guid? PaymentAccountId,
        PaymentMethod Method,
        decimal Amount,
        DateTimeOffset EffectiveAtUtc,
        bool IsScheduled,
        string? Reference,
        string? Notes,
        Guid? CustomerId,
        Guid? SupplierId,
        SalesInvoiceType? InvoiceType);

    private sealed class ApplyCounts
    {
        public int Payments { get; set; }
        public int Allocations { get; set; }
        public int LedgerEntries { get; set; }
        public int Schedules { get; set; }
        public int Decisions { get; set; }
        public int PaymentsRetired { get; set; }
        public int AllocationsRetired { get; set; }
        public int LedgerEntriesRetired { get; set; }
        public int SchedulesRetired { get; set; }
        public int DecisionsRetired { get; set; }
    }

    private sealed class ToolCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? CompanyId => companyId;
        public string? Email => "financial-rehearsal@local";
        public bool IsAuthenticated => true;
    }

    private sealed class ToolFinancialClock : IFinancialClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
