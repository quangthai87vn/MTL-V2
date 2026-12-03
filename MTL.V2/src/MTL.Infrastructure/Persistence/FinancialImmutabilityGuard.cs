using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using MTL.Application.Financial;
using MTL.Domain.Finance;

namespace MTL.Infrastructure.Persistence;

internal static class FinancialImmutabilityGuard
{
    public static void Ensure(ChangeTracker changeTracker)
    {
        foreach (var entry in changeTracker.Entries()
                     .Where(item => item.State is EntityState.Modified or EntityState.Deleted))
        {
            if (!IsProtectedFinancialRecord(entry.Entity))
            {
                continue;
            }

            if (entry.State == EntityState.Deleted)
            {
                ThrowImmutable(entry.Metadata.ClrType.Name);
            }

            switch (entry.Entity)
            {
                case Payment:
                    EnsurePaymentProjectionTransition(entry);
                    break;
                case InternalTransfer:
                    EnsureTransition(
                        entry,
                        nameof(InternalTransfer.Status),
                        InternalTransferStatus.Posted,
                        InternalTransferStatus.Reversed,
                        nameof(InternalTransfer.ConcurrencyToken));
                    break;
                case RevenueEvent:
                    EnsureTransition(
                        entry,
                        nameof(RevenueEvent.Status),
                        FinancialRecordStatus.Posted,
                        FinancialRecordStatus.Reversed);
                    break;
                case CreditNote:
                    EnsureTransition(
                        entry,
                        nameof(CreditNote.Status),
                        FinancialAdjustmentStatus.Posted,
                        FinancialAdjustmentStatus.Reversed);
                    break;
                case WriteOff:
                    EnsureTransition(
                        entry,
                        nameof(WriteOff.Status),
                        FinancialAdjustmentStatus.Posted,
                        FinancialAdjustmentStatus.Reversed);
                    break;
                case DocumentOffset:
                    EnsureTransition(
                        entry,
                        nameof(DocumentOffset.Status),
                        FinancialAdjustmentStatus.Posted,
                        FinancialAdjustmentStatus.Reversed);
                    break;
                case FinanceDisbursement:
                    EnsureTransition(
                        entry,
                        nameof(FinanceDisbursement.Status),
                        FinanceDisbursementStatus.Posted,
                        FinanceDisbursementStatus.Reversed);
                    break;
                default:
                    ThrowImmutable(entry.Metadata.ClrType.Name);
                    break;
            }
        }
    }

    private static void EnsurePaymentProjectionTransition(EntityEntry entry)
    {
        EnsureOnlyModified(entry, nameof(Payment.Status), nameof(Payment.ConcurrencyToken));
        var status = entry.Property(nameof(Payment.Status));
        if (!status.IsModified)
        {
            ThrowImmutable(nameof(Payment));
        }

        var original = (PaymentStatus)status.OriginalValue!;
        var current = (PaymentStatus)status.CurrentValue!;
        var valid = (original, current) switch
        {
            (PaymentStatus.Posted, PaymentStatus.PartiallyRefunded) => true,
            (PaymentStatus.Posted, PaymentStatus.Refunded) => true,
            (PaymentStatus.Posted, PaymentStatus.Reversed) => true,
            (PaymentStatus.PartiallyRefunded, PaymentStatus.Refunded) => true,
            _ => false
        };
        if (!valid)
        {
            ThrowImmutable(nameof(Payment));
        }
    }

    private static void EnsureTransition<TStatus>(
        EntityEntry entry,
        string statusProperty,
        TStatus expectedOriginal,
        TStatus expectedCurrent,
        params string[] additionalAllowedProperties)
        where TStatus : struct, Enum
    {
        EnsureOnlyModified(entry, [statusProperty, .. additionalAllowedProperties]);
        var status = entry.Property(statusProperty);
        if (!status.IsModified ||
            !Equals(status.OriginalValue, expectedOriginal) ||
            !Equals(status.CurrentValue, expectedCurrent))
        {
            ThrowImmutable(entry.Metadata.ClrType.Name);
        }
    }

    private static void EnsureOnlyModified(EntityEntry entry, params string[] allowedProperties)
    {
        var allowed = allowedProperties.ToHashSet(StringComparer.Ordinal);
        if (entry.Properties.Any(property => property.IsModified && !allowed.Contains(property.Metadata.Name)))
        {
            ThrowImmutable(entry.Metadata.ClrType.Name);
        }
    }

    private static bool IsProtectedFinancialRecord(object entity) => entity is
        Payment or
        PaymentSalesAllocation or
        PaymentPurchaseAllocation or
        PaymentTradeInAllocation or
        PaymentRepairAllocationDetail or
        PaymentRefund or
        FinancialLedgerEntry or
        InternalTransfer or
        RevenueEvent or
        CreditNote or
        WriteOff or
        DocumentOffset or
        FinanceDisbursement;

    private static void ThrowImmutable(string entityType) =>
        throw new FinancialServiceException(
            FinancialErrorCodes.ResourceStateInvalid,
            $"Posted financial record '{entityType}' is immutable; use an approved reversal or adjustment.");
}
