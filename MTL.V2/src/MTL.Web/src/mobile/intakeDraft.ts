import type { RepairDeviceDraft } from '../components/SalesInvoiceDialog'

export const photoLimit = 6
export type IntakePhoto = { id: string; image: string; slot?: number }
export type Photos = Record<string, IntakePhoto[]>
export type Upload = IntakePhoto & { machineId: string; model: string; slot: number }

export function uploadsFor(devices: RepairDeviceDraft[], photos: Photos): Upload[] {
  return devices.flatMap(d => {
    const images = photos[d.key] ?? []
    const used = new Set(images.map(photo => photo.slot))
    let slot = 0
    return images.flatMap(photo => {
      if (photo.slot !== undefined) return []
      while (used.has(slot)) slot++
      if (slot >= photoLimit) throw new Error('Máy đã đủ ảnh.')
      return [{ ...photo, slot:slot++, machineId:d.id ?? d.key, model:d.deviceModel }]
    })
  })
}

export function savedPhotos(invoice: string, slots: {machineId: string; slot: number}[]) {
  const result: Photos = {}
  for (const {machineId,slot} of slots) {
    const image = '/api/sales/' + encodeURIComponent(invoice) + '/intake-photos/' + encodeURIComponent(machineId) + '/' + slot
    const list = result[machineId] ??= []
    list.push({id:image, image, slot})
  }
  return result
}

export function intakeStock(item: {
  trackInventory: boolean; availability: string; availableQuantity?: number; stockQuantity?: number; status: string
}, selected: number) {
  if (item.status !== 'Active' || item.availability === 'OutOfStock')
    return { label:'Hết hàng', blocked:'Không còn hàng để thêm' }
  if (!item.trackInventory) return {label:item.availability === 'InStock' ? 'Còn hàng' : 'Chưa rõ tồn'}
  const qty = item.availableQuantity ?? item.stockQuantity
  if (qty == null || !Number.isFinite(qty)) return {label:'Chưa rõ tồn'}
  return { label:qty <= 0 ? 'Hết hàng' : 'Còn ' + qty.toLocaleString('vi-VN'),
    blocked:selected + 1 > qty ? 'Không đủ tồn khả dụng' : undefined }
}

export function accessoryFields(text: string) {
  const parts = tokens(text)
  const known = (s:string) => ['Sạc','Chuột','Túi'].includes(s) || (s === 'Không' && parts.length === 1)
  const fields = {accessoryChoices: parts.filter(known).join(', '), accessories:parts.filter(s => !known(s)).join(', ')}
  // Preserve free text verbatim if splitting would reorder the saved accessories.
  return [fields.accessoryChoices, fields.accessories].filter(Boolean).join(', ') === text ? fields : {accessories:text}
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
