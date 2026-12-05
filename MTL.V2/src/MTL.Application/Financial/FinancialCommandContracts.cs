namespace MTL.Application.Financial;

public sealed record FinancialCommandContext(
    Guid CompanyId,
    Guid ActorUserId,
    string Scope,
    string IdempotencyKey,
    string PayloadFingerprint,
    DateTimeOffset EffectiveAtUtc,
    string CorrelationId);

public sealed record FinancialCommandExecution<T>(
    T Value,
    bool IsReplay,
    string CorrelationId);

public sealed record FinancialDocumentLock(
    string DocumentType,
    Guid DocumentId);

public sealed record FinancialInventoryLock(
    string ResourceType,
    Guid ResourceId);

public sealed record FinancialLockRequest(
    Guid CompanyId,
    DateOnly BusinessDate,
    IReadOnlyCollection<Guid> FinancialAccountIds,
    IReadOnlyCollection<Guid> PaymentIds,
    IReadOnlyCollection<FinancialDocumentLock> Documents,
    IReadOnlyCollection<FinancialInventoryLock> InventoryResources);

public sealed record FinancialPeriodLock(
    Guid CompanyPeriodId,
    IReadOnlyDictionary<Guid, Guid> AccountPeriodIds);

public interface IFinancialCommandExecutor
{
    Task<FinancialCommandExecution<T>> ExecuteAsync<T>(
        FinancialCommandContext context,
        Func<CancellationToken, Task<T>> command,
        CancellationToken cancellationToken = default);
}

public interface IFinancialPeriodGuard
{
    Task<FinancialPeriodLock> EnsureOpenAndLockAsync(
        Guid companyId,
        DateOnly businessDate,
        IReadOnlyCollection<Guid> financialAccountIds,
        CancellationToken cancellationToken = default);
}

public interface IFinancialLockManager
{
    Task AcquireAsync(
        FinancialLockRequest request,
        CancellationToken cancellationToken = default);
}

public interface IFinancialClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IFinancialAuthorization
{
    Task EnsureAllowedAsync(
        string permission,
        CancellationToken cancellationToken = default);

    Task EnsureAnyAllowedAsync(
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default);
}
