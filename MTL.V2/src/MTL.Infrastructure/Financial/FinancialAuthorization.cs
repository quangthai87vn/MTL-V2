using Microsoft.AspNetCore.Http;
using MTL.Application.Financial;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialAuthorization(IHttpContextAccessor httpContextAccessor) : IFinancialAuthorization
{
    public Task EnsureAllowedAsync(string permission, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = httpContextAccessor.HttpContext?.User;
        var allowed = principal?.Identity?.IsAuthenticated == true &&
            (principal.IsInRole("Administrator") || principal.HasClaim("permission", permission));

        if (!allowed)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.PermissionDenied,
                $"Permission '{permission}' is required for this financial operation.");
        }

        return Task.CompletedTask;
    }

    public Task EnsureAnyAllowedAsync(
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = httpContextAccessor.HttpContext?.User;
        var allowed = principal?.Identity?.IsAuthenticated == true &&
            (principal.IsInRole("Administrator") || permissions.Any(permission => principal.HasClaim("permission", permission)));

        if (!allowed)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.PermissionDenied,
                $"One of these permissions is required: {string.Join(", ", permissions)}.");
        }

        return Task.CompletedTask;
    }
}
