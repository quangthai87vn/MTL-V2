using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Infrastructure.Financial;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed class FinancialCutoverSafetyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OptionsValidator_RejectsUnsafeModeCombinations()
    {
        var validator = new FinancialCoreOptionsValidator();

        var disabledDualRead = validator.Validate(null, new FinancialCoreOptions
        {
            ReadMode = FinancialReadMode.DualCompare
        });
        var coreWriterWithoutApproval = validator.Validate(null, new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.FinancialCoreOnly,
            WriteMode = FinancialWriteMode.FinancialCore
        });

        Assert.True(disabledDualRead.Failed);
        Assert.NotEmpty(disabledDualRead.Failures);
        Assert.True(coreWriterWithoutApproval.Failed);
        Assert.NotEmpty(coreWriterWithoutApproval.Failures);
    }

    [Fact]
    public void OptionsValidator_AcceptsApprovedCoreCutover()
    {
        var validator = new FinancialCoreOptionsValidator();
        var result = validator.Validate(null, new FinancialCoreOptions
        {
            Enabled = true,
            ReadMode = FinancialReadMode.FinancialCoreOnly,
            WriteMode = FinancialWriteMode.FinancialCore,
            CutoverEffectiveAtUtc = Now,
            ReconciliationApprovalReference = "APPROVAL-P03"
        });

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void LegacyGuard_AllowsDefaultModeAndBlocksAtCutover()
    {
        var allowed = new LegacyFinancialWriteGuard(
            Options.Create(new FinancialCoreOptions()),
            new TestClock(Now));
        var blocked = new LegacyFinancialWriteGuard(
            Options.Create(new FinancialCoreOptions
            {
                Enabled = true,
                ReadMode = FinancialReadMode.DualCompare,
                CutoverEffectiveAtUtc = Now
            }),
            new TestClock(Now));

        Assert.True(allowed.Check(Now, "test").IsAllowed);
        Assert.False(blocked.Check(Now.AddDays(-1), "test").IsAllowed);
        Assert.Equal("legacy_writer_cutover_reached", blocked.Check(Now, "test").Code);
    }

    [Fact]
    public void LegacyGuard_BlocksImmediatelyWhenCoreWriterIsSelected()
    {
        var guard = new LegacyFinancialWriteGuard(
            Options.Create(new FinancialCoreOptions
            {
                Enabled = true,
                ReadMode = FinancialReadMode.FinancialCoreOnly,
                WriteMode = FinancialWriteMode.FinancialCore,
                CutoverEffectiveAtUtc = Now,
                ReconciliationApprovalReference = "APPROVAL-P03"
            }),
            new TestClock(Now.AddMinutes(-1)));

        var decision = guard.Check(Now.AddDays(-1), "test");

        Assert.False(decision.IsAllowed);
        Assert.Equal("legacy_writer_disabled", decision.Code);
    }

    private sealed class TestClock(DateTimeOffset now) : IFinancialClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
