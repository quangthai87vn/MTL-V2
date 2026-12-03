using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MTL.FinancialRehearsal;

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
    var confirmIsolatedCopy = arguments.ContainsKey("confirm-isolated-copy");
    var connectionString = Environment.GetEnvironmentVariable("MTL_REHEARSAL_CONNECTION_STRING")
        ?? throw new ArgumentException("Thiếu biến MTL_REHEARSAL_CONNECTION_STRING.");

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

    var runner = new FinancialRehearsalRunner(connectionString, manifest);
    var report = await runner.RunAsync(apply, confirmIsolatedCopy, cancellation.Token);

    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    await File.WriteAllTextAsync(
        reportPath,
        JsonSerializer.Serialize(report, jsonOptions),
        cancellation.Token);

    Console.WriteLine(apply
        ? "Backfill rehearsal đã áp dụng trên bản sao cô lập."
        : "Dry-run backfill hoàn tất; chưa ghi dữ liệu.");
    Console.WriteLine($"Verified: {report.PlanSummary.VerifiedCount:N0} / {report.PlanSummary.VerifiedAmount:N0} đ");
    Console.WriteLine($"Scheduled: {report.PlanSummary.ScheduledCount:N0} / {report.PlanSummary.ScheduledAmount:N0} đ");
    Console.WriteLine($"Excluded: {report.PlanSummary.ExcludedCount:N0} / {report.PlanSummary.ExcludedAmount:N0} đ");
    Console.WriteLine($"NeedsReview: {report.PlanSummary.NeedsReviewCount:N0}; Invalid: {report.PlanSummary.InvalidCount:N0}");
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
