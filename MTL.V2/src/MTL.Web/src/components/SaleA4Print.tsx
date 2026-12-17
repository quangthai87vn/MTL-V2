import { useEffect, useEffectEvent, useRef, useState } from 'react'
import './saleA4.css'
import { printContact } from './printContact'
import { PrintPreview, PrintedCopy } from './PrintPreview'

export type SaleA4 = {
  version: number; handover?: boolean; number: string; bars?: string; date: string; status: string; paid: boolean
  company: string; address?: string; phone?: string; website?: string | null; email?: string | null; logoPng?: string | null
  customer: string; customerPhone?: string; customerAddress?: string; issuer: string; printNotes?: string
  items: { name: string; configuration?: string; warranty?: string; unit: string; quantity: string; price: string; total: string }[]
  offers: string[]; words: string; amounts: { label: string; value: string; style: string }[]
}

function Barcode({ bars }: { bars?: string }) {
  if (!bars) return null
  let x = 10
  const rectangles = [...bars].map((digit, index) => {
    const left = x
    x += Number(digit)
    return index % 2 ? null : <rect key={index} x={left} width={Number(digit)} height="44"/>
  })
  return <svg width={((x + 10) * .254) + 'mm'} height="11.176mm" viewBox={`0 0 ${x + 10} 44`} fill="black">{rectangles}</svg>
}

// Measure with the exact printed widths and fonts. Only the copies are mutated, never React's source.
type Density = 'normal' | 'compact' | 'dense'

function paginate(source: HTMLElement, output: HTMLElement) {
  // Keep the original single-page design when it fits. Measure with the final
  // fonts and all totals/signatures, keeping the roomiest plan on equal counts.
  let best: Node[] | undefined
  for (const density of ['normal', 'compact', 'dense'] as const) {
    layout(source, output, density)
    const sheets = Array.from(output.children)
    const fits = sheets.every(sheet => {
      const end = sheet.querySelector('.sa-end')!.getBoundingClientRect()
      return sheet.querySelector('.sa-content')!.getBoundingClientRect().bottom <= end.top - 6
        && end.bottom <= sheet.getBoundingClientRect().bottom
        && sheet.scrollWidth <= sheet.clientWidth + 1
    })
    if (!fits) continue
    if (sheets.length === 1) return true
    if (!best || sheets.length < best.length) best = sheets
  }
  if (!best) return false
  output.replaceChildren(...best)
  return true
}

