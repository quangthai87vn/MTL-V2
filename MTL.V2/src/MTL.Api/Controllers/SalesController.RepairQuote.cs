using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    private async Task<bool> LockRepairEditAsync(SalesInvoice invoice, CreateSalesInvoiceRequest request, CancellationToken ct)
    {
        var latest = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {invoice.Id} FOR UPDATE")
            .AsNoTracking().SingleAsync(ct);
        return latest.ConcurrencyToken == invoice.ConcurrencyToken && latest.UpdatedAtUtc.UtcTicks / 10 == invoice.UpdatedAtUtc.UtcTicks / 10 &&
            (!request.RepairEditToken.HasValue || latest.ConcurrencyToken == request.RepairEditToken);
    }

    private static bool MatchesQuote(RepairOrder machine, IReadOnlyList<CreateRepairServiceRequest> services) =>
        machine.ServiceTypes.Count == services.Count && machine.EstimatedCost == services.Sum(x => x.Amount) &&
        services.All(x => machine.ServiceTypes.Any(y => y.ServiceTypeId == x.ServiceTypeId &&
            y.Amount == x.Amount && Clean(y.Notes) == Clean(x.Notes) &&
            y.WarrantyPeriod == (Clean(x.WarrantyPeriod) ?? "3 tháng")));

    private async Task<string?> UpdateRepairQuoteAsync(SalesInvoice invoice, CreateSalesInvoiceRequest request,
        FinancialDocumentPaymentState state, CancellationToken ct, bool adjustment = false)
    {
        var inputs = GetRepairRequests(request);
        var machines = invoice.Repairs.ToDictionary(x => x.Id);
        var lines = invoice.Lines.Where(x => x.Sku == "DICH-VU-SUA-CHUA").ToList();
        var oldTags = machines.Values.SelectMany(x => x.ServiceTypes).Select(x => x.ServiceTypeId).ToHashSet();
        var tags = new HashSet<Guid>();
        var allowed = await db.ServiceTypes.Where(x => x.IsActive).Select(x => x.Id).ToListAsync(ct);
        var previous = invoice.TotalAmount;
        var count = invoice.Lines.Count;
        var productError = adjustment ? null : await AppendRepairProductsAsync(invoice, request, ct);
        if (productError != null) return productError;
        var changed = count != invoice.Lines.Count;
        var locked = invoice.InventoryPostedAtUtc.HasValue || invoice.RevenueRecognizedAtUtc.HasValue ||
            invoice.DeliveredAtUtc.HasValue || invoice.RepairStatus is RepairStatus.Returned or RepairStatus.Delivered ||
            state.Items.Any(x => x.IsRefund || x.IsScheduled);
        if (changed && locked) return "Phiếu đã ghi sổ hoặc có hoàn tiền hay lịch thanh toán. Không thể thêm sản phẩm.";
        foreach (var input in inputs)
        {
            var services = GetRepairServices(input);
            var adding = input.Id == null && inputs.Count > 1;
            var id = adding && request.IntakeEdit && input.NewMachineId is Guid newId ? newId :
                input.Id ?? (inputs.Count == 1 ? invoice.Repairs.Single().Id : Guid.NewGuid());
            RepairOrder machine;
            SalesInvoiceLine? line;
            if (adding)
            {
                if (id == Guid.Empty || db.RepairOrders.Local.Any(x => x.Id == id) ||
                    await db.RepairOrders.IgnoreQueryFilters().AnyAsync(x => x.Id == id, ct))
                    return "Mã máy bổ sung đã tồn tại. Hãy mở lại phiếu.";
                if (locked) return "Không thể thêm máy vào phiếu đã ghi sổ hoặc có hoàn tiền hay lịch thanh toán.";
                var now = DateTimeOffset.UtcNow;
                machine = new RepairOrder
                {
                    Id = id, CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id,
                    DeviceModel = input.DeviceModel?.Trim() ?? "", DeviceCondition = "", CustomerRequest = "",
                    TechnicianAssessment = Clean(input.TechnicianAssessment), Notes = Clean(input.Notes),
                    ExpectedReturnAtUtc = input.ExpectedReturnAtUtc?.ToUniversalTime() ?? invoice.ExpectedReturnAtUtc,
                    Status = RepairStatus.Received, ReceivedAtUtc = now
                };
                machine.StatusHistory.Add(new RepairStatusHistory
                {
                    CompanyId = invoice.CompanyId, ToStatus = RepairStatus.Received, ChangedAtUtc = now,
                    Reason = "Tiếp nhận bổ sung máy " + machine.DeviceModel
                });
                db.RepairOrders.Add(machine);
                line = new SalesInvoiceLine
                {
                    CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id, ProductName = $"Sửa chữa {machine.DeviceModel}",
                    Sku = "DICH-VU-SUA-CHUA", Quantity = 1, UnitName = "Dịch vụ", WarrantyPeriod = "Không BH"
                };
                db.SalesInvoiceLines.Add(line);
            }
            else
            {
                if (!machines.Remove(id, out var existing))
                    return "Không xác định được máy cần chỉnh sửa. Vui lòng tải lại phiếu.";
                machine = existing;
                line = lines.FirstOrDefault(x => x.ProductName == $"Sửa chữa {machine.DeviceModel}" &&
                    x.LineTotal == machine.EstimatedCost);
                if (line != null) lines.Remove(line);
            }
            if (string.IsNullOrWhiteSpace(input.DeviceModel) || services.Any(x => x.Amount < 0 ||
                (!allowed.Contains(x.ServiceTypeId) && !machine.ServiceTypes.Any(y => y.ServiceTypeId == x.ServiceTypeId))))
                return "Kiểm tra tên máy, dịch vụ và giá dịch vụ.";
            tags.UnionWith(services.Select(x => x.ServiceTypeId));
            if (!adding && MatchesQuote(machine, services) && machine.DeviceModel == input.DeviceModel.Trim() &&
                Clean(machine.DeviceCondition) == Clean(input.DeviceCondition) &&
                Clean(machine.CustomerRequest) == Clean(input.CustomerRequest) &&
                Clean(machine.SerialNumber) == Clean(input.SerialNumber) && Clean(machine.Accessories) == Clean(input.Accessories))
                continue;
            if (!adjustment && (locked || machine.Status is RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled or RepairStatus.Stopped))
                return "Phiếu đã bàn giao, ghi sổ hoặc có hoàn tiền hay lịch thanh toán. Cần điều chỉnh riêng.";
            if (line == null) return "Không khớp dòng sửa chữa với máy. Vui lòng kiểm tra phiếu trước khi đổi giá.";
            changed = true;
            machine.DeviceModel = input.DeviceModel.Trim();
            machine.DeviceCondition = Clean(input.DeviceCondition) ?? "";
            machine.CustomerRequest = Clean(input.CustomerRequest) ?? "";
            machine.SerialNumber = Clean(input.SerialNumber);
            machine.Accessories = Clean(input.Accessories);
            machine.ConcurrencyToken = Guid.NewGuid();
            machine.EstimatedCost = services.Sum(x => x.Amount);
            line.ProductName = $"Sửa chữa {machine.DeviceModel}";
            line.Notes = Clean(input.DeviceCondition);
            line.LineTotal = line.UnitPrice = machine.EstimatedCost;
            db.RepairOrderServiceTypes.RemoveRange(machine.ServiceTypes.Where(x =>
                !services.Any(y => y.ServiceTypeId == x.ServiceTypeId)).ToArray());
            foreach (var service in services)
            {
                var link = machine.ServiceTypes.SingleOrDefault(x => x.ServiceTypeId == service.ServiceTypeId);
                if (link == null)
                {
                    link = new RepairOrderServiceType { CompanyId = invoice.CompanyId, RepairOrderId = id, ServiceTypeId = service.ServiceTypeId };
                    db.RepairOrderServiceTypes.Add(link);
                }
                link.Amount = service.Amount;
                link.Notes = Clean(service.Notes);
                link.WarrantyPeriod = Clean(service.WarrantyPeriod) ?? "3 tháng";
            }
        }
        if (machines.Count != 0) return "Không thể xóa hoặc thay thế máy đã tiếp nhận.";
        var editDiscounts = request.IntakeEdit && !adjustment && request.Discounts != null &&
            (!SameDiscounts(invoice, request) || (changed && invoice.Subtotal != invoice.Lines.Sum(x => x.LineTotal)));
        if (editDiscounts && locked) return "Không thể đổi ưu đãi trên phiếu đã ghi sổ hoặc có hoàn tiền hay lịch thanh toán.";
        if (changed || editDiscounts)
        {
            tags.UnionWith(request.Lines.SelectMany(x => x.ServiceTypeIds ?? []));
            db.SalesInvoiceServiceTypes.RemoveRange(invoice.ServiceTypes.Where(x =>
                oldTags.Contains(x.ServiceTypeId) && !tags.Contains(x.ServiceTypeId)).ToArray());
            foreach (var tag in tags.Intersect(allowed).Except(invoice.ServiceTypes.Select(x => x.ServiceTypeId)).ToArray())
                db.SalesInvoiceServiceTypes.Add(new SalesInvoiceServiceType
                    { CompanyId = invoice.CompanyId, SalesInvoiceId = invoice.Id, ServiceTypeId = tag });
            if (adjustment) return null;
            invoice.Subtotal = invoice.Lines.Sum(x => x.LineTotal);
            if (editDiscounts)
            {
                var error = await ReplaceDiscountsAsync(invoice, request, DateTimeOffset.UtcNow, ct);
                if (error != null) return error;
            }
            else invoice.TotalAmount = Math.Max(0, invoice.Subtotal - invoice.DiscountAmount + invoice.TaxAmount);
            if (invoice.TotalAmount < state.SettledAmount)
                return $"Tổng mới thấp hơn số đã thu {state.SettledAmount.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))} ₫. Hãy xử lý hoàn tiền trước.";
            invoice.PaidAmount = state.SettledAmount;
            invoice.Status = ResolveStatus(invoice.TotalAmount, state.SettledAmount);
            db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog
            {
                CompanyId = invoice.CompanyId, UserId = currentUser.UserId, EntityType = nameof(SalesInvoice),
                EntityId = invoice.Id.ToString(), Action = "RepairQuote",
                ChangesJson = JsonSerializer.Serialize(new { previous, total = invoice.TotalAmount })
            });
        }
        return !adjustment && request.ExpectedRepairTotal.HasValue && request.ExpectedRepairTotal != invoice.TotalAmount
            ? "Tổng tiền chưa khớp. Kiểm tra lại sản phẩm và khuyến mãi. Phiếu chưa được lưu." : null;
    }
}
