using System.ComponentModel;
using System.Runtime.InteropServices;
using MTL.PrintAgent;

namespace MTL.PrintService;

// Use the local spooler, global driver defaults and a non-interactive GDI device context.
// Do not use WinForms PrintDocument or a user's default printer in session 0.
internal sealed class Printer : IDisposable
{
    private readonly nint dc;
    private readonly int width, height, outputWidth, outputHeight;
    private readonly int offsetX, offsetY;
    internal string Info { get; }
    // Report the usable page height in server pixels, preserving the aspect ratio.
    internal int BillHeight => Math.Min(2350, height * BillPages.Width / width);

    internal Printer(string name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Length > 200)
            throw new InvalidDataException("Cần hàng đợi cục bộ.");
        dc = OpenDevice(name, kind);
        try
        {
            int dx = GetDeviceCaps(dc, 88), dy = GetDeviceCaps(dc, 90); // LOGPIXELS
            if (dx <= 0 || dy <= 0) throw new InvalidDataException("Thiếu độ phân giải.");
            double w = GetDeviceCaps(dc, 110) * 25.4 / dx, h = GetDeviceCaps(dc, 111) * 25.4 / dy;
            var size = $"{w:0.#} × {h:0.#} mm";
            bool valid = kind switch {
                "a4" => Math.Abs(w - 210) < 2 && Math.Abs(h - 297) < 2,
                "bill" => w is >= 70 and <= 81 && h >= 50,
                "label" => Math.Abs(w - 50) < 1 && Math.Abs(h - 30) < 1,
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Sai khổ giấy {size}. Chỉnh Printing Defaults cho {kind}.");
            var dpi = kind == "a4" ? 300 : 203;
            int availableX = GetDeviceCaps(dc, 8), availableY = GetDeviceCaps(dc, 10);
            width = Math.Min(availableX * dpi / dx, kind == "bill" ? 575 : 2480);
            height = Math.Min(availableY * dpi / dy, kind == "bill" ? 2350 : 3507);
            if (width < 330 || height < 180) throw new InvalidDataException("Vùng in quá nhỏ.");
            offsetX = GetDeviceCaps(dc, 112) * dpi / dx; // PHYSICALOFFSETX/Y
            offsetY = GetDeviceCaps(dc, 113) * dpi / dy;
            outputWidth = width * dx / dpi;
            outputHeight = height * dy / dpi;
            Info = $"{name} · {size} · {dx} dpi";
        }
        catch { Dispose(); throw; }
    }

    private static nint OpenDevice(string name, string kind)
    {
        if (!OpenPrinter(name, out var printer, 0)) throw new Win32Exception();
        nint buffer = 0, mode = 0;
        try
        {
            // PRINTER_INFO_2: port, attributes and machine-wide DEVMODE.
            GetPrinter(printer, 2, 0, 0, out uint bytes);
            if (bytes == 0) throw new Win32Exception();
            buffer = Marshal.AllocHGlobal(checked((int)bytes));
            if (!GetPrinter(printer, 2, buffer, bytes, out _)) throw new Win32Exception();
            var port = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 3 * IntPtr.Size));
            var attributes = Marshal.ReadInt32(buffer, 13 * IntPtr.Size);
            if ((attributes & 0x40) == 0 || port is null || port.Contains('\\') ||
                port.Contains(',') || port.Contains(':') || port.Equals("PORTPROMPT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Cần máy in cục bộ qua USB hoặc TCP/IP.");
            if (!GetPrinter(printer, 8, buffer, bytes, out _)) throw new Win32Exception();
            var defaults = Marshal.ReadIntPtr(buffer);
            if (defaults == 0) throw new InvalidDataException("Thiếu Printing Defaults.");
            // Only edit this job's DEVMODEW. Ask the driver to merge public fields into its private data.
            var size = DocumentProperties(0, printer, name, 0, 0, 0);
            if (size < 88 || Marshal.ReadInt16(defaults, 68) < 88) throw new InvalidDataException("DEVMODE không hợp lệ.");
            mode = Marshal.AllocHGlobal(size);
            var fields = Marshal.ReadInt32(defaults, 72) | 0x101; // DM_ORIENTATION | DM_COPIES
            Marshal.WriteInt16(defaults, 76, 1); // portrait
            Marshal.WriteInt16(defaults, 86, 1); // one copy
            if (kind == "a4")
            {
                fields = (fields & ~0x1000c) | 2; // clear form name and custom dimensions
                Marshal.WriteInt16(defaults, 78, 9); // DMPAPER_A4
            }
            Marshal.WriteInt32(defaults, 72, fields);
            if (DocumentProperties(0, printer, name, mode, defaults, 10) != 1)
                throw new InvalidDataException("Driver từ chối cấu hình khổ giấy.");
            var context = CreateDC("WINSPOOL", name, null, mode);
            return context != 0 ? context : throw new Win32Exception();
        }
        finally
        {
            Marshal.FreeHGlobal(mode);
            Marshal.FreeHGlobal(buffer);
            ClosePrinter(printer);
        }
    }

    internal void Send(Work job)
    {
        var doc = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Name = $"MTL {job.Id:N}" };
        if (job.BillPng != null && job.PdfA4 != null) throw new InvalidDataException("Nhiều định dạng in.");
        using var pages = (job.BillPng is { } bill
            ? BillPages.Read(bill, job.Kind, width, height)
            : job.PdfA4 is { } pdf
            ? PdfPages.Read(pdf, job.Kind, width, height, offsetX, offsetY)
            : Raster.Pages(job.Document, job.Kind, width, height, offsetX, offsetY)).GetEnumerator();
        if (!pages.MoveNext()) throw new InvalidDataException("Phiếu trống.");
        if (StartDoc(dc, ref doc) <= 0) throw new Win32Exception();
        try
        {
            var info = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            do
            {
                if (StartPage(dc) <= 0) throw new Win32Exception();
                if (StretchDIBits(dc, 0, 0, outputWidth, outputHeight, 0, 0, width, height,
                    pages.Current.GetPixels(), ref info, 0, 0x00CC0020) <= 0) throw new Win32Exception();
                if (EndPage(dc) <= 0) throw new Win32Exception();
            } while (pages.MoveNext());
            if (EndDoc(dc) <= 0) throw new Win32Exception();
        }
        catch { AbortDoc(dc); throw; }
    }

    public void Dispose() => DeleteDC(dc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo { public int Size; public string Name; public nint Output, DataType; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; }
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out nint printer, nint defaults);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetPrinter(nint printer, uint level, nint buffer, uint size, out uint needed);
    [DllImport("winspool.drv")] private static extern bool ClosePrinter(nint printer);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode)]
    private static extern int DocumentProperties(nint window, nint printer, string name, nint output, nint input, int flags);
    [DllImport("gdi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDC(string driver, string name, string? port, nint mode);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDoc(nint dc, ref DocInfo doc);
    [DllImport("gdi32", SetLastError = true)] private static extern int StartPage(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern int EndPage(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern int EndDoc(nint dc);
    [DllImport("gdi32")] private static extern int AbortDoc(nint dc);
    [DllImport("gdi32", SetLastError = true)]
    private static extern int StretchDIBits(nint dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh,
        nint pixels, ref BitmapHeader header, uint usage, uint op);
}
