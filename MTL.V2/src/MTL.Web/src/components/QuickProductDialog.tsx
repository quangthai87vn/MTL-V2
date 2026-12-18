import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { X } from 'lucide-react'
import { api, ApiError } from '../lib/api'
import { formatDateTime } from '../lib/displayFormat'
import type { Product } from '../types'
import { MoneyInput } from './InvoiceMoneyInput'
import { ProductSyncProgress } from './ProductSyncProgress'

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
  const now = vnTime(new Date().toISOString())
  const [price,setPrice] = useState(item.salePrice)
  const [date,setDate] = useState(() => field === 'stock' ? now : vnTime(item.createdAtUtc))
  const [stock,setStock] = useState(single ? item.availability : '')
  const [progress,setProgress] = useState(0)
  const tracked = field === 'stock' && products.some(p => p.trackInventory)
  const changeDate = field === 'date' || (field === 'stock' && !tracked && (stock === 'InStock' || stock === 'OutOfStock'))
  const targets = field === 'stock' && stock ? products.filter(p => p.availability !== stock) : products
  const linked = targets.filter(p => p.wooProductId).length
  const invalid = field === 'stock' ? tracked || !stock || !targets.length || (changeDate && (!date || date > now))
    : field === 'date' ? !date || date === vnTime(item.createdAtUtc) || date > now
    : !Number.isSafeInteger(price) || price <= 0 || price === item.salePrice || price > 999999999999
  const save = useMutation({
    retry: false,
    networkMode: 'always',
    mutationFn: async () => {
      const issues: string[] = []
      let count = 0
      const publishedAtUtc = changeDate ? new Date(date + '+07:00').toISOString() : undefined
      for (const [index, p] of targets.entries()) {
        setProgress(index + 1)
        try {
          const result = await api.put<{warning?: string}>(`/api/products/${p.id}/quick`, {
            concurrencyToken: p.concurrencyToken, field,
            availability: field === 'stock' ? stock : undefined,
            salePrice: field === 'price' ? price : undefined,
            publishedAtUtc,
          })
          if (result.warning) issues.push(`${p.sku || p.name}: ${result.warning}`)
          else count++
        } catch (error) {
          issues.push(`${p.sku || p.name}: ${error instanceof ApiError ? error.message : 'Chưa xác nhận được kết quả. Kiểm tra lại trước khi gửi lần nữa.'}`)
        }
      }
      return {count, issues}
    },
    onSuccess: ({count, issues}) => done(count ? `Đã cập nhật ${labels[field].toLowerCase()}${field === 'stock' && changeDate ? ' và ngày xuất bản' : ''} cho ${count} sản phẩm.` : '', issues.join(' · ')),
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
        {changeDate && <div className="quick-published">
          <label htmlFor="quick-published-at">Ngày xuất bản <span>(giờ Việt Nam)</span></label>
          <input id="quick-published-at" type="datetime-local" max={now} required value={date} onChange={e => setDate(e.target.value)} />
          {date > now ? <small role="alert">Ngày xuất bản không được ở tương lai.</small>
            : field === 'stock' && <small>{single ? 'Ngày đã lưu · ' + formatDateTime(item.createdAtUtc) : 'Chỉ đổi ngày cho sản phẩm có thay đổi trạng thái kho.'}</small>}
        </div>}
      </fieldset>
      {!tracked && field === 'stock' && !targets.length && <span>Chọn trạng thái khác để cập nhật sản phẩm.</span>}
      {targets.length > 0 && !tracked && <span>{linked ? `Lưu tại MTL và cập nhật ${linked} sản phẩm trên WooCommerce.` : 'Chỉ lưu tại MTL vì sản phẩm chưa liên kết WooCommerce.'}</span>}
      {save.isPending && <ProductSyncProgress label={progress
        ? `${targets[progress - 1]?.wooProductId ? 'Đang lưu và đồng bộ Woo' : 'Đang lưu tại MTL'} · Sản phẩm ${progress}/${targets.length}…`
        : 'Đang chuẩn bị lưu…'} />}
      {!tracked && <button className="primary-button" aria-busy={save.isPending} disabled={invalid || save.isPending}>{save.isPending ? 'Đang xử lý…' : linked ? 'Xác nhận và đồng bộ' : 'Lưu tại MTL'}</button>}
    </form>
  </dialog>
}
