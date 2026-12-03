using System.Data.Common;
using Xunit;

namespace MTL.Infrastructure.Tests;

public static class PostgresTestEnvironment
{
    public const string ConnectionStringVariable = "MTL_TEST_CONNECTION_STRING";

    public static string GetRequiredConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        var unavailableReason = GetUnavailableReason(connectionString);
        if (unavailableReason is not null)
        {
            throw new InvalidOperationException(unavailableReason);
        }

        return connectionString!;
    }

    public static string? GetUnavailableReason()
    {
        return GetUnavailableReason(Environment.GetEnvironmentVariable(ConnectionStringVariable));
    }

    private static string? GetUnavailableReason(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return $"Set {ConnectionStringVariable} to an isolated PostgreSQL test database.";
        }

        try
        {
            var builder = new DbConnectionStringBuilder
            {
                ConnectionString = connectionString
            };
            var database = builder.TryGetValue("Database", out var databaseValue)
                ? databaseValue?.ToString()
                : builder.TryGetValue("Initial Catalog", out var catalogValue)
                    ? catalogValue?.ToString()
                    : null;

            if (string.IsNullOrWhiteSpace(database) ||
                !database.Contains("test", StringComparison.OrdinalIgnoreCase))
            {
                return $"{ConnectionStringVariable} must target a database whose name contains 'test'.";
            }
        }
        catch (ArgumentException exception)
        {
            return $"{ConnectionStringVariable} is invalid: {exception.Message}";
        }

        return null;
    }
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        Skip = PostgresTestEnvironment.GetUnavailableReason();
    }
}
