import type { RepairOrder, SalesInvoiceLine, ServiceType } from '../types'

type Draft = { deviceModel: string; services: { serviceTypeId: string; notes: string }[] }
type Service = { name: string; notes?: string }

const acronyms = new Set(['BIOS', 'CPU', 'GPU', 'HDD', 'LCD', 'PC', 'RAM', 'SSD', 'USB', 'WIFI'])
const manualDivider = '\nGhi thêm · '

function serviceName(name: string) {
  return name.trim().toLocaleLowerCase('vi-VN').split(/\s+/).map((word, index) => {
    const upper = word.toLocaleUpperCase('vi-VN')
    if (acronyms.has(upper)) return upper
    return index === 0 ? word.charAt(0).toLocaleUpperCase('vi-VN') + word.slice(1) : word
  }).join(' ')
}

function describe(service: Service, legacy = false) {
  const name = serviceName(service.name)
  const label = legacy ? name : name.replace(/^.(?!\p{Lu})/u, first => first.toLocaleLowerCase('vi'))
  return service.notes?.trim() ? `${label} (${service.notes.trim()})` : label
}

function deviceText(model: string, services: Service[]) {
  return services.length ? `Dịch vụ ${services.map(service => describe(service)).join(' + ')} cho ${model}` : `Sửa chữa cho ${model}`
}

function savedServices(machine: RepairOrder) {
  return machine.services?.length ? machine.services : machine.serviceTypes ?? []
}

// Derive text from the current devices, never a cached suggestion or a previous draft.
export function repairSummary(devices: Draft[], products: { name: string }[], catalog: ServiceType[] = [], saved: RepairOrder[] = []) {
  const names = new Map(catalog.map(service => [service.id, service.name]))
  // Keep the same labels when the catalog is still loading or a service is no longer active.
  for (const machine of saved) for (const service of savedServices(machine)) names.set(service.id, service.name)
  const parts = devices.map((device, i) => deviceText(device.deviceModel.trim() || `Máy ${i + 1}`,
    device.services.map(service => ({
      name: names.get(service.serviceTypeId) || 'Chưa rõ dịch vụ', notes: service.notes,
    }))))
  return [...parts, ...products.map(line => line.name.trim()).filter(Boolean)].join(' + ')
}

export function composeRepairNote(summary: string, manual: string) {
  return manual.trim() ? summary + manualDivider + manual.trim() : summary
}

// EF can return machines in a different order and services in catalog order.
// Compare complete device descriptions; a service must stay attached to its model.
function signature(text: string) {
  return JSON.stringify(text.split(/ \+ (?=Dịch vụ |Sửa chữa cho )/u).map(part =>
    part.replace(/^Dịch vụ (.+) cho (.+)$/u, (_, names: string, model: string) =>
      `Dịch vụ ${names.split(' + ').sort().join(' + ')} cho ${model}`)).sort())
}

// Split only a verified generated prefix. Treat unknown historical text as handwritten.
export function manualRepairNote(value: string | undefined, machines: RepairOrder[], lines: SalesInvoiceLine[]) {
  const text = value?.trim().replace(/\r\n/g, '\n') ?? ''
  if (!text || !machines.length) return text
  const models = machines.map((machine, i) => machine.deviceModel.trim() || `Máy ${i + 1}`)
  const extras = lines.filter(line => line.sku !== 'DICH-VU-SUA-CHUA').map(line => line.productName.trim()).filter(Boolean)
  const services = machines.map(savedServices)
  const devices = services.map((items, i) => deviceText(models[i]!, items)).join(' + ')
  const products = extras.length ? ' + ' + extras.join(' + ') : ''
  const productEnd = devices.length + products.length
  const actualProducts = text.slice(devices.length, productEnd)
  const tail = text.slice(productEnd)
  const sameProducts = actualProducts === products || (extras.length > 1 &&
    JSON.stringify(actualProducts.split(' + ').sort()) === JSON.stringify(products.split(' + ').sort()))
  if ((!tail || /^(?:\n| · )/u.test(tail)) && sameProducts && signature(text.slice(0, devices.length)) === signature(devices)) {
    if (tail.startsWith(manualDivider)) return tail.slice(manualDivider.length)
    return tail.replace(/^ · /u, '').trim()
  }

  // Earlier releases stored just the model(s), condition, or “Sửa (Thay) …”.
  const legacy = machines.slice(0, 2)
    .map(machine => [machine.deviceModel.trim(), machine.deviceCondition?.trim()].filter(Boolean).join(' — '))
    .join(' + ') + (machines.length > 2 ? ` + ${machines.length - 2} máy khác` : '')
  const intake = models.map(model => deviceText(model, [])).join(' + ')
  if (text === models[0] || text === models.join(' + ') || text === legacy || text === intake || text === intake + products ||
      lines.some(line => line.sku === 'DICH-VU-SUA-CHUA' && line.productName === text)) return ''
  for (const raw of [true, false]) {
    const descriptions = services.map((items, i) => {
      const names = items.map(service => raw ? service.name : describe(service, true))
      return names.length ? `Sửa (Thay) ${names.join(', ')} cho ${models[i]}` : `Sửa chữa cho ${models[i]}`
    })
    if (text === [...descriptions, ...extras].join(' + ')) return ''
  }
  return text
}
