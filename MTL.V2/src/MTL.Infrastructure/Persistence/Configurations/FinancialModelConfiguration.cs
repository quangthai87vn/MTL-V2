using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MTL.Domain.Common;
using MTL.Domain.Crm;
using MTL.Domain.Finance;
using MTL.Domain.Purchasing;
using MTL.Domain.Sales;
using MTL.Domain.TradeIns;

namespace MTL.Infrastructure.Persistence;

internal static class FinancialModelConfiguration
{
    private const string ActiveRowFilter = "\"IsDeleted\" = false";

    internal static void ConfigureFinancialModel(this ModelBuilder builder, AppDbContext context)
    {
        ConfigureExistingPrincipals(builder);
        ConfigurePayment(builder, context);
        ConfigureAllocations(builder, context);
        ConfigurePaymentSchedule(builder, context);
        ConfigurePaymentRefund(builder, context);
        ConfigureLedger(builder, context);
        ConfigureInternalTransfer(builder, context);
        ConfigureRevenueEvent(builder, context);
        ConfigureFinancialPeriod(builder, context);
        ConfigureDailyCashClosing(builder, context);
        ConfigureIdempotency(builder, context);
        ConfigureCreditNote(builder, context);
        ConfigureWriteOff(builder, context);
        ConfigureDocumentOffset(builder, context);
        ConfigureFinanceReceivable(builder, context);
        ConfigureFinanceDisbursement(builder, context);
        ConfigureLegacyFinancialDecision(builder, context);
    }

