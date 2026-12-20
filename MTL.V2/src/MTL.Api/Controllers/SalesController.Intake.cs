using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    // The core writer already claims this scope. For legacy installations only, record
    // the same document receipt inside the invoice transaction, without posting money.
    internal MTL.Api.Voice.VoiceCommit? VoiceCommit { get; set; }

    private const string IntakeScope = "document:sales-create";
    private static bool IsIntake(string? key) => key?.StartsWith("intake-", StringComparison.Ordinal) == true
        && Guid.TryParseExact(key[7..], "D", out _);

    private async Task<IdempotencyRequest?> FindIntake(Guid company, string key, CancellationToken ct)
        => await db.IdempotencyRequests.AsNoTracking().SingleOrDefaultAsync(
            r => r.CompanyId == company && r.Scope == IntakeScope && r.IdempotencyKey == key, ct);

    [Authorize(Policy = Permissions.SalesRead)]
    [HttpGet("intake-result")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<SalesInvoiceDetails>> IntakeResult(CancellationToken ct)
    {
        var key = GetFinancialIdempotencyKey();
        if (!IsIntake(key)) return BadRequest();
        var receipt = await FindIntake(currentUser.CompanyId ?? throw new UnauthorizedAccessException(), key!, ct);
        if (receipt?.Status != IdempotencyRequestStatus.Succeeded || receipt.ResourceId is not Guid id ||
            !await db.SalesInvoices.AnyAsync(i => i.Id == id && i.CompanyId == currentUser.CompanyId &&
                i.Type == SalesInvoiceType.Repair && i.CreatedByUserId == currentUser.UserId, ct)) return NotFound();
        return await GetById(id, ct);
    }

    private async Task<ActionResult<SalesInvoiceDetails>?> ClaimLegacyIntake(
        CreateSalesInvoiceRequest request, string key, Guid company, Guid invoiceId, CancellationToken ct)
    {
        var lockKey = $"{company:N}:{IntakeScope}:{key}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web)));
        var existing = await FindIntake(company, key, ct);
        if (existing is not null)
        {
            if (existing.PayloadFingerprint != fingerprint || existing.Status != IdempotencyRequestStatus.Succeeded ||
                existing.ResourceId is not Guid id)
                return Conflict(new { message = "Yêu cầu này đã dùng cho phiếu khác. Hãy kiểm tra danh sách hóa đơn." });
            return await GetById(id, ct);
        }
        db.IdempotencyRequests.Add(new IdempotencyRequest
        {
            CompanyId = company, Scope = IntakeScope, IdempotencyKey = key, PayloadFingerprint = fingerprint,
            ResourceType = "BusinessDocument", ResourceId = invoiceId, Status = IdempotencyRequestStatus.Succeeded,
            CompletedAtUtc = DateTimeOffset.UtcNow
        });
        return null;
    }
}
