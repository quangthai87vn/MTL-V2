namespace MTL.Domain.Integrations;

// Workflow data only. Business records and monetary operations stay in the sales module.
public sealed class VoiceRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid Actor { get; set; }
    public Guid Destination { get; set; }
    public Guid LinkVersion { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    public string Channel { get; set; } = "";
    public string State { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Expires { get; set; }
    public Guid? InvoiceId { get; set; }
    public Guid? PrintId { get; set; }
    public string Model { get; set; } = "";
    public decimal Cost { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int Seconds { get; set; }
    public long ElapsedMs { get; set; }
}
