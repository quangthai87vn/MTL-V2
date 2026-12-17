import { FileText, Printer, ReceiptText } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import type { SalesInvoiceDetails } from '../types'
import { stoppedRepair, repairForm, stage } from './repairLabels'

import { PrintPreview, PrintedCopy } from './PrintPreview'
import { BrowserBill } from './BillPreview'
import { printContact } from './printContact'
import { SaleA4Print, type SaleA4 } from './SaleA4Print'
import { StoreChoices, StoreInvoice, type PrintMode } from './StorePrint'

function repairMachines(invoice: SalesInvoiceDetails) {
  return invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []
}

function repairTitle(invoice: SalesInvoiceDetails, model?: SaleA4) {
  if (invoice.status === 'Cancelled' || invoice.repairStatus === 'Cancelled') return 'PHIẾU ĐÃ HỦY'
  const machines = repairMachines(invoice)
  if (invoice.repairStatus === 'Stopped' || machines.some(stoppedRepair))
    return invoice.deliveredAtUtc ? 'PHIẾU TRẢ MÁY · NGỪNG SỬA' : 'NGỪNG SỬA · CHỜ NHẬN'
  if (model?.handover) return 'PHIẾU BÀN GIAO'
  const first = machines[0]
  if (!first) return 'PHIẾU TIẾP NHẬN'
  return machines.every(item => stage(item) === stage(first)) ? repairForm(first) : 'PHIẾU SỬA CHỮA'
}

export function InvoicePrintDialog({ invoiceId, autoPrintMode, onClose }: {
  invoiceId: string; autoPrintMode?: PrintMode; onClose: () => void
}) {
  const [mode, printInvoice] = useState(autoPrintMode)
  const station = mode==='store-a4' || mode==='store-bill' || mode==='store-label'
  const query = useQuery({ queryKey: ['invoice-print-preview', invoiceId], gcTime: 0, enabled: !station && mode!=='bill',
    refetchOnWindowFocus: false, refetchOnReconnect: false, retry: false,
    queryFn: () => api.get<SalesInvoiceDetails & { saleA4?: SaleA4 }>(`/api/sales/${invoiceId}?printA4=true`) })
  const invoice = query.data
  // Both print routes use the API's whole-ticket decision. A single ready device
  // must never turn an in-progress repair ticket into a handover document.
  const form = invoice?.saleA4
  const model = invoice?.type === 'Repair'
    ? (form?.version === 2 && form.handover ? form : undefined)
    : (form?.version === 1 && !form.handover ? form : undefined)

  useEffect(() => {
    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape' && !document.querySelector('dialog.mtl-pv[open]')) onClose()
    }
    window.addEventListener('keydown', escape)
    return () => window.removeEventListener('keydown', escape)
  }, [onClose])

  if (mode==='bill') return <BrowserBill invoiceId={invoiceId} onClose={onClose}/>
  if (mode==='store-a4' || mode==='store-bill' || mode==='store-label') return <StoreInvoice mode={mode} invoiceId={invoiceId} onClose={onClose}/>
  if (!invoice) return <div className="modal-backdrop save-print-backdrop"><section className="modal-card save-print-dialog">
    <p>{query.error?.message ?? 'Đang tải phiếu…'}</p><button type="button" className="secondary-button" onClick={onClose}>Đóng</button>
  </section></div>
  if (mode && (invoice.type === 'Sale' || form?.handover) && !model) return <div className="modal-backdrop save-print-backdrop">
    <section className="modal-card save-print-dialog"><p role="alert">Mẫu in chưa tương thích. Hãy kiểm tra phiên bản ứng dụng và API.</p>
      <button type="button" onClick={onClose}>Đóng</button></section></div>
  if (mode === 'a4' && model) return createPortal(<SaleA4Print data={model} logo={invoice.company.logoDataUrl} onClose={onClose}/>, document.body)
  if (mode) return createPortal(<BrowserPreview key={invoiceId + mode} invoice={invoice} model={model} mode={mode} onClose={onClose}/>, document.body)
  return <div className="modal-backdrop save-print-backdrop no-print" role="dialog" aria-modal="true" aria-label="In phiếu" onMouseDown={event => { event.stopPropagation(); onClose() }}>
        <section className="modal-card save-print-dialog" onMouseDown={event => event.stopPropagation()}>
          <h3>{invoice.type === 'Sale' ? 'HOÁ ĐƠN BÁN HÀNG' : repairTitle(invoice, model)}</h3>
          {(invoice.type === 'Sale' || model?.handover) && <a className="secondary-button" target="_blank" rel="noopener noreferrer"
            href={`/api/print/sales/${encodeURIComponent(invoiceId)}/a4.pdf`}>
            <FileText size={18} /> Xem PDF A4
          </a>}
          <StoreChoices choose={printInvoice} repair={invoice.type === 'Repair'}/>
          <div className="save-print-options">
            <button type="button" onClick={() => printInvoice('a4')}><Printer size={20} /> In A4</button>
            <button type="button" onClick={() => printInvoice('bill')}><ReceiptText size={20} /> In bill 80 mm</button>
          </div>
        </section>
      </div>
}

