using MTL.Application.Financial;

namespace MTL.Infrastructure.Tests;

internal sealed class TestLegacyFinancialWriteGuard : ILegacyFinancialWriteGuard
{
    public LegacyFinancialWriteDecision Check(DateTimeOffset effectiveAtUtc, string operation) =>
        new(true, "test_legacy_writer_allowed", "Allowed by the test fixture.");
}
