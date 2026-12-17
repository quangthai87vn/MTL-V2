import { FileText, Printer, ReceiptText } from 'lucide-react'
import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import type { SalesInvoiceDetails, RepairOrder } from '../types'
import { stoppedRepair, repairForm, stage } from './repairLabels'

import { SaleA4Print, type SaleA4 } from './SaleA4Print'
import { StoreChoices, StoreInvoice, type PrintMode } from './StorePrint'

function title(machines: RepairOrder[]) {
  const first = machines[0]
  if (!first) return 'PHIẾU TIẾP NHẬN'
  return machines.every(item => stage(item) === stage(first)) ? repairForm(first) : 'PHIẾU SỬA CHỮA'
}

export function InvoicePrintDialog({ invoiceId, autoPrintMode, onClose }: {
  invoiceId: string; autoPrintMode?: PrintMode; onClose: () => void
}) {
  const [mode, printInvoice] = useState(autoPrintMode)
  const query = useQuery({ queryKey: ['invoice-print', invoiceId, mode === 'a4'], gcTime: 0,
    queryFn: () => api.get<SalesInvoiceDetails & { saleA4?: SaleA4 }>(`/api/sales/${invoiceId}${mode === 'a4' ? '?printA4=true' : ''}`) })
  const invoice = query.data
  const sale = mode === 'a4' && invoice?.type === 'Sale' && invoice.saleA4?.version === 1 ? invoice.saleA4 : null
  const machines = invoice?.repairs?.length ? invoice.repairs : invoice?.repair ? [invoice.repair] : []
  const wholeForm = title(machines)

  useEffect(() => {
    if (sale || !mode || mode==='store-a4' || mode==='store-bill' || mode==='store-label' || !invoice) return
    let cancelled = false
    const logo = document.querySelector<HTMLImageElement>('.invoice-print-template img')
    Promise.allSettled([document.fonts.ready, logo?.decode()]).then(() => {
      if (!cancelled) {
        window.print()
        onClose()
      }
    })
    return () => { cancelled = true }
  }, [invoice, mode, onClose, sale])

  useEffect(() => {
    function escape(event: KeyboardEvent) { if (event.key === 'Escape') onClose() }
    window.addEventListener('keydown', escape)
    return () => window.removeEventListener('keydown', escape)
  }, [onClose])

  if (mode==='store-a4' || mode==='store-bill' || mode==='store-label') return <StoreInvoice mode={mode} invoiceId={invoiceId} onClose={onClose}/>
  if (!invoice) return <div className="modal-backdrop save-print-backdrop"><section className="modal-card save-print-dialog">
    <p>{query.error?.message ?? 'Đang tải phiếu…'}</p><button type="button" className="secondary-button" onClick={onClose}>Đóng</button>
  </section></div>
  if (sale) return createPortal(<SaleA4Print data={sale} logo={invoice.company.logoDataUrl} onClose={onClose}/>, document.body)
  if (mode) return createPortal(<InvoicePrintTemplate invoice={invoice} mode={mode} />, document.body)
  return <div className="modal-backdrop save-print-backdrop no-print" role="dialog" aria-modal="true" aria-label="In phiếu" onMouseDown={event => { event.stopPropagation(); onClose() }}>
        <section className="modal-card save-print-dialog" onMouseDown={event => event.stopPropagation()}>
          <h3>{invoice.type === 'Sale' ? 'HOÁ ĐƠN BÁN HÀNG' : wholeForm}</h3>
          {invoice.type === 'Sale' && <a className="secondary-button" target="_blank" rel="noopener noreferrer"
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

function InvoicePrintTemplate({ invoice, mode }: { invoice: SalesInvoiceDetails; mode: 'a4' | 'bill' }) {
  const printedAt = formatPrintDateTime(new Date())
  const invoiceDate = formatPrintDate(new Date(invoice.invoiceDateUtc))
  const mtl = invoice.company.name?.trim().toUpperCase() === 'MỸ THO LAPTOP' || /^https?:\/\/(www\.)?mytholaptop\.vn\/?$/i.test(invoice.company.website ?? '')
  const address = invoice.company.address?.trim() || (mtl ? '46/7 Lê Thị Hồng Gấm, P. Thới Sơn, Đồng Tháp' : '')
  const website = invoice.company.website?.trim() || (mtl ? 'https://mytholaptop.vn' : '')
  const contact = [invoice.company.email?.trim(), website.replace(/^https?:\/\//i, '')].filter(Boolean).join(' · ')
  const companyPhone = (invoice.company.phone?.trim() || (mtl ? '(KD) 0907.077.226 · (KT) 0918.73.82.81' : ''))?.replace(/^hotline:\s*/i, '')
  const repairs = invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []
  const stopped = repairs.some(stoppedRepair) || invoice.repairStatus === 'Cancelled'
  const repairDocumentTitle = invoice.repairStatus === 'Cancelled' ? 'PHIẾU ĐÃ HỦY' : stopped ? (invoice.deliveredAtUtc ? 'PHIẾU TRẢ MÁY · NGỪNG SỬA' : 'NGỪNG SỬA · CHỜ NHẬN') : title(repairs)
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

  return <article className={`invoice-print-template print-${mode}`} aria-hidden="true">
    <header className="print-invoice-header">
      <div className="print-company-block">
        {invoice.company.logoDataUrl && <img src={invoice.company.logoDataUrl} alt="Logo công ty" />}
        <div><h1>{invoice.company.name || 'MỸ THO LAPTOP'}</h1>{address && <p>{address}</p>}{companyPhone && <p>Hotline: {companyPhone}</p>}{contact && <p>{contact}</p>}</div>
      </div>
      <div className="print-document-title"><h2>{invoice.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN'}</h2><div className="print-document-meta"><span><b>Mã phiếu:</b> {invoice.number}</span><span><b>Ngày lập:</b> {invoiceDate}</span></div></div>
    </header>

    <section className="print-customer-order">
      <div><h3>THÔNG TIN KHÁCH HÀNG</h3><p className="print-customer-line"><span><b>Khách hàng:</b> {invoice.customerName}</span><span><b>Điện thoại:</b> {invoice.customerPhone || '—'}</span></p>{invoice.customerAddress && <p className="print-customer-address"><b>Địa chỉ:</b> {invoice.customerAddress}</p>}</div>
      <div className="print-order-line"><h3>THÔNG TIN ĐƠN HÀNG</h3><div style={{display:'flex',justifyContent:'space-between',gap:'1mm',alignItems:'baseline'}}><p><b>Người lập:</b> {invoice.issuer.name}</p>{invoice.type === 'Repair' && invoice.expectedReturnAtUtc && <p><b>Dự kiến trả:</b> {formatPrintDate(new Date(invoice.expectedReturnAtUtc))}</p>}</div></div>
    </section>

    {invoice.printNotes && <section className="print-invoice-note"><b>Ghi chú:</b> <span>{invoice.printNotes}</span></section>}

    <table className="print-lines-table">
      <thead><tr><th>STT</th><th>HÀNG HÓA / DỊCH VỤ</th><th>SL</th><th>ĐƠN GIÁ</th><th>THÀNH TIỀN</th></tr></thead>
      <tbody>
        {printLines.map((line, index) => <tr key={line.key}><td>{index + 1}</td><td>{line.productName}<small>{mode === 'bill' && `${line.quantity} × ${formatPrintMoney(line.unitPrice)} · `}{line.unitName}{line.warrantyPeriod ? ` · ${formatWarrantyLabel(line.warrantyPeriod)}` : ''}</small></td><td>{line.quantity.toLocaleString('vi-VN')}</td><td>{formatPrintMoney(line.unitPrice)}</td><td>{formatPrintMoney(line.lineTotal)}</td></tr>)}
        {!stopped && invoice.discounts.map((discount, index) => <tr className="print-discount-row" key={discount.id || `${discount.source}-${index}`}><td>{printLines.length + index + 1}</td><td>{discount.source === 'Voucher' ? `Voucher ${discount.code || ''} — ${discount.name}` : discount.name}</td><td>1</td><td>{discount.amount ? '−' + formatPrintMoney(discount.amount) : '0'}</td><td>{discount.amount ? '−' + formatPrintMoney(discount.amount) : '0'}</td></tr>)}
      </tbody>
    </table>

    <section className="print-payment-summary">
      <h3>{invoice.type === 'Repair' ? 'THANH TOÁN TOÀN PHIẾU' : 'THÔNG TIN THANH TOÁN'}</h3>
      <dl><div className="print-total"><dt>Tổng cộng:</dt><dd>{formatPrintMoney(invoice.totalAmount)} đ</dd></div>{stopped && invoice.refundedAmount > 0 && <div><dt>Đã hoàn:</dt><dd>{formatPrintMoney(invoice.refundedAmount)} đ</dd></div>}<div><dt>{stopped ? 'Thực thu' : 'Đã thu'}:</dt><dd>{formatPrintMoney(invoice.paidAmount)} đ</dd></div><div><dt>Còn phải thu:</dt><dd>{formatPrintMoney(invoice.outstandingAmount)} đ</dd></div></dl>
    </section>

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
