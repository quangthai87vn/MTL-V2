using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MTL.PrintAgent;

internal record Line(string Text, string Style, string? Amount = null);
internal record Label(string Name, string Sku, string Price);
internal record Document(string Reference, Line[] Lines, Label[] Labels, int Copies = 1);
internal record Work(Guid Id, string Kind, string Printer, Document Document);

internal static class Program
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MTL.PrintAgent");
    private static readonly string Key = Path.Combine(Root, "device.bin");
    private static readonly string Log = Path.Combine(Root, "status.txt");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--preview", var folder])
        {
            try { Renderer.Preview(folder); return 0; }
            catch (Exception e) { File.WriteAllText(Path.Combine(folder, "error.txt"), e.ToString()); return 1; }
        }
        Directory.CreateDirectory(Root);
        if (args is ["--pair"])
        {
            var token = Console.ReadLine()?.Trim();
            if (token == null || !Regex.IsMatch(token, @"\A[0-9a-fA-F]{32}\.[0-9a-fA-F]{64}\z")) return 2;
            File.WriteAllBytes(Key, ProtectedData.Protect(Encoding.ASCII.GetBytes(token), null, DataProtectionScope.CurrentUser));
            return 0;
        }
        using var single = new Mutex(true, @"Local\MTL.PrintAgent.v1", out var first);
        if (!first) return 0;
        try { Run().GetAwaiter().GetResult(); return 0; }
        catch (Exception e) { Status("Dừng · " + e.GetType().Name); return 1; }
    }
    private static void Status(string state) => File.WriteAllText(Log, DateTimeOffset.Now.ToString("O") + " " + state);
    private static async Task Run()
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15) };
        const string endpoint = "https://admin.mtl.vn/api/print/poll";
        string[] queues = [];
        var refresh = DateTime.MinValue;
        var stamp = DateTime.MinValue;
        var report = DateTime.MinValue;
        Guid? done = null;
        string? error = null;
        while (true)
        {
            try
            {
                if (stamp != File.GetLastWriteTimeUtc(Key))
                {
                    var token = Encoding.ASCII.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Key), null, DataProtectionScope.CurrentUser));
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    stamp = File.GetLastWriteTimeUtc(Key);
                    report = DateTime.MinValue;
                }
                if (refresh < DateTime.UtcNow)
                {
                    queues = Renderer.Printers();
                    refresh = DateTime.UtcNow.AddMinutes(1);
                }
                using var response = await http.PostAsJsonAsync(endpoint, new { machine = Environment.MachineName, printers = queues, done, error });
                response.EnsureSuccessStatusCode();
                if (done.HasValue)
                {
                    done = null;
                    error = null;
                    continue;
                }
                if (DateTime.UtcNow >= report)
                {
                    Status($"Đã kết nối · {queues.Length} máy in");
                    report = DateTime.UtcNow.AddMinutes(1);
                }
                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    await Task.Delay(3000);
                    continue;
                }
                var job = await response.Content.ReadFromJsonAsync<Work>() ?? throw new InvalidDataException();
                done = job.Id;
                try { Renderer.Print(job); }
                catch (Exception e)
                {
                    error = e is InvalidDataException ? e.Message : "Lỗi driver Windows (" + e.GetType().Name + "). Kiểm tra hàng đợi trước khi in lại.";
                    Status(error);
                }
            }
            catch (Exception e)
            {
                Status("Đang kết nối lại · " + (e is HttpRequestException h ? h.StatusCode?.ToString() ?? "Mạng" : e.GetType().Name));
                report = DateTime.MinValue;
                await Task.Delay(5000);
            }
        }
    }
}
