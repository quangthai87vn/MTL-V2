import type { RepairStatus, SalesOrderStatus } from '../types'

export function salesOrderLabel(status?: SalesOrderStatus) {
  if (status === 'Draft') return 'Nháp'
  if (status === 'Confirmed') return 'Đã xác nhận'
  if (status === 'AwaitingDelivery') return 'Chờ giao hàng'
  if (status === 'Delivered') return 'Đã giao hàng'
  if (status === 'Cancelled') return 'Đã hủy'
  if (status === 'Returned') return 'Đã trả hàng'
  return 'Dữ liệu cũ'
}

export function processingLabel(status: RepairStatus | undefined) {
  if (status === 'Stopped') return 'Ngừng sửa · Chờ nhận'
  if (status === 'Received') return 'Đã tiếp nhận'
  if (status === 'Diagnosing') return 'Đang chẩn đoán'
  if (status === 'Quoted') return 'Đã báo giá'
  if (status === 'AwaitingCustomerApproval') return 'Chờ duyệt báo giá'
  if (status === 'Repairing' || status === 'InProgress') return 'Đang sửa chữa'
  if (status === 'AwaitingParts') return 'Chờ linh kiện'
  if (status === 'RepairCompleted') return 'Chờ xác nhận hoàn tất'
  if (status === 'AwaitingPickup' || status === 'ReadyForReturn') return 'Sửa xong · Chờ nhận'
  if (status === 'Delivered' || status === 'Returned') return 'Đã trả máy'
  if (status === 'Cancelled') return 'Đã hủy'
  return 'Chưa xác định'
}

type ListInvoice = import('../types').SalesInvoice

export function awaitsPickup(status?: string) {
  return ['AwaitingPickup', 'ReadyForReturn', 'Stopped'].includes(status ?? '')
}

export function canStartPickup(row: ListInvoice, allowed: boolean, viewingArchive: boolean) {
  return allowed && !viewingArchive && !row.archived && row.type === 'Repair' &&
    row.repairWorkflowEnabled !== false && !row.deliveredAtUtc && row.status !== 'Cancelled' &&
    !['Cancelled','Returned','Delivered'].includes(row.repairStatus ?? '') &&
    (row.repairReadyCount > 0 || (row.repairReadyCount == null && awaitsPickup(row.repairStatus)))
}

// The aggregate can be AwaitingPickup even if one device is stopped or still being repaired.
export function listStatus(row: ListInvoice) {
  if (row.archived) return { tone: 'slate', label: 'Đã lưu trữ' }
  if (row.type === 'Sale') {
    const state = row.salesOrderStatus
    const label = salesOrderLabel(state)
    if (state === 'Cancelled' || state === 'Returned') return { tone: 'red', label }
    if (state === 'Delivered') return { tone: row.paymentStatus === 'Paid' ? 'green' : 'amber', label }
    return { tone: state === 'Draft' || !state ? 'slate' : 'blue', label }
  }

  const state = row.repairStatus
  const label = processingLabel(state)
  if (state === 'Cancelled' || state === 'Stopped') return { tone: 'red', label }
  if (state === 'Delivered' || state === 'Returned') return { tone: 'green', label }
  if (row.repairReadyCount > 0 && (row.repairPendingCount > 0 || row.repairReturnedCount > 0 ||
      row.machines?.some(m => m.status === 'Stopped'))) {
    return { tone: 'purple', label: row.repairReadyCount + '/' + row.repairDeviceCount + ' máy chờ nhận' }
  }
  if (state === 'AwaitingPickup' || state === 'ReadyForReturn') return { tone: 'purple', label: 'Sửa xong' }
  if (state === 'Received') return { tone: 'blue', label }
  if (state === 'Repairing' || state === 'InProgress' || state === 'Diagnosing') return { tone: 'teal', label }
  return { tone: state ? 'amber' : 'slate', label }
}

export function listSummary(row: ListInvoice) {
  const notes = row.notes?.trim()
  if (row.type !== 'Repair') return notes
  const models = row.machines?.map(m => m.model).filter(Boolean) ?? []
  if (!models.length && row.repairDeviceModel) models.push(row.repairDeviceModel)
  const missing = models.filter(model => !notes?.includes(model))
  return [missing.join(', '), notes].filter(Boolean).join(' · ')
}
