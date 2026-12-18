import type { SalesInvoice, SalesPaymentSource } from '../types'

export const sourceFilters = [
  ['', 'Mọi nguồn tiền'],
  ['cash', 'Tiền mặt'],
  ['mbbank', 'MBBank'],
  ['other-bank', 'Ngân hàng khác'],
  ['combined', 'Kết hợp'],
  ['bank', 'Mọi chuyển khoản'],
  ['mixed', 'Tiền mặt + chuyển khoản'],
  ['unallocated', 'Chưa phân bổ'],
] as const

// The list also contains expected bank transfers. Never turn a schedule into a receipt.
export function receivedSources(sources: SalesPaymentSource[] = []) {
  return sources.filter(source => !source.isScheduled && source.amount > 0)
}

const mbNames = new Set([
  'mb', 'mbbank', '970422', 'quandoi', 'nganhangquandoi', 'nganhangtmcpquandoi',
  'nganhangthuongmaicophanquandoi', 'tmcpquandoi', 'militarybank', 'militarycommercialjointstockbank',
])

function bankLabel(source: SalesPaymentSource) {
  // An account nickname can include a full account number. Only show a safe name.
  const name = source.bankName?.trim() || source.paymentAccountName?.trim()
  const key = name?.normalize('NFD').toLowerCase().replaceAll('đ', 'd').replace(/[^a-z0-9]/g, '')
  if (key && mbNames.has(key)) return 'MBBank'
  // Some account nicknames group digits with slashes, underscores or non-breaking spaces.
  const digits = name?.normalize('NFKC').replace(/\D/g, '') ?? ''
  const account = source.accountNumber?.replace(/\D/g, '')
  if (!name || digits.length >= 6 || (account && digits.includes(account))) return 'Chuyển khoản'
  return name
}

export function paymentMethodLabel(actual: SalesPaymentSource[]) {
  const banks = new Map<string, Set<string>>()
  for (const source of actual) {
    if (source.method !== 'BankTransfer') continue
    const label = bankLabel(source)
    const accounts = banks.get(label) ?? new Set<string>()
    if (source.paymentAccountId) accounts.add(source.paymentAccountId)
    banks.set(label, accounts)
  }
  const labels = [...banks].map(([name, ids]) => ids.size > 1 ? name + ' (' + ids.size + ' TK)' : name)
  if (actual.some(source => source.method === 'Cash')) labels.push('Tiền mặt')
  return labels.join(' + ') || 'Chưa xác định'
}

type Hint = { label: string; paid?: boolean; due?: number }

export function invoicePaymentHint(row: SalesInvoice): Hint | null {
  if (row.archived || row.status === 'Cancelled' || row.repairStatus === 'Cancelled' ||
      row.salesOrderStatus === 'Cancelled') return null
  if (row.status === 'Refunded' || row.paymentStatus === 'Refunded') return { label: 'Đã hoàn tiền' }
  if (row.salesOrderStatus === 'Returned' || row.totalAmount <= 0) return null

  const receipts = receivedSources(row.paymentSources)
  const source = receipts.length ? paymentMethodLabel(receipts) : ''
  const prefix = row.isInstallment ? 'Trả góp · ' : ''
  if (row.type === 'Sale' && row.repairWorkflowEnabled === false && row.paymentSources?.some(p => p.isScheduled)) {
    return { label: prefix + (source ? source + ' · ' : '') + 'Cần đối soát' }
  }
  if (row.paymentStatus === 'Paid' && row.outstandingAmount !== 0) {
    // Some older lists report a paid status but still carry the original amount as outstanding.
    return { label: (source ? source + ' · ' : '') + 'Kiểm tra khoản thu' }
  }
  if (row.paymentStatus === 'Paid') {
    return { label: prefix + (source || 'Đã thu đủ · Chưa rõ nguồn'), paid: true }
  }
  if (row.paymentStatus === 'PartiallyPaid' || (row.paidAmount > 0 && row.outstandingAmount > 0)) {
    return { label: prefix + (source || 'Đã thu một phần'), due: row.outstandingAmount }
  }
  if (row.isInstallment) return { label: 'Trả góp' }
  if (row.type === 'Sale' || row.repairReadyCount > 0 || row.deliveredAtUtc) return { label: 'Chưa thanh toán' }
  return null
}
