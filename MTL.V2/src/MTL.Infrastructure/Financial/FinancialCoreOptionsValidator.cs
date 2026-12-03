using Microsoft.Extensions.Options;
using MTL.Application.Financial;

namespace MTL.Infrastructure.Financial;

public sealed class FinancialCoreOptionsValidator : IValidateOptions<FinancialCoreOptions>
{
    public ValidateOptionsResult Validate(string? name, FinancialCoreOptions options)
    {
        var failures = new List<string>();

        if (options.ReconciliationTolerance < 0m)
        {
            failures.Add("FinancialCore:ReconciliationTolerance cannot be negative.");
        }

        if (!options.Enabled &&
            (options.ReadMode != FinancialReadMode.LegacyOnly || options.WriteMode != FinancialWriteMode.Legacy))
        {
            failures.Add("FinancialCore must be enabled before dual/core reads or the Financial Core writer can be selected.");
        }

        if (options.WriteMode == FinancialWriteMode.FinancialCore)
        {
            if (!options.CutoverEffectiveAtUtc.HasValue)
            {
                failures.Add("FinancialCore:CutoverEffectiveAtUtc is required before selecting the Financial Core writer.");
            }

            if (string.IsNullOrWhiteSpace(options.ReconciliationApprovalReference))
            {
                failures.Add("FinancialCore:ReconciliationApprovalReference is required before selecting the Financial Core writer.");
            }
        }

        if (options.ReadMode == FinancialReadMode.FinancialCoreOnly &&
            options.WriteMode != FinancialWriteMode.FinancialCore)
        {
            failures.Add("FinancialCoreOnly reads cannot be combined with the legacy financial writer.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
