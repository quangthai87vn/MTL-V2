using MTL.Application.Financial;

namespace MTL.Infrastructure.Financial;

internal static class FinancialServiceSupport
{
    public static void EnsurePositive(decimal amount, string fieldName)
    {
        if (amount <= 0m)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                $"{fieldName} must be greater than zero.");
        }
    }

    public static void EnsureRequired(string? value, string fieldName, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                $"{fieldName} is required and must not exceed {maximumLength} characters.");
        }
    }

    public static async Task EnsureBackdatePermissionAsync(
        DateTimeOffset effectiveAtUtc,
        IFinancialClock clock,
        IFinancialAuthorization authorization,
        string permission,
        CancellationToken cancellationToken)
    {
        if (FinancialBusinessTime.ToBusinessDate(effectiveAtUtc) <
            FinancialBusinessTime.ToBusinessDate(clock.UtcNow))
        {
            await authorization.EnsureAllowedAsync(permission, cancellationToken);
        }
    }

    public static void EnsureContextDate(FinancialCommandContext context, DateTimeOffset effectiveAtUtc)
    {
        if (context.EffectiveAtUtc != effectiveAtUtc)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "The command effective date must match the financial command context.");
        }
    }
}
