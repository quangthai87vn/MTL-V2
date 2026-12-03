using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MTL.Domain.Companies;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class FinancialModelTests
{
    [Fact]
    public void Model_UsesTenantScopedFinancialKeysAndExactMoneyPrecision()
    {
        using var db = CreateModelContext(Guid.NewGuid());
        var payment = db.Model.FindEntityType(typeof(Payment));
        var paymentAccount = db.Model.FindEntityType(typeof(PaymentAccount));
        Assert.NotNull(payment);
        Assert.NotNull(paymentAccount);

        Assert.Equal("Payments", payment.GetTableName());
        Assert.Equal(18, payment.FindProperty(nameof(Payment.Amount))!.GetPrecision());
        Assert.Equal(2, payment.FindProperty(nameof(Payment.Amount))!.GetScale());
        Assert.True(payment.FindProperty(nameof(Payment.ConcurrencyToken))!.IsConcurrencyToken);
        Assert.Contains(
            paymentAccount.GetKeys(),
            key => PropertyNames(key.Properties).SequenceEqual([nameof(PaymentAccount.CompanyId), nameof(PaymentAccount.Id)]));

        Assert.All(
            payment.GetForeignKeys(),
            foreignKey => Assert.Contains(nameof(Payment.CompanyId), PropertyNames(foreignKey.Properties)));
    }

    [Fact]
    public void Model_ConstrainsRepairAllocationsToTheSameInvoiceAndCompany()
    {
        using var db = CreateModelContext(Guid.NewGuid());
        var repairDetail = db.Model.FindEntityType(typeof(PaymentRepairAllocationDetail));
        Assert.NotNull(repairDetail);
        var foreignKeys = repairDetail.GetForeignKeys().ToList();

        Assert.Contains(
            foreignKeys,
            foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(PaymentSalesAllocation) &&
                PropertyNames(foreignKey.Properties).SequenceEqual(
                    [
                        nameof(PaymentRepairAllocationDetail.CompanyId),
                        nameof(PaymentRepairAllocationDetail.SalesInvoiceId),
                        nameof(PaymentRepairAllocationDetail.PaymentSalesAllocationId)
                    ]));
        Assert.Contains(
            foreignKeys,
            foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(RepairOrder) &&
                PropertyNames(foreignKey.Properties).SequenceEqual(
                    [
                        nameof(PaymentRepairAllocationDetail.CompanyId),
                        nameof(PaymentRepairAllocationDetail.SalesInvoiceId),
                        nameof(PaymentRepairAllocationDetail.RepairOrderId)
                    ]));
    }

    [Fact]
    public void Model_HasCompanyScopedIdempotencyUniqueness()
    {
        using var db = CreateModelContext(Guid.NewGuid());
        var request = db.Model.FindEntityType(typeof(IdempotencyRequest));
        Assert.NotNull(request);

        Assert.Contains(
            request.GetIndexes(),
            index => index.IsUnique && PropertyNames(index.Properties).SequenceEqual(
                [
                    nameof(IdempotencyRequest.CompanyId),
                    nameof(IdempotencyRequest.Scope),
                    nameof(IdempotencyRequest.IdempotencyKey)
                ]));
    }

    [PostgresFact]
    public async Task PostgreSqlSchema_RejectsCrossCompanyAccountsDuplicateIdempotencyAndZeroPayments()
    {
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var ownAccountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();

        await using var schemaDb = CreatePostgresContext(companyId);
        await schemaDb.Database.EnsureDeletedAsync();

        try
        {
            Assert.True(await schemaDb.Database.EnsureCreatedAsync());
            schemaDb.Companies.AddRange(
                new Company { Id = companyId, Name = "Financial Test Company", Code = $"FTC-{companyId:N}" },
                new Company { Id = otherCompanyId, Name = "Other Financial Test Company", Code = $"OFC-{otherCompanyId:N}" });
            schemaDb.PaymentAccounts.AddRange(
                new PaymentAccount
                {
                    Id = ownAccountId,
                    CompanyId = companyId,
                    Code = "CASH-TEST",
                    Name = "Test Cash",
                    AccountType = FinancialAccountType.Cash
                },
                new PaymentAccount
                {
                    Id = otherAccountId,
                    CompanyId = otherCompanyId,
                    Code = "BANK-OTHER",
                    Name = "Other Bank",
                    AccountType = FinancialAccountType.Bank
                });
            await schemaDb.SaveChangesAsync();

            await using (var crossCompanyDb = CreatePostgresContext(companyId))
            {
                crossCompanyDb.FinancialPayments.Add(NewPayment(companyId, otherAccountId, "PAY-CROSS", 100_000));
                await Assert.ThrowsAsync<DbUpdateException>(() => crossCompanyDb.SaveChangesAsync());
            }

            await using (var idempotencyDb = CreatePostgresContext(companyId))
            {
                idempotencyDb.IdempotencyRequests.AddRange(
                    NewIdempotencyRequest(companyId, "duplicate-key"),
                    NewIdempotencyRequest(companyId, "duplicate-key"));
                await Assert.ThrowsAsync<DbUpdateException>(() => idempotencyDb.SaveChangesAsync());
            }

            await using (var amountDb = CreatePostgresContext(companyId))
            {
                amountDb.FinancialPayments.Add(NewPayment(companyId, ownAccountId, "PAY-ZERO", 0));
                await Assert.ThrowsAsync<DbUpdateException>(() => amountDb.SaveChangesAsync());
            }
        }
        finally
        {
            await schemaDb.Database.EnsureDeletedAsync();
            Assert.True(await schemaDb.Database.EnsureCreatedAsync());
            schemaDb.ChangeTracker.Clear();
            schemaDb.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Restored Infrastructure Test Company",
                Code = $"RESTORED-{companyId:N}"
            });
            await schemaDb.SaveChangesAsync();
        }
    }

    private static Payment NewPayment(Guid companyId, Guid accountId, string number, decimal amount) =>
        new()
        {
            CompanyId = companyId,
            Number = number,
            Kind = PaymentKind.Receipt,
            Direction = PaymentDirection.Inbound,
            PartyKind = FinancialPartyKind.Other,
            FinancialAccountId = accountId,
            Amount = amount,
            Status = PaymentStatus.Posted
        };

    private static IdempotencyRequest NewIdempotencyRequest(Guid companyId, string key) =>
        new()
        {
            CompanyId = companyId,
            Scope = "financial-payment",
            IdempotencyKey = key,
            PayloadFingerprint = new string('a', 64)
        };

    private static AppDbContext CreateModelContext(Guid companyId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=mtl_v2_model_test;Username=test;Password=test")
            .Options;
        return new AppDbContext(options, new TestCurrentUser(companyId));
    }

    private static AppDbContext CreatePostgresContext(Guid companyId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString())
            .Options;
        return new AppDbContext(options, new TestCurrentUser(companyId));
    }

    private static IReadOnlyList<string> PropertyNames(IEnumerable<IReadOnlyProperty> properties) =>
        properties.Select(property => property.Name).ToList();

    private sealed class TestCurrentUser(Guid companyId) : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? CompanyId { get; } = companyId;
        public string? Email => "financial-model-test@localhost";
        public bool IsAuthenticated => true;
    }
}
