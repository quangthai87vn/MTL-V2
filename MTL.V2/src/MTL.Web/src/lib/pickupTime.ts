import { useAuth } from '../auth/AuthProvider'
import type { RepairOrder } from '../types'

export type PickupDraft = { pickupTime: string, paidTime: string, receiptReason: string, note: string }

// datetime-local contains no offset. The store and ledger use Vietnam time.
export function pickupNow(days = 0) {
  return new Date(Date.now() + (7 + days * 24) * 3600000).toISOString().slice(0,16)
}

export function pickupUtc(value: string) {
  return new Date(value + '+07:00').toISOString()
}

export function pickupTimeError(value: string, machines: RepairOrder[]) {
  const ms = Date.parse(value + '+07:00')
  if (!Number.isFinite(ms)) return 'Chọn ngày giờ trả máy.'
  if (ms > Date.now()) return 'Ngày giờ trả máy không được ở tương lai.'
  if (machines.some(m => Math.floor(Date.parse(m.receivedAtUtc) / 60000) > Math.floor(ms / 60000)))
    return 'Ngày giờ trả máy không được trước lúc tiếp nhận máy.'
  return ''
}

export function receiptError(value: string, reason: string, allowed: boolean) {
  const ms = Date.parse(value + '+07:00')
  if (!Number.isFinite(ms)) return 'Chọn ngày giờ thanh toán.'
  if (ms > Date.now()) return 'Ngày giờ thanh toán không được ở tương lai.'
  if (value.slice(0,10) < pickupNow().slice(0,10)) {
    if (!allowed) return 'Cần quyền ghi nhận thanh toán lùi ngày.'
    if (!reason.trim()) return 'Nhập lý do ghi nhận thanh toán lùi ngày.'
  }
  return ''
}

export function useCanBackdateReceipt() {
  const { user, hasPermission } = useAuth()
  return user?.roles.includes('Administrator') || hasPermission('finance.payments.backdate')
}
