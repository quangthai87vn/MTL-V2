import type { SalesInvoiceDetails } from '../types'

export function salePermissions(roles:string[], has:(key:string)=>boolean) {
  const manager = roles.includes('Administrator') || roles.includes('Manager')
  const inventory = manager || has('inventory.manage')
  return {
    deliver: inventory || has('sales.orders.deliver'),
    reserve: inventory || has('sales.inventory.reserve'),
    debt: manager || has('sales.orders.deliver_with_debt'),
    confirm: manager || has('sales.orders.confirm') || has('sales.manage'),
    collect: has('sales.manage') || (roles.includes('Administrator') && has('sales.read')),
    postReceipt: roles.includes('Administrator') || has('finance.payments.post'),
  }
}

export function canEditExistingInvoice(
  row: Pick<SalesInvoiceDetails, 'type' | 'repairStatus' | 'salesOrderStatus' | 'archived'>,
  administrator: boolean, manage: boolean,
) {
  if (row.archived) return false
  if (administrator) return true
  return manage && (row.type === 'Repair'
    ? !['Stopped', 'Cancelled'].includes(row.repairStatus ?? '')
    : !['Cancelled', 'Returned'].includes(row.salesOrderStatus ?? ''))
}

type Access = { sale?: ReturnType<typeof salePermissions>; edit: boolean; pickup: boolean; archived: boolean; waiting: boolean }

type ActionRow = Pick<SalesInvoiceDetails, 'type' | 'archived' | 'salesOrderStatus' | 'repairStatus' |
  'repairDeviceCount' | 'isInstallment' | 'outstandingAmount' | 'repairPendingCount'> & {repairWorkflowEnabled?:boolean}

export function invoiceAction(row: ActionRow, { edit, pickup, archived, waiting, sale }: Access) {
  const details = { mode: 'details', label: 'Chi tiết' }
  if (archived) return details
  const repair = row.type === 'Repair'
  if (repair && !row.repairWorkflowEnabled) return details
  const status = repair ? row.repairStatus : row.salesOrderStatus
  if (!repair && sale) {
    if (row.archived || ['Cancelled','Returned'].includes(status ?? '') || !status) return details
    if (row.repairWorkflowEnabled && status === 'Draft' && sale.confirm)
      return {mode:'confirm',label:'Xác nhận đơn'}
    if (row.repairWorkflowEnabled && ['Confirmed','AwaitingDelivery'].includes(status) && sale.deliver)
      return {mode:'deliver',label:row.outstandingAmount > 0 && !row.isInstallment ? 'Bàn giao & thu tiền' : 'Bàn giao'}
    if (status === 'Delivered' && sale.collect && (!row.repairWorkflowEnabled || sale.postReceipt) &&
      !row.isInstallment && row.outstandingAmount > 0)
      return {mode:'collect',label:'Thu tiền'}
    return details
  }
  if (repair && pickup) return { mode: 'pickup', label: 'Trả máy' }
  if (!edit) return details
  if (status === 'Delivered') {
    return row.outstandingAmount > 0 && (!sale || sale.postReceipt) ? { mode: 'collect', label: 'Thu tiền' } : details
  }
  if (!repair || !status || ['Cancelled', 'Returned', 'Stopped'].includes(status)) return details
  if (waiting && !row.repairPendingCount) return details
  if (row.repairDeviceCount > 1) return { mode: 'status', label: 'Tiến độ' }
  if (status === 'Received') return { mode: 'status', label: 'Bắt đầu sửa' }
  if (['Quoted', 'AwaitingCustomerApproval'].includes(status)) return { mode: 'status', label: 'Duyệt sửa' }
  return { mode: 'status', label: 'Sửa xong' }
}
