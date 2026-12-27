using MTL.Api.Controllers;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed class BackupTicketsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void RequiresSameUserCompanyFileLoginAndStampAndExpiresAt90Seconds()
    {
        var clock = new Clock();
        var store = new BackupTickets(clock);
        var scope = new BackupTickets.Scope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "session", "stamp");
        var grant = store.Issue(scope)!.Value;
        Assert.Null(store.Consume(grant.Ticket, scope with { User = Guid.NewGuid() }));
        Assert.Null(store.Consume(grant.Ticket, scope with { Company = Guid.NewGuid() }));
        Assert.Null(store.Consume(grant.Ticket, scope with { Backup = Guid.NewGuid() }));
        Assert.Null(store.Consume(grant.Ticket, scope with { Session = "second" }));
        Assert.Null(store.Consume(grant.Ticket, scope with { Stamp = "changed" }));
        clock.Now = clock.Now.AddSeconds(90);
        Assert.Null(store.Consume(grant.Ticket, scope));
    }

    [Fact]
    public async Task ConcurrentRequestsOnlyGetOneDownload()
    {
        var store = new BackupTickets(TimeProvider.System);
        var scope = new BackupTickets.Scope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "session", "stamp");
        var grant = store.Issue(scope)!.Value;
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => store.Consume(grant.Ticket, scope))));
        Assert.Equal(grant.Receipt, Assert.Single(results.OfType<string>()));
    }
}
