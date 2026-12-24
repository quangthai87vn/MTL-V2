using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MTL.Application.Financial;
using MTL.Domain.Finance;
using MTL.Domain.Integrations;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;
using Config = MTL.Domain.Integrations.StaffBot;

namespace MTL.Api.StaffBot;

// Only called inside the document's transaction, after payment posting. No outbound HTTP.
public sealed class BotOutbox(AppDbContext db, ICurrentUser user, IFinancialDocumentPaymentGateway gateway,
    IDataProtectionProvider keys)
{
    public static IDataProtector PayloadKey(IDataProtectionProvider keys, Guid company) =>
        keys.CreateProtector("MTL.StaffBot.document.v1", company.ToString("N"));

    async Task<Config?> Target(string kind, CancellationToken ct)
    {
        var config = await db.StaffBots.AsNoTracking().SingleOrDefaultAsync(b =>
            b.CompanyId == user.CompanyId && b.Enabled && b.Tested && b.Chat != null, ct);
        return config?.Options.Allows(kind) == true ? config : null;
    }

    async Task<string> Staff(Guid? id, CancellationToken ct) => id.HasValue ?
        await db.Users.Where(u => u.CompanyId == user.CompanyId && u.Id == id).Select(u => u.FullName)
            .FirstOrDefaultAsync(ct) ?? "" : "";

    static BotSource Source(FinancialDocumentPaymentItem item) => new(
        item.Method == FinancialPaymentMethod.Cash ? "Tiền mặt" :
        !string.IsNullOrWhiteSpace(item.BankName) ? item.BankName : item.FinancialAccountName ?? "Chuyển khoản",
        item.Amount, item.EffectiveAtUtc);

    public async Task Trade(TradeInReceipt receipt, CancellationToken ct)
    {
        if (receipt.Status != TradeInReceiptStatus.Completed || receipt.CompanyId != user.CompanyId) return;
        var b = await Target("Trade", ct);
        if (b == null) return;
        var position = await gateway.GetTradeInAsync(receipt.Id, ct);
        var goods = await db.TradeInReceiptLines.Where(l => l.TradeInReceiptId == receipt.Id)
            .Select(l => l.ProductName).ToArrayAsync(ct);
        await Add(b, new(receipt.Id, "Trade", receipt.Number, await Staff(user.UserId, ct),
            receipt.SellerName, receipt.SellerPhone, receipt.ReceivedAtUtc, receipt.ReceivedAtUtc, null,
            receipt.TotalAmount, 0, 0, 0, position.Payments.Where(p => !p.IsScheduled && !p.IsRefund)
                .Select(Source).ToArray(), goods, [], 0), "", ct);
    }

    public async Task Invoice(SalesInvoice invoice, string kind, CancellationToken ct,
        FinancialDocumentPaymentState? before = null, IEnumerable<Guid>? selection = null,
        DateTimeOffset? effective = null, decimal? net = null, Guid? legacyPayment = null)
    {
        if (invoice.CompanyId != user.CompanyId || invoice.SalesOrderStatus == SalesOrderStatus.Draft ||
            invoice.Status == InvoiceStatus.Draft && invoice.SalesOrderStatus != SalesOrderStatus.Confirmed) return;
        var b = await Target(kind, ct);
        if (b == null) return;
        var id = invoice.Id;
        var state = gateway.IsFinancialCoreWriter ? await gateway.GetSalesAsync(id, ct) :
            new FinancialDocumentPaymentState(invoice.PaidAmount, 0, await db.SalesPayments.AsNoTracking()
                .Where(p => p.SalesInvoiceId == id && !p.IsScheduled)
                .Select(p => new FinancialDocumentPaymentItem(p.Id, p.Method == PaymentMethod.Cash ?
                    FinancialPaymentMethod.Cash : FinancialPaymentMethod.BankTransfer,
                    p.PaymentAccountId, p.PaymentAccount == null ? null : p.PaymentAccount.Name,
                    p.Amount, p.PaidAtUtc, false, null, null, false)).ToListAsync(ct));
        var prior = before?.Items.Select(p => p.Id).ToHashSet() ?? [];
        var actual = state.Items.Where(p => !p.IsScheduled && !p.IsRefund).ToArray();
        var parts = actual.Where(p => !prior.Contains(p.Id) && (legacyPayment == null || legacyPayment == p.Id)
            && kind is not ("Cancel" or "Ready")).ToArray();
        if (kind == "Payment" && parts.Length == 0) return;
        var certain = parts.Select(x => x.Id).Distinct().Order().ToArray();
        var suffix = kind == "Payment" ? string.Join(",", certain) : "";
        var at = effective ?? (kind == "Payment" ? parts.Max(p => p.EffectiveAtUtc) : DateTimeOffset.UtcNow);
        var repairs = invoice.Type == SalesInvoiceType.Repair ?
            await db.RepairOrders.AsNoTracking().Where(r => r.SalesInvoiceId == id)
                .Include(r => r.ServiceTypes).ThenInclude(t => t.ServiceType).OrderBy(r => r.CreatedAtUtc).ToListAsync(ct) : [];
        var chosen = selection?.ToHashSet();
        var machines = new List<BotMachine>();
        foreach (var r in repairs.Where(r => chosen == null || chosen.Contains(r.Id)))
            machines.Add(new(r.DeviceModel, kind == "Intake" ? r.CustomerRequest : null,
                kind == "Intake" ? r.Accessories : null,
                r.ServiceTypes.Select(t => t.ServiceType.Name).ToArray(),
                kind == "Ready" ? await Staff(r.TechnicianUserId ?? r.AssignedTechnicianId, ct) : null));
        if (kind is "Ready" or "Pickup")
        {
            if (chosen == null || machines.Count == 0) return;
            suffix = string.Join(",", chosen.Order());
        }
        var held = repairs.Count(r => r.Status is not (RepairStatus.Delivered or RepairStatus.Returned or RepairStatus.Cancelled));
        var lines = kind == "Sale" ? await db.SalesInvoiceLines.Where(l => l.SalesInvoiceId == id)
            .Select(l => new { l.ProductName, l.Quantity }).ToListAsync(ct) : [];
        var ids = actual.Select(p => p.Id).ToArray();
        var deposits = ids.Length == 0 ? [] : await db.FinancialPayments
            .Where(p => ids.Contains(p.Id) && p.Purpose == FinancialPaymentPurpose.Deposit)
            .Select(p => p.Id).ToListAsync(ct);
        var deposit = parts.Where(p => deposits.Contains(p.Id)).Sum(p => p.Amount);
        var previousDeposit = actual.Where(p => deposits.Contains(p.Id) && !certain.Contains(p.Id)).Sum(p => p.Amount);
        await Add(b, new(id, kind, invoice.Number, await Staff(user.UserId, ct), invoice.CustomerName,
            invoice.CustomerPhone, invoice.InvoiceDateUtc, at, invoice.ExpectedReturnAtUtc, net ?? invoice.TotalAmount,
            invoice.DiscountAmount, state.SettledAmount, before?.SettledAmount ?? state.SettledAmount - parts.Sum(s => s.Amount),
            parts.Select(Source).ToArray(), lines.Select(l => l.Quantity == 1 ? l.ProductName : $"{l.Quantity:0.##} × {l.ProductName}").ToArray(),
            machines.ToArray(), held, deposit, kind is "Pickup" or "Payment" ? previousDeposit : 0), suffix, ct);
    }

    // A single successful edit, identified by its command claim or committed document revision.
    // No historical payments are treated as fresh cash and no free-text fields are copied.
    public async Task Edited(SalesInvoice invoice, string revision, EditCategory edit, CancellationToken ct,
        decimal? beforePaid = null)
    {
        if (invoice.CompanyId != user.CompanyId || invoice.SalesOrderStatus == SalesOrderStatus.Draft ||
            invoice.Status == InvoiceStatus.Draft && invoice.SalesOrderStatus != SalesOrderStatus.Confirmed) return;
        var b = await Target("Edit", ct);
        if (b == null) return;
        var actor = b.Options.Staff ? BotSnapshot.Clean(await Staff(user.UserId, ct)) : "";
        await Add(b, new(invoice.Id, "Edit", invoice.Number, actor, null, null,
            invoice.InvoiceDateUtc, DateTimeOffset.UtcNow, null, invoice.TotalAmount, 0,
            edit == EditCategory.Payment ? invoice.PaidAmount : 0, beforePaid ?? 0,
            [], [], [], 0, Edit: edit), revision, ct);
    }

    async Task Add(Config b, BotSnapshot snapshot, string suffix, CancellationToken ct)
    {
        // Keep the unique index key bounded even for a large batch of devices.
        if (suffix.Length > 512)
            suffix = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(suffix)));
        var key = $"{snapshot.Kind}:{snapshot.Id:N}:{suffix}";
        var payload = PayloadKey(keys, b.CompanyId).Protect(JsonSerializer.Serialize(new BotPayload(snapshot.Filter(b.Options), b.Options)));
        var now = DateTimeOffset.UtcNow;
        // Idempotency is enforced by PostgreSQL, including concurrent retries. A conflict must not roll back the invoice.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "BotMessages"
            ("CompanyId","Destination","DocumentId","EventKey","Kind","Number","Actor","GroupName","Payload","Status","Attempts","Created","Due")
            VALUES ({b.CompanyId},{b.Destination},{snapshot.Id},{key},{snapshot.Kind},{snapshot.Number},{snapshot.Actor},
                {b.GroupName!},{payload},'Pending',0,{now},{now})
            ON CONFLICT ("CompanyId","EventKey") DO NOTHING
            """, ct);
    }
}
