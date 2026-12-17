namespace MTL.Printing;

// Shared wire contract. Values are already formatted by the tenant-scoped invoice projection.
public sealed record SaleA4(int Version, string Number, string? Bars, string Date, string Status, bool Paid,
    string Company, string? Address, string? Phone, string? Website, string? LogoPng,
    string Customer, string? CustomerPhone, string? CustomerAddress, string Issuer, string? PrintNotes,
    SaleItem[] Items, string[] Offers, string Words, SaleAmount[] Amounts, string? Email = null)
{
    // v1 is a sale. v2 is a repair handover. Older clients fall back to the text lines.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Handover { get; init; }

    // Keep configuration unchanged. Normalize only the display string for print.
    public static string ContactLine(string? website, string? email)
    {
        var site = website?.Trim() ?? "";
        if (site.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) site = site[8..];
        else if (site.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) site = site[7..];
        site = site.TrimEnd('/');
        if (site.Equals("mytholaptop.vn", StringComparison.OrdinalIgnoreCase)) site = "www.mytholaptop.vn";

        var mail = email?.Trim() ?? "";
        if (site.Length == 0) return mail.Length == 0 ? "" : $"Email: {mail}";
        return mail.Length == 0 ? $"Website: {site}" : $"Website: {site} - Email: {mail}";
    }
}
public sealed record SaleItem(string Name, string? Configuration, string? Warranty, string Unit,
    string Quantity, string Price, string Total);
public sealed record SaleAmount(string Label, string Value, string Style = "normal");
