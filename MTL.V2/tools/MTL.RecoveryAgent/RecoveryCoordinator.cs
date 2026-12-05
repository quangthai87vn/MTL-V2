using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MTL.RecoveryAgent;

public sealed partial class RecoveryCoordinator(
    RecoveryAgentOptions options,
    ILogger<RecoveryCoordinator> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim operationLock = new(1, 1);
    private RecoveryOperation? currentOperation;

    public async Task<RecoveryAgentStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var target = LoadSafeReleases().SingleOrDefault();
        var preflight = target is null
            ? new RecoveryPreflight(false, null, 0, FindLatestBackup(), ["Không tìm thấy release an toàn đã được phê duyệt."], [])
            : await RunPreflightAsync(target, cancellationToken);

        return new RecoveryAgentStatus(
            true,
            options.ExecutionEnabled,
            target is null ? null : ToTarget(target),
            preflight,
            currentOperation ?? LoadLastOperation());
    }

    public async Task<RecoveryOperation> StartAsync(StartRecoveryRequest request, CancellationToken cancellationToken)
    {
        if (!options.ExecutionEnabled)
        {
            throw new InvalidOperationException("Recovery Agent đang ở chế độ khóa. Cần bật MTL_RECOVERY_EXECUTION_ENABLED trên máy chủ.");
        }

        if (!await operationLock.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("Đang có một thao tác khôi phục khác chạy trên hệ thống.");
        }

        var target = LoadSafeReleases().SingleOrDefault(item => item.ReleaseId == request.ReleaseId)
            ?? throw new InvalidOperationException("Release yêu cầu không nằm trong danh sách an toàn.");
        var preflight = await RunPreflightAsync(target, cancellationToken);
        if (!preflight.Compatible)
        {
            operationLock.Release();
            throw new InvalidOperationException(string.Join(" ", preflight.Blockers));
        }

        var operation = new RecoveryOperation(
            Guid.NewGuid(),
            RecoveryOperationState.Pending,
            target.ReleaseId,
            target.ImageTag,
            request.RequestedBy,
            request.Reason,
            DateTimeOffset.UtcNow,
            null,
            null,
            "Đã tiếp nhận yêu cầu khôi phục.");
        currentOperation = operation;
        SaveOperation(operation);

        _ = Task.Run(() => ExecuteAsync(operation, target), CancellationToken.None);
        return operation;
    }

    private async Task ExecuteAsync(RecoveryOperation operation, SafeReleaseManifest target)
    {
        try
        {
            operation = Update(operation, RecoveryOperationState.BackingUp, "Đang tạo backup PostgreSQL trước khi đổi release.");
            var backupResult = await RunProcessAsync(
                "/bin/sh",
                ["/control/scripts/backup-postgres.sh"],
                new Dictionary<string, string?>
                {
                    ["COMPOSE_FILE"] = options.ComposeFile,
                    ["ENV_FILE"] = options.EnvFile,
                    ["BACKUP_DIR"] = options.BackupDirectory
                },
                CancellationToken.None);
            EnsureSuccess(backupResult, "Không thể tạo backup PostgreSQL");
            var backupFile = FindLatestBackup();
            if (backupFile is null)
            {
                throw new InvalidOperationException("Backup script hoàn tất nhưng không tìm thấy tập tin dump mới.");
            }

            operation = operation with { BackupFile = backupFile };
            operation = Update(operation, RecoveryOperationState.Switching, "Backup đã tạo; đang chuyển API/Web sang image SHA an toàn.");
            var switchResult = await RunProcessAsync(
                "/bin/sh",
                [
                    "/control/scripts/safe-switch-release.sh",
                    target.ImageTag,
                    operation.Id.ToString("N"),
                    target.ApiManifestDigest,
                    target.WebManifestDigest
                ],
                new Dictionary<string, string?>
                {
                    ["COMPOSE_FILE"] = options.ComposeFile,
                    ["ENV_FILE"] = options.EnvFile,
                    ["RECOVERY_STATE_DIR"] = options.StateDirectory
                },
                CancellationToken.None);
            EnsureSuccess(switchResult, "Không thể chuyển sang release an toàn");

            operation = operation with
            {
                State = RecoveryOperationState.Succeeded,
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Message = $"Đã chuyển API/Web sang {target.ImageTag}. Database được giữ nguyên; backup: {backupFile}."
            };
            currentOperation = operation;
            SaveOperation(operation);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Recovery operation {OperationId} failed", operation.Id);
            operation = operation with
            {
                State = RecoveryOperationState.Failed,
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Message = exception.Message
            };
            currentOperation = operation;
            SaveOperation(operation);
        }
        finally
        {
            operationLock.Release();
        }
    }

    private RecoveryOperation Update(RecoveryOperation operation, RecoveryOperationState state, string message)
    {
        operation = operation with { State = state, Message = message };
        currentOperation = operation;
        SaveOperation(operation);
        return operation;
    }

    private async Task<RecoveryPreflight> RunPreflightAsync(
        SafeReleaseManifest target,
        CancellationToken cancellationToken)
    {
        var blockers = new List<string>();
        var checks = new List<string>();
        var migrations = await ReadAppliedMigrationsAsync(cancellationToken);
        var latestMigration = migrations.LastOrDefault();

        if (latestMigration is null)
        {
            blockers.Add("Không đọc được migration hiện tại của database.");
        }
        else if (string.CompareOrdinal(latestMigration, target.MaximumTestedDatabaseMigration) > 0)
        {
            blockers.Add($"Database đang ở migration {latestMigration}, mới hơn mốc đã kiểm thử {target.MaximumTestedDatabaseMigration}.");
        }
        else
        {
            checks.Add($"Migration {latestMigration} nằm trong phạm vi đã kiểm thử.");
        }

        var writerCount = migrations.Contains("20261202051944_AddFinancialCoreFoundation", StringComparer.Ordinal)
            ? await CountCanonicalWriterRecordsAsync(cancellationToken)
            : 0;
        if (writerCount > 0 && target.BlockWhenCanonicalWriterDataExists)
        {
            blockers.Add($"Đã có {writerCount} bản ghi do Financial Core writer tạo; release cũ không được phép chạy.");
        }
        else if (writerCount > 0)
        {
            checks.Add($"Release tương thích Financial Core; giữ nguyên được {writerCount} bản ghi writer hiện có.");
        }
        else
        {
            checks.Add("Chưa phát hiện giao dịch Financial Core mới ngoài dữ liệu backfill P03.");
        }

        if (!ShaTagRegex().IsMatch(target.ImageTag) || !CommitRegex().IsMatch(target.CommitSha))
        {
            blockers.Add("Manifest release không dùng commit SHA bất biến hợp lệ.");
        }
        else
        {
            checks.Add($"Release được ghim bằng SHA {target.CommitSha[..12]}.");
        }

        return new RecoveryPreflight(
            blockers.Count == 0,
            latestMigration,
            writerCount,
            FindLatestBackup(),
            blockers,
            checks);
    }

    private async Task<IReadOnlyList<string>> ReadAppliedMigrationsAsync(CancellationToken cancellationToken)
    {
        const string sql = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\";";
        const string command = "psql --username=\"$POSTGRES_USER\" --dbname=\"$POSTGRES_DB\" --tuples-only --no-align --command=\"$1\"";
        var result = await RunDockerComposeAsync(
            ["exec", "-T", "postgres", "sh", "-c", command, "mtl-recovery", sql],
            cancellationToken);
        if (result.ExitCode != 0)
        {
            logger.LogWarning("Cannot read migrations: {Error}", result.Error);
            return [];
        }

        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private async Task<int> CountCanonicalWriterRecordsAsync(CancellationToken cancellationToken)
    {
        const string sql = "SELECT " +
            "(SELECT COUNT(*) FROM \"IdempotencyRequests\") + " +
            "(SELECT COUNT(*) FROM \"Payments\" WHERE COALESCE(\"CorrelationId\", '') NOT LIKE 'P03:%') + " +
            "(SELECT COUNT(*) FROM \"InternalTransfers\") + " +
            "(SELECT COUNT(*) FROM \"RevenueEvents\") + " +
            "(SELECT COUNT(*) FROM \"PaymentRefunds\") + " +
            "(SELECT COUNT(*) FROM \"CreditNotes\") + " +
            "(SELECT COUNT(*) FROM \"WriteOffs\") + " +
            "(SELECT COUNT(*) FROM \"DocumentOffsets\") + " +
            "(SELECT COUNT(*) FROM \"FinanceReceivables\") + " +
            "(SELECT COUNT(*) FROM \"FinanceDisbursements\");";
        const string command = "psql --username=\"$POSTGRES_USER\" --dbname=\"$POSTGRES_DB\" --tuples-only --no-align --command=\"$1\"";
        var result = await RunDockerComposeAsync(
            ["exec", "-T", "postgres", "sh", "-c", command, "mtl-recovery", sql],
            cancellationToken);
        if (result.ExitCode != 0 || !int.TryParse(result.Output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
        {
            throw new InvalidOperationException("Không thể xác minh dữ liệu Financial Core writer; thao tác khôi phục bị chặn.");
        }

        return count;
    }

    private Task<ProcessResult> RunDockerComposeAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var allArguments = new List<string>
        {
            "compose", "--env-file", options.EnvFile, "-f", options.ComposeFile
        };
        allArguments.AddRange(arguments);
        return RunProcessAsync("docker", allArguments, null, cancellationToken);
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?>? environment,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        if (environment is not null)
        {
            foreach (var item in environment)
            {
                startInfo.Environment[item.Key] = item.Value;
            }
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Không thể chạy {fileName}.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return new ProcessResult(process.ExitCode, await outputTask, await errorTask);
    }

    private IReadOnlyCollection<SafeReleaseManifest> LoadSafeReleases()
    {
        if (!Directory.Exists(options.ReleaseManifestDirectory))
        {
            return [];
        }

        return Directory.GetFiles(options.ReleaseManifestDirectory, "*.json")
            .Select(path => JsonSerializer.Deserialize<SafeReleaseManifest>(File.ReadAllText(path), JsonOptions))
            .Where(item => item is not null)
            .Cast<SafeReleaseManifest>()
            .ToList();
    }

    private string? FindLatestBackup() => Directory.Exists(options.BackupDirectory)
        ? Directory.GetFiles(options.BackupDirectory, "mtl-v2-*.dump")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
        : null;

    private RecoveryOperation? LoadLastOperation()
    {
        var path = Path.Combine(options.StateDirectory, "last-operation.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<RecoveryOperation>(File.ReadAllText(path), JsonOptions)
            : null;
    }

    private void SaveOperation(RecoveryOperation operation)
    {
        Directory.CreateDirectory(options.StateDirectory);
        var path = Path.Combine(options.StateDirectory, "last-operation.json");
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(operation, JsonOptions));
        File.Move(temporaryPath, path, true);
    }

    private static RecoveryTarget ToTarget(SafeReleaseManifest item) => new(
        item.ReleaseId,
        item.DisplayName,
        item.CommitSha,
        item.ImageTag,
        item.ApiImage,
        item.WebImage,
        item.ApiManifestDigest,
        item.WebManifestDigest,
        item.ApiRuntimeDigest,
        item.WebRuntimeDigest,
        item.CiRunUrl,
        item.MaximumTestedDatabaseMigration,
        item.VerifiedAtUtc,
        item.Notes);

    private static void EnsureSuccess(ProcessResult result, string message)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"{message}: {result.Error.Trim()}");
        }
    }

    [GeneratedRegex("^sha-[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShaTagRegex();

    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitRegex();

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
