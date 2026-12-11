import type { RepairOrder, RepairStatus } from '../types'

export function repairStatusLabel(status?: RepairStatus) {
  if (status === 'Stopped') return 'Ngừng sửa · Chờ nhận'
  if (status === 'Received') return 'Đã tiếp nhận'
  if (status === 'Diagnosing') return 'Đang chẩn đoán'
  if (status === 'Quoted') return 'Đã báo giá'
  if (status === 'AwaitingCustomerApproval') return 'Chờ khách duyệt báo giá'
  if (status === 'Repairing' || status === 'InProgress') return 'Đang sửa chữa'
  if (status === 'AwaitingParts') return 'Chờ linh kiện'
  if (status === 'RepairCompleted') return 'Chờ xác nhận hoàn tất'
  if (status === 'AwaitingPickup' || status === 'ReadyForReturn') return 'Sửa xong · Chờ khách nhận'
  if (status === 'Delivered' || status === 'Returned') return 'Đã trả máy'
  if (status === 'Cancelled') return 'Đã hủy'
  return 'Chưa xác định'
}

const forms = ['PHIẾU TIẾP NHẬN', 'PHIẾU BÁO GIÁ', 'PHIẾU SỬA CHỮA', 'HOÁ ĐƠN SỬA CHỮA']
export const groups = [
  ['Received'],
  ['Diagnosing', 'Quoted', 'AwaitingCustomerApproval', 'Repairing', 'InProgress', 'AwaitingParts'],
  ['Stopped', 'RepairCompleted', 'AwaitingPickup', 'ReadyForReturn'],
  ['Delivered', 'Returned'],
]
export const stage = (machine: RepairOrder) => groups.findIndex(group => group.includes(machine.status))
export function repairForm(machine: RepairOrder) {
  return forms[stage(machine)] ?? 'PHIẾU SỬA CHỮA'
}

export function stoppedRepair(machine: RepairOrder) {
  return machine.status === 'Stopped' || (machine.status === 'Returned' && machine.statusHistory?.some(event => event.toStatus === 'Stopped'))
}
