using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MTL.PrintAgent;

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
        try { PrintClient.Run(ReadKey, Renderer.Printers, Renderer.Print, Status, CancellationToken.None).GetAwaiter().GetResult(); return 0; }
        catch (Exception e) { Status("Dừng · " + e.GetType().Name); return 1; }
    }
    private static void Status(string state) => File.WriteAllText(Log, DateTimeOffset.Now.ToString("O") + " " + state);
    private static DateTime stamp;
    private static string token = "";
    private static string ReadKey()
    {
        var next = File.GetLastWriteTimeUtc(Key);
        if (token == "" || stamp != next)
        {
            token = Encoding.ASCII.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Key), null, DataProtectionScope.CurrentUser));
            stamp = next;
        }
        return token;
    }
}
