using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Printing;
using MTL.Domain.Identity;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController, Route("api/print"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PrintController(IConfiguration config, IDataProtectionProvider protection, ICurrentUser user, AppDbContext db) : ControllerBase
{
    private readonly PrintSpool spool = new(config, protection);
    private Guid Company => user.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => user.UserId ?? throw new UnauthorizedAccessException();
    private bool Can(string permission) => User.HasClaim("permission", permission);
    private bool CanPrintTradeIn => Can(Permissions.TradeInsRead) && Can(Permissions.TradeInsManage);
    private bool Allowed(string kind, PrintState state) => Can(kind == "label" ? Permissions.ProductsRead : Permissions.SalesRead)
        && ((kind != "label" && state.Routes.AllowReaders) || Can(kind == "label" ? Permissions.ProductsManage : Permissions.SalesManage) || Can(Permissions.SettingsManage));

    [Authorize, HttpGet("status")]
    public IActionResult Status() => spool.Use(Company, (s, now) => Ok(new {
        online = s.Online(now), invoice = Allowed("a4", s), label = Allowed("label", s), tradeIn = CanPrintTradeIn,
        a4 = s.Printers.Contains(s.Routes.A4), bill = s.Printers.Contains(s.Routes.Bill),
        barcode = s.Printers.Contains(s.Routes.Label)
    }));

    [Authorize(Policy = Permissions.SettingsManage), HttpGet("settings")]
    public IActionResult Settings() => spool.Use(Company, (s, now) => Ok(new {
        online = s.Online(now), s.Seen, s.Machine, s.Printers, s.Routes,
        history = s.Jobs.Take(40).Select(j => j.Summary()).ToArray()
    }));

    [Authorize(Policy = Permissions.SettingsManage), HttpGet("installer")]
    public IActionResult Installer()
    {
        const string fileName = "MTL-Print-Agent-Service-win-x64.zip";
        var path = Path.Combine(AppContext.BaseDirectory, "downloads", fileName);
        if (!System.IO.File.Exists(path))
            return NotFound(new { message = "Chưa có bộ cài MTL Print Agent trên máy chủ." });
        return PhysicalFile(path, "application/zip", fileName, enableRangeProcessing: true);
    }

    [Authorize(Policy = Permissions.SettingsManage), HttpPost("pair")]
    public IActionResult Pair()
    {
        var token = Company.ToString("N") + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return spool.Use(Company, (_, _) => Ok(new { token }), newKey: token);
    }

    [Authorize(Policy = Permissions.SettingsManage), HttpPut("settings")]
    public IActionResult Save(PrintRoutes routes) => spool.Use<IActionResult>(Company, (s, now) => {
        if (!s.Online(now) || new[] { routes.A4, routes.Bill, routes.Label }.Any(p => p != "" && !s.Printers.Contains(p)))
            return BadRequest(new { message = "Chỉ chọn máy in mà Agent vừa báo có trên Windows." });
        s.Routes = routes;
        return NoContent();
    });

    public sealed record Order(Guid Id, string Kind, Guid? InvoiceId, Guid[]? Products, int Copies = 1, bool Test = false, Guid? TradeInId = null, string? PreviewKey = null);

    // Existing 50 x 30 mm agents accept at most 12 Code 128-B characters.
    private IQueryable<SalesInvoice> InvoiceMatches(string code)
    {
        var invoices = db.SalesInvoices.AsNoTracking().Where(x => x.CompanyId == Company);
        if (code.Length != 12 || !code.StartsWith("R:", StringComparison.Ordinal) || !code.Skip(2).All(char.IsAsciiHexDigit))
            return invoices.Where(x => x.Number == code);
        var suffix = code[2..].ToLowerInvariant();
        return invoices.Where(x => x.Number == code ||
            (x.Type == SalesInvoiceType.Repair && x.Id.ToString().EndsWith(suffix)));
    }

    [Authorize, HttpGet("lookup")]
    public async Task<IActionResult> Lookup([FromQuery] string code, CancellationToken ct)
    {
        if (!Can(Permissions.SalesRead) && !Can(Permissions.ProductsRead)) return Forbid();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 128 || code.Any(char.IsControl)) return BadRequest();
        Guid[] matches = Can(Permissions.SalesRead)
            ? await InvoiceMatches(code).Select(x => x.Id).Take(2).ToArrayAsync(ct) : [];
        var product = Can(Permissions.ProductsRead) &&
            await db.Products.AsNoTracking().AnyAsync(x => x.CompanyId == Company && x.Sku == code, ct);
        return Ok(new { invoiceId = matches.Length == 1 ? (Guid?)matches[0] : null, ambiguous = matches.Length > 1, product });
    }

    [Authorize, HttpPost("preview")]
    public Task<IActionResult> Preview(Order input, CancellationToken ct) => Prepare(input, true, ct);

    [Authorize, HttpPost("jobs")]
    public Task<IActionResult> Submit(Order input, CancellationToken ct) => Prepare(input, false, ct);

    // Same tenant checks and projection on both requests. A preview never creates a job.
    private async Task<IActionResult> Prepare(Order input, bool preview, CancellationToken ct)
    {
        if (input.Kind is not ("a4" or "bill" or "label") || input.Id == Guid.Empty) return BadRequest();
        if (input.TradeInId.HasValue && (input.TradeInId == Guid.Empty || input.Test || input.Kind == "label" ||
            input.InvoiceId.HasValue || input.Products != null || input.Copies != 1)) return BadRequest();
        var repairLabel = input.Kind == "label" && input.InvoiceId.HasValue;
        if (repairLabel && (input.Test || input.Products != null || input.Copies is < 1 or > 100)) return BadRequest();
        bool Authorized(PrintState state) => input.Test ? Can(Permissions.SettingsManage)
            : input.TradeInId.HasValue ? CanPrintTradeIn : Allowed(repairLabel ? "a4" : input.Kind, state);
        if (!spool.Use(Company, (s, _) => Authorized(s))) return Forbid();
        PrintDocument document;
        if (input.Test)
        {
            document = new("TEST", [new("MTL TECHNOLOGY", "title"), new("IN THỬ · " + input.Kind.ToUpperInvariant(), "bold"),
                new("Kiểm tra tiếng Việt • 123.456 đ")], [new("MTL • In thử", "MTL-123", "123.456 đ")]);
            if (input.Kind == "bill")
            {
                var company = await db.Companies.Where(c => c.Id == Company).Select(c => new { c.Name, c.LogoDataUrl }).SingleAsync(ct);
                document = document with { Lines = [new(company.Name, "title"), new("IN THỬ BILL 80 MM", "title"),
                    new("TEST"), new("Kiểm tra tiếng Việt", "bold", "123.456 đ")],
                    Bill = new(SalePrintModel.Logo(company.LogoDataUrl, true), 1, 4, 4, false) };
            }
        }
        else if (input.TradeInId is Guid tradeInId)
        {
            // Project only printable fields. Identity scans, identifiers and private notes stay out of the spool.
            var receipt = await db.TradeInReceipts.AsNoTracking()
                .Where(x => x.Id == tradeInId && x.CompanyId == Company && x.Customer.CompanyId == Company)
                .Select(x => new {
                    x.Number, x.ReceivedAtUtc, x.Status, FullName = x.SellerName ?? x.Customer.FullName, x.TotalAmount,
                    Lines = x.Lines.OrderBy(l => l.CreatedAtUtc).ThenBy(l => l.Id)
                        .Select(l => new PrintForms.TradeInLine(l.ProductName, l.Quantity, l.UnitName, l.UnitPrice, l.LineTotal)).ToList()
                }).SingleOrDefaultAsync(ct);
            if (receipt == null) return NotFound();
            var shop = await db.Companies.Where(c => c.Id == Company).Select(c => new { c.Name, c.LogoDataUrl }).SingleAsync(ct);
            document = PrintForms.TradeIn(shop.Name, receipt.Number, receipt.ReceivedAtUtc, receipt.Status,
                receipt.FullName, receipt.Lines, receipt.TotalAmount);
            if (input.Kind == "bill")
                document = document with { Bill = new(SalePrintModel.Logo(shop.LogoDataUrl, true), 1, 6, 6 + receipt.Lines.Count * 2, false, true) };
        }
        else if (repairLabel)
        {
            var repair = await db.SalesInvoices.AsNoTracking()
                .Where(x => x.CompanyId == Company && x.Id == input.InvoiceId && x.Type == SalesInvoiceType.Repair)
                .Select(x => new { x.Id, x.Number, x.CustomerName, x.CustomerPhone }).SingleOrDefaultAsync(ct);
            if (repair == null) return NotFound();
            var code = PrintForms.RepairCode(repair.Id);
            if (await InvoiceMatches(code).AnyAsync(x => x.Id != repair.Id, ct))
                return Conflict(new { message = "Mã tem trùng phiếu khác. Vui lòng tra cứu bằng số phiếu." });
            document = PrintForms.RepairLabel(repair.Id, repair.Number, repair.CustomerName, repair.CustomerPhone, input.Copies);
        }
        else if (input.Kind == "label")
        {
            if (input.Products is not { Length: > 0 and <= 100 } ids || input.Copies is < 1 or > 100 || ids.Length * input.Copies > 100)
                return BadRequest(new { message = "Chọn từ 1 đến 100 tem cho mỗi lần in." });
            var products = await db.Products.AsNoTracking().Where(x => x.CompanyId == Company && ids.Contains(x.Id))
                .Select(x => new { x.Id, x.Name, x.Sku, x.SalePrice }).ToDictionaryAsync(x => x.Id, ct);
            if (products.Count != ids.Length) return NotFound();
            if (products.Values.Any(x => string.IsNullOrWhiteSpace(x.Sku) || x.Sku.Length > 12 || x.Sku.Any(c => c < ' ' || c > '~')))
                return BadRequest(new { message = "Tem 50 × 30 mm cần SKU từ 1 đến 12 ký tự ASCII để quét rõ." });
            var labels = ids.Select(id => products[id]).Select(x => new PrintLabel(x.Name, x.Sku,
                x.SalePrice > 0 ? PrintForms.Money(x.SalePrice) : "Liên hệ")).ToArray();
            document = new($"{labels.Length * input.Copies} tem · {labels[0].Sku}", [], labels, input.Copies);
        }
        else
        {
            if (input.InvoiceId is not Guid id) return BadRequest();
            var invoice = await InvoiceForPrint(id, ct);
            if (invoice == null) return NotFound();
            document = PrintForms.Invoice(invoice, input.Kind);
        }
        try
        {
            // Render outside the spool lock. Recheck the negotiated format before committing a job.
            int height = input.Kind == "bill" ? spool.Use(Company, (s, _) => s.BillHeight) : 0;
            var fitted = document.FitLogo();
            byte[][]? pages = null;
            if (fitted.Bill is { } bill)
            {
                fitted = fitted with { Bill = height == 0 ? null : bill with { PageHeight = height } };
                if (preview && height > 0) pages = BillRenderer.Render(fitted);
            }
            return spool.Use<IActionResult>(Company, (s, now) => {
                if (!Authorized(s)) return Forbid();
                if (input.Kind == "bill" && height != s.BillHeight)
                    throw new PrintConflict("Khổ giấy hoặc trạm in thay đổi. Hãy mở lại bản xem trước.");
                var printer = s.Routes.For(input.Kind);
                var key = Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    new { Company, Actor, input.Id, input.Kind, input.InvoiceId, input.TradeInId,
                        input.Products, input.Copies, input.Test, printer, fitted, billVersion = height > 0 ? BillRenderer.Version : 0 })));
                if (preview)
                {
                    s.CheckDestination(input.Kind, now);
                    return Ok(new { previewKey = key, printer, document = fitted, billPng = pages });
                }
                // Older clients do not send the key. Updated UIs always send the preview's key.
                if (input.PreviewKey != null && !string.Equals(key, input.PreviewKey, StringComparison.Ordinal))
                    return Conflict(new { message = "Phiếu hoặc máy in đã thay đổi. Đóng và mở lại bản xem trước để kiểm tra." });
                return Ok(s.Queue(input.Id, Actor, User.Identity?.Name ?? user.Email ?? Actor.ToString(), input.Kind, fitted, now).Summary());
            });
        }
        catch (PrintConflict e) { return Conflict(new { message = e.Message }); }
        catch (InvalidDataException e) { return UnprocessableEntity(new { message = e.Message }); }
    }

    [Authorize(Policy = Permissions.SalesRead), HttpGet("sales/{id:guid}/bill")]
    public async Task<IActionResult> BrowserBill(Guid id, CancellationToken ct)
    {
        var invoice = await InvoiceForPrint(id, ct);
        if (invoice == null) return NotFound();
        var doc = PrintForms.Invoice(invoice, "bill");
        var height = spool.Use(Company, (s, _) => s.BillHeight);
        var layout = doc.Bill! with { PageHeight = height > 0 ? height : BillRenderer.DefaultHeight };
        try
        {
            return Ok(new { doc.Reference, doc.Lines, billPng = BillRenderer.Render(doc with { Bill = layout }) });
        }
        catch (InvalidDataException e) { return UnprocessableEntity(new { message = e.Message }); }
    }

    [Authorize, HttpGet("jobs/{id:guid}")]
    public IActionResult Job(Guid id) => spool.Use<IActionResult>(Company, (s, _) =>
        s.Jobs.Find(j => j.Id == id && (j.Actor == Actor || Can(Permissions.SettingsManage))) is { } job
            ? Ok(job.Summary()) : NotFound());

    private async Task<SalesInvoiceDetails?> InvoiceForPrint(Guid id, CancellationToken ct)
    {
        var sales = ActivatorUtilities.CreateInstance<SalesController>(HttpContext.RequestServices);
        sales.ControllerContext = ControllerContext;
        var result = await sales.GetById(id, ct);
        return (result.Result as OkObjectResult)?.Value as SalesInvoiceDetails;
    }

    [Authorize(Policy = Permissions.SalesRead), HttpGet("sales/{id:guid}/a4.pdf")]
    public async Task<IActionResult> SalePdf(Guid id, CancellationToken ct)
    {
        var invoice = await InvoiceForPrint(id, ct);
        if (invoice == null || (invoice.Type != SalesInvoiceType.Sale && !PrintForms.IsHandover(invoice))) return NotFound();
        try
        {
            var snapshot = PrintForms.Invoice(invoice, "a4").FitLogo();
            using var renderer = new SaleRenderer(snapshot.SaleA4!);
            return File(renderer.Pdf(), "application/pdf");
        }
        catch (InvalidDataException e) { return UnprocessableEntity(new { message = e.Message }); }
    }

    public sealed record Poll(string Machine, string[] Printers, Guid? Done = null, string? Error = null,
        bool AcceptsPdfA4 = false, int BillPngHeight = 0);
    // No cookie authorization on this endpoint. A dedicated random device token is required.
    [HttpPost("poll"), AllowAnonymous, IgnoreAntiforgeryToken, RequestSizeLimit(16384)]
    public IActionResult PollAgent(Poll request)
    {
        var header = Request.Headers.Authorization.ToString();
        if (header.Length != 104 || !header.StartsWith("Bearer ", StringComparison.Ordinal) ||
            !Guid.TryParseExact(header.AsSpan(7, 32), "N", out var company) || header[39] != '.') return Unauthorized();
        if (request.Machine.Length is 0 or > 80 || request.Printers.Length > 50 ||
            request.Printers.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 200)) return BadRequest();
        try
        {
            var work = spool.Use<PrintWork?>(company, (s, now) => {
                if (!s.Seen.HasValue || now - s.Seen >= TimeSpan.FromSeconds(8)) s.Seen = now;
                s.Machine = request.Machine;
                s.BillHeight = request.BillPngHeight is >= BillRenderer.MinHeight and <= BillRenderer.MaxHeight ? request.BillPngHeight : 0;
                s.Printers = request.Printers.Distinct().ToArray();
                if (request.Done is Guid id)
                {
                    var job = s.Jobs.Find(j => j.Id == id);
                    if (job?.Status is "claimed" or "unknown")
                        job.Finish(request.Error == null ? "spooled" : "failed", request.Error?[..Math.Min(200, request.Error.Length)]);
                    return null;
                }
                return s.Claim(now);
            }, agent: header[7..]);
            if (work == null) return NoContent();
            try { return Ok(work.ForDevice(request.AcceptsPdfA4, request.BillPngHeight)); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                var message = e is InvalidDataException ? e.Message : "Máy chủ không tạo được bản in.";
                HttpContext.RequestServices.GetRequiredService<ILogger<PrintController>>()
                    .LogError("Print job {JobId} failed during rendering ({ErrorType})", work.Id, e.GetType().Name);
                return spool.Use<IActionResult>(company, (s, _) => {
                    s.Jobs.Find(j => j.Id == work.Id && j.Status == "claimed")?.Finish("failed", message);
                    return NoContent();
                }, agent: header[7..]);
            }
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
    }
}
