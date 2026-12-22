namespace MTL.Infrastructure.Persistence;

// Explicit event trail instead of AuditableEntity: never copy customer snapshots or PDF into AuditLogs.
public sealed class SalesQuote
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid Owner { get; set; }
    public string Agent { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public Guid? OriginId { get; set; }
    public string Number { get; set; } = "";
    public Guid Current { get; set; }
    public string Status { get; set; } = "Draft";
    public Guid Token { get; set; } = Guid.NewGuid();
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class QuoteVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid QuoteId { get; set; }
    public int Version { get; set; }
    public DateOnly Issued { get; set; }
    public DateOnly Until { get; set; }
    public string Customer { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Items { get; set; } = "";
    public decimal Total { get; set; }
    // Ordered product, service and discount lines are immutable with the version.
    public string Snapshot { get; set; } = "";
    public byte[]? Pdf { get; set; }
}

public sealed class QuoteEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid QuoteId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid Actor { get; set; }
    public string Agent { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Action { get; set; } = "";
    public string? Reason { get; set; }
}

public sealed class QuoteConversion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid QuoteId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid InvoiceId { get; set; }
    public Guid Actor { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Key { get; set; } = "";
    public string Fingerprint { get; set; } = "";
}
