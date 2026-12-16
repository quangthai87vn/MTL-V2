namespace MTL.Printing;

// Shared wire contract. Values are already formatted by the tenant-scoped invoice projection.
public sealed record SaleA4(int Version, string Number, string? Bars, string Date, string Status, bool Paid,
    string Company, string? Address, string? Phone, string? Website, string? LogoPng,
    string Customer, string? CustomerPhone, string? CustomerAddress, string Issuer, string? PrintNotes,
    SaleItem[] Items, string[] Offers, string Words, SaleAmount[] Amounts);
public sealed record SaleItem(string Name, string? Configuration, string? Warranty, string Unit,
    string Quantity, string Price, string Total);
public sealed record SaleAmount(string Label, string Value, string Style = "normal");