    private static void ConfigureExistingPrincipals(ModelBuilder builder)
    {
        builder.Entity<Customer>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<Supplier>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<InstallmentProvider>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<SalesInvoice>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<PurchaseInvoice>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<TradeInReceipt>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<RepairOrder>().HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Entity<RepairOrder>().HasAlternateKey(x => new { x.CompanyId, x.SalesInvoiceId, x.Id });

        builder.Entity<PaymentAccount>(entity =>
        {
            entity.HasAlternateKey(x => new { x.CompanyId, x.Id });
            entity.Property(x => x.Code).HasMaxLength(80);
            entity.Property(x => x.AccountType).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.OpeningBalance).HasPrecision(18, 2);
            entity.Property(x => x.ReconciliationReference).HasMaxLength(250);
            entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
            entity.HasIndex(x => new { x.CompanyId, x.Code })
                .IsUnique()
                .HasFilter("\"Code\" IS NOT NULL AND \"IsDeleted\" = false");
        });
    }

    private static void ConfigurePayment(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<Payment>(builder, context, "Payments");

        entity.Property(x => x.Number).HasMaxLength(80);
        ConfigureEnum(entity.Property(x => x.Kind));
        ConfigureEnum(entity.Property(x => x.Direction));
        ConfigureEnum(entity.Property(x => x.BusinessSource));
        ConfigureEnum(entity.Property(x => x.Purpose));
        ConfigureEnum(entity.Property(x => x.Method));
        ConfigureEnum(entity.Property(x => x.Status));
        ConfigureEnum(entity.Property(x => x.PartyKind));
        ConfigureEnum(entity.Property(x => x.DataQualityStatus));
        ConfigureMoney(entity.Property(x => x.Amount));
        entity.Property(x => x.Currency).HasMaxLength(3);
        entity.Property(x => x.CounterpartyName).HasMaxLength(300);
        entity.Property(x => x.BankReference).HasMaxLength(250);
        entity.Property(x => x.CorrelationId).HasMaxLength(150);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();

        entity.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.FinancialAccountId, x.PaidAtUtc });
        entity.HasIndex(x => new { x.CompanyId, x.Status, x.PostedAtUtc });
        entity.HasIndex(x => new { x.CompanyId, x.CorrelationId })
            .HasFilter("\"CorrelationId\" IS NOT NULL AND \"IsDeleted\" = false");

        entity.HasOne(x => x.Customer)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.CustomerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.Supplier)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SupplierId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinanceProvider)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinanceProviderId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfPayment)
            .WithOne(x => x.ReversedByPayment)
            .HasForeignKey<Payment>(x => new { x.CompanyId, x.ReversalOfPaymentId })
            .HasPrincipalKey<Payment>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("Payments", table =>
        {
            table.HasCheckConstraint("CK_Payments_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_Payments_Party",
                "(\"PartyKind\" = 'Customer' AND \"CustomerId\" IS NOT NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NULL) OR " +
                "(\"PartyKind\" = 'Supplier' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NOT NULL AND \"FinanceProviderId\" IS NULL) OR " +
                "(\"PartyKind\" = 'FinanceProvider' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NOT NULL) OR " +
                "(\"PartyKind\" = 'Other' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NULL)");
            table.HasCheckConstraint(
                "CK_Payments_Reversal_NotSelf",
                "\"ReversalOfPaymentId\" IS NULL OR \"ReversalOfPaymentId\" <> \"Id\"");
        });
    }

    private static void ConfigureAllocations(ModelBuilder builder, AppDbContext context)
    {
        var sales = ConfigureCompanyEntity<PaymentSalesAllocation>(builder, context, "PaymentSalesAllocations");
        sales.HasAlternateKey(x => new { x.CompanyId, x.SalesInvoiceId, x.Id });
        ConfigureMoney(sales.Property(x => x.Amount));
        ConfigureEnum(sales.Property(x => x.Purpose));
        ConfigureEnum(sales.Property(x => x.Status));
        sales.HasIndex(x => new { x.CompanyId, x.PaymentId });
        sales.HasIndex(x => new { x.CompanyId, x.SalesInvoiceId, x.Status });
        sales.HasOne(x => x.Payment)
            .WithMany(x => x.SalesAllocations)
            .HasForeignKey(x => new { x.CompanyId, x.PaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        sales.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        sales.HasOne(x => x.ReversalOfAllocation)
            .WithOne(x => x.ReversedByAllocation)
            .HasForeignKey<PaymentSalesAllocation>(x => new { x.CompanyId, x.ReversalOfAllocationId })
            .HasPrincipalKey<PaymentSalesAllocation>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        sales.ToTable("PaymentSalesAllocations", table =>
        {
            table.HasCheckConstraint("CK_PaymentSalesAllocations_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_PaymentSalesAllocations_Reversal_NotSelf",
                "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
        });

        var purchase = ConfigureCompanyEntity<PaymentPurchaseAllocation>(builder, context, "PaymentPurchaseAllocations");
        ConfigureMoney(purchase.Property(x => x.Amount));
        ConfigureEnum(purchase.Property(x => x.Purpose));
        ConfigureEnum(purchase.Property(x => x.Status));
        purchase.HasIndex(x => new { x.CompanyId, x.PaymentId });
        purchase.HasIndex(x => new { x.CompanyId, x.PurchaseInvoiceId, x.Status });
        purchase.HasOne(x => x.Payment)
            .WithMany(x => x.PurchaseAllocations)
            .HasForeignKey(x => new { x.CompanyId, x.PaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        purchase.HasOne(x => x.PurchaseInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.PurchaseInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        purchase.HasOne(x => x.ReversalOfAllocation)
            .WithOne(x => x.ReversedByAllocation)
            .HasForeignKey<PaymentPurchaseAllocation>(x => new { x.CompanyId, x.ReversalOfAllocationId })
            .HasPrincipalKey<PaymentPurchaseAllocation>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        purchase.ToTable("PaymentPurchaseAllocations", table =>
        {
            table.HasCheckConstraint("CK_PaymentPurchaseAllocations_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_PaymentPurchaseAllocations_Reversal_NotSelf",
                "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
        });

        var tradeIn = ConfigureCompanyEntity<PaymentTradeInAllocation>(builder, context, "PaymentTradeInAllocations");
        ConfigureMoney(tradeIn.Property(x => x.Amount));
        ConfigureEnum(tradeIn.Property(x => x.Purpose));
        ConfigureEnum(tradeIn.Property(x => x.Status));
        tradeIn.HasIndex(x => new { x.CompanyId, x.PaymentId });
        tradeIn.HasIndex(x => new { x.CompanyId, x.TradeInReceiptId, x.Status });
        tradeIn.HasOne(x => x.Payment)
            .WithMany(x => x.TradeInAllocations)
            .HasForeignKey(x => new { x.CompanyId, x.PaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        tradeIn.HasOne(x => x.TradeInReceipt)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.TradeInReceiptId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        tradeIn.HasOne(x => x.ReversalOfAllocation)
            .WithOne(x => x.ReversedByAllocation)
            .HasForeignKey<PaymentTradeInAllocation>(x => new { x.CompanyId, x.ReversalOfAllocationId })
            .HasPrincipalKey<PaymentTradeInAllocation>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        tradeIn.ToTable("PaymentTradeInAllocations", table =>
        {
            table.HasCheckConstraint("CK_PaymentTradeInAllocations_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_PaymentTradeInAllocations_Reversal_NotSelf",
                "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
        });

        var repair = ConfigureCompanyEntity<PaymentRepairAllocationDetail>(builder, context, "PaymentRepairAllocationDetails");
        ConfigureMoney(repair.Property(x => x.Amount));
        repair.HasIndex(x => new { x.CompanyId, x.PaymentSalesAllocationId });
        repair.HasIndex(x => new { x.CompanyId, x.RepairOrderId });
        repair.HasOne(x => x.PaymentSalesAllocation)
            .WithMany(x => x.RepairDetails)
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId, x.PaymentSalesAllocationId })
            .HasPrincipalKey(x => new { x.CompanyId, x.SalesInvoiceId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        repair.HasOne(x => x.RepairOrder)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId, x.RepairOrderId })
            .HasPrincipalKey(x => new { x.CompanyId, x.SalesInvoiceId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        repair.ToTable("PaymentRepairAllocationDetails", table =>
            table.HasCheckConstraint("CK_PaymentRepairAllocationDetails_Amount_Positive", "\"Amount\" > 0"));
    }

    private static void ConfigurePaymentSchedule(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<PaymentSchedule>(builder, context, "PaymentSchedules");
        ConfigureEnum(entity.Property(x => x.PayerKind));
        ConfigureEnum(entity.Property(x => x.Purpose));
        ConfigureEnum(entity.Property(x => x.ExpectedMethod));
        ConfigureEnum(entity.Property(x => x.Status));
        ConfigureMoney(entity.Property(x => x.ExpectedAmount));
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.SalesInvoiceId, x.ExpectedAtUtc });
        entity.HasIndex(x => new { x.CompanyId, x.Status, x.ExpectedAtUtc });

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.Customer)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.CustomerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinanceProvider)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinanceProviderId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ExpectedFinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.ExpectedFinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ActualPayment)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.ActualPaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("PaymentSchedules", table =>
        {
            table.HasCheckConstraint("CK_PaymentSchedules_ExpectedAmount_Positive", "\"ExpectedAmount\" > 0");
            table.HasCheckConstraint(
                "CK_PaymentSchedules_Payer",
                "(\"PayerKind\" = 'Customer' AND \"CustomerId\" IS NOT NULL AND \"FinanceProviderId\" IS NULL) OR " +
                "(\"PayerKind\" = 'FinanceProvider' AND \"CustomerId\" IS NULL AND \"FinanceProviderId\" IS NOT NULL)");
        });
    }

    private static void ConfigurePaymentRefund(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<PaymentRefund>(builder, context, "PaymentRefunds");
        ConfigureEnum(entity.Property(x => x.Source));
        ConfigureMoney(entity.Property(x => x.Amount));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.RefundPaymentId }).IsUnique().HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.OriginalPaymentId, x.EffectiveAtUtc });

        entity.HasOne(x => x.OriginalPayment)
            .WithMany(x => x.Refunds)
            .HasForeignKey(x => new { x.CompanyId, x.OriginalPaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.RefundPayment)
            .WithOne(x => x.RefundOf)
            .HasForeignKey<PaymentRefund>(x => new { x.CompanyId, x.RefundPaymentId })
            .HasPrincipalKey<Payment>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.CreditNote)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.CreditNoteId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("PaymentRefunds", table =>
        {
            table.HasCheckConstraint("CK_PaymentRefunds_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_PaymentRefunds_DifferentPayments",
                "\"OriginalPaymentId\" <> \"RefundPaymentId\"");
        });
    }

    private static void ConfigureLedger(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<FinancialLedgerEntry>(builder, context, "FinancialLedgerEntries");
        ConfigureMoney(entity.Property(x => x.SignedAmount));
        entity.Property(x => x.Currency).HasMaxLength(3);
        ConfigureEnum(entity.Property(x => x.EntryType));
        ConfigureEnum(entity.Property(x => x.Status));
        ConfigureEnum(entity.Property(x => x.DataQualityStatus));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.FinancialAccountId, x.EffectiveAtUtc });
        entity.HasIndex(x => new { x.CompanyId, x.TransactionGroupId });
        entity.HasIndex(x => new { x.CompanyId, x.PaymentId })
            .IsUnique()
            .HasFilter("\"PaymentId\" IS NOT NULL AND \"IsDeleted\" = false");
        entity.HasIndex(x => new { x.CompanyId, x.InternalTransferId, x.FinancialAccountId })
            .IsUnique()
            .HasFilter("\"InternalTransferId\" IS NOT NULL AND \"IsDeleted\" = false");

        entity.HasOne(x => x.FinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinancialPeriod)
            .WithMany(x => x.LedgerEntries)
            .HasForeignKey(x => new { x.CompanyId, x.FinancialPeriodId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.Payment)
            .WithMany(x => x.LedgerEntries)
            .HasForeignKey(x => new { x.CompanyId, x.PaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.InternalTransfer)
            .WithMany(x => x.LedgerEntries)
            .HasForeignKey(x => new { x.CompanyId, x.InternalTransferId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfLedgerEntry)
            .WithOne(x => x.ReversedByLedgerEntry)
            .HasForeignKey<FinancialLedgerEntry>(x => new { x.CompanyId, x.ReversalOfLedgerEntryId })
            .HasPrincipalKey<FinancialLedgerEntry>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("FinancialLedgerEntries", table =>
        {
            table.HasCheckConstraint("CK_FinancialLedgerEntries_SignedAmount_NonZero", "\"SignedAmount\" <> 0");
            table.HasCheckConstraint(
                "CK_FinancialLedgerEntries_Reversal_NotSelf",
                "\"ReversalOfLedgerEntryId\" IS NULL OR \"ReversalOfLedgerEntryId\" <> \"Id\"");
        });
    }

    private static void ConfigureInternalTransfer(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<InternalTransfer>(builder, context, "InternalTransfers");
        entity.Property(x => x.Number).HasMaxLength(80);
        ConfigureMoney(entity.Property(x => x.Amount));
        entity.Property(x => x.Currency).HasMaxLength(3);
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.EffectiveAtUtc });

        entity.HasOne(x => x.FromFinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FromFinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ToFinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.ToFinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfInternalTransfer)
            .WithOne(x => x.ReversedByInternalTransfer)
            .HasForeignKey<InternalTransfer>(x => new { x.CompanyId, x.ReversalOfInternalTransferId })
            .HasPrincipalKey<InternalTransfer>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("InternalTransfers", table =>
        {
            table.HasCheckConstraint("CK_InternalTransfers_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_InternalTransfers_DifferentAccounts",
                "\"FromFinancialAccountId\" <> \"ToFinancialAccountId\"");
            table.HasCheckConstraint(
                "CK_InternalTransfers_Reversal_NotSelf",
                "\"ReversalOfInternalTransferId\" IS NULL OR \"ReversalOfInternalTransferId\" <> \"Id\"");
        });
    }

    private static void ConfigureRevenueEvent(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<RevenueEvent>(builder, context, "RevenueEvents");
        ConfigureEnum(entity.Property(x => x.EventType));
        ConfigureEnum(entity.Property(x => x.Status));
        ConfigureMoney(entity.Property(x => x.Amount));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.RevenueDateUtc });
        entity.HasIndex(x => new { x.CompanyId, x.SalesInvoiceId, x.Status });

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.RepairOrder)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId, x.RepairOrderId })
            .HasPrincipalKey(x => new { x.CompanyId, x.SalesInvoiceId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfRevenueEvent)
            .WithOne(x => x.ReversedByRevenueEvent)
            .HasForeignKey<RevenueEvent>(x => new { x.CompanyId, x.ReversalOfRevenueEventId })
            .HasPrincipalKey<RevenueEvent>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("RevenueEvents", table =>
        {
            table.HasCheckConstraint("CK_RevenueEvents_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_RevenueEvents_Reversal_NotSelf",
                "\"ReversalOfRevenueEventId\" IS NULL OR \"ReversalOfRevenueEventId\" <> \"Id\"");
        });
    }

    private static void ConfigureFinancialPeriod(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<FinancialPeriod>(builder, context, "FinancialPeriods");
        ConfigureEnum(entity.Property(x => x.Scope));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.CloseReason).HasMaxLength(1000);
        entity.Property(x => x.ReopenReason).HasMaxLength(1000);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.BusinessDate })
            .IsUnique()
            .HasFilter("\"Scope\" = 'Company' AND \"FinancialAccountId\" IS NULL AND \"IsDeleted\" = false");
        entity.HasIndex(x => new { x.CompanyId, x.FinancialAccountId, x.BusinessDate })
            .IsUnique()
            .HasFilter("\"Scope\" = 'FinancialAccount' AND \"FinancialAccountId\" IS NOT NULL AND \"IsDeleted\" = false");

        entity.HasOne(x => x.FinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("FinancialPeriods", table => table.HasCheckConstraint(
            "CK_FinancialPeriods_Scope",
            "(\"Scope\" = 'Company' AND \"FinancialAccountId\" IS NULL) OR " +
            "(\"Scope\" = 'FinancialAccount' AND \"FinancialAccountId\" IS NOT NULL)"));
    }

    private static void ConfigureDailyCashClosing(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<DailyCashClosing>(builder, context, "DailyCashClosings");
        ConfigureMoney(entity.Property(x => x.OpeningBalance));
        ConfigureMoney(entity.Property(x => x.TotalInflow));
        ConfigureMoney(entity.Property(x => x.TotalOutflow));
        ConfigureMoney(entity.Property(x => x.TransferIn));
        ConfigureMoney(entity.Property(x => x.TransferOut));
        ConfigureMoney(entity.Property(x => x.LedgerClosingBalance));
        ConfigureMoney(entity.Property(x => x.CountedAmount));
        ConfigureMoney(entity.Property(x => x.Difference));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.DifferenceReason).HasMaxLength(1000);
        entity.Property(x => x.ReopenReason).HasMaxLength(1000);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.FinancialAccountId, x.BusinessDate })
            .IsUnique()
            .HasFilter(ActiveRowFilter);

        entity.HasOne(x => x.FinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinancialPeriod)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialPeriodId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("DailyCashClosings", table =>
        {
            table.HasCheckConstraint("CK_DailyCashClosings_TotalInflow_NonNegative", "\"TotalInflow\" >= 0");
            table.HasCheckConstraint("CK_DailyCashClosings_TotalOutflow_NonNegative", "\"TotalOutflow\" >= 0");
            table.HasCheckConstraint("CK_DailyCashClosings_TransferIn_NonNegative", "\"TransferIn\" >= 0");
            table.HasCheckConstraint("CK_DailyCashClosings_TransferOut_NonNegative", "\"TransferOut\" >= 0");
        });
    }

    private static void ConfigureIdempotency(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<IdempotencyRequest>(builder, context, "IdempotencyRequests");
        entity.Property(x => x.Scope).HasMaxLength(100);
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
        entity.Property(x => x.PayloadFingerprint).HasMaxLength(64);
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.ResourceType).HasMaxLength(150);
        entity.Property(x => x.ResponseJson).HasColumnType("jsonb");
        entity.Property(x => x.ErrorCode).HasMaxLength(100);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.Scope, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.CompanyId, x.ExpiresAtUtc });
    }

    private static void ConfigureCreditNote(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<CreditNote>(builder, context, "CreditNotes");
        entity.Property(x => x.Number).HasMaxLength(80);
        ConfigureMoney(entity.Property(x => x.Amount));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter(ActiveRowFilter);

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.PurchaseInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.PurchaseInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfCreditNote)
            .WithOne(x => x.ReversedByCreditNote)
            .HasForeignKey<CreditNote>(x => new { x.CompanyId, x.ReversalOfCreditNoteId })
            .HasPrincipalKey<CreditNote>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("CreditNotes", table =>
        {
            table.HasCheckConstraint("CK_CreditNotes_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_CreditNotes_ExactlyOneDocument",
                "(CASE WHEN \"SalesInvoiceId\" IS NULL THEN 0 ELSE 1 END + " +
                "CASE WHEN \"PurchaseInvoiceId\" IS NULL THEN 0 ELSE 1 END) = 1");
            table.HasCheckConstraint(
                "CK_CreditNotes_Reversal_NotSelf",
                "\"ReversalOfCreditNoteId\" IS NULL OR \"ReversalOfCreditNoteId\" <> \"Id\"");
        });
    }

    private static void ConfigureWriteOff(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<WriteOff>(builder, context, "WriteOffs");
        entity.Property(x => x.Number).HasMaxLength(80);
        ConfigureMoney(entity.Property(x => x.Amount));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter(ActiveRowFilter);

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.PurchaseInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.PurchaseInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.TradeInReceipt)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.TradeInReceiptId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfWriteOff)
            .WithOne(x => x.ReversedByWriteOff)
            .HasForeignKey<WriteOff>(x => new { x.CompanyId, x.ReversalOfWriteOffId })
            .HasPrincipalKey<WriteOff>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("WriteOffs", table =>
        {
            table.HasCheckConstraint("CK_WriteOffs_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_WriteOffs_ExactlyOneDocument",
                "(CASE WHEN \"SalesInvoiceId\" IS NULL THEN 0 ELSE 1 END + " +
                "CASE WHEN \"PurchaseInvoiceId\" IS NULL THEN 0 ELSE 1 END + " +
                "CASE WHEN \"TradeInReceiptId\" IS NULL THEN 0 ELSE 1 END) = 1");
            table.HasCheckConstraint(
                "CK_WriteOffs_Reversal_NotSelf",
                "\"ReversalOfWriteOffId\" IS NULL OR \"ReversalOfWriteOffId\" <> \"Id\"");
        });
    }

    private static void ConfigureDocumentOffset(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<DocumentOffset>(builder, context, "DocumentOffsets");
        entity.Property(x => x.Number).HasMaxLength(80);
        ConfigureMoney(entity.Property(x => x.Amount));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.SalesInvoiceId, x.TradeInReceiptId });

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.TradeInReceipt)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.TradeInReceiptId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfDocumentOffset)
            .WithOne(x => x.ReversedByDocumentOffset)
            .HasForeignKey<DocumentOffset>(x => new { x.CompanyId, x.ReversalOfDocumentOffsetId })
            .HasPrincipalKey<DocumentOffset>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("DocumentOffsets", table =>
        {
            table.HasCheckConstraint("CK_DocumentOffsets_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint(
                "CK_DocumentOffsets_Reversal_NotSelf",
                "\"ReversalOfDocumentOffsetId\" IS NULL OR \"ReversalOfDocumentOffsetId\" <> \"Id\"");
        });
    }

    private static void ConfigureFinanceReceivable(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<FinanceReceivable>(builder, context, "FinanceReceivables");
        ConfigureMoney(entity.Property(x => x.ApprovedGrossAmount));
        entity.Property(x => x.Currency).HasMaxLength(3);
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.Reference).HasMaxLength(250);
        entity.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        entity.HasIndex(x => new { x.CompanyId, x.SalesInvoiceId, x.FinanceProviderId })
            .IsUnique()
            .HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.Status, x.DueAtUtc });

        entity.HasOne(x => x.SalesInvoice)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SalesInvoiceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.FinanceProvider)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinanceProviderId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("FinanceReceivables", table =>
            table.HasCheckConstraint("CK_FinanceReceivables_ApprovedGrossAmount_Positive", "\"ApprovedGrossAmount\" > 0"));
    }

    private static void ConfigureFinanceDisbursement(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<FinanceDisbursement>(builder, context, "FinanceDisbursements");
        ConfigureMoney(entity.Property(x => x.GrossAmount));
        ConfigureMoney(entity.Property(x => x.WithheldFeeAmount));
        ConfigureMoney(entity.Property(x => x.NetCashAmount));
        ConfigureEnum(entity.Property(x => x.Status));
        entity.Property(x => x.BankReference).HasMaxLength(250);
        entity.HasIndex(x => new { x.CompanyId, x.PaymentId }).IsUnique().HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.FinanceReceivableId, x.EffectiveAtUtc });

        entity.HasOne(x => x.FinanceReceivable)
            .WithMany(x => x.Disbursements)
            .HasForeignKey(x => new { x.CompanyId, x.FinanceReceivableId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.Payment)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.PaymentId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.ReversalOfFinanceDisbursement)
            .WithOne(x => x.ReversedByFinanceDisbursement)
            .HasForeignKey<FinanceDisbursement>(x => new { x.CompanyId, x.ReversalOfFinanceDisbursementId })
            .HasPrincipalKey<FinanceDisbursement>(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable("FinanceDisbursements", table =>
        {
            table.HasCheckConstraint("CK_FinanceDisbursements_GrossAmount_Positive", "\"GrossAmount\" > 0");
            table.HasCheckConstraint("CK_FinanceDisbursements_WithheldFeeAmount_NonNegative", "\"WithheldFeeAmount\" >= 0");
            table.HasCheckConstraint("CK_FinanceDisbursements_NetCashAmount_NonNegative", "\"NetCashAmount\" >= 0");
            table.HasCheckConstraint(
                "CK_FinanceDisbursements_AmountEquation",
                "\"GrossAmount\" = \"WithheldFeeAmount\" + \"NetCashAmount\"");
            table.HasCheckConstraint(
                "CK_FinanceDisbursements_Reversal_NotSelf",
                "\"ReversalOfFinanceDisbursementId\" IS NULL OR \"ReversalOfFinanceDisbursementId\" <> \"Id\"");
        });
    }

    private static void ConfigureLegacyFinancialDecision(ModelBuilder builder, AppDbContext context)
    {
        var entity = ConfigureCompanyEntity<LegacyFinancialDecision>(builder, context, "LegacyFinancialDecisions");
        entity.Property(x => x.BatchId).HasMaxLength(80);
        ConfigureEnum(entity.Property(x => x.Source));
        ConfigureEnum(entity.Property(x => x.DecisionType));
        entity.Property(x => x.Reason).HasMaxLength(1000);
        entity.Property(x => x.EvidenceReference).HasMaxLength(250);
        entity.HasIndex(x => new { x.CompanyId, x.Source, x.LegacyRecordId })
            .IsUnique()
            .HasFilter(ActiveRowFilter);
        entity.HasIndex(x => new { x.CompanyId, x.BatchId });
        entity.HasOne(x => x.FinancialAccount)
            .WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.FinancialAccountId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        entity.ToTable("LegacyFinancialDecisions", table =>
            table.HasCheckConstraint(
                "CK_LegacyFinancialDecisions_Target",
                "(\"DecisionType\" = 'MapToFinancialAccount' AND \"FinancialAccountId\" IS NOT NULL) OR " +
                "(\"DecisionType\" = 'Exclude' AND \"FinancialAccountId\" IS NULL)"));
    }

    private static EntityTypeBuilder<TEntity> ConfigureCompanyEntity<TEntity>(
        ModelBuilder builder,
        AppDbContext context,
        string tableName)
        where TEntity : CompanyOwnedEntity
    {
        var entity = builder.Entity<TEntity>();
        entity.ToTable(tableName);
        entity.HasQueryFilter(x => !x.IsDeleted && context.CurrentCompanyId.HasValue && x.CompanyId == context.CurrentCompanyId.Value);
        entity.HasAlternateKey(x => new { x.CompanyId, x.Id });
        return entity;
    }

    private static void ConfigureMoney<TProperty>(PropertyBuilder<TProperty> property) =>
        property.HasPrecision(18, 2);

    private static void ConfigureEnum<TEnum>(PropertyBuilder<TEnum> property)
        where TEnum : struct, Enum =>
        property.HasConversion<string>().HasMaxLength(40);

    private static void ConfigureEnum<TEnum>(PropertyBuilder<TEnum?> property)
        where TEnum : struct, Enum =>
        property.HasConversion<string>().HasMaxLength(40);
}
