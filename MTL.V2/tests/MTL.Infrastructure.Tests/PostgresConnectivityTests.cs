using Microsoft.EntityFrameworkCore;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Xunit;

namespace MTL.Infrastructure.Tests;

[Collection(FinancialPostgresCollection.Name)]
public sealed class PostgresConnectivityTests
{
    [PostgresFact]
    public async Task ConfiguredTestDatabase_IsReachable()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestEnvironment.GetRequiredConnectionString())
            .Options;
        await using var db = new AppDbContext(options, new AnonymousTestUser());

        Assert.True(await db.Database.CanConnectAsync());
    }

    private sealed class AnonymousTestUser : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? CompanyId => null;
        public string? Email => null;
        public bool IsAuthenticated => false;
    }
}
