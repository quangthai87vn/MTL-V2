import type { SalesInvoiceDetails } from '../types'

type Access = { edit: boolean; pickup: boolean; archived: boolean; waiting: boolean }

export function invoiceAction(row: SalesInvoiceDetails, { edit, pickup, archived, waiting }: Access) {
  const details = { mode: 'details', label: 'Chi tiết' }
  if (archived) return details
  const repair = row.type === 'Repair'
  if (repair && !row.repairWorkflowEnabled) return details
  const status = repair ? row.repairStatus : row.salesOrderStatus
  if (repair && pickup) return { mode: 'pickup', label: 'Trả máy' }
  if (!edit) return details
  if (status === 'Delivered') {
    return row.outstandingAmount > 0 ? { mode: 'collect', label: 'Thu tiền' } : details
  }
  if (!repair || !status || ['Cancelled', 'Returned', 'Stopped'].includes(status)) return details
  if (waiting && !row.repairPendingCount) return details
  if (row.repairDeviceCount > 1) return { mode: 'status', label: 'Tiến độ' }
  if (status === 'Received') return { mode: 'status', label: 'Bắt đầu sửa' }
  if (['Quoted', 'AwaitingCustomerApproval'].includes(status)) return { mode: 'status', label: 'Duyệt sửa' }
  return { mode: 'status', label: 'Sửa xong' }
}
