using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.SalesRead)]
[Route("api/sales/{invoiceId:guid}/intake-photos")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RepairPhotosController(AppDbContext db, ICurrentUser user, IHostEnvironment env,
    IDataProtectionProvider protection) : ControllerBase
{
    private const int Slots = 6;
    private Guid Company => user.CompanyId ?? throw new UnauthorizedAccessException();
    private string Folder(Guid invoiceId, Guid machineId) =>
        Path.Combine(env.ContentRootPath, "repair-photos", Company.ToString("N"), invoiceId.ToString("N"), machineId.ToString("N"));
    private IDataProtector Protector(Guid invoiceId, Guid machineId, int slot) =>
        protection.CreateProtector($"repair-intake-v1/{Company:N}/{invoiceId:N}/{machineId:N}/{slot}");

    private IQueryable<Guid> Machines(Guid invoiceId) =>
        db.RepairOrders.AsNoTracking().Where(r => r.CompanyId == Company && r.SalesInvoiceId == invoiceId &&
            db.SalesInvoices.Any(i => i.Id == invoiceId && i.CompanyId == Company)).Select(r => r.Id);

    [HttpGet]
    public async Task<IActionResult> List(Guid invoiceId, CancellationToken ct)
    {
        var ids = await Machines(invoiceId).ToListAsync(ct);
        return Ok(ids.SelectMany(id => Enumerable.Range(0, Slots)
            .Where(slot => System.IO.File.Exists(Path.Combine(Folder(invoiceId, id), slot + ".bin")))
            .Select(slot => new { machineId = id, slot })));
    }

    [HttpGet("{machineId:guid}/{slot:int}")]
    public async Task<IActionResult> Read(Guid invoiceId, Guid machineId, int slot, CancellationToken ct)
    {
        if (slot is < 0 or >= Slots || !await Machines(invoiceId).ContainsAsync(machineId, ct)) return NotFound();
        var path = Path.Combine(Folder(invoiceId, machineId), slot + ".bin");
        if (!System.IO.File.Exists(path)) return NotFound();
        var image = Protector(invoiceId, machineId, slot).Unprotect(await System.IO.File.ReadAllBytesAsync(path, ct));
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image, "image/jpeg");
    }

    public sealed record Upload(string Image);

    [Authorize(Policy = SalesController.InvoiceEditPolicy)]
    [HttpPut("{machineId:guid}/{slot:int}"), RequestSizeLimit(3_210_000)]
    public async Task<IActionResult> Save(Guid invoiceId, Guid machineId, int slot, Upload upload, CancellationToken ct)
    {
        if (slot is < 0 or >= Slots || !await Machines(invoiceId).ContainsAsync(machineId, ct)) return NotFound();
        const string prefix = "data:image/jpeg;base64,";
        if (upload.Image.Length > 3_200_000 || !upload.Image.StartsWith(prefix, StringComparison.Ordinal))
            return BadRequest(new { message = "Chỉ nhận ảnh JPEG tối đa 2,4 MB." });
        var buffer = new byte[upload.Image.Length * 3 / 4];
        if (!Convert.TryFromBase64Chars(upload.Image.AsSpan(prefix.Length), buffer, out int size) || size < 4 ||
            buffer[0] != 0xff || buffer[1] != 0xd8 || buffer[2] != 0xff || buffer[size-2] != 0xff || buffer[size-1] != 0xd9)
            return BadRequest(new { message = "Ảnh JPEG không hợp lệ." });

        var folder = Folder(invoiceId, machineId);
        Directory.CreateDirectory(folder);
        var protector = Protector(invoiceId, machineId, slot);
        var path = Path.Combine(folder, slot + ".bin");
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await System.IO.File.WriteAllBytesAsync(temp, protector.Protect(buffer[..size]), ct);
            System.IO.File.Move(temp, path, overwrite: false);
        }
        catch (IOException) when (System.IO.File.Exists(path))
        {
            var previous = protector.Unprotect(await System.IO.File.ReadAllBytesAsync(path, ct));
            if (!CryptographicOperations.FixedTimeEquals(previous, buffer.AsSpan(0, size)))
                return Conflict(new { message = "Vị trí đã có ảnh khác. Không ghi đè ảnh cũ." });
        }
        finally { System.IO.File.Delete(temp); }
        return NoContent();
    }
}
