using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Companies;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class FinancialCutoverPostgresTests
{
    private static readonly DateTimeOffset LedgerStartAtUtc = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AsOfUtc = new(2026, 12, 2, 4, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task DualRead_ExcludesSchedulesAndUnverifiedLedger_AndReportsReviewRows()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var settings = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.DualCompare,
            WriteMode = FinancialWriteMode.Legacy,
            CutoverEffectiveAtUtc = LedgerStartAtUtc,
            ReconciliationApprovalReference = "P03-TEST",
            ReconciliationTolerance = 0.01m
        });
        var readService = new FinancialReadService(db, settings);
        var reconciliationService = new FinancialReconciliationService(
            db,
            readService,
            new TestClock(AsOfUtc),
            settings);

        var document = await readService.GetSalesDocumentAsync(seed.InvoiceId);
        var account = await readService.GetAccountAsync(seed.AccountId, AsOfUtc);
        var report = await reconciliationService.BuildReportAsync(AsOfUtc);

        Assert.Equal(400_000m, document.LegacySettledAmount);
        Assert.Equal(600_000m, document.LegacyScheduledAmount);
        Assert.Equal(400_000m, document.FinancialCoreSettledAmount);
        Assert.False(document.HasDiscrepancy);
        Assert.Equal(1_400_000m, account.LegacyBalance);
        Assert.Equal(1_400_000m, account.FinancialCoreBalance);
        Assert.False(account.HasDiscrepancy);
        Assert.Equal(1, report.CandidateSummary.VerifiedCount);
        Assert.Equal(1, report.CandidateSummary.ScheduledCount);
        Assert.Equal(1, report.CandidateSummary.NeedsReviewCount);
        Assert.DoesNotContain(report.Blockers, item => item.Contains("Payment dự kiến legacy", StringComparison.Ordinal));
        Assert.Contains(report.Blockers, item => item.Contains("cần xác minh", StringComparison.Ordinal));
        Assert.False(report.IsCutoverReady);
    }

    [PostgresFact]
    public async Task AccountRead_FlagsOpeningBalanceDoubleCountRisk()
    {
        var seed = await ResetDatabaseAsync(includeOpeningLedgerEntry: true);
        await using var db = CreateContext(seed);
        var settings = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.DualCompare,
            CutoverEffectiveAtUtc = LedgerStartAtUtc,
            ReconciliationApprovalReference = "P03-TEST"
        });
        var service = new FinancialReadService(db, settings);

        var result = await service.GetAccountAsync(seed.AccountId, AsOfUtc);

        Assert.True(result.HasOpeningBalanceDoubleCountRisk);
        Assert.Equal(1_400_000m, result.FinancialCoreBalance);
    }

    [PostgresFact]
    public async Task Reconciliation_AcceptsAuditedMappingAndExclusion_WithZeroBlockers()
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var mappedPaymentId = Guid.NewGuid();
        db.LegacyFinancialDecisions.AddRange(
            new LegacyFinancialDecision
            {
                CompanyId = seed.CompanyId,
                BatchId = "P03-TEST-BATCH",
                Source = LegacyFinancialSource.SalesPayment,
                LegacyRecordId = seed.ReviewLegacyPaymentId,
                DecisionType = LegacyFinancialDecisionType.MapToFinancialAccount,
                FinancialAccountId = seed.AccountId,
                Reason = "Test mapping approved.",
                EvidenceReference = "P03-TEST-MAP",
                ApprovedAtUtc = AsOfUtc
            },
            new LegacyFinancialDecision
            {
                CompanyId = seed.CompanyId,
                BatchId = "P03-TEST-BATCH",
                Source = LegacyFinancialSource.SalesPayment,
                LegacyRecordId = seed.NegativeLegacyPaymentId,
                DecisionType = LegacyFinancialDecisionType.Exclude,
                Reason = "Known invalid legacy negative row.",
                EvidenceReference = "P03-TEST-EXCLUSION",
                ApprovedAtUtc = AsOfUtc
            });
        db.SalesInvoices.Add(new SalesInvoice
        {
            Id = seed.NegativeInvoiceId,
            CompanyId = seed.CompanyId,
            Number = "HD-P03-NEGATIVE",
            CustomerId = seed.CustomerId,
            CustomerName = "P0.3 Customer",
            TotalAmount = -50_000m,
            PaidAmount = -50_000m
        });
        db.SalesPayments.Add(new SalesPayment
        {
            Id = seed.NegativeLegacyPaymentId,
            CompanyId = seed.CompanyId,
            SalesInvoiceId = seed.NegativeInvoiceId,
            Method = PaymentMethod.Cash,
            Amount = -50_000m,
            PaidAtUtc = LedgerStartAtUtc.AddHours(3)
        });
        db.FinancialPayments.Add(new Payment
        {
            Id = mappedPaymentId,
            CompanyId = seed.CompanyId,
            Number = "PAY-P03-MAPPED",
            Kind = PaymentKind.Receipt,
            Direction = PaymentDirection.Inbound,
            BusinessSource = FinancialBusinessSource.Sale,
            Purpose = FinancialPaymentPurpose.Other,
            Method = FinancialPaymentMethod.Cash,
            Status = PaymentStatus.Posted,
            PartyKind = FinancialPartyKind.Customer,
            CustomerId = seed.CustomerId,
            FinancialAccountId = seed.AccountId,
            Amount = 100_000m,
            PaidAtUtc = LedgerStartAtUtc.AddHours(2),
            PostedAtUtc = AsOfUtc,
            DataQualityStatus = FinancialDataQualityStatus.Verified
        });
        db.PaymentSalesAllocations.Add(new PaymentSalesAllocation
        {
            CompanyId = seed.CompanyId,
            PaymentId = mappedPaymentId,
            SalesInvoiceId = seed.ReviewInvoiceId,
            Amount = 100_000m,
            Status = FinancialRecordStatus.Posted,
            EffectiveAtUtc = LedgerStartAtUtc.AddHours(2)
        });
        db.FinancialLedgerEntries.Add(new FinancialLedgerEntry
        {
            CompanyId = seed.CompanyId,
            FinancialAccountId = seed.AccountId,
            FinancialPeriodId = seed.PeriodId,
            TransactionGroupId = Guid.NewGuid(),
            SignedAmount = 100_000m,
            EntryType = FinancialLedgerEntryType.Receipt,
            Status = FinancialRecordStatus.Posted,
            DataQualityStatus = FinancialDataQualityStatus.Verified,
            EffectiveAtUtc = LedgerStartAtUtc.AddHours(2),
            PaymentId = mappedPaymentId
        });
        await db.SaveChangesAsync();

        var settings = Options.Create(new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.DualCompare,
            WriteMode = FinancialWriteMode.Legacy,
            CutoverEffectiveAtUtc = LedgerStartAtUtc,
            ReconciliationApprovalReference = "P03-TEST"
        });
        var readService = new FinancialReadService(db, settings);
        var service = new FinancialReconciliationService(db, readService, new TestClock(AsOfUtc), settings);

        var account = await readService.GetAccountAsync(seed.AccountId, AsOfUtc);
        var report = await service.BuildReportAsync(AsOfUtc);

        Assert.Equal(500_000m, account.LegacyNetMovement);
        Assert.Equal(500_000m, account.FinancialCoreNetMovement);
        Assert.Equal(2, report.CandidateSummary.VerifiedCount);
        Assert.Equal(1, report.CandidateSummary.ExcludedCount);
        Assert.Equal(-50_000m, report.CandidateSummary.ExcludedAmount);
        Assert.Empty(report.Blockers);
        Assert.True(report.IsCutoverReady);
    }

    private static async Task<SeedData> ResetDatabaseAsync(bool includeOpeningLedgerEntry = false)
    {
        var seed = new SeedData(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid());
        await using var db = CreateContext(seed);
        await db.Database.EnsureDeletedAsync();
        Assert.True(await db.Database.EnsureCreatedAsync());

        db.Companies.Add(new Company
        {
            Id = seed.CompanyId,
            Name = "P0.3 Cutover Test",
            Code = $"P03-{seed.CompanyId:N}"
        });
        db.Customers.Add(new Customer
        {
            Id = seed.CustomerId,
            CompanyId = seed.CompanyId,
            Code = "KH-P03",
            FullName = "P0.3 Customer"
        });
        db.PaymentAccounts.Add(new PaymentAccount
        {
            Id = seed.AccountId,
            CompanyId = seed.CompanyId,
            Code = "BANK-P03",
            Name = "P0.3 Bank",
            AccountType = FinancialAccountType.Bank,
            OpeningBalance = 1_000_000m,
            LedgerStartAtUtc = LedgerStartAtUtc,
            CutoverAtUtc = LedgerStartAtUtc,
            ReconciliationReference = "P03-ACCOUNT-APPROVED"
        });
        db.SalesInvoices.AddRange(
            new SalesInvoice
            {
                Id = seed.InvoiceId,
                CompanyId = seed.CompanyId,
                Number = "HD-P03-1",
                CustomerId = seed.CustomerId,
                CustomerName = "P0.3 Customer",
                TotalAmount = 1_000_000m,
                PaidAmount = 1_000_000m
            },
            new SalesInvoice
            {
                Id = seed.ReviewInvoiceId,
                CompanyId = seed.CompanyId,
                Number = "HD-P03-REVIEW",
                CustomerId = seed.CustomerId,
                CustomerName = "P0.3 Customer",
                TotalAmount = 100_000m,
                PaidAmount = 100_000m
            });
        db.SalesPayments.AddRange(
            new SalesPayment
            {
                CompanyId = seed.CompanyId,
                SalesInvoiceId = seed.InvoiceId,
                PaymentAccountId = seed.AccountId,
                Method = PaymentMethod.BankTransfer,
                Amount = 400_000m,
                PaidAtUtc = LedgerStartAtUtc.AddHours(1)
            },
            new SalesPayment
            {
                CompanyId = seed.CompanyId,
                SalesInvoiceId = seed.InvoiceId,
                PaymentAccountId = seed.AccountId,
                Method = PaymentMethod.BankTransfer,
                Amount = 600_000m,
                PaidAtUtc = LedgerStartAtUtc.AddDays(10),
                IsScheduled = true
            },
            new SalesPayment
            {
                Id = seed.ReviewLegacyPaymentId,
                CompanyId = seed.CompanyId,
                SalesInvoiceId = seed.ReviewInvoiceId,
                Method = PaymentMethod.Cash,
                Amount = 100_000m,
                PaidAtUtc = LedgerStartAtUtc.AddHours(2)
            });
        db.FinancialPeriods.Add(new FinancialPeriod
        {
            Id = seed.PeriodId,
            CompanyId = seed.CompanyId,
            Scope = FinancialPeriodScope.Company,
            BusinessDate = DateOnly.FromDateTime(LedgerStartAtUtc.Date)
        });
        db.FinancialPayments.Add(new Payment
        {
            Id = seed.PaymentId,
            CompanyId = seed.CompanyId,
            Number = "PAY-P03",
            Kind = PaymentKind.Receipt,
            Direction = PaymentDirection.Inbound,
            BusinessSource = FinancialBusinessSource.Sale,
            Purpose = FinancialPaymentPurpose.ImmediatePayment,
            Method = FinancialPaymentMethod.BankTransfer,
            PartyKind = FinancialPartyKind.Customer,
            CustomerId = seed.CustomerId,
            FinancialAccountId = seed.AccountId,
            Amount = 400_000m,
            Status = PaymentStatus.Posted,
            PaidAtUtc = LedgerStartAtUtc.AddHours(1),
            PostedAtUtc = LedgerStartAtUtc.AddHours(1)
        });
        db.PaymentSalesAllocations.Add(new PaymentSalesAllocation
        {
            CompanyId = seed.CompanyId,
            PaymentId = seed.PaymentId,
            SalesInvoiceId = seed.InvoiceId,
            Amount = 400_000m,
            Status = FinancialRecordStatus.Posted,
            EffectiveAtUtc = LedgerStartAtUtc.AddHours(1)
        });
        db.FinancialLedgerEntries.AddRange(
            new FinancialLedgerEntry
            {
                CompanyId = seed.CompanyId,
                FinancialAccountId = seed.AccountId,
                FinancialPeriodId = seed.PeriodId,
                TransactionGroupId = Guid.NewGuid(),
                SignedAmount = 400_000m,
                EntryType = FinancialLedgerEntryType.Receipt,
                Status = FinancialRecordStatus.Posted,
                DataQualityStatus = FinancialDataQualityStatus.Verified,
                EffectiveAtUtc = LedgerStartAtUtc.AddHours(1),
                PaymentId = seed.PaymentId
            },
            new FinancialLedgerEntry
            {
                CompanyId = seed.CompanyId,
                FinancialAccountId = seed.AccountId,
                FinancialPeriodId = seed.PeriodId,
                TransactionGroupId = Guid.NewGuid(),
                SignedAmount = 999_000m,
                EntryType = FinancialLedgerEntryType.Adjustment,
                Status = FinancialRecordStatus.Posted,
                DataQualityStatus = FinancialDataQualityStatus.Unverified,
                EffectiveAtUtc = LedgerStartAtUtc.AddHours(2)
            });
        if (includeOpeningLedgerEntry)
        {
            db.FinancialLedgerEntries.Add(new FinancialLedgerEntry
            {
                CompanyId = seed.CompanyId,
                FinancialAccountId = seed.AccountId,
                FinancialPeriodId = seed.PeriodId,
                TransactionGroupId = Guid.NewGuid(),
                SignedAmount = 1_000_000m,
                EntryType = FinancialLedgerEntryType.OpeningBalance,
                Status = FinancialRecordStatus.Posted,
                DataQualityStatus = FinancialDataQualityStatus.Verified,
                EffectiveAtUtc = LedgerStartAtUtc
            });
        }

        db.PaymentSchedules.Add(new PaymentSchedule
        {
            CompanyId = seed.CompanyId,
            SalesInvoiceId = seed.InvoiceId,
            PayerKind = FinancialPartyKind.Customer,
            CustomerId = seed.CustomerId,
            ExpectedFinancialAccountId = seed.AccountId,
            Purpose = FinancialPaymentPurpose.DebtCollection,
            ExpectedMethod = FinancialPaymentMethod.BankTransfer,
            ExpectedAmount = 600_000m,
            ExpectedAtUtc = LedgerStartAtUtc.AddDays(10)
        });
        await db.SaveChangesAsync();
        return seed;
    }

    private static AppDbContext CreateContext(SeedData seed)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString())
            .EnableDetailedErrors()
            .Options;
        return new AppDbContext(options, new TestCurrentUser(seed.CompanyId, seed.ActorUserId));
    }

    private sealed record SeedData(
        Guid CompanyId,
        Guid ActorUserId,
        Guid CustomerId,
        Guid AccountId,
        Guid InvoiceId,
        Guid ReviewInvoiceId,
        Guid PeriodId)
    {
        public Guid PaymentId { get; } = Guid.NewGuid();
        public Guid ReviewLegacyPaymentId { get; } = Guid.NewGuid();
        public Guid NegativeInvoiceId { get; } = Guid.NewGuid();
        public Guid NegativeLegacyPaymentId { get; } = Guid.NewGuid();
    }

    private sealed class TestCurrentUser(Guid companyId, Guid actorUserId) : ICurrentUser
    {
        public Guid? UserId { get; } = actorUserId;
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "p03-test@localhost";
        public bool IsAuthenticated => true;
    }

    private sealed class TestClock(DateTimeOffset now) : IFinancialClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
