using Microsoft.EntityFrameworkCore;
using MTL.Domain.Crm;
using MTL.Domain.Sales;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    private bool SameDiscounts(SalesInvoice invoice, CreateSalesInvoiceRequest request) =>
        db.Entry(invoice).Property(x => x.Subtotal).OriginalValue == invoice.Subtotal &&
            request.PromotionId == null && request.ManualDiscountAmount == 0 && Clean(request.VoucherCode) == null &&
            (request.Discounts?.Count ?? 0) == invoice.Discounts.Count &&
            (request.Discounts ?? []).All(input => invoice.Discounts.Any(old =>
                input.Source == old.Source && input.PromotionId == old.PromotionId && input.Amount == old.Amount &&
                Clean(input.Name) == Clean(old.Name) && (old.VoucherId == null || Clean(input.VoucherCode) == Clean(old.Code))));

    private async Task<string?> ReplaceDiscountsAsync(SalesInvoice invoice, CreateSalesInvoiceRequest request,
        DateTimeOffset now, CancellationToken ct)
    {
        await RestoreVoucherUsageAsync(invoice, ct);
        db.SalesDiscountLines.RemoveRange(invoice.Discounts);
        invoice.Discounts.Clear();
        return await ApplyDiscountsAsync(invoice, request, now, ct);
    }

    private async Task<string?> AdjustPostedMetadataAsync(
        SalesInvoice invoice, CreateSalesInvoiceRequest request, decimal previousTotal, CancellationToken ct)
    {
        if (ContactError(request, invoice) is { } issue) return issue;
        if (request.DeferContact)
        {
            if (request.InvoiceDateUtc is { } when && when != invoice.InvoiceDateUtc)
                return "Bổ sung SĐT trước khi đổi ngày phiếu đã ghi sổ.";
            if (!SameDiscounts(invoice, request)) return await ReplaceDiscountsAsync(invoice, request, DateTimeOffset.UtcNow, ct);
            return null;
        }
        if (string.IsNullOrWhiteSpace(request.CustomerName) || string.IsNullOrWhiteSpace(request.CustomerPhone))
            return "Tên và số điện thoại khách hàng là bắt buộc.";
        var phone = NormalizePhone(request.CustomerPhone);
        if (phone.Length < 8) return "Số điện thoại khách hàng không hợp lệ.";

        var date = (request.InvoiceDateUtc ?? invoice.InvoiceDateUtc).ToUniversalTime();
        var now = DateTimeOffset.UtcNow;
        if (date != invoice.InvoiceDateUtc && (date > now || date > invoice.DeliveredAtUtc || date > invoice.ReturnedAtUtc))
            return "Ngày hóa đơn không được sau thời điểm hiện tại hoặc thời điểm giao trả.";

        var (customer, error) = await ResolveCustomerAsync(request.CustomerId, phone, ct);
        if (error is not null) return error;
        Customer? previous = null;
        if (invoice.CustomerId is Guid oldId && oldId != customer?.Id)
        {
            previous = await db.Customers.SingleOrDefaultAsync(x => x.Id == oldId, ct);
            if (previous is null) return "Không tìm thấy khách hàng cũ của hóa đơn.";
        }

        // Keep original promotion snapshots and redemption IDs when nothing changed.
        if (!SameDiscounts(invoice, request))
        {
            var discountError = await ReplaceDiscountsAsync(invoice, request, now, ct);
            if (discountError is not null) return discountError;
        }
        if (invoice.CustomerId == request.CustomerId && invoice.CustomerName == request.CustomerName.Trim() &&
            invoice.CustomerPhone == phone && Clean(request.CustomerEmail) == Clean(invoice.CustomerEmail) &&
            Clean(request.CustomerAddress) == Clean(invoice.CustomerAddress) && previousTotal == invoice.TotalAmount &&
            invoice.InvoiceDateUtc == date) return null;

        // A mobile intake edit can relink a customer. Never write an old invoice snapshot back to CRM.
        var intake = (request.IntakeEdit && invoice.Type == SalesInvoiceType.Repair) || (request.SaleWizard && invoice.Type == SalesInvoiceType.Sale);
        var keepSnapshot = intake && request.CustomerId == invoice.CustomerId && invoice.CustomerId.HasValue;
        var newProfile = customer is null;
        if (customer is null)
        {
            await CustomerProfiles.Lock(db, invoice.CompanyId, ct);
            if (await CustomerProfiles.Matches(db,phone).AnyAsync(ct)) return "Số này vừa có hồ sơ. Tra cứu lại khách hàng.";
            customer = new Customer
            {
                CompanyId = invoice.CompanyId,
                Code = await NextCustomerCode(ct),
                FullName = request.CustomerName.Trim(),
                Phone = phone
            };
            db.Customers.Add(customer);
        }
        if (newProfile)
        {
            customer.Email = Clean(request.CustomerEmail) ?? customer.Email;
            customer.Address = Clean(request.CustomerAddress) ?? customer.Address;
            customer.Notes = Clean(request.CustomerNotes) ?? customer.Notes;
        }

        if (IsRevenueEligible(invoice) && !invoice.CancelledAtUtc.HasValue)
        {
            if (previous is not null)
            {
                previous.TotalSpent = Math.Max(0m, previous.TotalSpent - previousTotal);
                previous.LastPurchaseAtUtc = await LastOtherPurchaseAsync(previous.Id);
            }
            var contribution = invoice.CustomerId == customer.Id ? previousTotal : 0m;
            customer.TotalSpent = Math.Max(0m, customer.TotalSpent + invoice.TotalAmount - contribution);
            var purchase = invoice.DeliveredAtUtc ?? date;
            var other = await LastOtherPurchaseAsync(customer.Id);
            customer.LastPurchaseAtUtc = other > purchase ? other : purchase;

        }
        if (!keepSnapshot)
        {
            invoice.CustomerId = customer.Id;
            invoice.CustomerName = request.CustomerName.Trim();
            invoice.CustomerPhone = customer.Phone;
            invoice.CustomerEmail = Clean(request.CustomerEmail) ?? customer.Email;
            invoice.CustomerAddress = Clean(request.CustomerAddress) ?? customer.Address;
        }
        invoice.InvoiceDateUtc = date;
        return null;

        Task<DateTimeOffset?> LastOtherPurchaseAsync(Guid customerId) =>
            db.SalesInvoices.Where(x => x.Id != invoice.Id && x.CustomerId == customerId &&
                ((x.Type == SalesInvoiceType.Sale &&
                  (x.SalesOrderStatus == null || x.SalesOrderStatus == SalesOrderStatus.Delivered)) ||
                 (x.Type == SalesInvoiceType.Repair &&
                  (x.RepairStatus == RepairStatus.Delivered || x.RepairStatus == RepairStatus.Returned))))
                .MaxAsync(x => (DateTimeOffset?)(x.DeliveredAtUtc ?? x.InvoiceDateUtc), ct);
    }
}
