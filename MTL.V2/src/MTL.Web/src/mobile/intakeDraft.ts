import type { RepairDeviceDraft } from '../components/SalesInvoiceDialog'

export const photoLimit = 6
export type IntakePhoto = { id: string; image: string }
export type Photos = Record<string, IntakePhoto[]>
export type Upload = IntakePhoto & { machineId: string; model: string; slot: number }

export function uploadsFor(devices: RepairDeviceDraft[], photos: Photos): Upload[] {
  return devices.flatMap(d => (photos[d.key] ?? []).map((photo, slot) =>
    ({ ...photo, slot, machineId: d.key, model: d.deviceModel })))
}

export function tokens(text: string) {
  return text.split(',').map(s => s.trim()).filter(Boolean)
}

export function toggleToken(text: string, value: string, exclusive?: string) {
  const list = tokens(text)
  if (list.includes(value)) return list.filter(s => s !== value).join(', ')
  if (value === exclusive) return value
  return [...list.filter(s => s !== exclusive), value].join(', ')
}

export function requestText(d: RepairDeviceDraft) {
  return [d.issues, d.customerRequest.trim()].filter(Boolean).join(', ')
}

export function accessoryText(d: RepairDeviceDraft) {
  if (d.accessoryChoices === 'Không') return 'Không'
  return [d.accessoryChoices, d.accessories.trim()].filter(Boolean).join(', ')
}

export function machineError(devices: RepairDeviceDraft[], date: string, due: string) {
  const missing = devices.findIndex(d => !d.deviceModel.trim())
  if (missing >= 0) return { key: devices[missing]!.key, message: 'Máy ' + (missing + 1) + ' cần có model.' }
  if (!date || !due) return { message: 'Hãy chọn ngày lập phiếu và ngày hẹn trả.' }
}
