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
