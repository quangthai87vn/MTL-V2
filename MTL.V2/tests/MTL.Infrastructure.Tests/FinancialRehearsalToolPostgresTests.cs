using Microsoft.EntityFrameworkCore;
using MTL.Domain.Companies;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.FinancialRehearsal;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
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
