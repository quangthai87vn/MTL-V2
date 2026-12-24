using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Auditing;
using MTL.Domain.Identity;
using SkiaSharp;

namespace MTL.Api.Controllers;

public sealed partial class TradeInsController
{
    private IDataProtector Protector => protection.CreateProtector("TradeIn.Identity.v1", Company.ToString("N"));
    private string? Protect(string? data) => data == null ? null : "mtl:" + Protector.Protect(data);
    private string? Reveal(string? data) => data?.StartsWith("mtl:") == true ? Protector.Unprotect(data[4..]) : data;

    private async Task AuditAccess(string type, Guid id, CancellationToken ct)
    {
        db.AuditLogs.Add(new AuditLog { CompanyId = Company, UserId = currentUser.UserId, Action = "ReadIdentity",
            EntityType = type, EntityId = id.ToString() });
        await db.SaveChangesAsync(ct);
    }

    [Authorize(Policy = Permissions.TradeInsManage)]
    [HttpGet("{id:guid}/identity")]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> Identity(Guid id, CancellationToken ct)
    {
        if (!IdentityAccess) return Forbid();
        var row = await db.TradeInReceipts.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new { r.SellerName, r.SellerCitizenId, r.Customer.CitizenId, r.Revision,
                r.CitizenIdFrontImageDataUrl, r.CitizenIdBackImageDataUrl }).SingleOrDefaultAsync(ct);
        if (row == null) return NotFound();
        await AuditAccess("TradeInReceipt", id, ct);
        return Ok(new { revision = row.Revision ?? Guid.Empty,
            citizenId = row.SellerName == null ? row.CitizenId : Reveal(row.SellerCitizenId),
            front = Reveal(row.CitizenIdFrontImageDataUrl), back = Reveal(row.CitizenIdBackImageDataUrl) });
    }

    private string? ApplyImage(string action, string? previous, string? data)
    {
        if (action == "Keep" && data == null) return previous;
        if (!IdentityAccess) throw new InvalidDataException("Không có quyền thay ảnh căn cước.");
        if (action == "Delete" && data == null) return null;
        const string prefix = "data:image/jpeg;base64,";
        if (action != "Replace" || data == null || data.Length > 3200000 || !data.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("Cần ảnh JPEG dưới 2,4 MB.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data[prefix.Length..]); }
        catch (FormatException) { throw new InvalidDataException("Ảnh bị lỗi."); }
        using var source = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(source);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Jpeg ||
            (long)codec.Info.Width * codec.Info.Height > 5000000 || Math.Max(codec.Info.Width, codec.Info.Height) > 3000)
            throw new InvalidDataException("Kích thước hoặc định dạng ảnh không hợp lệ.");
        using var bitmap = new SKBitmap(codec.Info.Width, codec.Info.Height);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Không đọc được ảnh.");
        using var clean = bitmap.Encode(SKEncodedImageFormat.Jpeg, 83);
        if (clean == null || clean.Size > 2399900) throw new InvalidDataException("Ảnh quá lớn.");
        return Protect(prefix + Convert.ToBase64String(clean.ToArray()));
    }
}
