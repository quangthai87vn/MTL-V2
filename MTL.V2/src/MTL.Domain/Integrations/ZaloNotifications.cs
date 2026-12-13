namespace MTL.Domain.Integrations;

public sealed class ZaloConnection
{
    public Guid CompanyId { get; set; }
    public string SettingsCiphertext { get; set; } = "";
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class ZaloOrderNotification
{
    public Guid CompanyId { get; set; }
    public Guid InvoiceId { get; set; }
    public Guid TrackingId { get; set; }
    public Guid RequestedBy { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public string TemplateId { get; set; } = "";
    public string State { get; set; } = "";
    public string? MessageId { get; set; }
    public int? ErrorCode { get; set; }
}
