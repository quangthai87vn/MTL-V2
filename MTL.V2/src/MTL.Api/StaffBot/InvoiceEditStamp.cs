using MTL.Domain.Sales;

namespace MTL.Api.StaffBot;

// In memory only. Compare business fields, not the audit clock, row IDs or the order
// of EF collections. Some legacy clients replace the same rows on each save.
internal sealed class InvoiceEditStamp
{
    private readonly object header;
    private readonly object notes;
    private readonly HashSet<(object, int)> details;
    private readonly HashSet<(object, int)> payments;
    public decimal Paid { get; }

    private static HashSet<(object, int)> Bag(IEnumerable<object> values) =>
        values.GroupBy(v => v).Select(g => (g.Key, g.Count())).ToHashSet();

    public InvoiceEditStamp(SalesInvoice i)
    {
        Paid = i.PaidAmount;
        header = new {
            i.CustomerId, i.CustomerName, i.CustomerEmail, i.CustomerPhone, i.CustomerAddress,
            i.InvoiceDateUtc, i.ExpectedReturnAtUtc, i.PaymentDueDateUtc, i.SalesOrderStatus, i.RepairStatus,
            i.IsInstallment, i.InstallmentProvider, i.InstallmentReference, i.InstallmentPaymentAccountId,
            i.Subtotal, i.DiscountAmount, i.TaxAmount, i.TotalAmount, i.DeliveredAtUtc, i.CancelledAtUtc
        };
        notes = new { i.Notes, i.PrintNotes };
        var items = new List<object>();
        items.AddRange(i.Lines.Where(l => !l.IsDeleted).Select(l => new {
            l.ProductId, l.ProductName, l.Sku, l.UnitName, l.Quantity, l.UnitPrice, l.DiscountAmount,
            l.WarrantyPeriod, l.SerialNumbersJson, l.Notes
        }));
        items.AddRange(i.Discounts.Where(d => !d.IsDeleted).Select(d => new {
            d.Source, d.PromotionId, d.VoucherId, d.Amount, d.Code, d.Name
        }));
        items.AddRange(i.ServiceTypes.Where(s => !s.IsDeleted).Select(s => new { s.ServiceTypeId }));
        foreach (var r in i.Repairs.Where(r => !r.IsDeleted))
        {
            var machine = new {
                r.DeviceModel, r.SerialNumber, r.CustomerRequest, r.DeviceCondition, r.TechnicianAssessment,
                r.Accessories, r.ExpectedReturnAtUtc, r.EstimatedCost, r.Status, r.Notes, r.ReceivedAtUtc,
                r.RepairStartedAtUtc, r.CompletedAtUtc, r.DeliveredAtUtc
            };
            items.Add(machine);
            items.AddRange(r.ServiceTypes.Where(s => !s.IsDeleted).Select(s => new {
                machine, s.ServiceTypeId, s.WarrantyPeriod, s.Amount, s.Notes
            }));
        }
        details = Bag(items);
        payments = Bag(i.Payments.Where(p => !p.IsDeleted).Select(p => new {
            p.Method, p.PaymentAccountId, p.PaidAtUtc, p.Amount, p.IsScheduled, p.Reference, p.Notes
        }));
    }

    public EditCategory? Change(SalesInvoice invoice)
    {
        var next = new InvoiceEditStamp(invoice);
        if (!header.Equals(next.header) || !details.SetEquals(next.details)) return EditCategory.Document;
        if (Paid != next.Paid || !payments.SetEquals(next.payments)) return EditCategory.Payment;
        return notes.Equals(next.notes) ? null : EditCategory.Note;
    }
}
