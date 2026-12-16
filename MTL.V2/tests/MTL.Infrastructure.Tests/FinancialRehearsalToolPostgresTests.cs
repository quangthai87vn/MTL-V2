using Microsoft.EntityFrameworkCore;
using MTL.Domain.Companies;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.FinancialRehearsal;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class FinancialRehearsalToolPostgresTests
{
    [PostgresFact]
    public async Task Apply_IsIdempotent_AndProducesZeroBlockerReport()
    {
        var connectionString = PostgresTestEnvironment.GetRequiredConnectionString();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var positiveInvoiceId = Guid.NewGuid();
        var positivePaymentId = Guid.NewGuid();
        var negativeInvoiceId = Guid.NewGuid();
        var negativePaymentId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var cutover = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

        await using (var db = CreateContext(connectionString, companyId))
        {
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
            db.Companies.Add(new Company
            {
                Id = companyId,
                Name = "P0.3 Rehearsal Tool Test",
                Code = $"P03-TOOL-{companyId:N}"
            });
            db.Customers.Add(new Customer
            {
                Id = customerId,
                CompanyId = companyId,
                Code = "KH-P03-TOOL",
                FullName = "Rehearsal Customer"
            });
            db.SalesInvoices.AddRange(
                new SalesInvoice
                {
                    Id = positiveInvoiceId,
                    CompanyId = companyId,
                    Number = "HD-P03-TOOL-POSITIVE",
                    CustomerId = customerId,
                    CustomerName = "Rehearsal Customer",
                    TotalAmount = 100_000m,
                    PaidAmount = 100_000m
                },
                new SalesInvoice
                {
                    Id = negativeInvoiceId,
                    CompanyId = companyId,
                    Number = "HD-P03-TOOL-NEGATIVE",
                    CustomerId = customerId,
                    CustomerName = "Rehearsal Customer",
                    TotalAmount = -50_000m,
                    PaidAmount = -50_000m
                });
            db.SalesPayments.AddRange(
                new SalesPayment
                {
                    Id = positivePaymentId,
                    CompanyId = companyId,
                    SalesInvoiceId = positiveInvoiceId,
                    Method = PaymentMethod.Cash,
                    Amount = 100_000m,
                    PaidAtUtc = cutover.AddDays(-1)
                },
                new SalesPayment
                {
                    Id = negativePaymentId,
                    CompanyId = companyId,
                    SalesInvoiceId = negativeInvoiceId,
                    Method = PaymentMethod.Cash,
                    Amount = -50_000m,
                    PaidAtUtc = cutover.AddDays(-1)
                });
            await db.SaveChangesAsync();
        }

        var manifest = new FinancialRehearsalManifest(
            "P03-TOOL-IDEMPOTENCY",
            companyId,
            cutover.AddDays(1),
            cutover,
            "P03-TOOL-APPROVAL",
            [
                new FinancialAccountResolution(
                    cashAccountId,
                    true,
                    "CASH-TEST",
                    "Test Cash",
                    FinancialAccountType.Cash,
                    "VND",
                    1_000_000m,
                    cutover,
                    cutover,
                    "P03-TOOL-ACCOUNT",
                    "P03-TOOL-ACCOUNT-EVIDENCE")
            ],
            [
                new LegacyPaymentMappingRule(
                    LegacyFinancialSource.SalesPayment,
                    PaymentMethod.Cash,
                    cashAccountId,
                    "Approved cash mapping.",
                    "P03-TOOL-MAPPING-EVIDENCE")
            ],
            [
                new LegacyPaymentExclusion(
                    LegacyFinancialSource.SalesPayment,
                    negativePaymentId,
                    "Approved invalid negative legacy exclusion.",
                    "P03-TOOL-EXCLUSION-EVIDENCE")
            ]);
        var runner = new FinancialRehearsalRunner(connectionString, manifest);

        var first = await runner.RunAsync(true, true, CancellationToken.None);
        var second = await runner.RunAsync(true, true, CancellationToken.None);

        Assert.Equal(1, first.PaymentsInserted);
        Assert.Equal(1, first.AllocationsInserted);
        Assert.Equal(1, first.LedgerEntriesInserted);
        Assert.Equal(2, first.DecisionsInserted);
        Assert.Empty(first.PlanBlockers);
        Assert.NotNull(first.Reconciliation);
        Assert.True(first.Reconciliation.IsCutoverReady);
        Assert.Equal(1, first.Reconciliation.CandidateSummary.ExcludedCount);
        Assert.Equal(0, second.PaymentsInserted);
        Assert.Equal(0, second.AllocationsInserted);
        Assert.Equal(0, second.LedgerEntriesInserted);
        Assert.Equal(0, second.DecisionsInserted);
        Assert.True(second.Reconciliation!.IsCutoverReady);
    }

    [PostgresFact]
    public async Task ProductionApply_RequiresApprovedDryRunFingerprint()
    {
        var baseConnectionString = PostgresTestEnvironment.GetRequiredConnectionString();
        var databaseName = $"mtl_financial_prod_sim_{Guid.NewGuid():N}";
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = "postgres" };
        var productionBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = databaseName };

        await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\";", admin);
            await create.ExecuteNonQueryAsync();
        }

        try
        {
            var companyId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var invoiceId = Guid.NewGuid();
            var legacyPaymentId = Guid.NewGuid();
            var cashAccountId = Guid.NewGuid();
            var cutover = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

            await using (var db = CreateContext(productionBuilder.ConnectionString, companyId))
            {
                // Exercise the original production fingerprint path on the approved P1 schema.
                // Later migrations include a new trade-in writer and must fail the production guard.
                await db.Database.MigrateAsync("20261205093731_AddP1RepairWorkflow");
                var code = $"P03-PROD-{companyId:N}";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Companies" ("Id", "Name", "Code", "Currency", "TimeZone", "IsActive", "IsDeleted",
                        "DefaultRepairTurnaroundDays", "CreatedAtUtc", "UpdatedAtUtc")
                    VALUES ({companyId}, 'Production Backfill Guard Test', {code}, 'VND', 'Asia/Ho_Chi_Minh',
                        true, false, 5, now(), now())
                    """);
                db.Customers.Add(new Customer
                {
                    Id = customerId,
                    CompanyId = companyId,
                    Code = "KH-P03-PROD",
                    FullName = "Production Guard Customer"
                });
                db.SalesInvoices.Add(new SalesInvoice
                {
                    Id = invoiceId,
                    CompanyId = companyId,
                    Number = "HD-P03-PROD",
                    CustomerId = customerId,
                    CustomerName = "Production Guard Customer",
                    TotalAmount = 100_000m,
                    PaidAmount = 100_000m
                });
                db.SalesPayments.Add(new SalesPayment
                {
                    Id = legacyPaymentId,
                    CompanyId = companyId,
                    SalesInvoiceId = invoiceId,
                    Method = PaymentMethod.Cash,
                    Amount = 100_000m,
                    PaidAtUtc = cutover.AddDays(-1)
                });
                await db.SaveChangesAsync();
            }

            var manifest = new FinancialRehearsalManifest(
                "P03-PRODUCTION-GUARD-TEST",
                companyId,
                cutover.AddDays(1),
                cutover,
                "P03-PRODUCTION-APPROVAL-TEST",
                [
                    new FinancialAccountResolution(
                        cashAccountId,
                        true,
                        "CASH-PROD-GUARD",
                        "Production Guard Cash",
                        FinancialAccountType.Cash,
                        "VND",
                        0m,
                        cutover,
                        cutover,
                        "P03-PRODUCTION-ACCOUNT",
                        "P03-PRODUCTION-EVIDENCE")
                ],
                [
                    new LegacyPaymentMappingRule(
                        LegacyFinancialSource.SalesPayment,
                        PaymentMethod.Cash,
                        cashAccountId,
                        "Approved production cash mapping.",
                        "P03-PRODUCTION-MAPPING")
                ],
                []);
            var runner = new FinancialRehearsalRunner(
                productionBuilder.ConnectionString,
                manifest,
                FinancialBackfillTarget.Production,
                databaseName);

            var dryRun = await runner.RunAsync(false, true, CancellationToken.None);
            Assert.False(dryRun.Applied);
            Assert.Empty(dryRun.PlanBlockers);
            Assert.NotEmpty(dryRun.SourceFingerprint);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(
                    true,
                    true,
                    CancellationToken.None,
                    dryRun.SourceFingerprint));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(
                    true,
                    true,
                    CancellationToken.None,
                    "WRONG-FINGERPRINT",
                    confirmLegacyWriter: true));

            await using (var db = CreateContext(productionBuilder.ConnectionString, companyId))
            {
                Assert.Empty(await db.FinancialPayments.IgnoreQueryFilters().ToListAsync());
            }

            var applied = await runner.RunAsync(
                true,
                true,
                CancellationToken.None,
                dryRun.SourceFingerprint,
                confirmLegacyWriter: true);
            Assert.True(applied.Applied);
            Assert.Equal(1, applied.PaymentsInserted);
            Assert.True(applied.Reconciliation!.IsCutoverReady);

            await using (var db = CreateContext(productionBuilder.ConnectionString, companyId))
                await db.Database.MigrateAsync();
            var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(false, true, CancellationToken.None));
            Assert.Contains("Production migration", blocked.Message);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync();
            await using var terminate = new NpgsqlCommand(
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{databaseName}';",
                admin);
            await terminate.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\";", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task IncrementalApply_RetiresStaleP03Graph_AndBackfillsReplacement()
    {
        var connectionString = PostgresTestEnvironment.GetRequiredConnectionString();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var originalLegacyPaymentId = Guid.NewGuid();
        var replacementLegacyPaymentId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var cutover = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        await using (var db = CreateContext(connectionString, companyId))
        {
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
            db.Companies.Add(new Company
            {
                Id = companyId,
                Name = "P0.3 Incremental Test",
                Code = $"P03-INCREMENTAL-{companyId:N}"
            });
            db.Customers.Add(new Customer
            {
                Id = customerId,
                CompanyId = companyId,
                Code = "KH-P03-INCREMENTAL",
                FullName = "Incremental Customer"
            });
            db.SalesInvoices.Add(new SalesInvoice
            {
                Id = invoiceId,
                CompanyId = companyId,
                Number = "HD-P03-INCREMENTAL",
                CustomerId = customerId,
                CustomerName = "Incremental Customer",
                TotalAmount = 100_000m,
                PaidAmount = 100_000m
            });
            db.SalesPayments.Add(new SalesPayment
            {
                Id = originalLegacyPaymentId,
                CompanyId = companyId,
                SalesInvoiceId = invoiceId,
                Method = PaymentMethod.Cash,
                Amount = 100_000m,
                PaidAtUtc = cutover.AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        var manifest = new FinancialRehearsalManifest(
            "P03-TOOL-INCREMENTAL",
            companyId,
            cutover.AddDays(1),
            cutover,
            "P03-INCREMENTAL-APPROVAL",
            [
                new FinancialAccountResolution(
                    cashAccountId,
                    true,
                    "CASH-INCREMENTAL",
                    "Incremental Cash",
                    FinancialAccountType.Cash,
                    "VND",
                    0m,
                    cutover,
                    cutover,
                    "P03-INCREMENTAL-ACCOUNT",
                    "P03-INCREMENTAL-EVIDENCE")
            ],
            [
                new LegacyPaymentMappingRule(
                    LegacyFinancialSource.SalesPayment,
                    PaymentMethod.Cash,
                    cashAccountId,
                    "Approved incremental cash mapping.",
                    "P03-INCREMENTAL-MAPPING")
            ],
            []);
        var runner = new FinancialRehearsalRunner(connectionString, manifest);
        var initial = await runner.RunAsync(true, true, CancellationToken.None);
        var earlierSnapshotRunner = new FinancialRehearsalRunner(
            connectionString,
            manifest with { AsOfUtc = cutover.AddMinutes(30) });
        var earlierSnapshot = await earlierSnapshotRunner.RunAsync(false, true, CancellationToken.None);
        Assert.Equal(0, earlierSnapshot.StaleP03RecordsDetected);

        await using (var db = CreateContext(connectionString, companyId))
        {
            var original = await db.SalesPayments.SingleAsync(item => item.Id == originalLegacyPaymentId);
            db.SalesPayments.Remove(original);
            db.SalesPayments.Add(new SalesPayment
            {
                Id = replacementLegacyPaymentId,
                CompanyId = companyId,
                SalesInvoiceId = invoiceId,
                Method = PaymentMethod.Cash,
                Amount = 100_000m,
                PaidAtUtc = cutover.AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        var dryRun = await runner.RunAsync(false, true, CancellationToken.None);
        Assert.Equal(1, dryRun.StaleP03RecordsDetected);
        Assert.NotEqual(initial.SourceFingerprint, dryRun.SourceFingerprint);
        Assert.Equal(0, dryRun.PaymentsRetired);

        var incremental = await runner.RunAsync(true, true, CancellationToken.None);
        Assert.Equal(1, incremental.StaleP03RecordsDetected);
        Assert.Equal(1, incremental.PaymentsInserted);
        Assert.Equal(1, incremental.PaymentsRetired);
        Assert.Equal(1, incremental.AllocationsRetired);
        Assert.Equal(1, incremental.LedgerEntriesRetired);
        Assert.Equal(1, incremental.DecisionsRetired);
        Assert.True(incremental.Reconciliation!.IsCutoverReady);

        var idempotent = await runner.RunAsync(true, true, CancellationToken.None);
        Assert.Equal(0, idempotent.StaleP03RecordsDetected);
        Assert.Equal(0, idempotent.PaymentsInserted);
        Assert.Equal(0, idempotent.PaymentsRetired);
        Assert.True(idempotent.Reconciliation!.IsCutoverReady);

        await using (var db = CreateContext(connectionString, companyId))
        {
            var activePayments = await db.FinancialPayments.ToListAsync();
            var allPayments = await db.FinancialPayments.IgnoreQueryFilters().ToListAsync();
            Assert.Single(activePayments);
            Assert.Equal(2, allPayments.Count);
            Assert.Single(allPayments, item => item.IsDeleted);
            Assert.Single(await db.AuditLogs.Where(item => item.Action == "P03BackfillGraphRetired").ToListAsync());
        }
    }

    private static AppDbContext CreateContext(string connectionString, Guid companyId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .EnableDetailedErrors()
            .Options;
        return new AppDbContext(options, new TestCurrentUser(companyId));
    }

    private sealed class TestCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? CompanyId => companyId;
        public string? Email => "p03-tool-test@localhost";
        public bool IsAuthenticated => true;
    }
}