type BrowserProps = { invoice: SalesInvoiceDetails; mode: 'a4'; model?: SaleA4 }
function BrowserPreview({invoice, mode, model, onClose}: BrowserProps & {onClose:()=>void}) {
  const ref = useRef<HTMLElement>(null)
  const [proof, setProof] = useState<{node:HTMLElement;invoice:SalesInvoiceDetails}>()
  useEffect(() => {
    const node = ref.current!
    let cancelled = false
    Promise.allSettled([document.fonts.ready, node.querySelector('img')?.decode()]).then(() => {
      if (!cancelled) setProof({node,invoice})
    })
    return () => { cancelled = true }
  }, [invoice])
  return <>
    <InvoicePrintTemplate invoice={invoice} mode={mode} ref={ref} model={model}/>
    {proof && proof.invoice===invoice ? <PrintPreview format={mode} reference={invoice.number}
      destination="Trình duyệt / AirPrint" onClose={onClose}
      warning={model?.status === 'CẦN ĐỐI SOÁT'} onPrint={()=>{window.print();onClose()}}>
      <PrintedCopy node={proof.node}/>
    </PrintPreview> : <div className="modal-backdrop save-print-backdrop no-print">
      <section className="modal-card save-print-dialog"><p role="status">Đang chuẩn bị bản xem trước…</p>
        <button type="button" onClick={onClose}>Đóng</button></section></div>}
  </>
}