function layout(source: HTMLElement, output: HTMLElement, density: Density) {
  const compact = density !== 'normal'
  function addWarranty(grid: HTMLElement, header: boolean) {
    const cell = document.createElement('span')
    cell.className = 'sa-bh'
    const old = grid.querySelector('.sa-warranty')
    const value = old?.textContent?.trim() ?? ''
    const duration = value.match(/^Bảo hành +([0-9]+(?: +(?:ngày|tuần|tháng|năm))?)$/u)
    cell.textContent = header ? 'BH' : (duration?.[1] ?? value) || '—'
    old?.remove()
    grid.insertBefore(cell, grid.children.item(2))
  }
  const copy = (selector: string) => source.querySelector<HTMLElement>(selector)!.cloneNode(true) as HTMLElement
  output.replaceChildren()
  function page(continued: boolean, table = true) {
    const sheet = copy('.sa-sheet')
    const content = sheet.querySelector<HTMLElement>('.sa-content')!
    content.append(copy(continued ? '.sa-continued' : '.sa-start'))
    if (compact) {
      sheet.classList.add('sa-compact')
      if (density === 'dense') sheet.classList.add('sa-dense')
      const date = content.querySelector('.sa-date')
      if (date) content.querySelector('.sa-title > b')!.after(date)
    }
    if (table) {
      const columns = copy('.sa-columns')
      if (compact) addWarranty(columns, true)
      content.append(columns)
    }
    output.append(sheet)
    return content
  }
  let content = page(false)
  const exceeds = () => content.getBoundingClientRect().bottom > content.parentElement!.querySelector('.sa-end')!.getBoundingClientRect().top - 8
  const items = [...source.querySelectorAll<HTMLElement>('.sa-line')]
  for (const item of items) {
    const row = item.cloneNode(true) as HTMLElement
    if (compact) addWarranty(row, false)
    content.append(row)
    if (exceeds()) {
      row.remove()
      content = page(true)
      content.append(row)
    }
  }
  const payment = copy('.sa-payment')
  const signatures = copy('.sa-signatures')
  content.append(payment, signatures)
  if (exceeds()) {
    payment.remove()
    signatures.remove()
    // Keep the last article with the summary if the new page has room.
    const last = content.querySelector<HTMLElement>('.sa-line:last-child')
    const previous = content
    const move = last && content.querySelectorAll('.sa-line').length > 1
    content = page(true, !!move)
    if (move) content.append(last)
    content.append(payment, signatures)
    if (move && exceeds()) {
      previous.append(last)
      content.querySelector('.sa-columns')!.remove()
    }
  }
  if (exceeds()) {
    signatures.remove()
    content = page(true, false)
    content.append(signatures)
  }
  // Avoid stranding one item with the totals if the preceding page can spare a row.
  const previous = content.parentElement!.previousElementSibling?.querySelector('.sa-content')
  const lastItem = content.querySelector('.sa-line')
  if (previous && lastItem && content.querySelectorAll('.sa-line').length === 1
      && previous.querySelectorAll('.sa-line').length >= 3) {
    const neighbour = previous.querySelector('.sa-line:last-child')
    if (neighbour) {
      lastItem.before(neighbour)
      if (exceeds()) previous.append(neighbour)
    }
  }
  // Keep the writing area near the bottom even on very short invoices.
  const sheet = content.parentElement!.getBoundingClientRect()
  const sign = signatures.getBoundingClientRect()
  const targetTop = compact && content.querySelectorAll('.sa-line').length > 4
    ? content.parentElement!.querySelector('.sa-end')!.getBoundingClientRect().top - sign.height - sheet.width * 5 / 210
    : sheet.top + sheet.width * 190 / 210
  const shift = targetTop - sign.top
  if (shift > 0 && sign.bottom + shift < content.parentElement!.querySelector('.sa-end')!.getBoundingClientRect().top - 8)
    signatures.style.marginTop = (parseFloat(getComputedStyle(signatures).marginTop) + shift) + 'px'
  output.querySelectorAll('.sa-page').forEach((label, index, labels) => {
    label.textContent = `Trang ${index + 1} / ${labels.length}`
  })
}

