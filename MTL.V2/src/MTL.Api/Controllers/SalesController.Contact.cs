using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Auditing;
using MTL.Domain.Crm;
using MTL.Domain.Identity;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    // A missing contact belongs to one document. Never create a shared anonymous CRM record.
    private static bool MissingContact(SalesInvoice invoice) =>
        string.IsNullOrWhiteSpace(invoice.CustomerPhone);

    private static string? ContactError(CreateSalesInvoiceRequest request, SalesInvoice? existing = null)
    {
        if (!request.DeferContact)
            return existing is { CustomerId: null } && MissingContact(existing)
                ? "Dùng Bổ sung SĐT để liên kết khách với phiếu này." : null;
        if (existing != null && (!MissingContact(existing) || existing.CustomerId != null))
            return "Không được xóa liên hệ của phiếu đã lưu.";
        if (request.CustomerId != null || Clean(request.CustomerPhone) != null ||
            Clean(request.CustomerAddress) != null || Clean(request.CustomerNotes) != null || Clean(request.CustomerEmail) != null)
            return "Bỏ thông tin khách đã chọn trước khi chọn bổ sung SĐT sau.";
        if (request.CustomerName?.Trim().Length > 100) return "Tên gợi nhớ tối đa 100 ký tự.";
        if (request.IsInstallment || request.PaymentDueDateUtc != null || Clean(request.DeliveryDebtReason) != null ||
            Clean(request.VoucherCode) != null || request.Discounts?.Any(x => x.Source == SalesDiscountSource.Voucher) == true)
            return "Cần liên hệ khách hàng để ghi nợ, trả góp hoặc dùng voucher.";
        if (request.Type == SalesInvoiceType.Repair && existing?.DeliveredAtUtc == null &&
            (request.RepairStatus is RepairStatus.Delivered or RepairStatus.Returned ||
             GetRepairRequests(request).Any(x => (x.Status is RepairStatus.Delivered or RepairStatus.Returned)
                 && existing?.Repairs.Any(r => r.Id == x.Id && r.Status == x.Status) != true)))
            return "Hãy dùng chức năng Trả máy để xác minh người nhận.";
        return null;
    }

    private static string ContactName(CreateSalesInvoiceRequest request) =>
        Clean(request.CustomerName) ?? (request.Type == SalesInvoiceType.Repair ? "Chờ bổ sung SĐT" : "Khách lẻ");

    public sealed record AddContact(Guid Token, string Phone, Guid? CustomerId, string? Name, bool CreateNew);

    [Authorize(Policy = InvoiceEditPolicy), Authorize(Policy = Permissions.CustomersRead)]
    [Authorize(Policy = Permissions.SalesRead), HttpPatch("{id:guid}/contact")]
    public async Task<ActionResult<SalesInvoiceDetails>> AttachContact(Guid id, AddContact input, CancellationToken ct)
    {
        var company = currentUser.CompanyId ?? throw new UnauthorizedAccessException();
        var phone = CustomerProfiles.Phone(input.Phone);
        if (phone is null || !Regex.IsMatch(input.Phone, @"\A(?:\+?84|0)[0-9 .()-]{7,24}\z") ||
            !Regex.IsMatch(phone, @"^0(?:[35789][0-9]{8}|2[0-9]{9})$"))
            return BadRequest(new { message = "Kiểm tra lại số điện thoại Việt Nam." });
        if (input.CreateNew == input.CustomerId.HasValue)
            return BadRequest(new { message = "Chọn đúng hồ sơ hoặc xác nhận tạo mới." });
        if (input.CreateNew && !User.HasClaim("permission", Permissions.CustomersManage)) return Forbid();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await CustomerProfiles.Lock(db, company, ct);
        var invoice = await db.SalesInvoices.FromSqlInterpolated(
            $"SELECT * FROM \"SalesInvoices\" WHERE \"CompanyId\"={company} AND \"Id\"={id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (invoice == null) return NotFound();
        if (!MissingContact(invoice) || invoice.ConcurrencyToken != input.Token ||
            invoice.CancelledAtUtc.HasValue || invoice.Status is InvoiceStatus.Cancelled or InvoiceStatus.Refunded ||
            invoice.SalesOrderStatus is SalesOrderStatus.Cancelled or SalesOrderStatus.Returned ||
            invoice.RepairStatus == RepairStatus.Cancelled || await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Phiếu đã thay đổi, đã có liên hệ hoặc không còn hiệu lực. Hãy mở lại." });
        if (invoice.CustomerId.HasValue && invoice.CustomerId != input.CustomerId)
            return Conflict(new { message = "Phiếu đã có hồ sơ. Hãy cập nhật số trong hồ sơ đó rồi chọn lại." });

        Customer customer;
        if (input.CustomerId is Guid customerId)
        {
            var selected = await db.Customers.FromSqlInterpolated(
                $"SELECT * FROM \"Customers\" WHERE \"CompanyId\"={company} AND \"Id\"={customerId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (selected == null || CustomerProfiles.Phone(selected.Phone) != phone)
                return Conflict(new { message = "Hồ sơ không còn khớp số điện thoại. Hãy chọn lại." });
            customer = selected;
        }
        else
        {
            if (Clean(input.Name) is not { Length: <= 150 } name)
                return BadRequest(new { message = "Nhập tên khách hàng, tối đa 150 ký tự." });
            if (await CustomerProfiles.Matches(db, phone).AnyAsync(ct))
                return Conflict(new { message = "Số đã có hồ sơ. Hãy tìm và chọn đúng khách hàng." });
            customer = new Customer { CompanyId = company, Code = await NextCustomerCode(ct), FullName = name, Phone = phone };
            db.Customers.Add(customer);
        }

        if (invoice.CustomerId == null && IsRevenueEligible(invoice))
        {
            var total = await NetTotalAsync(invoice, ct);
            customer.TotalSpent += total;
            var date = invoice.DeliveredAtUtc ?? invoice.InvoiceDateUtc;
            if (total > 0 && (customer.LastPurchaseAtUtc == null || customer.LastPurchaseAtUtc < date))
                customer.LastPurchaseAtUtc = date;
        }
        invoice.CustomerId = customer.Id;
        invoice.CustomerName = customer.FullName;
        invoice.CustomerPhone = phone;
        invoice.CustomerEmail = customer.Email;
        invoice.CustomerAddress = customer.Address;
        invoice.UpdatedAtUtc = DateTimeOffset.UtcNow;
        invoice.ConcurrencyToken = Guid.NewGuid();
        db.AuditLogs.Add(new AuditLog {
            CompanyId = company, UserId = currentUser.UserId, EntityType = nameof(SalesInvoice), EntityId = id.ToString(),
            Action = "AttachContact", ChangesJson = JsonSerializer.Serialize(new { customer.Id, input.CreateNew, input.Token })
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetById(id, ct);
    }
}
