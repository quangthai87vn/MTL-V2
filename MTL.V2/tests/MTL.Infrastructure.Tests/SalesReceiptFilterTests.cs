using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Finance;
using MTL.Domain.Sales;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    [PostgresFact]
    public Task SalesReceiptFilters_Core() => VerifyReceiptFiltersAsync(core: true);

    [PostgresFact]
    public Task SalesReceiptFilters_Legacy() => VerifyReceiptFiltersAsync(core: false);

    private static async Task VerifyReceiptFiltersAsync(bool core)
    {
        var seed = await ResetDatabaseAsync();
        await using var db = CreateContext(seed);
        var services = CreateServices(db, seed);
        var api = new SalesController(db, new TestCurrentUser(seed.CompanyId, seed.ActorUserId),
            new TestLegacyFinancialWriteGuard(), core
                ? CreateCoreGateway(db, seed, services.Payment)
                : new TestFinancialDocumentPaymentGateway(), services.Revenue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var mb = await db.PaymentAccounts.SingleAsync(a => a.Id == seed.BankAccountId);
        mb.BankName = "Ngân hàng TMCP Quân Đội";
        mb.IsActive = false; // Historical transfers must still be findable.
        var other = new PaymentAccount { CompanyId = seed.CompanyId, Name = "Bank 2", BankName = "ACB" };
        var unknown = new PaymentAccount { CompanyId = seed.CompanyId, Name = "Không rõ" };
        var mbAlias = new PaymentAccount { CompanyId = seed.CompanyId, Name = " MB Bank " };
        db.PaymentAccounts.AddRange(other, unknown, mbAlias);

        SalesInvoice Invoice(string number)
        {
            var row = new SalesInvoice
            {
                CompanyId = seed.CompanyId, Number = number, TotalAmount = 1_000_000m,
                Status = InvoiceStatus.Confirmed, CustomerId = seed.CustomerId
            };
            db.SalesInvoices.Add(row);
            return row;
        }
        void Add(SalesInvoice row, Guid? bank, PaymentStatus status = PaymentStatus.Posted, bool reversed = false)
        {
            if (!core)
            {
                db.SalesPayments.Add(new SalesPayment
                {
                    CompanyId = seed.CompanyId, SalesInvoiceId = row.Id, Amount = 100_000m,
                    Method = bank.HasValue ? PaymentMethod.BankTransfer : PaymentMethod.Cash,
                    PaymentAccountId = bank
                });
                return;
            }
            var payment = new Payment
            {
                CompanyId = seed.CompanyId, Number = Guid.NewGuid().ToString("N"), Amount = 100_000m,
                Method = bank.HasValue ? FinancialPaymentMethod.BankTransfer : FinancialPaymentMethod.Cash,
                FinancialAccountId = bank ?? seed.CashAccountId, Status = status, PostedAtUtc = EffectiveAtUtc
            };
            db.FinancialPayments.Add(payment);
            var allocation = new PaymentSalesAllocation
            {
                CompanyId = seed.CompanyId, SalesInvoiceId = row.Id, PaymentId = payment.Id, Amount = payment.Amount
            };
            db.PaymentSalesAllocations.Add(allocation);
            if (reversed)
                db.PaymentSalesAllocations.Add(new PaymentSalesAllocation
                {
                    CompanyId = seed.CompanyId, SalesInvoiceId = row.Id, PaymentId = payment.Id,
                    Amount = payment.Amount, ReversalOfAllocationId = allocation.Id
                });
        }
        var mixed = Invoice("A");
        Add(mixed, mb.Id);
        Add(mixed, null);
        mixed.TotalAmount = 200_000m;
        if (!core) mixed.PaidAmount = mixed.TotalAmount;
        var twoBanks = Invoice("B");
        Add(twoBanks, mbAlias.Id);
        Add(twoBanks, other.Id);
        var repeated = Invoice("C");
        Add(repeated, mb.Id);
        Add(repeated, mb.Id);
        Add(Invoice("D"), unknown.Id);
        var cancelled = Invoice("E");
        cancelled.Status = InvoiceStatus.Cancelled;
        Add(cancelled, mb.Id);
        var returned = Invoice("F");
        returned.SalesOrderStatus = SalesOrderStatus.Returned;
        Add(returned, other.Id);
        var refunded = Invoice("G");
        refunded.Status = InvoiceStatus.Refunded;
        Add(refunded, null);
        var planned = await db.SalesInvoices.SingleAsync(i => i.Id == seed.InvoiceId);
        planned.InstallmentPaymentAccountId = mb.Id;
        if (core)
        {
            db.PaymentSchedules.Add(new PaymentSchedule
            {
                CompanyId = seed.CompanyId, SalesInvoiceId = planned.Id, CustomerId = seed.CustomerId,
                ExpectedAmount = 15_000m, ExpectedAtUtc = EffectiveAtUtc.AddDays(1), ExpectedFinancialAccountId = mb.Id
            });
            Add(repeated, null, PaymentStatus.Reversed);
            Add(repeated, other.Id, PaymentStatus.Failed);
            Add(repeated, other.Id, reversed: true);
        }
        else
        {
            db.SalesPayments.Add(new SalesPayment
            {
                CompanyId = seed.CompanyId, SalesInvoiceId = planned.Id, PaymentAccountId = mb.Id,
                Amount = 15_000m, Method = PaymentMethod.BankTransfer, IsScheduled = true
            });
        }
        await db.SaveChangesAsync();

        async Task<PagedResult<SalesInvoiceListItem>> List(string? method, Guid? accountId = null, int size = 25, int page = 1,
            bool outstandingOnly = false)
        {
            var result = await api.GetAll(null, null, null, null, null, null, method, null, accountId,
                page: page, pageSize: size, outstandingOnly: outstandingOnly);
            return Assert.IsType<PagedResult<SalesInvoiceListItem>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        }
        async Task<string> Codes(string? method, Guid? accountId = null) =>
            string.Concat((await List(method, accountId)).Items.Select(i => i.Number).Order());

        Assert.Equal("A", await Codes("cash"));
        Assert.Equal("ABCD", await Codes("bank"));
        Assert.Equal("ABC", await Codes("mbbank"));
        Assert.Equal("B", await Codes("other-bank"));
        Assert.Equal("A", await Codes("mixed"));
        Assert.Equal("AB", await Codes("combined"));
        Assert.Equal("AC", await Codes(null, mb.Id));
        Assert.Equal(planned.Number, await Codes("unallocated"));
        var outstanding = await List("mbbank", outstandingOnly: true);
        Assert.Equal(2, outstanding.Total);
        Assert.Equal("BC", string.Concat(outstanding.Items.Select(i => i.Number).Order()));
        Assert.Equal("C", Assert.Single((await List("mbbank", mb.Id, outstandingOnly: true)).Items).Number);
        var page1 = await List("mbbank", size: 1);
        var page2 = await List("mbbank", size: 1, page: 2);
        Assert.Equal(3, page1.Total);
        Assert.Equal(page1.Total, page2.Total);
        Assert.NotEqual(Assert.Single(page1.Items).Id, Assert.Single(page2.Items).Id);
    }
}
