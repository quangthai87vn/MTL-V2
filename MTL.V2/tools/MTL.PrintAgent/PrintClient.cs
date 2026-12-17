using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace MTL.PrintAgent;

internal record Line(string Text, string Style, string? Amount = null);
internal record Label(string Name, string Sku, string Price);
internal record Document(string Reference, Line[] Lines, Label[] Labels, int Copies = 1, System.Text.Json.JsonElement? SaleA4 = null);
internal record Work(Guid Id, string Kind, string Printer, Document Document, byte[]? PdfA4 = null, byte[][]? BillPng = null);

internal static class PrintClient
{
    internal static async Task Run(Func<string> readKey, Func<string[]> printers, Action<Work> print,
        Action<string> status, CancellationToken stopping, HttpMessageHandler? handler = null, bool acceptsPdfA4 = false, Func<int>? billPngHeight = null)
    {
        using var http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 12 * 1024 * 1024 };
        const string endpoint = "https://admin.mtl.vn/api/print/poll";
        string[] queues = [];
        var refresh = DateTime.MinValue;
        string? lastKey = null;
        var report = DateTime.MinValue;
        Guid? done = null;
        string? error = null;
        // Finish a claimed job and its acknowledgement before stopping. Never replay it on a lost acknowledgement.
        while (!stopping.IsCancellationRequested || done.HasValue)
        {
            try
            {
                var token = readKey();
                if (lastKey != token)
                {
                    lastKey = token;
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                    report = DateTime.MinValue;
                }
                if (refresh < DateTime.UtcNow)
                {
                    queues = printers();
                    refresh = DateTime.UtcNow.AddMinutes(1);
                }
                using var response = await http.PostAsJsonAsync(endpoint, new { machine = Environment.MachineName, printers = queues, done, error, acceptsPdfA4, billPngHeight = billPngHeight?.Invoke() ?? 0 });
                response.EnsureSuccessStatusCode();
                if (done.HasValue)
                {
                    done = null;
                    error = null;
                    continue;
                }
                if (DateTime.UtcNow >= report)
                {
                    status($"Đã kết nối · {queues.Length} máy in");
                    report = DateTime.UtcNow.AddMinutes(1);
                }
                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    await Task.Delay(3000, stopping);
                    continue;
                }
                var job = await response.Content.ReadFromJsonAsync<Work>() ?? throw new InvalidDataException();
                done = job.Id;
                try { print(job); }
                catch (Exception e)
                {
                    error = e is InvalidDataException ? e.Message : "Lỗi driver Windows (" + e.GetType().Name + "). Kiểm tra hàng đợi trước khi in lại.";
                    status(error);
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                status("Đang kết nối lại · " + (e is HttpRequestException h ? h.StatusCode?.ToString() ?? "Mạng" : e.GetType().Name));
                report = DateTime.MinValue;
                if (stopping.IsCancellationRequested) return;
                await Task.Delay(5000, stopping);
            }
        }
    }
}
