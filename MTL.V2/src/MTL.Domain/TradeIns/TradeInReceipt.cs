using MTL.Domain.Common;
using MTL.Domain.Crm;

namespace MTL.Domain.TradeIns;

public enum TradeInReceiptStatus
{
    InProgress,
    Completed,
    Cancelled
}

public sealed class TradeInReceipt : CompanyOwnedEntity
{
    public string Number { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public DateTimeOffset ReceivedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public TradeInReceiptStatus Status { get; set; } = TradeInReceiptStatus.InProgress;
    public decimal TotalAmount { get; set; }
    public string? Notes { get; set; }
    public string? CitizenIdFrontImageDataUrl { get; set; }
    public string? CitizenIdBackImageDataUrl { get; set; }
    public ICollection<TradeInReceiptLine> Lines { get; set; } = [];
}

public sealed class TradeInReceiptLine : CompanyOwnedEntity
{
    public Guid TradeInReceiptId { get; set; }
    public TradeInReceipt TradeInReceipt { get; set; } = null!;
    public string Category { get; set; } = "Laptop";
    public string ProductName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string UnitName { get; set; } = "Cái";
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
    public string? Notes { get; set; }
}
