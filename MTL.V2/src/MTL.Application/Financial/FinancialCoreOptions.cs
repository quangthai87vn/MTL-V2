namespace MTL.Application.Financial;

public enum FinancialReadMode
{
    LegacyOnly,
    DualCompare,
    FinancialCoreOnly
}

public enum FinancialWriteMode
{
    Legacy,
    FinancialCore
}

public sealed class FinancialCoreOptions
{
    public const string SectionName = "FinancialCore";

    public bool Enabled { get; init; }
    public FinancialReadMode ReadMode { get; init; } = FinancialReadMode.LegacyOnly;
    public FinancialWriteMode WriteMode { get; init; } = FinancialWriteMode.Legacy;
    public DateTimeOffset? CutoverEffectiveAtUtc { get; init; }
    public string? ReconciliationApprovalReference { get; init; }
    public decimal ReconciliationTolerance { get; init; } = 0.01m;
}
