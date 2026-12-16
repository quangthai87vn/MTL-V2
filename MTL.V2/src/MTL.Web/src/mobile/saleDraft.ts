import type { Product, SalesOrderStatus, SalesSettlementMode } from '../types'
import type { CartLine } from '../components/SalesInvoiceDialog'

export function canUseCustomer(id?:string, name?:string, phone?:string) {
  return !!id && !!name?.trim() && (phone ?? '').replace(/\D/g,'').length >= 8
}

export function initialSaleStep(edit:boolean, copy:boolean, selected:boolean) {
  return edit ? 0 : !copy && selected ? 2 : 1
}

export function settlementFor(status: SalesOrderStatus, mode: SalesSettlementMode, amount:number, due:number): SalesSettlementMode {
  if (mode !== 'Deposit' && mode !== 'PartialPayment') return mode
  if (amount === due && amount > 0) return 'FullPayment'
  return status === 'Delivered' ? 'PartialPayment' : 'Deposit'
}

export function lineError(line: CartLine) {
  if (!line.name.trim() || !line.unitName.trim()) return 'Nhập tên và đơn vị.'
  if (!(line.quantity > 0) || !Number.isFinite(line.quantity) || (line.product?.hasSerials && !Number.isInteger(line.quantity)))
    return 'Kiểm tra số lượng.'
  if (line.unitPrice < 0 || line.discountAmount < 0 || line.discountAmount > line.unitPrice*line.quantity)
    return 'Chiết khấu không được lớn hơn giá trị dòng hàng.'
  return ''
}

export function stockError(product:Product, lines:CartLine[], extra = 0) {
  if (product.status !== 'Active' || product.availability !== 'InStock') return 'Hàng đã ngừng bán hoặc hết hàng.'
  if (!product.trackInventory) return ''
  if (product.availableQuantity == null || product.hasSerials == null) return 'Chưa kiểm tra được tồn kho.'
  const qty = lines.filter(l => l.productId === product.id).reduce((n,l) => n+l.quantity,extra)
  return qty > product.availableQuantity ? product.name+' chỉ còn '+product.availableQuantity+' khả dụng.' : ''
}

export type SerialOptions = { lineId:string; reserved:string[]; available:string[] }
export function deliveryLines(rows:SerialOptions[], picks:Record<string,string[]>, lines:{id:string;quantity:number}[]) {
  const used = new Set<string>()
  return rows.map(row => {
    const serialNumbers = picks[row.lineId] ?? row.reserved
    if (serialNumbers.length !== lines.find(l => l.id === row.lineId)?.quantity)
      throw new Error('Chọn đủ serial cho từng dòng.')
    for (const s of serialNumbers) {
      if (!s || used.has(s.toUpperCase()) || ![...row.reserved,...row.available].includes(s))
        throw new Error('Serial bị trùng hoặc không còn khả dụng.')
      used.add(s.toUpperCase())
    }
    return {salesInvoiceLineId:row.lineId, serialNumbers}
  })
}

export function saleDelivery(lines:ReturnType<typeof deliveryLines>, payment:object|null, remaining:number, due:string, reason:string, now:string) {
  return {deliveredAtUtc:now, lines, payments:payment ? [payment] : [],
    paymentDueDateUtc:remaining ? due : null, debtReason:remaining ? reason.trim() : null}
}

// The separate handover endpoint always enforces its own debt policy.
export function needsSaleDebtApproval(status: SalesOrderStatus, remaining: number, installment: boolean) {
  return status === 'Delivered' && remaining > 0 && !installment
}
