using Microsoft.EntityFrameworkCore;
using MTL.Domain.Companies;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FinancialPostgresCollection : ICollectionFixture<PostgresDatabaseFixture>
{
    public const string Name = "Financial PostgreSQL";
}

public sealed class PostgresDatabaseFixture : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        if (PostgresTestEnvironment.GetUnavailableReason() is not null)
        {
            return;
        }

        var connectionString = PostgresTestEnvironment.GetRequiredConnectionString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using var db = new AppDbContext(options, new FixtureCurrentUser());
        await db.Database.EnsureCreatedAsync();
        if (!await db.Companies.AnyAsync())
        {
            var companyId = Guid.NewGuid();
            db.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Infrastructure Test Company",
                Code = $"INFRA-{companyId:N}"
            });
            await db.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private sealed class FixtureCurrentUser : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? CompanyId => null;
        public string? Email => "fixture@localhost";
        public bool IsAuthenticated => false;
    }
}
