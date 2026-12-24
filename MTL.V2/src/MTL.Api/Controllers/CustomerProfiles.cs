using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Auditing;
using MTL.Domain.Crm;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

public sealed record CustomerUpdate(string[]? Fields, string? ExpectedVersion = null,
    string? CitizenIdSource = null, bool IdentityConfirmed = false);

internal sealed class ProfileError(string code, string message, int status = 400) : Exception(message)
{
    public ObjectResult Result(bool legacy = false) =>
        status == 400 || legacy && code is "SELLER_PHONE" or "PHONE_DUPLICATE" ?
            new BadRequestObjectResult(new { code, message = Message }) :
            new ObjectResult(new { code, message = Message }) { StatusCode = status };
}

// Caller owns the transaction. One tenant gate also protects allocation of sequential customer codes.
// Legacy duplicates remain selectable by explicit ID, never silently merged.
internal static class CustomerProfiles
{
    public static string? Phone(string? value)
    {
        var digits = new string((value ?? "").Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84") && digits.Length is 11 or 12) digits = "0" + digits[2..];
        return digits.Length == 0 ? null : digits;
    }

    public static IQueryable<Customer> Matches(AppDbContext db, string phone)
    {
        var other = phone.StartsWith('0') && phone.Length is 10 or 11 ? "84" + phone[1..] : phone;
        return db.Customers.Where(x => x.Phone != null &&
            new[] { phone, other }.Contains(x.Phone.Replace("+", "").Replace(" ", "").Replace(".", "")
                .Replace("-", "").Replace("(", "").Replace(")", "").Replace("\u00a0","").Replace("\t","")));
    }

    public static Task Lock(AppDbContext db, Guid company, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"customer-profile:" + company.ToString("N")}, 0))", ct);

    public static string Version(Customer c) => (c.UpdatedAtUtc.UtcTicks / 10).ToString();
    public static object View(Customer c) => new { c.Id, c.Code, c.FullName, c.Phone, c.Email, c.Address,
        c.CitizenId, c.Birthday, c.TaxCode, c.Notes, version = Version(c) };

    public static void Audit(AppDbContext db, Customer c, Guid? actor, string source, Guid? documentId, IEnumerable<string> fields)
    {
        db.AuditLogs.Add(new AuditLog { CompanyId = c.CompanyId, UserId = actor, Action = "CustomerProfile",
            EntityType = "Customer", EntityId = c.Id.ToString(),
            ChangesJson = JsonSerializer.Serialize(new { source, documentId, fields, result = "success" }) });
    }

    public static async Task Apply(AppDbContext db, Customer c, SaveCustomerRequest data, string[]? fields,
        Guid? actor, string source, Guid? document, CancellationToken ct)
    {
        if (fields == null || fields.Any(f => f is not ("fullName" or "phone" or "email" or "address" or "birthday" or "taxCode" or "notes" or "citizenId")))
            throw new ProfileError("PROFILE_FIELDS", "Chọn lại thông tin cần cập nhật.");
        var trade = source is "receipt" or "reconcile";
        var changed = new List<string>();
        foreach (var f in fields.Distinct())
        {
            var raw = f switch { "phone" => data.Phone, "fullName" => data.FullName, "address" => data.Address,
                "citizenId" => data.CitizenId, "taxCode" => data.TaxCode, "notes" => data.Notes, "email" => data.Email, _ => null };
            var v = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
            if (v == null && (trade || f is "fullName" or "citizenId"))
                throw new ProfileError("PROFILE_EMPTY", "Không thể cập nhật bằng thông tin trống.");
            if (v?.Length > (f switch { "fullName" => 200, "address" => 500, "phone" => 40, "taxCode" => 50, "email" => 254, _ => 2000 }))
                throw new ProfileError("PROFILE_LENGTH", "Thông tin khách hàng quá dài.");
            switch (f)
            {
                case "phone":
                    var phone = Phone(v);
                    if (v != null && (phone == null || phone.Length > 20 || v.Any(ch => !char.IsDigit(ch) && !char.IsWhiteSpace(ch) && !"+-.()".Contains(ch))))
                        throw new ProfileError("PROFILE_PHONE", "Số điện thoại không hợp lệ.");
                    if (phone != null && (Phone(c.Phone) != phone || db.Entry(c).State == EntityState.Added)
                        && await Matches(db, phone).AnyAsync(x => x.Id != c.Id, ct))
                        throw new ProfileError("PHONE_DUPLICATE", "Số điện thoại đã có hồ sơ. Hãy chọn đúng khách hàng.",409);
                    if (c.Phone == phone && db.Entry(c).State != EntityState.Added) continue;
                    c.Phone = phone;
                    break;
                case "citizenId":
                    if (v is not {Length:12} || !v.All(char.IsAsciiDigit))
                        throw new ProfileError("IDENTITY_INVALID", "Cần đúng 12 chữ số CCCD đã xác nhận.");
                    if (c.CitizenId is {Length:12} && c.CitizenId != v)
                        throw new ProfileError("IDENTITY_CONFLICT", "CCCD khác hồ sơ. Xác minh lại người bán.",409);
                    if (await db.Customers.AnyAsync(x => x.Id != c.Id && x.CitizenId == v,ct))
                        throw new ProfileError("IDENTITY_DUPLICATE", "CCCD thuộc hồ sơ khác. Chọn lại khách hàng.",409);
                    if (c.CitizenId == v) continue;
                    c.CitizenId = v;
                    break;
                case "fullName": if (c.FullName == v && db.Entry(c).State != EntityState.Added) continue; c.FullName = v!; break;
                case "address": if (c.Address == v) continue; c.Address = v; break;
                case "email":
                    if (v != null && !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(v))
                        throw new ProfileError("PROFILE_EMAIL","Kiểm tra địa chỉ email.");
                    if (c.Email == v) continue;
                    c.Email = v; break;
                case "birthday": if (c.Birthday == data.Birthday) continue; c.Birthday = data.Birthday; break;
                case "taxCode": if (c.TaxCode == v) continue; c.TaxCode = v; break;
                case "notes": if (c.Notes == v) continue; c.Notes = v; break;
            }
            changed.Add(f);
        }
        Audit(db,c,actor,source,document,changed);
    }
}