function InvoicePrintTemplate({ invoice, mode, model, ref }: BrowserProps & {ref:React.Ref<HTMLElement>}) {
  const printedAt = formatPrintDateTime(new Date())
  const invoiceDate = model?.handover ? model.date.replace(/\s+·\s+/u, ' ') : formatPrintDate(new Date(invoice.invoiceDateUtc))
  const address = invoice.company.address?.trim()
  const contact = printContact(invoice.company.website, invoice.company.email)
  const companyPhone = invoice.company.phone?.trim().replace(/^hotline:\s*/i, '')
  const repairs = repairMachines(invoice)
  const stopped = invoice.repairStatus === 'Stopped' || repairs.some(stoppedRepair)
  const repairDocumentTitle = repairTitle(invoice, model)
  const repairServiceLines = repairs.flatMap((repair, repairIndex) => (repair.services?.length ? repair.services : [{ id: repair.id, name: repair.serviceTypes?.map(item => item.name).join(', ') || 'Sửa chữa', amount: repair.estimatedCost, notes: '', warrantyPeriod: '' }]).map((service, serviceIndex) => ({
    key: `repair-${repair.id || repairIndex}-${service.id}-${serviceIndex}`,
    productName: `${service.name}${service.notes ? ` — ${service.notes}` : ''} cho ${repair.deviceModel}`,
    unitName: 'Dịch vụ',
    warrantyPeriod: service.warrantyPeriod,
    quantity: 1,
    unitPrice: service.amount,
    lineTotal: service.amount,
  })))
  const nonRepairLines = invoice.lines
    .filter((line) => line.sku !== 'DICH-VU-SUA-CHUA')
    .map((line) => ({ ...line, key: line.id }))
  const printLines = stopped ? [{ key: 'check', productName: 'Phí kiểm tra · ' + repairs.map(item => item.deviceModel).join(', '), unitName: 'Phiếu', quantity: 1, warrantyPeriod: '', unitPrice: invoice.totalAmount, lineTotal: invoice.totalAmount }] : invoice.type === 'Repair' && repairServiceLines.length > 0
    ? [...repairServiceLines, ...nonRepairLines]
    : invoice.lines.map((line) => ({ ...line, key: line.id }))

  return <article ref={ref} className={`invoice-print-template print-${mode}`} aria-hidden="true">
    <header className="print-invoice-header">
      <div className="print-company-block">
        {invoice.company.logoDataUrl && <img src={invoice.company.logoDataUrl} alt="Logo công ty" />}
        <div><h1>{invoice.company.name || 'MỸ THO LAPTOP'}</h1>{address && <p>{address}</p>}{companyPhone && <p>Hotline: {companyPhone}</p>}{contact && <p>{contact}</p>}</div>
      </div>
      <div className="print-document-title"><h2>{invoice.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN'}</h2>
        {model?.handover && <div style={{textAlign:'center'}}><b>{model.status}</b></div>}
        <div className="print-document-meta" style={model?.handover ? {flexWrap:'wrap'} : undefined}><span><b>Mã phiếu:</b> {invoice.number}</span><span><b>Ngày lập:</b> {invoiceDate}</span></div></div>
    </header>

    <section className="print-customer-order">
      <div><h3>THÔNG TIN KHÁCH HÀNG</h3><p className="print-customer-line"><span><b>Khách hàng:</b> {invoice.customerName}</span><span><b>Điện thoại:</b> {invoice.customerPhone || '—'}</span></p>{invoice.customerAddress && <p className="print-customer-address"><b>Địa chỉ:</b> {invoice.customerAddress}</p>}</div>
      <div className="print-order-line"><h3>THÔNG TIN ĐƠN HÀNG</h3><div style={{display:'flex',justifyContent:'space-between',gap:'1mm',alignItems:'baseline'}}><p><b>Người lập:</b> {invoice.issuer.name}</p>{invoice.type === 'Repair' && !model?.handover && invoice.expectedReturnAtUtc && <p><b>Dự kiến trả:</b> {formatPrintDate(new Date(invoice.expectedReturnAtUtc))}</p>}</div></div>
    </section>

    {invoice.printNotes && <section className="print-invoice-note"><b>Ghi chú:</b> <span>{invoice.printNotes}</span></section>}

    <table className="print-lines-table">
      <thead><tr><th>STT</th><th>{model?.handover ? 'MÁY / DỊCH VỤ' : 'HÀNG HÓA / DỊCH VỤ'}</th><th>SL</th><th>ĐƠN GIÁ</th><th>THÀNH TIỀN</th></tr></thead>
      <tbody>
        {model?.handover ? model.items.map((item, index) => <tr key={index}>
          <td>{index + 1}</td><td><b>{item.name}</b>
            {item.configuration && <div style={{whiteSpace:'pre-line'}}>{item.configuration}</div>}
            <small>{item.quantity} × {item.price} · {item.unit}{item.warranty && ' · ' + item.warranty}</small>
          </td><td>{item.quantity}</td><td>{item.price}</td><td>{item.total}</td>
        </tr>) : printLines.map((line, index) => <tr key={line.key}><td>{index + 1}</td><td>{line.productName}<small>{line.unitName}{line.warrantyPeriod ? ` · ${formatWarrantyLabel(line.warrantyPeriod)}` : ''}</small></td><td>{line.quantity.toLocaleString('vi-VN')}</td><td>{formatPrintMoney(line.unitPrice)}</td><td>{formatPrintMoney(line.lineTotal)}</td></tr>)}
        {!model && !stopped && invoice.discounts.map((discount, index) => <tr className="print-discount-row" key={discount.id || `${discount.source}-${index}`}><td>{printLines.length + index + 1}</td><td>{discount.source === 'Voucher' ? `Voucher ${discount.code || ''} — ${discount.name}` : discount.name}</td><td>1</td><td>{discount.amount ? '−' + formatPrintMoney(discount.amount) : '0'}</td><td>{discount.amount ? '−' + formatPrintMoney(discount.amount) : '0'}</td></tr>)}
      </tbody>
    </table>

    {model && model.offers.length > 0 && <section className="print-invoice-note">
      <b>Ưu đãi áp dụng</b>{model.offers.map((offer,i)=><div key={i}>{offer}</div>)}
    </section>}
    <section className="print-payment-summary">
      <h3>{invoice.type === 'Repair' ? 'THANH TOÁN TOÀN PHIẾU' : 'THÔNG TIN THANH TOÁN'}</h3>
      {model ? <div>{!model.handover && <strong>{model.status}</strong>}<dl>
        {model.amounts.map((row,i)=><div key={i} className={row.style==='total'?'print-total':undefined}>
          <dt>{row.label}</dt><dd>{row.value}</dd></div>)}
      </dl></div> : <dl><div className="print-total"><dt>Tổng cộng:</dt><dd>{formatPrintMoney(invoice.totalAmount)} đ</dd></div>{stopped && invoice.refundedAmount > 0 && <div><dt>Đã hoàn:</dt><dd>{formatPrintMoney(invoice.refundedAmount)} đ</dd></div>}<div><dt>{stopped ? 'Thực thu' : 'Đã thu'}:</dt><dd>{formatPrintMoney(invoice.paidAmount)} đ</dd></div><div><dt>Còn phải thu:</dt><dd>{formatPrintMoney(invoice.outstandingAmount)} đ</dd></div></dl>}
    </section>

    {model?.handover && <section style={{display:'flex', justifyContent:'space-around', minHeight:'14mm', breakInside:'avoid'}}>
      <b>Người nhận</b><b>Người bàn giao</b>
    </section>}
    {(invoice.type === 'Sale' || repairDocumentTitle === 'HOÁ ĐƠN SỬA CHỮA') && <>
    <p className="print-amount-words">SỐ TIỀN (BẰNG CHỮ): {numberToVietnamese(invoice.totalAmount).toUpperCase()}.</p>
    <section className="print-signatures"><div><b>Khách hàng</b><span>Ký, họ tên</span></div><div><b>Thủ kho</b><span>Ký, họ tên</span></div><div><b>Triển khai</b><span>Ký, họ tên</span></div><div><b>Người bán hàng</b><span>Ký, họ tên</span></div></section>
    </>}
    <footer>Hệ thống phần mềm MTL TECHNOLOGY — Ngày in: {printedAt}</footer>
  </article>
}

function formatPrintMoney(value: number) {
  return Math.round(value).toLocaleString('vi-VN')
}

function formatWarrantyLabel(value?: string) {
  if (!value) return 'Bảo hành —'
  return value === 'Không BH' ? value : `Bảo hành ${value}`
}

function formatPrintDateTime(value: Date) {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${pad(value.getDate())}/${pad(value.getMonth() + 1)}/${value.getFullYear()} ${pad(value.getHours())}:${pad(value.getMinutes())}`
}

function formatPrintDate(value: Date) {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${pad(value.getDate())}/${pad(value.getMonth() + 1)}/${value.getFullYear()}`
}

function numberToVietnamese(value: number) {
  const number = Math.max(0, Math.round(value))
  if (number === 0) return 'Không đồng chẵn'
  const scale = ['', 'nghìn', 'triệu', 'tỷ', 'nghìn tỷ', 'triệu tỷ']
  const groups: number[] = []
  let remaining = number
  while (remaining > 0) {
    groups.push(remaining % 1000)
    remaining = Math.floor(remaining / 1000)
  }
  const words: string[] = []
  for (let index = groups.length - 1; index >= 0; index -= 1) {
    const group = groups[index] ?? 0
    if (group === 0) continue
    words.push(readThreeDigits(group, index < groups.length - 1 && group < 100))
    const scaleName = scale[index]
    if (scaleName) words.push(scaleName)
  }
  return `${words.join(' ').replace(/\s+/g, ' ').trim()} đồng chẵn`.replace(/^./, (letter) => letter.toUpperCase())
}

function readThreeDigits(value: number, full: boolean) {
  const digits = ['không', 'một', 'hai', 'ba', 'bốn', 'năm', 'sáu', 'bảy', 'tám', 'chín']
  const digit = (index: number) => digits[index] ?? ''
  const hundred = Math.floor(value / 100)
  const ten = Math.floor((value % 100) / 10)
  const unit = value % 10
  const words: string[] = []
  if (hundred > 0 || full) words.push(`${digit(hundred)} trăm`)
  if (ten > 1) {
    words.push(`${digit(ten)} mươi`)
    if (unit === 1) words.push('mốt')
    else if (unit === 5) words.push('lăm')
    else if (unit > 0) words.push(digit(unit))
  } else if (ten === 1) {
    words.push('mười')
    if (unit === 5) words.push('lăm')
    else if (unit > 0) words.push(digit(unit))
  } else if (unit > 0) {
    if (hundred > 0 || full) words.push('lẻ')
    words.push(digit(unit))
  }
  return words.join(' ')
}
