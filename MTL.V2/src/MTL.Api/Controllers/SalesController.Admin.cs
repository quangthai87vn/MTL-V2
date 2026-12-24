using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Catalog;
using MTL.Domain.Finance;
using MTL.Domain.Identity;
using MTL.Domain.Inventory;
using MTL.Domain.Sales;
using MTL.Infrastructure.Identity;

namespace MTL.Api.Controllers;

public sealed partial class SalesController
{
    public const string InvoiceEditPolicy = "sales.edit-existing";

    public record AdminRevision(Guid Token, string? Reason, DateTimeOffset InvoiceDate, DateTimeOffset? Expected,
        Guid? MachineId, string Stage, DateTimeOffset? Received, DateTimeOffset? Started,
        DateTimeOffset? Completed, DateTimeOffset? Delivered, string? Notes, string? PrintNotes);

    [Authorize(Roles = SystemRoles.Administrator, Policy = InvoiceEditPolicy)]
    [HttpPut("{id:guid}/admin-revision")]
    public async Task<ActionResult<SalesInvoiceDetails>> Revise(Guid id, AdminRevision input, CancellationToken ct)
    {
        if (!User.IsInRole(SystemRoles.Administrator) || currentUser.UserId is not Guid actor) return Forbid();
        var reason = Clean(input.Reason) ?? "Cập nhật phiếu qua Điều chỉnh quản trị";
        var key = GetFinancialIdempotencyKey();
        if (reason.Length > 400 || key is null || input.Notes?.Length > 2000 || input.PrintNotes?.Length > 2000)
            return BadRequest(new { message = "Kiểm tra mã yêu cầu và độ dài ghi chú." });
        var now = DateTimeOffset.UtcNow;
        if (input.InvoiceDate == default || input.InvoiceDate > now)
            return BadRequest(new { message = "Ngày lập không hợp lệ." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Guid? claimId = null;
        if (financialPayments.IsFinancialCoreWriter)
        {
            var claim = await financialPayments.BeginDocumentRequestAsync($"admin-revision:{id:N}:{actor:N}", key, input, ct);
            if (claim.IsReplay)
            {
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return await GetById(id, ct);
            }
            claimId = claim.Id;
        }
        var invoice = await db.SalesInvoices
            .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(x => x.Repairs).Include(x => x.Lines).AsSplitQuery().SingleOrDefaultAsync(ct);
        if (invoice == null || invoice.CompanyId != currentUser.CompanyId) return NotFound();
        if (await ArchivedInvoiceIds().ContainsAsync(id.ToString(), ct))
            return Conflict(new { message = "Phiếu đã lưu trữ. Hãy kiểm tra lịch sử trước khi điều chỉnh." });
        if (invoice.ConcurrencyToken != input.Token)
            return Conflict(new { message = "Phiếu đã thay đổi. Vui lòng mở lại." });
        var repair = invoice.Type == SalesInvoiceType.Repair;
        var machine = invoice.Repairs.SingleOrDefault(x => x.Id == input.MachineId);
        if (input.MachineId.HasValue && machine == null) return BadRequest();
        object Snapshot() => new {
            invoice.InvoiceDateUtc, invoice.ExpectedReturnAtUtc, invoice.DeliveredAtUtc, invoice.SalesOrderStatus,
            invoice.RepairStatus, invoice.Notes, invoice.PrintNotes,
            machines = invoice.Repairs.Select(r => new { r.Id, r.Status, r.ReceivedAtUtc, r.RepairStartedAtUtc,
                r.CompletedAtUtc, r.DeliveredAtUtc }).ToArray()
        };
        var before = Snapshot();
        var editStamp = bot == null ? null : new StaffBot.InvoiceEditStamp(invoice);
        var oldDelivery = invoice.DeliveredAtUtc;
        var wasPosted = IsRevenueEligible(invoice) && !invoice.CancelledAtUtc.HasValue;
        var reopen = input.Stage != "keep";
        if (reopen && (invoice.ReturnedAtUtc.HasValue || invoice.Status == InvoiceStatus.Refunded ||
            await db.CreditNotes.AnyAsync(c => c.SalesInvoiceId == id && c.Status == FinancialAdjustmentStatus.Posted,ct)))
            return Conflict(new { message = "Cần đối soát chứng từ hoàn tiền trước khi mở lại." });
        if (reopen && (invoice.CancelledAtUtc.HasValue || invoice.Status == InvoiceStatus.Cancelled))
        {
            if (invoice.InventoryPostedAtUtc.HasValue || invoice.RevenueRecognizedAtUtc.HasValue ||
                await db.SalesDiscountLines.AnyAsync(x=>x.SalesInvoiceId==id && x.VoucherId!=null,ct))
                return Conflict(new { message = "Cần đối soát kho, doanh thu hoặc voucher trước khi khôi phục." });
            invoice.CancelledAtUtc = null;
            invoice.Status = ResolveStatus(invoice.TotalAmount,invoice.PaidAmount);
            foreach (var other in invoice.Repairs.Where(x=>x!=machine && x.Status==RepairStatus.Cancelled))
            {
                TransitionRepairStatus(other,RepairStatus.Received,now,reason,currentUser.UserId);
                other.CompletedAtUtc=other.DeliveredAtUtc=other.RepairStartedAtUtc=null;
            }
        }
        if (repair && machine != null)
        {
            var target = input.Stage switch {
                "keep" => machine.Status, "received" => RepairStatus.Received,
                "diagnosing" => RepairStatus.Diagnosing, "quoted" => RepairStatus.Quoted,
                "approval" => RepairStatus.AwaitingCustomerApproval, "working" => RepairStatus.Repairing,
                "parts" => RepairStatus.AwaitingParts, "completed" => RepairStatus.RepairCompleted,
                "ready" => RepairStatus.AwaitingPickup, "stopped" => RepairStatus.Stopped,
                _ => (RepairStatus?)null
            };
            if (target == null || input.Received == null) return BadRequest();
            // A status correction preserves charges and receipts. Fee changes and refunds use StopRepair.
            var beforeWork = input.Stage is "received" or "diagnosing" or "quoted" or "approval";
            var finished = input.Stage is "completed" or "ready";
            var started = beforeWork ? null : input.Started?.ToUniversalTime();
            var completed = finished || !reopen ? input.Completed?.ToUniversalTime() : null;
            var delivered = !reopen && machine.DeliveredAtUtc.HasValue ? input.Delivered?.ToUniversalTime() : null;
            if ((input.Stage == "working" && started == null) || (finished && completed == null) ||
                (!reopen && machine.DeliveredAtUtc.HasValue && delivered == null) ||
                input.Received > now || started > now || completed > now || delivered > now ||
                started < input.Received || completed < (started ?? input.Received) ||
                delivered < (completed ?? started ?? input.Received))
                return BadRequest(new { message = "Kiểm tra thứ tự tiếp nhận, bắt đầu, hoàn thành và bàn giao." });
            TransitionRepairStatus(machine, target.Value, now, reason, currentUser.UserId);
            machine.ReceivedAtUtc = input.Received.Value.ToUniversalTime();
            machine.RepairStartedAtUtc = started;
            machine.CompletedAtUtc = completed;
            machine.DeliveredAtUtc = delivered;
            if (beforeWork)
            {
                machine.CustomerApprovedAtUtc = null;
                if (input.Stage == "received") machine.DiagnosedAtUtc = null;
                machine.QuotedAtUtc = input.Stage is "quoted" or "approval" ? now : null;
            }
            if (input.Stage == "working") machine.CustomerApprovedAtUtc = started;
            machine.UpdatedAtUtc = now;
            machine.ConcurrencyToken = Guid.NewGuid();
            if (reopen) invoice.RepairStatus = ResolveAggregateRepairStatus(invoice.Repairs);
            if (wasPosted && (reopen || oldDelivery.HasValue && db.Entry(machine).Property(x=>x.DeliveredAtUtc).OriginalValue != delivered))
                invoice.DeliveredAtUtc = reopen ? null : invoice.Repairs.Max(r => r.DeliveredAtUtc);
        }
        else if (!repair && input.Stage == "pending" && invoice.SalesOrderStatus is SalesOrderStatus.Delivered or SalesOrderStatus.Cancelled)
        {
            TransitionSalesStatus(invoice, SalesOrderStatus.Confirmed, now, reason);
            invoice.DeliveredAtUtc = null;
        }
        else if (reopen) return BadRequest();
        else if (!repair && oldDelivery.HasValue)
        {
            if (input.Delivered == null || input.Delivered > now) return BadRequest(new { message = "Kiểm tra ngày giao hàng." });
            invoice.DeliveredAtUtc = input.Delivered.Value.ToUniversalTime();
        }
        if (invoice.DeliveredAtUtc < input.InvoiceDate)
            return BadRequest(new { message = "Ngày lập phải trước hoặc bằng ngày giao." });
        invoice.InvoiceDateUtc = input.InvoiceDate.ToUniversalTime();
        invoice.Notes = Clean(input.Notes);
        invoice.PrintNotes = Clean(input.PrintNotes);
        if (repair && invoice.ExpectedReturnAtUtc != input.Expected?.ToUniversalTime())
        {
            invoice.ExpectedReturnAtUtc = input.Expected?.ToUniversalTime();
            foreach (var r in invoice.Repairs) r.ExpectedReturnAtUtc = invoice.ExpectedReturnAtUtc;
        }
        if (!reopen && JsonSerializer.Serialize(before) == JsonSerializer.Serialize(Snapshot()))
            return BadRequest(new { message = "Chưa có thay đổi trên phiếu." });
        if (wasPosted && (reopen || oldDelivery != invoice.DeliveredAtUtc))
        {
            if (!financialPayments.IsFinancialCoreWriter || revenueRecognition == null ||
                await NetTotalAsync(invoice,ct) != invoice.TotalAmount)
                return Conflict(new { message = "Cần đối soát sổ doanh thu hoặc phiếu hoàn trước khi đổi bàn giao." });
            var events = await db.RevenueEvents.Where(e => e.SalesInvoiceId == id &&
                e.Status == FinancialRecordStatus.Posted && e.EventType != RevenueEventType.Reversal).ToListAsync(ct);
            foreach (var e in events)
            {
                var cmd = new ReverseRevenueCommand(e.Id, e.RevenueDateUtc, reason);
                await revenueRecognition.ReverseAsync(BuildFinancialCommandContext(invoice,"admin-reopen",
                    $"{key}:{e.Id:N}",e.RevenueDateUtc,cmd),cmd,ct);
            }
            invoice.RevenueRecognizedAtUtc = null;
            if (reopen)
            {
                var error = await UndoIssue(invoice, now, reason, ct);
                if (error != null) return Conflict(new { message = error });
                invoice.InventoryPostedAtUtc = null;
            }
            await db.SaveChangesAsync(ct);
            if (!reopen && invoice.DeliveredAtUtc is {} date)
            {
                if (repair) await RecognizeRepairRevenueAsync(invoice,date,key,ct);
                else await RecognizeSaleRevenueAsync(invoice,date,key,ct);
            }
            if (invoice.CustomerId is Guid customerId && await db.Customers.SingleOrDefaultAsync(c=>c.Id==customerId,ct) is {} customer)
            {
                if (reopen) customer.TotalSpent = Math.Max(0,customer.TotalSpent-invoice.TotalAmount);
                customer.LastPurchaseAtUtc = await db.SalesInvoices.Where(x=>x.CustomerId==customerId &&
                    x.CancelledAtUtc==null && x.ReturnedAtUtc==null).MaxAsync(x=>x.DeliveredAtUtc,ct);
            }
        }
        invoice.ConcurrencyToken = Guid.NewGuid();
        invoice.UpdatedAtUtc = now;
        db.AuditLogs.Add(new MTL.Domain.Auditing.AuditLog {
            CompanyId=invoice.CompanyId, EntityType=nameof(SalesInvoice), EntityId=id.ToString(),
            UserId=currentUser.UserId, Action="AdminRevision",
            ChangesJson=JsonSerializer.Serialize(new {reason,before,after=Snapshot()})
        });
        await db.SaveChangesAsync(ct);
        if (claimId is Guid pending) await financialPayments.CompleteDocumentRequestAsync(pending, id, ct);
        if (bot != null && editStamp?.Change(invoice) != null)
            await bot.Edited(invoice, invoice.ConcurrencyToken.ToString("N"), StaffBot.EditCategory.Admin, ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await GetById(id,ct);
    }

    private async Task<string?> UndoIssue(SalesInvoice invoice, DateTimeOffset now, string reason, CancellationToken ct)
    {
        var movements = await db.StockMovements.Where(x=>x.ReferenceId==invoice.Id && x.ReferenceType==nameof(SalesInvoice)
            && (x.Type==StockMovementType.Sale || x.Type==StockMovementType.ReturnIn))
            .GroupBy(x=>x.ProductId).Select(g=>new { Id=g.Key, Quantity=-g.Sum(x=>x.Quantity) }).ToListAsync(ct);
        if (invoice.InventoryPostedAtUtc.HasValue)
        {
            var tracked = invoice.Lines.Where(x=>x.ProductId.HasValue).Select(x=>x.ProductId!.Value).Distinct().ToArray();
            var issued = movements.Where(x=>x.Quantity>0).Select(x=>x.Id).ToArray();
            if (await db.Products.AnyAsync(x=>tracked.Contains(x.Id) && x.TrackInventory && !issued.Contains(x.Id),ct))
                return "Không tìm thấy lịch sử xuất kho tương ứng. Cần đối soát trước khi mở lại.";
        }
        foreach(var item in movements.OrderBy(x=>x.Id))
        {
            if(item.Quantity==0) continue;
            var product=await db.Products.FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {item.Id} FOR UPDATE").SingleAsync(ct);
            if(item.Quantity<0 || invoice.Lines.Where(l=>l.ProductId==item.Id).Sum(l=>l.Quantity)!=item.Quantity)
                return "Số lượng đã xuất không khớp. Vui lòng đối soát kho.";
            product.StockQuantity+=item.Quantity;
            product.Availability=ProductAvailability.InStock;
            product.ConcurrencyToken=Guid.NewGuid();
            db.StockMovements.Add(new StockMovement { CompanyId=invoice.CompanyId,ProductId=item.Id,
                Type=StockMovementType.ReturnIn,Quantity=item.Quantity,UnitCost=product.CostPrice,
                ReferenceType=nameof(SalesInvoice),ReferenceId=invoice.Id,Notes=reason,OccurredAtUtc=now });
            foreach(var line in invoice.Lines.Where(l=>l.ProductId==item.Id))
            {
                var serials=await db.ProductSerials.Where(x=>x.SalesInvoiceLineId==line.Id).ToListAsync(ct);
                if(serials.Count!=DeserializeSerialNumbers(line.SerialNumbersJson).Count ||
                    serials.Any(x=>x.Status!=ProductSerialStatus.Sold)) return "Serial không khớp, cần đối soát kho.";
                foreach(var serial in serials)
                {
                    serial.Status=ProductSerialStatus.InStock;
                    serial.SalesInvoiceLineId=null;
                    serial.SoldAtUtc=null;
                }
                line.SerialNumbersJson=null;
            }
        }
        return null;
    }
}
