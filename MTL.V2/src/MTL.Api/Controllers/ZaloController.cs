using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Domain.Integrations;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController, Route("api/zalo"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ZaloController(AppDbContext db, ICurrentUser user, IDataProtectionProvider protection,
    IHttpClientFactory clients) : ControllerBase
{
    private Guid Company => user.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => user.UserId ?? throw new UnauthorizedAccessException();
    private IDataProtector Protector => protection.CreateProtector("MTL.ZaloOA.v1", Company.ToString("N"));

    public sealed record Parameters(string Customer, string Number, string Date, string Total, string Products = "");
    public sealed record Settings(bool Enabled, string TemplateId, Parameters Fields, string AppId, bool Automatic,
        string? Secret, string? Refresh, string? Access, bool Disconnect = false);
    private sealed record Connection(Settings Settings, DateTimeOffset? Expires, Guid Revision);

    private Connection? Decode(ZaloConnection? row)
    {
        if (row == null) return null;
        try { return JsonSerializer.Deserialize<Connection>(Protector.Unprotect(row.SettingsCiphertext)); }
        catch (CryptographicException) { return null; }
    }

    private static object PublicSettings(Connection? config) => new
    {
        enabled = config?.Settings.Enabled ?? false, templateId = config?.Settings.TemplateId ?? "",
        fields = config?.Settings.Fields ?? new Parameters("customer_name", "order_code", "order_date", "total_amount"),
        appId = config?.Settings.AppId ?? "", automatic = config?.Settings.Automatic ?? true,
        configured = config != null
    };

    // Serialize configuration edits and one-use refresh tokens, even with multiple API instances.
    private Task LockCompany(CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({Company.ToString()}, 1309))", ct);

    [HttpGet("settings"), Authorize(Policy = Permissions.SettingsManage)]
    public async Task<IActionResult> ReadSettings(CancellationToken ct)
    {
        var row = await db.ZaloConnections.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == Company, ct);
        var config = Decode(row);
        if (row != null && config == null) return Conflict(new { message = "Không giải mã được kết nối. Kiểm tra khóa ứng dụng." });
        return Ok(PublicSettings(config));
    }

    [HttpPut("settings"), Authorize(Policy = Permissions.SettingsManage)]
    public async Task<IActionResult> Save(Settings input, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockCompany(ct);
        var row = await db.ZaloConnections.SingleOrDefaultAsync(x => x.CompanyId == Company, ct);
        var existing = Decode(row);
        var old = existing?.Settings;
        if (input.Disconnect)
        {
            if (row != null) db.ZaloConnections.Remove(row);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Ok(PublicSettings(null));
        }

        var fields = input.Fields;
        var keys = new[] { fields.Customer, fields.Number, fields.Date, fields.Total, fields.Products }.Where(x => x != "").ToArray();
        if (!Regex.IsMatch(input.TemplateId, @"\A[A-Za-z0-9_-]{1,128}\z") ||
            keys.Length == 0 || keys.Any(x => !Regex.IsMatch(x, @"\A[A-Za-z0-9_]{1,64}\z")) ||
            keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            return BadRequest(new { message = "Kiểm tra mã mẫu và tên tham số. Cần ít nhất một tham số và không được trùng tên." });

        if (input.Automatic)
        {
            var sameApp = old?.Automatic == true && old.AppId == input.AppId;
            var secret = string.IsNullOrWhiteSpace(input.Secret) && sameApp ? old?.Secret : input.Secret?.Trim();
            var refresh = string.IsNullOrWhiteSpace(input.Refresh) && sameApp ? old?.Refresh : input.Refresh?.Trim();
            if (!Regex.IsMatch(input.AppId, @"\A[0-9]{1,32}\z") || !ZaloGateway.ValidToken(secret) || !ZaloGateway.ValidToken(refresh))
                return BadRequest(new { message = "Cần App ID, Secret Key và Refresh Token của cùng ứng dụng." });
            var reuse = sameApp && string.IsNullOrWhiteSpace(input.Refresh) && string.IsNullOrWhiteSpace(input.Secret);
            input = input with { Secret = secret, Refresh = refresh, Access = reuse ? old?.Access : null };
        }
        else
        {
            var token = string.IsNullOrWhiteSpace(input.Access) && old?.Automatic == false ? old.Access : input.Access?.Trim();
            if (!ZaloGateway.ValidToken(token)) return BadRequest(new { message = "Cần Access Token của Zalo OA." });
            input = input with { Access = token, Secret = null, Refresh = null, AppId = "" };
        }
        var config = new Connection(input, input.Automatic && input.Access != null ? existing?.Expires : null, Guid.NewGuid());
        if (row == null) db.ZaloConnections.Add(row = new ZaloConnection { CompanyId = Company });
        row.SettingsCiphertext = Protector.Protect(JsonSerializer.Serialize(config));
        row.UpdatedAtUtc = DateTimeOffset.UtcNow;
        row.UpdatedBy = Actor;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(PublicSettings(config));
    }

    public sealed record DocumentStatus(SalesInvoiceType Type, InvoiceStatus Status,
        SalesOrderStatus? SalesOrderStatus, RepairStatus? RepairStatus, bool Archived);
    public sealed record Preview(string Phone, string Customer, string Number, string TemplateId,
        Dictionary<string, string> Parameters, string Fingerprint, DocumentStatus Document);
    public sealed record Confirmation(string Fingerprint, bool Confirmed);
    public sealed record Status(string State, string TrackingId, string? MessageId, int? ErrorCode, DateTimeOffset RequestedAtUtc);
    private static Status Describe(ZaloOrderNotification job) => new(job.State, job.TrackingId.ToString("N"),
        job.MessageId, job.ErrorCode, job.RequestedAtUtc);

    private sealed record Order(Guid Id, string Number, string CustomerName, string? CustomerPhone,
        DateTimeOffset InvoiceDateUtc, decimal TotalAmount, DocumentStatus Document, string[] Products, string[] Models);

    private Task<Order?> FindOrder(Guid id, CancellationToken ct) =>
        db.SalesInvoices.AsNoTracking()
            .Where(x => x.CompanyId == Company && x.Id == id && !x.IsDeleted)
            .Select(x => new Order(x.Id, x.Number, x.CustomerName, x.CustomerPhone, x.InvoiceDateUtc, x.TotalAmount,
                new DocumentStatus(x.Type, x.Status, x.SalesOrderStatus, x.RepairStatus,
                    db.AuditLogs.Any(log => log.CompanyId == Company && log.EntityType == nameof(SalesInvoice)
                        && log.Action == "Archive" && log.EntityId == id.ToString())),
                x.Lines.Where(l => l.CompanyId == Company && !l.IsDeleted)
                    .OrderBy(l => l.CreatedAtUtc).ThenBy(l => l.Id).Select(l => l.ProductName).ToArray(),
                x.Repairs.Where(r => r.CompanyId == Company && !r.IsDeleted)
                    .OrderBy(r => r.ReceivedAtUtc).ThenBy(r => r.Id).Select(r => r.DeviceModel).ToArray()))
            .AsSplitQuery().SingleOrDefaultAsync(ct);

    private static Preview? Prepare(Order invoice, Connection config)
    {
        var phone = Regex.Replace(invoice.CustomerPhone ?? "", @"[\s.()-]", "");
        if (!Regex.IsMatch(phone, @"\A(?:0|\+?84)[35789][0-9]{8}\z")) return null;
        phone = "84" + phone[^9..];

        var fields = config.Settings.Fields;
        var data = new Dictionary<string, string>();
        if (fields.Customer != "") data[fields.Customer] = invoice.CustomerName.Trim();
        if (fields.Number != "") data[fields.Number] = invoice.Number;
        if (fields.Date != "") data[fields.Date] = invoice.InvoiceDateUtc.ToOffset(TimeSpan.FromHours(7))
            .ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        if (fields.Total != "") data[fields.Total] = invoice.TotalAmount.ToString("0.##", CultureInfo.InvariantCulture);
        if (fields.Products != "")
        {
            var names = invoice.Document.Type == SalesInvoiceType.Repair
                ? invoice.Models.Concat(invoice.Products) : invoice.Products;
            data[fields.Products] = string.Join(", ", names.Select(name => name.Trim()).Where(name => name.Length > 0));
        }
        if (data.Values.Any(string.IsNullOrWhiteSpace)) return null;
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            invoice.Id, invoice.Document, invoice.CustomerName, invoice.Number, config.Revision, phone, data
        }));
        return new(phone, invoice.CustomerName, invoice.Number, config.Settings.TemplateId, data, Convert.ToHexString(hash), invoice.Document);
    }

    [HttpGet("orders/{id:guid}"), Authorize(Policy = Permissions.SalesManage)]
    public async Task<IActionResult> Review(Guid id, CancellationToken ct)
    {
        var invoice = await FindOrder(id, ct);
        if (invoice == null) return NotFound(new { message = "Không tìm thấy phiếu." });
        var job = await db.ZaloOrderNotifications.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == Company && x.InvoiceId == id, ct);
        if (job != null && job.State != "Rejected") return Ok(Describe(job));
        var config = Decode(await db.ZaloConnections.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == Company, ct));
        if (config?.Settings.Enabled != true) return Ok(new { state = "Disabled" });
        var preview = Prepare(invoice, config);
        if (preview == null) return BadRequest(new { message = "Kiểm tra số di động Việt Nam và các trường trên phiếu mà mẫu Zalo yêu cầu." });
        return Ok(preview);
    }

    [HttpPost("orders/{id:guid}"), Authorize(Policy = Permissions.SalesManage)]
    public async Task<IActionResult> Send(Guid id, Confirmation confirmation, CancellationToken ct)
    {
        if (!confirmation.Confirmed) return BadRequest(new { message = "Cần xác nhận trước khi gửi." });
        using var client = clients.CreateClient("ZaloOA");
        var gateway = new ZaloGateway(client);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockCompany(ct);
        var row = await db.ZaloConnections.SingleOrDefaultAsync(x => x.CompanyId == Company, ct);
        var config = Decode(row);
        if (row == null || config?.Settings.Enabled != true)
            return Conflict(new { message = "Kết nối Zalo OA chưa bật." });
        var invoice = await FindOrder(id, ct);
        if (invoice == null) return NotFound();
        var preview = Prepare(invoice, config);
        if (preview == null || preview.Fingerprint != confirmation.Fingerprint)
            return Conflict(new { message = "Thông tin đã thay đổi. Mở lại để kiểm tra trước khi gửi." });
        var job = await db.ZaloOrderNotifications.SingleOrDefaultAsync(x => x.CompanyId == Company && x.InvoiceId == id, ct);
        if (job != null && job.State != "Rejected") return Ok(Describe(job));

        var settings = config.Settings;
        if (settings.Automatic && (settings.Access == null || config.Expires <= DateTimeOffset.UtcNow.AddMinutes(1)))
        {
            var tokens = await gateway.Refresh(settings.AppId, settings.Secret!, settings.Refresh!);
            if (tokens == null) return Conflict(new { message = "Không gia hạn được token. Kiểm tra cấu hình Zalo OA trước khi gửi." });
            settings = settings with { Access = tokens.Access, Refresh = tokens.Refresh };
            config = config with { Settings = settings, Expires = DateTimeOffset.UtcNow.AddSeconds(tokens.Lifetime) };
            row.SettingsCiphertext = Protector.Protect(JsonSerializer.Serialize(config));
            // Persist the rotated token even if the order changed while OAuth was in flight.
            var latest = await FindOrder(id, CancellationToken.None);
            if (latest == null || Prepare(latest, config)?.Fingerprint != preview.Fingerprint)
            {
                await db.SaveChangesAsync(CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
                return Conflict(new { message = "Phiếu đã thay đổi. Mở lại để kiểm tra." });
            }
        }

        // Commit the reservation before contacting Zalo. A crashed/ambiguous send must stay blocked.
        if (job == null) db.ZaloOrderNotifications.Add(job = new ZaloOrderNotification { CompanyId = Company, InvoiceId = id });
        job.TrackingId = Guid.NewGuid();
        job.State = "Pending";
        job.ErrorCode = null;
        job.RequestedAtUtc = DateTimeOffset.UtcNow;
        job.RequestedBy = Actor;
        job.TemplateId = preview.TemplateId;
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        (job.State, job.MessageId, job.ErrorCode) = await gateway.Send(settings.Access!, preview.Phone,
            preview.TemplateId, preview.Parameters, job.TrackingId);
        await db.SaveChangesAsync(CancellationToken.None);
        return Ok(Describe(job));
    }
}
