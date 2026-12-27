using System.Security.Cryptography;

namespace MTL.Api.Controllers;

// Single API replica. Restarting the service invalidates all outstanding grants.
public sealed class BackupTickets(TimeProvider clock)
{
    public sealed record Scope(Guid User, Guid Company, Guid Backup, string Session, string? Stamp);
    private readonly Dictionary<string, (Scope Scope, DateTimeOffset Until, string Receipt)> grants = [];

    public (string Ticket, string Receipt)? Issue(Scope scope)
    {
        lock (grants)
        {
            var now = clock.GetUtcNow();
            foreach (var key in grants.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray())
                grants.Remove(key);
            if (grants.Count >= 512) return null;
            var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var receipt = Guid.NewGuid().ToString("N");
            grants.Add(ticket, (scope, now.AddSeconds(90), receipt));
            return (ticket, receipt);
        }
    }

    public string? Consume(string? ticket, Scope scope)
    {
        lock (grants)
        {
            if (ticket is not { Length: 64 } || !grants.TryGetValue(ticket, out var grant) ||
                grant.Scope != scope || !grants.Remove(ticket) || grant.Until <= clock.GetUtcNow()) return null;
            return grant.Receipt;
        }
    }
}
