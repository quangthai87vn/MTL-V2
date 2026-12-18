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
    public string? SellerName { get; set; }
    public string? SellerPhone { get; set; }
    public string? SellerAddress { get; set; }
    public string? SellerCitizenId { get; set; }
    public string? SellerCitizenIdTail { get; set; }
    public Guid? Revision { get; set; }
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

// Explicit management evidence only. Never posts stock or changes the serial's accounting cost.
public sealed class TradeInUnitLink : CompanyOwnedEntity
{
    public Guid TradeInReceiptLineId { get; set; }
    public Guid ProductSerialId { get; set; }
    public decimal? RefurbishmentCost { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
}
