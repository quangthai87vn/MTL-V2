using Microsoft.Extensions.Options;
using MTL.Application.Financial;

namespace MTL.Infrastructure.Financial;

public sealed class LegacyFinancialWriteGuard(
    IOptions<FinancialCoreOptions> options,
    IFinancialClock clock) : ILegacyFinancialWriteGuard
{
    public LegacyFinancialWriteDecision Check(DateTimeOffset effectiveAtUtc, string operation)
    {
        var settings = options.Value;
        if (settings.WriteMode == FinancialWriteMode.FinancialCore)
        {
            return Blocked(operation, "legacy_writer_disabled");
        }

        if (settings.CutoverEffectiveAtUtc is { } cutoverAtUtc &&
            (clock.UtcNow >= cutoverAtUtc || effectiveAtUtc >= cutoverAtUtc))
        {
            return Blocked(operation, "legacy_writer_cutover_reached");
        }

        return new LegacyFinancialWriteDecision(
            true,
            "legacy_writer_allowed",
            "Legacy financial writes are allowed before cutover.");
    }

    private static LegacyFinancialWriteDecision Blocked(string operation, string code) =>
        new(
            false,
            code,
            $"Không thể {operation} bằng luồng tài chính cũ sau cutover. Hãy dùng Financial Core.");
}
