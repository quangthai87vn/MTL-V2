using System.Text.Json.Serialization;

namespace MTL.RecoveryAgent;

public sealed class RecoveryAgentOptions
{
    public bool ExecutionEnabled { get; init; }
    public string SharedSecret { get; init; } = string.Empty;
    public string ComposeFile { get; init; } = "/control/compose.prod.yml";
    public string EnvFile { get; init; } = "/control/.env";
    public string BackupDirectory { get; init; } = "/control/backups/postgres";
    public string StateDirectory { get; init; } = "/state";
    public string ReleaseManifestDirectory { get; init; } = "/control/deploy/releases";
}

public sealed record SafeReleaseManifest(
    string ReleaseId,
    string DisplayName,
    string CommitSha,
    string ImageTag,
    string ApiImage,
    string WebImage,
    string ApiManifestDigest,
    string WebManifestDigest,
    string ApiRuntimeDigest,
    string WebRuntimeDigest,
    string CiRunUrl,
    string MaximumTestedDatabaseMigration,
    bool BlockWhenCanonicalWriterDataExists,
    DateTimeOffset VerifiedAtUtc,
    string Notes);

public sealed record RecoveryTarget(
    string ReleaseId,
    string DisplayName,
    string CommitSha,
    string ImageTag,
    string ApiImage,
    string WebImage,
    string ApiManifestDigest,
    string WebManifestDigest,
    string ApiRuntimeDigest,
    string WebRuntimeDigest,
    string CiRunUrl,
    string MaximumTestedDatabaseMigration,
    DateTimeOffset VerifiedAtUtc,
    string Notes);

public sealed record RecoveryPreflight(
    bool Compatible,
    string? LatestDatabaseMigration,
    int CanonicalWriterRecordCount,
    string? LatestBackupFile,
    IReadOnlyCollection<string> Blockers,
    IReadOnlyCollection<string> Checks);

public enum RecoveryOperationState
{
    Pending,
    BackingUp,
    Switching,
    Succeeded,
    Failed
}

public sealed record RecoveryOperation(
    Guid Id,
    RecoveryOperationState State,
    string TargetReleaseId,
    string TargetImageTag,
    string RequestedBy,
    string Reason,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? BackupFile,
    string? Message);

public sealed record RecoveryAgentStatus(
    bool AgentHealthy,
    bool ExecutionEnabled,
    RecoveryTarget? Target,
    RecoveryPreflight Preflight,
    RecoveryOperation? LastOperation);

public sealed record StartRecoveryRequest(
    string ReleaseId,
    string RequestedBy,
    string Reason);
