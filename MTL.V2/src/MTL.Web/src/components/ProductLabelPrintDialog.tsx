import { StoreLabels } from './StorePrint'
import { Printer, ScanBarcode, Tag, X } from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import type { Product } from '../types'
import './productLabels.css'

type LabelSizeKey = '80x40' | '70x40' | '50x30'

const labelSizes: Record<LabelSizeKey, { label: string; width: number; height: number }> = {
  '80x40': { label: '80 × 40 mm', width: 80, height: 40 },
  '70x40': { label: '70 × 40 mm', width: 70, height: 40 },
  '50x30': { label: '50 × 30 mm', width: 50, height: 30 },
}

const priceFormat = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })

function escapeHtml(value: string) {
  return value.replace(/[&<>"']/g, (character) => ({
    '&': '&amp;',
    '<': '&lt;',
    '>': '&gt;',
    '"': '&quot;',
    "'": '&#039;',
  }[character] ?? character))
}

export function ProductLabelPrintDialog({ products, onClose }: { products: Product[]; onClose: () => void }) {
  const [barcode, setBarcode] = useState(true)
  const [submitted, setSubmitted] = useState(false)
  const [sizeKey, setSizeKey] = useState<LabelSizeKey>('50x30')
  const [copies, setCopies] = useState(1)
  const [printing, setPrinting] = useState(false)
  const active = useRef<HTMLIFrameElement | null>(null)
  useEffect(() => {
    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape' && !active.current && !document.querySelector('dialog.mtl-pv[open]')) onClose()
    }
    window.addEventListener('keydown', escape)
    return () => window.removeEventListener('keydown', escape)
  }, [onClose])
  useEffect(() => () => {
    active.current?.remove()
    active.current = null
  }, [])
  const size = labelSizes[sizeKey]
  const labels = useMemo(
    () => barcode ? [] : products.flatMap((product) => Array.from({ length: copies }, (_, copyIndex) => ({ product, copyIndex }))),
    [barcode, copies, products],
  )
  const productsWithoutPrice = products.filter((product) => product.salePrice <= 0).length

  const printLabels = () => {
    if (barcode || active.current || !labels.length) return
    const frame = document.createElement('iframe')
    active.current = frame
    setPrinting(true)
    const cleanup = () => {
      window.clearTimeout(timeout)
      if (active.current !== frame) return
      frame.remove()
      active.current = null
      setPrinting(false)
    }
    const timeout = window.setTimeout(cleanup, 120_000)
    frame.title = 'In tem sản phẩm'
    frame.style.position = 'fixed'
    frame.style.left = '-10000px'
    frame.style.top = '-10000px'
    frame.style.width = '1px'
    frame.style.height = '1px'
    frame.style.border = '0'

    const labelMarkup = labels.map(({ product }) => {
      const nameSize = labelTitleSize(product.name, sizeKey)
      const price = product.salePrice > 0 ? `${priceFormat.format(product.salePrice)} đ` : 'Liên hệ'

      return `<div class="label-sheet"><article class="product-price-label size-${sizeKey}">
        <h3 style="font-size:${nameSize}">${escapeHtml(product.name)}</h3>
        <strong>${escapeHtml(price)}</strong>
        <em>mytholaptop.vn</em>
      </article></div>`
    }).join('')

    frame.srcdoc = `<!doctype html><html lang="vi"><head><meta charset="utf-8"><title>In tem sản phẩm</title>
      <style>
        @page { size: ${size.width}mm ${size.height}mm; margin: 0; }
        * { box-sizing: border-box; }
        html, body { width: ${size.width}mm; margin: 0; padding: 0; background: #fff; }
        body { font-family: "Roboto", Arial, sans-serif; }
        .label-sheet { width: ${size.width}mm; height: ${size.height}mm; margin: 0; padding: 2mm; display: block; overflow: hidden; break-inside: avoid; page-break-inside: avoid; }
        .label-sheet + .label-sheet { break-before: page; page-break-before: always; }
        .product-price-label { width: 100%; height: 100%; padding: 2.2mm 3mm 1.8mm; display: flex; flex-direction: column; align-items: center; justify-content: center; overflow: hidden; border: .3mm solid #111; color: #111; background: #fff; text-align: center; }
        h3 { width: 100%; min-height: 0; margin: 0; flex: 1 1 auto; display: flex; align-items: center; justify-content: center; overflow: visible; overflow-wrap: anywhere; font-weight: 700; line-height: 1.04; letter-spacing: -.06mm; white-space: normal; }
        strong { margin-top: 1.1mm; font-size: 6.2mm; line-height: 1; letter-spacing: .05mm; }
        em { margin-top: 1.3mm; font-size: 3.1mm; line-height: 1; font-style: normal; }
        .size-50x30 { padding: 1.5mm 2mm 1.2mm; }
        .size-50x30 h3 { font-size: inherit; }
        .size-50x30 strong { flex: 0 0 auto; margin-top: .65mm; font-size: 4.5mm; }
        .size-50x30 em { flex: 0 0 auto; margin-top: .7mm; font-size: 2.35mm; }
      </style></head><body>${labelMarkup}</body></html>`

    frame.addEventListener('load', () => {
      const printWindow = frame.contentWindow
      const printDocument = frame.contentDocument
      if (!printWindow || !printDocument) return cleanup()
      printWindow.addEventListener('afterprint', cleanup, { once: true })
      void printDocument.fonts.ready.then(() => {
        if (active.current !== frame || !frame.isConnected) return
        printWindow.focus()
        printWindow.print()
      }).catch(cleanup)
    }, { once: true })

    document.body.appendChild(frame)
  }

  return createPortal(<div className="label-print-backdrop" role="presentation">
    <section className="label-print-dialog catalog-label-dialog" role="dialog" aria-modal="true" aria-labelledby="label-print-title">
      <header className="label-print-head">
        <div>
          <h2 id="label-print-title">In tem sản phẩm</h2>
          <p>{products.length} sản phẩm · {products.length * copies} tem</p>
        </div>
        <button type="button" className="icon-button" onClick={onClose} aria-label="Đóng cửa sổ in tem"><X size={21} /></button>
      </header>
      <div className="label-mode" role="group" aria-label="Loại tem">
        <button type="button" aria-pressed={barcode} disabled={printing || submitted} onClick={()=>setBarcode(true)}>
          <ScanBarcode size={18}/>Tem mã vạch
        </button>
        <button type="button" aria-pressed={!barcode} disabled={printing || submitted} onClick={()=>setBarcode(false)}>
          <Tag size={17}/>Tem giá
        </button>
      </div>
      <div className="label-print-toolbar">
        {barcode ? <div className="label-format"><span>Code 128 · SKU</span><strong>50 × 30 mm</strong></div> :
          <label>
            <span>Khổ tem giá</span>
            <select value={sizeKey} disabled={printing} onChange={event=>setSizeKey(event.target.value as LabelSizeKey)}>
              {Object.entries(labelSizes).map(([key, item]) => <option key={key} value={key}>{item.label}</option>)}
            </select>
          </label>}
        <label>
          <span>Số bản / sản phẩm</span>
          <span className="label-copies">
            <button type="button" aria-label="Giảm số bản" disabled={printing || submitted || copies === 1} onClick={()=>setCopies(copies-1)}>−</button>
            <input type="number" inputMode="numeric" aria-label="Số bản mỗi sản phẩm" min={1} max={20} step={1}
              disabled={printing || submitted} value={copies} onFocus={event=>event.target.select()}
              onChange={event=>setCopies(Math.min(20,Math.max(1,Math.trunc(Number(event.target.value) || 1))))}/>
            <button type="button" aria-label="Tăng số bản" disabled={printing || submitted || copies >= 20} onClick={()=>setCopies(copies+1)}>+</button>
          </span>
        </label>
      </div>
      {barcode ? <StoreLabels key={JSON.stringify([copies, ...products.map(p=>p.id)])}
        products={products} copies={copies} onClose={onClose} onSubmit={()=>setSubmitted(true)}/> : <>
      <style>{`@media print { @page { size: ${size.width}mm ${size.height}mm; margin: 0; } }`}</style>
      <div className="label-print-status" aria-live="polite">
        {productsWithoutPrice > 0 && <div className="label-price-warning">Có {productsWithoutPrice} sản phẩm chưa có giá bán; tem sẽ hiển thị “Liên hệ”.</div>}
      </div>

      <div className="label-print-area" aria-label="Bản xem trước tem sản phẩm">
        {labels.map(({ product, copyIndex }) => <div
          className="label-sheet"
          style={{ width: `${size.width}mm`, height: `${size.height}mm` }}
          key={`${product.id}-${copyIndex}`}
        >
          <article className={`product-price-label size-${sizeKey}`}>
            <h3 style={{ fontSize: labelTitleSize(product.name, sizeKey) }}>{product.name}</h3>
            <strong>{product.salePrice > 0 ? `${priceFormat.format(product.salePrice)} đ` : 'Liên hệ'}</strong>
            <em>mytholaptop.vn</em>
          </article>
        </div>)}
      </div>

      <footer className="label-print-actions">
        <small>Không có mã vạch · In từ trình duyệt, tỷ lệ 100%, không lề.</small>
        <span><strong>{labels.length}</strong> tem · khổ {size.width} × {size.height} mm</span>
        <div>
          <button type="button" className="secondary-button" onClick={onClose}>Đóng</button>
          <button type="button" className="secondary-button" disabled={printing || !labels.length} onClick={printLabels}><Printer size={18} /> {printing ? 'Đang mở hộp thoại…' : 'In tem giá'}</button>
        </div>
      </footer>
      </>}
    </section>
  </div>, document.body)
}

function labelTitleSize(name: string, size: LabelSizeKey) {
  if (size === '50x30') {
    if (name.length > 145) return '1.65mm'
    if (name.length > 110) return '1.9mm'
    if (name.length > 80) return '2.2mm'
    if (name.length > 52) return '2.55mm'
    return '2.9mm'
  }
  if (name.length > 150) return '2.25mm'
  if (name.length > 105) return '2.7mm'
  if (name.length > 70) return '3.2mm'
  return '3.8mm'
}