export function SaleA4Print({data: d, logo, onClose, onConfirm, destination, disabled}: {
  data: SaleA4; logo?: string | null; onClose: () => void; onConfirm?: () => void; destination?: string; disabled?: boolean
}) {
  const [proof, setProof] = useState<{ data: SaleA4; node: HTMLElement; pages: number; logo?: string | null }>()
  const ready = proof && proof.data === d && logo === proof.logo ? proof : undefined
  const contact = printContact(d.website, d.email)
  const title = d.handover ? 'PHIẾU BÀN GIAO' : 'HÓA ĐƠN BÁN HÀNG'
  const signatures = d.handover ? ['NGƯỜI NHẬN MÁY', 'NGƯỜI BÀN GIAO'] : ['KHÁCH HÀNG', 'NGƯỜI LẬP PHIẾU']
  const source = useRef<HTMLDivElement>(null)
  const output = useRef<HTMLDivElement>(null)
  const close = useEffectEvent(onClose)
  useEffect(() => {
    let cancelled = false
    const src = source.current!
    const target = output.current!
    const image = src.querySelector('img')
    async function prepare() {
      if (image) {
        try { await image.decode() } catch { if (!cancelled) image.hidden = true }
      }
      await document.fonts.ready
      if (cancelled) return
      if (!paginate(src, target)) {
        window.alert('Có nội dung vượt vùng in A4. Vui lòng kiểm tra các dòng hàng và ghi chú trước khi in.')
        close()
        return
      }
      await Promise.allSettled([...target.querySelectorAll('img')].map(i => i.decode()))
      await new Promise(requestAnimationFrame)
      if (!cancelled) setProof({data:d, node:target, pages:target.children.length, logo})
    }
    void prepare()
    return () => { cancelled = true }
  }, [d, logo])
  return <>
    {ready ? <PrintPreview format="a4" reference={d.number + ' · ' + ready.pages + ' trang'}
      destination={destination || 'Trình duyệt / AirPrint'} onClose={onClose}
      warning={d.status === 'CẦN ĐỐI SOÁT'} disabled={disabled}
      onPrint={onConfirm ?? (()=>{ window.print(); onClose() })}>
      <PrintedCopy node={ready.node} a4/>
    </PrintPreview> : <div className="modal-backdrop save-print-backdrop no-print"><section className="modal-card save-print-dialog">
      <p role="status">Đang dàn trang A4…</p><button type="button" onClick={onClose}>Đóng</button>
    </section></div>}
    <div className="sale-a4">
    <div className="sa-source" ref={source} aria-hidden="true">
      <div className={d.handover ? 'sa-sheet sa-handover' : 'sa-sheet'}>
        <div className="sa-content"/>
        <div className="sa-end sa-rule">
          <div><strong>Cảm ơn Quý khách đã lựa chọn {d.company}!</strong><b>{d.website}</b></div>
          <div>Khi cần hỗ trợ bảo hành, vui lòng cung cấp mã {d.handover ? 'phiếu' : 'hóa đơn'}.<span className="sa-page"/></div>
        </div>
      </div>
      <div className="sa-start">
        <div className="sa-brand">
          {logo && <img src={logo} alt=""/>}
          <div><b>{d.company}</b>{d.address && <div>{d.address}</div>}{d.phone && <div>{d.phone}</div>}{contact && <strong className="sa-contact">{contact}</strong>}</div>
          <div className="sa-code"><Barcode bars={d.bars}/><b>{d.number}</b></div>
        </div>
        <div className="sa-title sa-rule"><b>{title}</b><strong>
          {!d.handover && d.paid && <svg width="5mm" height="5mm" viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth="1.6"><circle cx="10" cy="10" r="8.5"/><path d="m6 10 3 3 5-6"/></svg>}
          {d.status}</strong></div>
        <div className="sa-date">Ngày lập&#x3000;{d.date}</div>
        <div className="sa-buyer">
          <div><small>KHÁCH HÀNG</small>{d.customer}</div>
          <div><small>ĐIỆN THOẠI</small>{d.customerPhone || '—'}</div>
          <div><small>NGƯỜI LẬP</small>{d.issuer}</div>
        </div>
        {d.customerAddress && <div className="sa-note">Địa chỉ&#x3000;{d.customerAddress}</div>}
        {d.printNotes && <div className="sa-note">Ghi chú&#x3000;{d.printNotes}</div>}
      </div>
      <div className="sa-continued"><b>{title}</b><b>{d.number}</b></div>
      <div className="sa-columns sa-grid"><span>STT</span><span>{d.handover ? 'MÁY / DỊCH VỤ' : 'HÀNG HÓA / DỊCH VỤ'}</span><span>ĐVT</span><span>SL</span><span>ĐƠN GIÁ</span><span>THÀNH TIỀN</span></div>
      {d.items.map((item, i) => <div key={i} className="sa-line sa-grid">
        <span>{i + 1}</span><div><b>{item.name}</b>
          {item.configuration && <div className="sa-spec">{item.configuration}</div>}
          {item.warranty && <div className="sa-warranty">
            <svg width="4mm" height="4mm" viewBox="0 0 18 18" fill="none" stroke="currentColor" strokeWidth="1.5">
              <path d="M9 1 16 4V9Q16 14 9 17Q2 14 2 9V4Z M6 8l2 2 4-4"/></svg>{item.warranty}</div>}
        </div><span>{item.unit}</span><span>{item.quantity}</span><span>{item.price}</span><b>{item.total}</b>
      </div>)}
      <div className="sa-payment">
        <div>{d.offers.length > 0 && <><small>ƯU ĐÃI ÁP DỤNG</small>
          {d.offers.map((offer,i) => <div className="sa-offer" key={i}>{offer}</div>)}</>}
          <div className="sa-words"><small>SỐ TIỀN BẰNG CHỮ</small>{d.words}</div>
        </div>
        <div>{d.amounts.map(a => <div className={'sa-amount sa-' + a.style} key={a.label}>
          <span>{a.label}</span><span>{a.value}</span></div>)}</div>
      </div>
      <div className="sa-signatures">{signatures.map((label,i) =>
        <div key={label}><b>{label}</b><i>Ký và ghi rõ họ tên</i><div>{!d.handover && (i ? d.issuer : d.customer)}</div></div>)}</div>
    </div>
    <div ref={output} className="sa-pages"/>
  </div></>
}
