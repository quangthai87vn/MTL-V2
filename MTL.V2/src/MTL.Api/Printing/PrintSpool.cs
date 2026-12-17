using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace MTL.Api.Printing;

public sealed record PrintRoutes(string A4 = "", string Bill = "", string Label = "", bool AllowReaders = false)
{
    public string For(string kind) => kind switch { "a4" => A4, "bill" => Bill, "label" => Label, _ => "" };
}
public sealed record PrintLine(string Text, string Style = "body", string? Amount = null);
public sealed record PrintLabel(string Name, string Sku, string Price);
public sealed record PrintDocument(string Reference, PrintLine[] Lines, PrintLabel[] Labels, int Copies = 1,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    MTL.Printing.SaleA4? SaleA4 = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BillLayout? Bill = null)
{
    public PrintDocument FitLogo() =>
        SaleA4 is { LogoPng: not null } sale && JsonSerializer.SerializeToUtf8Bytes(this).Length > 128_000
            ? this with { SaleA4 = sale with { LogoPng = null } } : this;
}
public sealed record PrintWork(Guid Id, string Kind, string Printer, PrintDocument Document,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    byte[]? PdfA4 = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    byte[][]? BillPng = null)
{
    // Render the immutable queued snapshot after the claim is durable and the spool lock released.
    // The PDF never goes into the queue, job history or a public download directory.
    public PrintWork ForDevice(bool acceptsPdf, int billHeight = 0)
    {
        if (Kind == "bill" && Document.Bill is { PageHeight: > 0 } layout)
        {
            if (billHeight < layout.PageHeight)
                throw new InvalidDataException("Trạm in hoặc khổ bill đã thay đổi. Hãy mở lại bản xem trước.");
            return this with { Document = new(Document.Reference, [], []), BillPng = BillRenderer.Render(Document) };
        }
        if (Kind != "a4" || Document.SaleA4 is not { } sale) return this;
        // Old agents have the sale title hard-coded. Send only the handover text
        // to those agents instead of risking a document labelled as a sale.
        if (!acceptsPdf) return sale.Handover ? this with { Document = Document with { SaleA4 = null } } : this;
        if (sale.Version != (sale.Handover ? 2 : 1) || sale.Number != Document.Reference)
            throw new InvalidDataException("Dữ liệu hóa đơn A4 không khớp.");
        using var renderer = new SaleRenderer(sale);
        return this with { Document = new(Document.Reference, [], []), PdfA4 = renderer.Pdf() };
    }
}
public sealed record PrintJob(Guid Id, Guid Actor, string Operator, string Kind, string Printer,
    string Reference, string Fingerprint, DateTimeOffset Created, PrintDocument? Document)
{
    public PrintDocument? Document { get; set; } = Document;
    public string Status { get; set; } = "queued";
    public string? Error { get; set; }
    public DateTimeOffset? Claimed { get; set; }
    public void Finish(string status, string? error = null)
    {
        Status = status;
        Error = error;
        Document = null;
    }
    public object Summary() => new { Id, Operator, Kind, Printer, Reference, Created, Status, Error };
}

public sealed class PrintState
{
    public PrintRoutes Routes { get; set; } = new();
    public string[] Printers { get; set; } = [];
    public int BillHeight { get; set; }
    public string Machine { get; set; } = "";
    public DateTimeOffset? Seen { get; set; }
    public List<PrintJob> Jobs { get; set; } = [];
    public bool Online(DateTimeOffset now) => Seen.HasValue && now - Seen.Value < TimeSpan.FromSeconds(25);
    public void Expire(DateTimeOffset now)
    {
        foreach (var j in Jobs)
        {
            if (j.Status == "queued" && now - j.Created > TimeSpan.FromMinutes(2)) j.Finish("expired");
            if (j.Status == "claimed" && now - j.Claimed > TimeSpan.FromMinutes(3)) j.Finish("unknown");
        }
        Jobs.RemoveAll(j => now - j.Created > TimeSpan.FromDays(14));
    }
    internal string CheckDestination(string kind, DateTimeOffset now)
    {
        if (!Online(now)) throw new PrintConflict("Máy tính in đang ngoại tuyến. Mở MTL Print Agent hoặc dùng in trình duyệt.");
        var printer = Routes.For(kind);
        if (string.IsNullOrEmpty(printer) || !Printers.Contains(printer)) throw new PrintConflict("Chưa có máy in phù hợp. Kiểm tra Cấu hình → Máy in.");
        return printer;
    }

