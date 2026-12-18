import type { SalesInvoiceDetails, SalesPayment } from '../types'

// Keep individual transactions, even for multiple receipts from the same account.
// Use the server's net settlement. A refund is already deducted from paidAmount.
export function receiptBreakdown(invoice: SalesInvoiceDetails) {
  const receipts: SalesPayment[] = []
  const refunds: SalesPayment[] = []
  const scheduled: SalesPayment[] = []
  for (const item of invoice.payments) {
    if (item.amount <= 0) continue
    if (item.isScheduled) scheduled.push(item)
    else if (item.isRefund) refunds.push(item)
    else receipts.push(item)
  }

  // Older installment records may include planned payments in paidAmount.
  // Never present that figure as a verified receipt or infer a new receivable.
  const legacySchedule = invoice.type === 'Sale' && invoice.saleWizardEnabled === false && scheduled.length > 0
  return { receipts, refunds, scheduled, legacySchedule }
}
