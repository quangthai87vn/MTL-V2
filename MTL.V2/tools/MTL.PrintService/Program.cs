using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MTL.PrintAgent;

namespace MTL.PrintService;

internal sealed class Agent : ServiceBase
{
    private readonly CancellationTokenSource stopping = new();
    private Task? worker;
    private static readonly string Home = AppContext.BaseDirectory;
    private static readonly string Key = Path.Combine(Home, "device.bin");
    private static readonly string State = Path.Combine(Home, "state");
    private static readonly string[] Kinds = ["a4", "bill", "label"];

    private Agent()
    {
        ServiceName = "MTLPrintAgent";
        CanShutdown = true;
        AutoLog = false;
    }

    private static int Main(string[] args)
    {
        if (args is not ["--service"]) Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (args is ["--check", var a4, var bill, var label])
            {
                var routes = new Dictionary<string,string> { ["a4"] = a4, ["bill"] = bill, ["label"] = label };
                return Probe(routes, Console.WriteLine).Length == 3 ? 0 : 1;
            }
            if (args is ["--self-test", var folder]) { SelfTest.Run(folder); return 0; }
            if (args is ["--pair"])
            {
                var token = Console.ReadLine()?.Trim();
                if (token == null || !Regex.IsMatch(token, @"\A[0-9a-fA-F]{32}\.[0-9a-fA-F]{64}\z")) return 2;
                // Machine DPAPI is paired with an installer-enforced ACL on the program directory.
                var bytes = ProtectedData.Protect(Encoding.ASCII.GetBytes(token), null, DataProtectionScope.LocalMachine);
                var tmp = Key + ".new";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, Key, true);
                return 0;
            }
            if (args is not ["--service"]) return 2;
            using var agent = new Agent();
            Run(agent);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static void WriteState(string file, string message)
    {
        var path = Path.Combine(State, file);
        File.WriteAllText(path + ".tmp", message);
        File.Move(path + ".tmp", path, true);
    }

    private static void Status(string message)
    {
        try { WriteState("status.txt", $"{DateTimeOffset.Now:O} {message}"); }
        catch (IOException) { /* A reader may briefly hold the status file. */ }
    }

    protected override void OnStart(string[] args)
    {
        worker = Task.Run(async () =>
        {
            try { await Serve(stopping.Token); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Status("Dừng · " + ex.GetType().Name);
                Environment.Exit(1); // let SCM restart the service
            }
        });
    }

    private static string[] Probe(Dictionary<string,string> routes, Action<string> report, Action<int>? setBillHeight = null)
    {
        if (routes.Count != 3 || Kinds.Any(k => !routes.ContainsKey(k)) ||
            routes.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3) throw new InvalidDataException();
        List<string> ready = [], diagnostics = [];
        foreach (var kind in Kinds)
        {
            try
            {
                using var device = new Printer(routes[kind], kind);
                if (kind == "bill")
                {
                    // Preserve the legacy text path on unusually short paper profiles.
                    if (device.BillHeight >= 320) setBillHeight?.Invoke(device.BillHeight);
                }
                diagnostics.Add($"OK {kind} · {device.Info}");
                ready.Add(routes[kind]);
            }
            catch (Exception ex) { diagnostics.Add($"ERROR {kind} · {routes[kind]} · {ex.Message}"); }
        }
        report(string.Join(Environment.NewLine, diagnostics));
        return ready.ToArray();
    }

    private static async Task Serve(CancellationToken cancel)
    {
        var routes = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(Home, "printers.json")))!;
        int billHeight = 0;
        string[] CheckStation()
        {
            billHeight = 0;
            return Probe(routes, message => WriteState("printers.txt", message), h => billHeight = h);
        }
        void Print(Work job)
        {
            if (!routes.TryGetValue(job.Kind, out var chosen) || chosen != job.Printer)
                throw new InvalidDataException("Máy in không khớp cấu hình tại cửa hàng.");
            using var printer = new Printer(chosen, job.Kind);
            printer.Send(job);
        }

        // Verify the native renderer and fonts in the service account, before accepting any work.
        SelfTest.Render();
        // In preflight mode no production token is needed and no jobs are claimed.
        while (!File.Exists(Key))
        {
            Status("Chờ ghép nối");
            CheckStation();
            await Task.Delay(3000, cancel);
        }
        var token = Encoding.ASCII.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Key), null, DataProtectionScope.LocalMachine));
        await PrintClient.Run(() => token, CheckStation, Print, Status, cancel, acceptsPdfA4: true, billPngHeight: () => billHeight);
    }

    protected override void OnStop()
    {
        stopping.Cancel();
        if (worker is { IsCompleted: false })
        {
            RequestAdditionalTime(45000);
            worker.Wait(TimeSpan.FromSeconds(40));
        }
    }
    protected override void OnShutdown() { stopping.Cancel(); worker?.Wait(TimeSpan.FromSeconds(12)); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) stopping.Dispose();
        base.Dispose(disposing);
    }
}
