using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Persistence;

namespace MTL.Infrastructure.Financial;

public sealed class FinancialReconciliationService(
    AppDbContext db,
    IFinancialReadService financialReadService,
    IFinancialClock clock,
    IOptions<FinancialCoreOptions> options) : IFinancialReconciliationService
{
    private const int MaximumReviewCandidates = 500;

    public async Task<FinancialReconciliationReport> BuildReportAsync(
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default)
    {
        var accounts = await db.PaymentAccounts
            .AsNoTracking()
            .OrderBy(item => item.DisplayOrder)
            .ThenBy(item => item.Name)
            .Select(item => new
            {
                item.Id,
                item.Name,
                item.OpeningBalance,
                item.LedgerStartAtUtc,
                item.CutoverAtUtc,
                item.ReconciliationReference
            })
            .ToListAsync(cancellationToken);
        var accountIds = accounts.Select(item => item.Id).ToHashSet();
        var decisions = await db.LegacyFinancialDecisions
            .AsNoTracking()
            .ToDictionaryAsync(
                item => (item.Source, item.LegacyRecordId),
                cancellationToken);
        var candidates = await LoadLegacyCandidatesAsync(accountIds, decisions, asOfUtc, cancellationToken);
        var candidateSummary = BuildCandidateSummary(candidates);
        var blockers = BuildConfigurationBlockers(accounts.Count, candidateSummary);
        var reconciliations = new List<FinancialAccountReconciliation>(accounts.Count);

        foreach (var account in accounts)
        {
            var position = await financialReadService.GetAccountAsync(account.Id, asOfUtc, cancellationToken);
            var issues = new List<string>();
            if (!account.OpeningBalance.HasValue)
            {
                issues.Add("Chưa có số dư đầu kỳ được phê duyệt.");
            }

            if (!account.LedgerStartAtUtc.HasValue && !account.CutoverAtUtc.HasValue)
            {
                issues.Add("Chưa có LedgerStartAt hoặc CutoverAt.");
            }

            if (account.LedgerStartAtUtc.HasValue && account.CutoverAtUtc.HasValue &&
                account.LedgerStartAtUtc.Value > account.CutoverAtUtc.Value)
            {
                issues.Add("LedgerStartAt không được sau CutoverAt.");
            }

            if (string.IsNullOrWhiteSpace(account.ReconciliationReference))
            {
                issues.Add("Chưa có mã biên bản đối soát.");
            }

            if (position.HasOpeningBalanceDoubleCountRisk)
            {
                issues.Add("Có cả OpeningBalance và ledger OpeningBalance; nguy cơ cộng số dư đầu kỳ hai lần.");
            }

            if (position.HasDiscrepancy)
            {
                issues.Add($"Chênh lệch legacy/ledger {position.Discrepancy:0.##} VND vượt ngưỡng.");
            }

            var reconciliation = new FinancialAccountReconciliation(
                account.Id,
                account.Name,
                account.OpeningBalance,
                account.LedgerStartAtUtc,
                account.CutoverAtUtc,
                account.ReconciliationReference,
                position.LegacyNetMovement,
                position.FinancialCoreNetMovement,
                position.LegacyBalance,
                position.FinancialCoreBalance,
                position.Discrepancy,
                position.HasOpeningBalanceDoubleCountRisk,
                issues.Count == 0,
                issues);
            reconciliations.Add(reconciliation);

            foreach (var issue in issues)
            {
                blockers.Add($"Tài khoản {account.Name}: {issue}");
            }
        }

        await AddScheduleParityBlockerAsync(candidateSummary, blockers, cancellationToken);

        return new FinancialReconciliationReport(
            clock.UtcNow,
            asOfUtc,
            options.Value.ReadMode,
            options.Value.WriteMode,
            candidateSummary,
            reconciliations,
            candidates
                .Where(item => item.Classification != LegacyFinancialDataClassification.Verified)
                .OrderBy(item => item.Classification)
                .ThenBy(item => item.EffectiveAtUtc)
                .Take(MaximumReviewCandidates)
                .ToList(),
            blockers,
            blockers.Count == 0 && reconciliations.All(item => item.IsReady));
    }

    private async Task<List<LegacyFinancialCandidate>> LoadLegacyCandidatesAsync(
        IReadOnlySet<Guid> accountIds,
        IReadOnlyDictionary<(LegacyFinancialSource Source, Guid LegacyRecordId), LegacyFinancialDecision> decisions,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken)
    {
        var sales = await db.SalesPayments
            .AsNoTracking()
            .Where(item => item.IsScheduled || item.PaidAtUtc <= asOfUtc)
            .Select(item => new
            {
                item.Id,
                item.SalesInvoiceId,
                item.PaymentAccountId,
                item.Amount,
                item.PaidAtUtc,
                item.IsScheduled
            })
            .ToListAsync(cancellationToken);
        var purchases = await db.PurchasePayments
            .AsNoTracking()
            .Where(item => item.PaidAtUtc <= asOfUtc)
            .Select(item => new
            {
                item.Id,
                item.PurchaseInvoiceId,
                item.PaymentAccountId,
                item.Amount,
                item.PaidAtUtc
            })
            .ToListAsync(cancellationToken);
        var candidates = new List<LegacyFinancialCandidate>(sales.Count + purchases.Count);

        candidates.AddRange(sales.Select(item =>
        {
            decisions.TryGetValue((LegacyFinancialSource.SalesPayment, item.Id), out var decision);
            var financialAccountId = item.PaymentAccountId ??
                (decision?.DecisionType == LegacyFinancialDecisionType.MapToFinancialAccount
                    ? decision.FinancialAccountId
                    : null);
            var classification = Classify(
                item.Amount,
                financialAccountId,
                accountIds,
                item.IsScheduled,
                decision?.DecisionType == LegacyFinancialDecisionType.Exclude);
            return new LegacyFinancialCandidate(
                item.IsScheduled
                    ? LegacyFinancialRecordKind.ScheduledReceipt
                    : LegacyFinancialRecordKind.ActualReceipt,
                item.Id,
                FinancialDocumentType.SalesInvoice,
                item.SalesInvoiceId,
                financialAccountId,
                item.Amount,
                item.PaidAtUtc,
                classification,
                ClassificationReason(classification, decision));
        }));
        candidates.AddRange(purchases.Select(item =>
        {
            decisions.TryGetValue((LegacyFinancialSource.PurchasePayment, item.Id), out var decision);
            var financialAccountId = item.PaymentAccountId ??
                (decision?.DecisionType == LegacyFinancialDecisionType.MapToFinancialAccount
                    ? decision.FinancialAccountId
                    : null);
            var classification = Classify(
                item.Amount,
                financialAccountId,
                accountIds,
                false,
                decision?.DecisionType == LegacyFinancialDecisionType.Exclude);
            return new LegacyFinancialCandidate(
                LegacyFinancialRecordKind.ActualDisbursement,
                item.Id,
                FinancialDocumentType.PurchaseInvoice,
                item.PurchaseInvoiceId,
                financialAccountId,
                item.Amount,
                item.PaidAtUtc,
                classification,
                ClassificationReason(classification, decision));
        }));

        return candidates;
    }

    private List<string> BuildConfigurationBlockers(
        int accountCount,
        LegacyFinancialCandidateSummary candidateSummary)
    {
        var blockers = new List<string>();
        if (!options.Value.Enabled)
        {
            blockers.Add("Financial Core chưa được bật cho dry-run đối soát.");
        }

        if (options.Value.ReadMode == FinancialReadMode.LegacyOnly)
        {
            blockers.Add("ReadMode phải là DualCompare trước khi phê duyệt cutover.");
        }

        if (!options.Value.CutoverEffectiveAtUtc.HasValue)
        {
            blockers.Add("Chưa cấu hình thời điểm cutover toàn hệ thống.");
        }

        if (string.IsNullOrWhiteSpace(options.Value.ReconciliationApprovalReference))
        {
            blockers.Add("Chưa cấu hình mã phê duyệt đối soát toàn hệ thống.");
        }

        if (accountCount == 0)
        {
            blockers.Add("Không có tài khoản tài chính để đối soát.");
        }

        if (candidateSummary.NeedsReviewCount > 0)
        {
            blockers.Add($"Có {candidateSummary.NeedsReviewCount} giao dịch legacy cần xác minh; không được backfill vào số dư vận hành.");
        }

        if (candidateSummary.InvalidCount > 0)
        {
            blockers.Add($"Có {candidateSummary.InvalidCount} giao dịch legacy không hợp lệ.");
        }

        return blockers;
    }

    private async Task AddScheduleParityBlockerAsync(
        LegacyFinancialCandidateSummary candidateSummary,
        ICollection<string> blockers,
        CancellationToken cancellationToken)
    {
        if (options.Value.ReadMode == FinancialReadMode.LegacyOnly)
        {
            return;
        }

        var scheduleState = await db.PaymentSchedules
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Count = group.Count(),
                Amount = group.Sum(item => item.ExpectedAmount)
            })
            .SingleOrDefaultAsync(cancellationToken);
        var coreCount = scheduleState?.Count ?? 0;
        var coreAmount = scheduleState?.Amount ?? 0m;
        if (coreCount != candidateSummary.ScheduledCount ||
            Math.Abs(coreAmount - candidateSummary.ScheduledAmount) > options.Value.ReconciliationTolerance)
        {
            blockers.Add(
                "Payment dự kiến legacy chưa khớp PaymentSchedule; các dòng này không được tính là tiền thực thu.");
        }
    }

    private static LegacyFinancialDataClassification Classify(
        decimal amount,
        Guid? financialAccountId,
        IReadOnlySet<Guid> accountIds,
        bool isScheduled,
        bool isExcluded)
    {
        if (isExcluded)
        {
            return LegacyFinancialDataClassification.Excluded;
        }

        if (amount <= 0m)
        {
            return LegacyFinancialDataClassification.Invalid;
        }

        if (isScheduled)
        {
            return LegacyFinancialDataClassification.Scheduled;
        }

        if (!financialAccountId.HasValue || !accountIds.Contains(financialAccountId.Value))
        {
            return LegacyFinancialDataClassification.NeedsReview;
        }

        return LegacyFinancialDataClassification.Verified;
    }

    private static string ClassificationReason(
        LegacyFinancialDataClassification classification,
        LegacyFinancialDecision? decision) =>
        classification switch
        {
            LegacyFinancialDataClassification.Verified => "Có số tiền, ngày hiệu lực và tài khoản tài chính hợp lệ.",
            LegacyFinancialDataClassification.Scheduled => "Khoản dự kiến phải chuyển sang PaymentSchedule, không tạo cashflow.",
            LegacyFinancialDataClassification.Excluded =>
                $"Đã loại theo quyết định {decision?.EvidenceReference}: {decision?.Reason}",
            LegacyFinancialDataClassification.NeedsReview => "Thiếu hoặc không khớp tài khoản tài chính; loại khỏi số dư cho đến khi xác minh.",
            _ => "Số tiền không hợp lệ; không được backfill."
        };

    private static LegacyFinancialCandidateSummary BuildCandidateSummary(
        IReadOnlyCollection<LegacyFinancialCandidate> candidates)
    {
        var verified = candidates.Where(item => item.Classification == LegacyFinancialDataClassification.Verified).ToList();
        var scheduled = candidates.Where(item => item.Classification == LegacyFinancialDataClassification.Scheduled).ToList();
        var review = candidates.Where(item => item.Classification == LegacyFinancialDataClassification.NeedsReview).ToList();
        var invalid = candidates.Where(item => item.Classification == LegacyFinancialDataClassification.Invalid).ToList();
        var excluded = candidates.Where(item => item.Classification == LegacyFinancialDataClassification.Excluded).ToList();
        return new LegacyFinancialCandidateSummary(
            verified.Count,
            verified.Sum(item => item.Amount),
            scheduled.Count,
            scheduled.Sum(item => item.Amount),
            review.Count,
            review.Sum(item => item.Amount),
            invalid.Count,
            invalid.Sum(item => item.Amount),
            excluded.Count,
            excluded.Sum(item => item.Amount));
    }
}
