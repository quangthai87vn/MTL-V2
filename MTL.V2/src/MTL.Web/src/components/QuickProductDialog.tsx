import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { X } from 'lucide-react'
import { api } from '../lib/api'
import type { Product } from '../types'
import { MoneyInput } from './InvoiceMoneyInput'

export type QuickField = 'stock' | 'price' | 'date'
export type QuickTarget = { products: Product[]; field: QuickField }
const labels = { stock: 'Trạng thái kho', price: 'Giá bán', date: 'Ngày xuất bản' }
const states = { InStock: 'Còn hàng', OutOfStock: 'Hết hàng', OnBackorder: 'Đặt trước' }
const vnTime = (value: string) => new Date(new Date(value).getTime() + 7 * 3600000).toISOString().slice(0,16)

export function QuickProductDialog({ target, close, done }: {
  target: QuickTarget
  close: () => void
  done: (message: string, warning: string) => void
}) {
  const { products, field } = target
  const item = products[0]!
  const single = products.length === 1
  const linked = products.filter(p => p.wooProductId).length
  const [price,setPrice] = useState(item.salePrice)
  const [date,setDate] = useState(vnTime(item.createdAtUtc))
  const [stock,setStock] = useState(single ? item.availability : '')
  const [progress,setProgress] = useState(0)
  const tracked = field === 'stock' && products.some(p => p.trackInventory)
  const invalid = field === 'stock' ? tracked || !stock || products.every(p => p.availability === stock)
    : field === 'date' ? !date || date === vnTime(item.createdAtUtc) || date > vnTime(new Date().toISOString())
    : !Number.isSafeInteger(price) || price <= 0 || price === item.salePrice || price > 999999999999
  const save = useMutation({
    mutationFn: async () => {
      const issues: string[] = []
      let count = 0
      for (const p of products) {
        setProgress(n => n + 1)
        if (field === 'stock' && p.availability === stock) continue
        try {
          const result = await api.put<{warning?: string}>(`/api/products/${p.id}/quick`, {
            concurrencyToken: p.concurrencyToken, field,
            availability: field === 'stock' ? stock : undefined,
            salePrice: field === 'price' ? price : undefined,
            publishedAtUtc: field === 'date' ? new Date(date + ':00+07:00').toISOString() : undefined,
          })
          if (result.warning) issues.push(`${p.sku || p.name}: ${result.warning}`)
          else count++
        } catch (error) {
          issues.push(`${p.sku || p.name}: ${error instanceof Error ? error.message : 'Chưa xác nhận được thay đổi'}`)
        }
      }
      return {count, issues}
    },
    onSuccess: ({count, issues}) => done(count ? `Đã cập nhật ${labels[field].toLowerCase()} cho ${count} sản phẩm.` : '', issues.join(' · ')),
  })
  return <dialog className="quick-product" ref={node => { if (node && !node.open) node.showModal() }}
    onCancel={e => { e.preventDefault(); if (!save.isPending) close() }}>
    <form onSubmit={e => { e.preventDefault(); if (!invalid && !save.isPending) save.mutate() }}>
      <header><h2>{labels[field]}</h2><button type="button" className="icon-button" aria-label="Đóng" disabled={save.isPending} onClick={close}><X size={18}/></button></header>
      <strong>{single ? item.name : `${products.length} sản phẩm đã chọn`}</strong>
      {single && <span>{item.sku} · Hiện tại {field === 'stock' ? states[item.availability] : field === 'price' ? item.salePrice.toLocaleString('vi-VN') + ' ₫' : new Date(item.createdAtUtc).toLocaleString('vi-VN',{timeZone:'Asia/Ho_Chi_Minh'})}</span>}
      <fieldset disabled={save.isPending}>
        {field === 'stock' && (tracked ? <p>Đã chọn sản phẩm quản lý theo số lượng. Mở Kiểm kê kho hàng để chỉnh số lượng hoặc bỏ chọn sản phẩm đó.</p> :
          <div className="quick-stock">{Object.entries(states).map(([key,text]) => <button type="button" aria-pressed={key === stock} key={key} onClick={() => setStock(key)}>{text}</button>)}</div>)}
        {field === 'price' && <MoneyInput ariaLabel="Giá bán mới" value={price} onChange={setPrice}/>}
        {field === 'date' && <label>Giờ Việt Nam<input type="datetime-local" max={vnTime(new Date().toISOString())} required value={date} onChange={e => setDate(e.target.value)}/></label>}
      </fieldset>
      <span>{linked ? `Lưu tại MTL và cập nhật ${linked} sản phẩm trên WooCommerce.` : 'Chỉ lưu tại MTL vì sản phẩm chưa liên kết WooCommerce.'}</span>
      {!tracked && <button className="primary-button" disabled={invalid || save.isPending}>{save.isPending ? `Đang lưu ${progress}/${products.length}…` : linked ? 'Xác nhận và đồng bộ' : 'Lưu tại MTL'}</button>}
    </form>
  </dialog>
}
