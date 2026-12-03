using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MTL.FinancialRehearsal;
using Npgsql;

var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    var arguments = ParseArguments(args);
    var manifestPath = Path.GetFullPath(Required(arguments, "manifest"));
    var reportPath = Path.GetFullPath(Required(arguments, "report"));
    var apply = arguments.ContainsKey("apply");
    var target = arguments.TryGetValue("target", out var targetValue) &&
        string.Equals(targetValue, "production", StringComparison.OrdinalIgnoreCase)
            ? FinancialBackfillTarget.Production
            : FinancialBackfillTarget.IsolatedCopy;
    var connectionVariable = target == FinancialBackfillTarget.Production
        ? "MTL_FINANCIAL_CONNECTION_STRING"
        : "MTL_REHEARSAL_CONNECTION_STRING";
    var connectionString = Environment.GetEnvironmentVariable(connectionVariable) ??
        (target == FinancialBackfillTarget.Production
            ? BuildProductionConnectionString()
            : throw new ArgumentException($"Thiếu biến {connectionVariable}."));

    var jsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };
    var manifest = JsonSerializer.Deserialize<FinancialRehearsalManifest>(
        await File.ReadAllTextAsync(manifestPath, cancellation.Token),
        jsonOptions) ?? throw new InvalidDataException("Manifest rehearsal không hợp lệ.");
    if (arguments.TryGetValue("as-of-utc", out var asOfValue) && !string.IsNullOrWhiteSpace(asOfValue))
    {
        manifest = manifest with
        {
            AsOfUtc = DateTimeOffset.Parse(
                asOfValue,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind)
        };
    }

    var expectedDatabase = target == FinancialBackfillTarget.Production
        ? Required(arguments, "expected-database")
        : null;
    var confirmed = target == FinancialBackfillTarget.Production
        ? arguments.ContainsKey("confirm-production-read") &&
            (!apply || arguments.ContainsKey("confirm-production-backfill"))
        : arguments.ContainsKey("confirm-isolated-copy");
    if (target == FinancialBackfillTarget.Production &&
        !string.Equals(
            Required(arguments, "production-approval-reference"),
            manifest.ReconciliationApprovalReference,
            StringComparison.Ordinal))
    {
        throw new InvalidOperationException(
            "Production approval reference không khớp manifest.");
    }

    var runner = new FinancialRehearsalRunner(connectionString, manifest, target, expectedDatabase);
    arguments.TryGetValue("approval-fingerprint", out var approvedFingerprint);
    var report = await runner.RunAsync(
        apply,
        confirmed,
        cancellation.Token,
        approvedFingerprint,
        arguments.ContainsKey("confirm-legacy-writer"));

    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    await File.WriteAllTextAsync(
        reportPath,
        JsonSerializer.Serialize(report, jsonOptions),
        cancellation.Token);

    Console.WriteLine(apply
        ? target == FinancialBackfillTarget.Production
            ? "Backfill production đã áp dụng trong transaction Serializable."
            : "Backfill rehearsal đã áp dụng trên bản sao cô lập."
        : "Dry-run backfill hoàn tất; chưa ghi dữ liệu.");
    Console.WriteLine($"Source fingerprint: {report.SourceFingerprint}");
    Console.WriteLine($"Verified: {report.PlanSummary.VerifiedCount:N0} / {report.PlanSummary.VerifiedAmount:N0} đ");
    Console.WriteLine($"Scheduled: {report.PlanSummary.ScheduledCount:N0} / {report.PlanSummary.ScheduledAmount:N0} đ");
    Console.WriteLine($"Excluded: {report.PlanSummary.ExcludedCount:N0} / {report.PlanSummary.ExcludedAmount:N0} đ");
    Console.WriteLine($"NeedsReview: {report.PlanSummary.NeedsReviewCount:N0}; Invalid: {report.PlanSummary.InvalidCount:N0}");
    Console.WriteLine($"Stale P03 detected: {report.StaleP03RecordsDetected:N0}");
    Console.WriteLine($"Retired P03 graph: payments={report.PaymentsRetired:N0}; allocations={report.AllocationsRetired:N0}; ledger={report.LedgerEntriesRetired:N0}; schedules={report.SchedulesRetired:N0}; decisions={report.DecisionsRetired:N0}");
    Console.WriteLine($"Blockers: {report.PlanBlockers.Count:N0}");
    Console.WriteLine($"Reconciliation ready: {report.Reconciliation?.IsCutoverReady.ToString() ?? "not generated"}");
    Console.WriteLine($"Báo cáo: {reportPath}");
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Đã hủy financial rehearsal.");
    Environment.ExitCode = 2;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Financial rehearsal thất bại: {exception.Message}");
    Environment.ExitCode = 1;
}

static Dictionary<string, string?> ParseArguments(string[] args)
{
    var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    for (var index = 0; index < args.Length; index++)
    {
        var token = args[index];
        if (!token.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Tham số không hợp lệ: {token}");
        }

        var key = token[2..];
        if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            result[key] = args[++index];
        }
        else
        {
            result[key] = null;
        }
    }

    return result;
}

static string Required(IReadOnlyDictionary<string, string?> arguments, string name) =>
    arguments.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new ArgumentException($"Thiếu --{name}.");

static string BuildProductionConnectionString()
{
    var builder = new NpgsqlConnectionStringBuilder
    {
        Host = RequiredEnvironment("PGHOST"),
        Port = int.Parse(RequiredEnvironment("PGPORT"), CultureInfo.InvariantCulture),
        Database = RequiredEnvironment("PGDATABASE"),
        Username = RequiredEnvironment("PGUSER"),
        Password = RequiredEnvironment("PGPASSWORD"),
        Timeout = 15,
        CommandTimeout = 300
    };
    return builder.ConnectionString;
}

static string RequiredEnvironment(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new ArgumentException($"Thiếu biến {name}.");
