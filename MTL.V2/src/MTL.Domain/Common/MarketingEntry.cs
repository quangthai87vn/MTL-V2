namespace MTL.Domain.Common;

public sealed class MarketingEntry : CompanyOwnedEntity
{
    public Guid? CampaignId { get; set; }
    public DateOnly? Day { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Brief { get; set; } = string.Empty;
    public string Script { get; set; } = string.Empty;
    public string Social { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Delivery { get; set; } = string.Empty;
}