    public PrintJob Queue(Guid id, Guid actor, string name, string kind, PrintDocument document, DateTimeOffset now)
    {
        // Fingerprint the actual payload after fitting the optional logo, including Base64 escaping.
        document = document.FitLogo();
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, document })));
        var duplicate = Jobs.Find(j => j.Id == id);
        if (duplicate != null)
        {
            if (duplicate.Actor != actor || duplicate.Fingerprint != key) throw new PrintConflict("Mã yêu cầu in đã được sử dụng.");
            return duplicate;
        }
        var recent = Jobs.Find(j => j.Fingerprint == key && (j.Status is "queued" or "claimed" ||
            j.Status == "spooled" && now - j.Created < TimeSpan.FromSeconds(12)));
        if (recent != null) throw new PrintConflict("Phiếu vừa được gửi in. Kiểm tra máy in trước khi in lại.");
        var printer = CheckDestination(kind, now);
        if (Jobs.Count(j => j.Status == "queued") >= 20 || Jobs.Count(j => j.Actor == actor && now - j.Created < TimeSpan.FromMinutes(1)) >= 15)
            throw new PrintConflict("Có nhiều lệnh in. Vui lòng chờ một phút.");
        if (JsonSerializer.SerializeToUtf8Bytes(document).Length > 128_000) throw new PrintConflict("Phiếu quá dài. Hãy dùng in trình duyệt.");
        var job = new PrintJob(id, actor, name, kind, printer, document.Reference, key, now, document);
        Jobs.Insert(0, job);
        if (Jobs.Count > 500) Jobs.RemoveAt(Jobs.FindLastIndex(j => j.Status is not ("queued" or "claimed")));
        return job;
    }
    // Persist the claim before returning the only copy. A missing acknowledgement
    // must never trigger a second physical print after a network interruption.
    public PrintWork? Claim(DateTimeOffset now)
    {
        var j = Jobs.FindLast(x => x.Status == "queued");
        if (j?.Document is not { } document) return null;
        j.Claimed = now;
        j.Finish("claimed");
        return new(j.Id, j.Kind, j.Printer, document);
    }
}

public sealed class PrintConflict(string message) : Exception(message);

// A single API host shares one durable volume. The exclusive per-company lock
// also covers overlapping processes during a rolling restart.
public sealed class PrintSpool(IConfiguration configuration, IDataProtectionProvider provider)
{
    private readonly string root = Path.Combine(configuration["DataProtection:KeysPath"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MTL"), "print-v1");

    public static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public T Use<T>(Guid company, Func<PrintState, DateTimeOffset, T> run, string? agent = null, string? newKey = null)
    {
        var path = Path.Combine(root, company.ToString("N"));
        if (agent != null && !File.Exists(path + ".key")) throw new UnauthorizedAccessException();
        Directory.CreateDirectory(root);
        lock (Gate)
        {
            using var lease = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (agent != null && !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(File.ReadAllText(path + ".key").Trim()), Encoding.ASCII.GetBytes(Digest(agent))))
                throw new UnauthorizedAccessException();
            var protector = provider.CreateProtector("MTL.Print.v1", company.ToString("N"));
            var file = path + ".bin";
            var original = File.Exists(file) ? protector.Unprotect(File.ReadAllBytes(file)) : null;
            var state = original == null ? new PrintState() : JsonSerializer.Deserialize<PrintState>(original)!;
            // An administrator can pre-provision routes on the host before first start.
            if (original == null && newKey == null && File.Exists(path + ".routes"))
                state.Routes = JsonSerializer.Deserialize<PrintRoutes>(File.ReadAllBytes(path + ".routes"))!;
            var now = DateTimeOffset.UtcNow;
            state.Expire(now);
            if (newKey != null)
            {
                state.Seen = null;
                state.BillHeight = 0;
                state.Machine = "";
                state.Printers = [];
                state.Routes = new();
                foreach (var j in state.Jobs.Where(j => j.Status == "queued")) j.Finish("expired");
            }
            var result = run(state, now);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
            if (original == null || !bytes.AsSpan().SequenceEqual(original))
            {
                File.WriteAllBytes(file + ".new", protector.Protect(bytes));
                File.Move(file + ".new", file, true);
            }
            if (newKey != null)
            {
                File.WriteAllText(path + ".key.new", Digest(newKey));
                File.Move(path + ".key.new", path + ".key", true);
            }
            return result;
        }
    }
    private static readonly object Gate = new();
}
