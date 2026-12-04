using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Npgsql;

namespace MTL.Infrastructure.Financial;

internal sealed class FinancialCommandExecutor(
    AppDbContext db,
    ICurrentUser currentUser,
    IOptions<FinancialCoreOptions> options) : IFinancialCommandExecutor
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task<FinancialCommandExecution<T>> ExecuteAsync<T>(
        FinancialCommandContext context,
        Func<CancellationToken, Task<T>> command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(context);

        if (!options.Value.Enabled)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CoreDisabled,
                "Financial Core is disabled.");
        }

        if (currentUser.CompanyId != context.CompanyId || currentUser.UserId != context.ActorUserId)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.CrossCompanyReference,
                "The financial command context does not match the authenticated user context.");
        }

        if (db.Database.CurrentTransaction is not null)
        {
            return await ExecuteAttemptAsync(
                context,
                command,
                transaction: null,
                ownsTransaction: false,
                cancellationToken);
        }

        const int maximumAttempts = 3;
        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                return await ExecuteAttemptAsync(
                    context,
                    command,
                    transaction,
                    ownsTransaction: true,
                    cancellationToken);
            }
            catch (Exception exception) when (attempt < maximumAttempts && IsRetryable(exception))
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                throw;
            }
        }

        throw new FinancialServiceException(
            FinancialErrorCodes.ConcurrencyConflict,
            "The financial command could not be completed after safe retries.");
    }

    private async Task<FinancialCommandExecution<T>> ExecuteAttemptAsync<T>(
        FinancialCommandContext context,
        Func<CancellationToken, Task<T>> command,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        bool ownsTransaction,
        CancellationToken cancellationToken)
    {
        await AcquireIdempotencyLockAsync(context, cancellationToken);
        var existing = await db.IdempotencyRequests
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                item => item.CompanyId == context.CompanyId &&
                    item.Scope == context.Scope &&
                    item.IdempotencyKey == context.IdempotencyKey,
                cancellationToken);

        if (existing is not null)
        {
            return await ReplayAsync<T>(existing, context, transaction, ownsTransaction, cancellationToken);
        }

        var idempotencyRequest = new IdempotencyRequest
        {
            CompanyId = context.CompanyId,
            Scope = context.Scope,
            IdempotencyKey = context.IdempotencyKey,
            PayloadFingerprint = context.PayloadFingerprint,
            Status = IdempotencyRequestStatus.Processing
        };
        db.IdempotencyRequests.Add(idempotencyRequest);
        await db.SaveChangesAsync(cancellationToken);

        var value = await command(cancellationToken);
        idempotencyRequest.Status = IdempotencyRequestStatus.Succeeded;
        idempotencyRequest.ResponseJson = JsonSerializer.Serialize(value, SerializerOptions);
        idempotencyRequest.HttpStatusCode = StatusCodes.Status200OK;
        idempotencyRequest.CompletedAtUtc = DateTimeOffset.UtcNow;
        idempotencyRequest.ResourceType = typeof(T).Name;
        idempotencyRequest.ResourceId = TryGetResourceId(value);
        await db.SaveChangesAsync(cancellationToken);
        if (ownsTransaction)
        {
            await transaction!.CommitAsync(cancellationToken);
        }

        return new FinancialCommandExecution<T>(value, false, context.CorrelationId);
    }

    private async Task<FinancialCommandExecution<T>> ReplayAsync<T>(
        IdempotencyRequest existing,
        FinancialCommandContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        bool ownsTransaction,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                existing.PayloadFingerprint,
                context.PayloadFingerprint,
                StringComparison.Ordinal))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.IdempotencyFingerprintConflict,
                "The idempotency key was already used with a different payload.");
        }

        if (existing.Status != IdempotencyRequestStatus.Succeeded ||
            string.IsNullOrWhiteSpace(existing.ResponseJson))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ConcurrencyConflict,
                "An unfinished or failed request already owns this idempotency key.");
        }

        var value = JsonSerializer.Deserialize<T>(existing.ResponseJson, SerializerOptions)
            ?? throw new FinancialServiceException(
                FinancialErrorCodes.ResourceStateInvalid,
                "The stored idempotency response could not be restored.");
        if (ownsTransaction)
        {
            await transaction!.CommitAsync(cancellationToken);
        }
        return new FinancialCommandExecution<T>(value, true, context.CorrelationId);
    }

    private async Task AcquireIdempotencyLockAsync(
        FinancialCommandContext context,
        CancellationToken cancellationToken)
    {
        var lockKey = $"{context.CompanyId:N}:{context.Scope}:{context.IdempotencyKey}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);
    }

    private static void ValidateContext(FinancialCommandContext context)
    {
        if (context.CompanyId == Guid.Empty || context.ActorUserId == Guid.Empty)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "Company and actor identifiers are required.");
        }

        if (string.IsNullOrWhiteSpace(context.Scope) || context.Scope.Length > 100)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A valid idempotency scope is required.");
        }

        if (string.IsNullOrWhiteSpace(context.IdempotencyKey) || context.IdempotencyKey.Length > 200)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.IdempotencyKeyRequired,
                "A valid idempotency key is required.");
        }

        if (context.PayloadFingerprint.Length != 64 ||
            context.PayloadFingerprint.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "PayloadFingerprint must be a SHA-256 hexadecimal value.");
        }

        if (string.IsNullOrWhiteSpace(context.CorrelationId) || context.CorrelationId.Length > 150)
        {
            throw new FinancialServiceException(
                FinancialErrorCodes.ValidationFailed,
                "A valid correlation identifier is required.");
        }
    }

    private static bool IsRetryable(Exception exception)
    {
        var postgresException = exception switch
        {
            PostgresException postgres => postgres,
            DbUpdateException { InnerException: PostgresException postgres } => postgres,
            _ => null
        };

        return postgresException?.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected;
    }

    private static Guid? TryGetResourceId<T>(T value)
    {
        if (value is null)
        {
            return null;
        }

        var property = typeof(T).GetProperties()
            .FirstOrDefault(item => item.PropertyType == typeof(Guid) && item.Name.EndsWith("Id", StringComparison.Ordinal));
        return property?.GetValue(value) is Guid id ? id : null;
    }
}
