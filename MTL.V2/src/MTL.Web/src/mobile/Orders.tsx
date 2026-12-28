import { Link } from 'react-router-dom'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { ChevronRight, CircleCheck, ReceiptText, RefreshCw, Wrench, X } from 'lucide-react'
import { api, ApiError } from '../lib/api'
import { currency, formatDateTime } from '../lib/displayFormat'
import { compactProductSummary } from '../lib/productSummary'
import { InvoiceReceipts } from './InvoiceReceipts'
import { invoicePaymentHint } from '../lib/invoicePayment'
import { listStatus, listSummary, processingLabel, salesOrderLabel } from '../lib/invoiceStatus'
import type { SalesInvoice, SalesInvoiceDetails } from '../types'
import { CustomerPhone } from './CustomerPhone'

function Status({ row }: { row: SalesInvoice }) {
  const {tone, label} = listStatus(row)
  return <span className="bill-state order-label" data-order-tone={tone}>{label}</span>
}

function Contact({ row, icon = false }: { row: SalesInvoice; icon?: boolean }) {
  return <div className="bill-contact">
    <strong>{row.customerName || 'Khách lẻ'}</strong>
    {row.customerPhone && <CustomerPhone number={row.customerPhone} icon={icon}/>}
    {!row.customerPhone && <span className="bill-missing-tag">Chưa có SĐT</span>}
  </div>
}

function Reference({ row }: { row: SalesInvoice }) {
  return <div className="bill-meta">
    {row.type === 'Repair' ? <Wrench size={15} aria-label="Sửa chữa"/> : <ReceiptText size={15} aria-label="Bán hàng"/>}
    <span>{row.number}</span>
    <time dateTime={row.invoiceDateUtc}>{formatDateTime(row.invoiceDateUtc)}</time>
  </div>
}

type ListProps = {
  rows?: SalesInvoice[]
  total: number
  loading: boolean
  refreshing: boolean
  refresh: () => void
  open: (row: SalesInvoice) => void
  actions: (row: SalesInvoice) => ReactNode
  reset: () => void
  filtered: boolean
  sort: string
  changeSort: (value: string) => void
}

export function InvoiceCards({ rows, total, loading, refreshing, refresh, open, actions, reset, filtered, sort, changeSort }: ListProps) {
  const [receipt, setReceipt] = useState<SalesInvoice | null>(null)
  return <div className="bill-list" aria-busy={loading}>
    <div className="bill-count">
      <strong role="status">{loading ? 'Đang tìm…' : rows && total.toLocaleString('vi-VN') + ' hóa đơn'}</strong>
      <button type="button" aria-label="Tải lại hóa đơn" disabled={refreshing || loading} onClick={refresh}><RefreshCw size={16}/></button>
      <select value={sort} aria-label="Sắp xếp hóa đơn" onChange={e => changeSort(e.target.value)}>
        <option value="date">Mới nhất trước</option>
        <option value="oldest">Cũ nhất trước</option>
        <option value="updated">Mới cập nhật</option>
        <option value="total">Tổng tiền cao nhất</option>
        <option value="debt">Nợ nhiều nhất</option>
      </select>
    </div>
    {rows?.map(row => {
      const summary = listSummary(row)
      const product = row.type === 'Sale' ? compactProductSummary(summary) : null
      const hint = invoicePaymentHint(row)
      return <article key={row.id} className="bill-card" data-order-tone={listStatus(row).tone}>
        <Contact row={row} icon/>
        <Reference row={row}/>
        {product ? <div className="bill-product" title={summary}>
          <strong>{product.model}</strong>
          <span>{product.specs}</span>
        </div> : summary && <p>{summary}</p>}
        <footer>
          <div className="bill-status">
            <Status row={row}/>
            {hint && <button type="button" className="bill-payment" aria-haspopup="dialog"
              aria-label={['Chi tiết khoản thu', row.number, hint.paid && 'Đã thu đủ', hint.label,
                hint.due && 'Còn thu ' + currency.format(hint.due)].filter(Boolean).join(' · ')}
              onClick={() => setReceipt(row)}>
              <span className="bill-source">
                {hint.paid && <CircleCheck size={14} aria-hidden="true"/>}
                <span>{hint.label}</span><ChevronRight size={14} aria-hidden="true"/>
              </span>
              {hint.due != null && hint.due > 0 && <span className="bill-due">Còn thu {currency.format(hint.due)}</span>}
            </button>}
          </div>
          <b>{currency.format(row.totalAmount)}</b>
        </footer>
        <div className="bill-actions">{actions(row)}</div>
        <button type="button" className="bill-open" aria-label={'Xem phiếu ' + row.number + ' của ' + row.customerName}
          aria-haspopup="dialog" onClick={() => open(row)}/>
      </article>
    })}
    {receipt && <InvoiceReceipts row={receipt} close={() => setReceipt(null)}/>}
    {rows?.length === 0 && <div className="bill-empty">Chưa có hóa đơn phù hợp.
      {filtered && <button type="button" className="secondary-button" onClick={reset}>Xóa bộ lọc</button>}
    </div>}
  </div>
}

function SavedIntakePhotos({ invoice, machine }: { invoice: string; machine: string }) {
  const [open, setOpen] = useState(false)
  const path = '/api/sales/' + encodeURIComponent(invoice) + '/intake-photos'
  const query = useQuery({
    queryKey: ['intake-photos', invoice],
    enabled: open, gcTime: 0, retry: false,
    queryFn: ({ signal }) => api.get<{ machineId: string; slot: number }[]>(path, signal),
  })
  const images = query.data?.filter(item => item.machineId === machine)
  return <details onToggle={e => setOpen(e.currentTarget.open)}>
    <summary style={{ paddingBlock: 12 }}>Ảnh khi nhận máy</summary>
    {open && (query.isError ? <button onClick={() => void query.refetch()}>Tải lại ảnh</button>
      : query.isPending ? <p>Đang tải ảnh…</p>
      : !images?.length ? <p>Không có ảnh.</p>
      : images.map(({slot}) => {
        const url = path + '/' + encodeURIComponent(machine) + '/' + slot
        return <a href={url} target="_blank" rel="noreferrer" key={slot}>
          <img src={url} width={88} height={88} style={{ objectFit:'cover', margin:4, borderRadius:8 }} alt={'Ảnh máy ' + (slot + 1)}/>
        </a>
      }))}
  </details>
}

export function InvoiceSummary({ row, focusMachine }: { row: SalesInvoiceDetails; focusMachine?:string }) {
  const machines = row.repairs?.length ? row.repairs : row.repair ? [row.repair] : []
  const repair = row.type === 'Repair'
  const goods = repair ? row.lines.filter(line => line.sku !== 'DICH-VU-SUA-CHUA') : row.lines
  return <>
    <Contact row={row}/>
    <Reference row={row}/>
    {!repair && <p><b>{salesOrderLabel(row.salesOrderStatus)}</b> · Đã ghi nhận {currency.format(row.paidAmount)} · Còn {currency.format(row.outstandingAmount)}</p>}
    {repair && <p><b>{processingLabel(row.repairStatus)}</b>{row.expectedReturnAtUtc && ' · Hẹn ' + formatDateTime(row.expectedReturnAtUtc)}</p>}
    {machines.map((device,i) => <div className="bill-machine" key={device.id}>
      <strong>Máy {i + 1} · {device.deviceModel}{focusMachine === device.id && ' · Đang xem'}</strong>
      {device.serialNumber && <span> S/N · {device.serialNumber}</span>}
      {device.customerRequest && <p>Yêu cầu · {device.customerRequest}</p>}
      <p>Phụ kiện · {device.accessories || 'Chưa xác nhận'}</p>
      {device.deviceCondition && <p>Tình trạng · {device.deviceCondition}</p>}
      {device.technicianAssessment && <p>Kỹ thuật · {device.technicianAssessment}</p>}
      <p>Dịch vụ · {device.services?.map(s => [s.name,s.notes,s.warrantyPeriod,currency.format(s.amount)].filter(Boolean).join(' · ')).join(', ') ||
        [device.serviceTypes?.map(s => s.name).join(', '), device.estimatedCost && currency.format(device.estimatedCost)].filter(Boolean).join(' · ') || 'Chưa chọn'}</p>
      <SavedIntakePhotos invoice={row.id} machine={device.id}/>
      {machines.length > 1 && <p>{processingLabel(device.status)}{device.expectedReturnAtUtc && !device.deliveredAtUtc && ' · Hẹn ' + formatDateTime(device.expectedReturnAtUtc)}</p>}
    </div>)}
    {row.notes && row.notes !== row.lines[0]?.productName && !machines.some(m => m.customerRequest === row.notes) && <p>{row.notes}</p>}
    {repair && row.printNotes && <p>Ghi chú in · {row.printNotes}</p>}
    {repair && <p><strong>Sản phẩm & ưu đãi</strong>{!goods.length && !row.discounts.length && ' · Chưa có'}</p>}
    {goods.length > 0 && <div className="bill-lines">{goods.map(line =>
      <div key={line.id}><span>{line.productName} × {line.quantity} {line.unitName}
        {!repair && line.discountAmount>0 && <small>Giảm {currency.format(line.discountAmount)}</small>}
        {!repair && !!line.serialNumbers?.length && <small>{line.serialNumbers.join(', ')}</small>}
        {line.warrantyPeriod && <small> Bảo hành · {line.warrantyPeriod}</small>}</span>
        <b>{currency.format(line.lineTotal)}</b></div>)}</div>}
    {row.discounts.map(d => <p key={d.id}>{d.name} {d.code} · {d.amount ? '−'+currency.format(d.amount) : 'Tặng kèm'}</p>)}
    <dl>
      <div><dt>Trạng thái</dt><dd><Status row={row}/></dd></div>
      {row.deliveredAtUtc ? <div><dt>{row.type === 'Repair' ? 'Đã trả máy' : 'Đã giao hàng'}</dt><dd>{formatDateTime(row.deliveredAtUtc)}</dd></div>
        : row.expectedReturnAtUtc && <div><dt>Hẹn trả máy</dt><dd>{formatDateTime(row.expectedReturnAtUtc)}</dd></div>}
      <div><dt>Tổng tiền</dt><dd>{currency.format(row.totalAmount)}</dd></div>
      {repair && <><div><dt>Đã ghi nhận</dt><dd>{currency.format(row.paidAmount)}</dd></div>
      <div><dt>Còn nợ</dt><dd>{currency.format(row.outstandingAmount)}</dd></div></>}
    </dl>
  </>
}

export function InvoicePreview({ id, close, actions }: {
  id: string
  close: () => void
  actions: (row: SalesInvoiceDetails) => ReactNode
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const { data, isPending, error, refetch } = useQuery({
    queryKey: ['sales-invoices', 'preview', id],
    queryFn: ({ signal }) => api.get<SalesInvoiceDetails>('/api/sales/' + encodeURIComponent(id), signal),
    gcTime: 0,
    retry: false,
  })
  useEffect(() => {
    const node = dialog.current!
    node.showModal()
    return () => node.close()
  }, [])
  return <dialog ref={dialog} className="bill-preview" aria-label="Xem nhanh hóa đơn"
    onCancel={close} onClick={e => { if (e.target === dialog.current) close() }}>
    <div className="bill-sheet">
      <header><h2>{data ? data.type === 'Repair' ? 'Phiếu sửa chữa' : 'Hóa đơn bán hàng' : 'Thông tin phiếu'}</h2>
        <button type="button" aria-label="Đóng xem nhanh" onClick={close}><X size={21}/></button>
      </header>
      <div className="bill-body">
        {isPending ? <p role="status">Đang mở phiếu…</p> : error ? <div role="alert">
          <p>{error instanceof ApiError && error.status === 403 ? 'Tài khoản chưa có quyền xem phiếu.'
            : error instanceof ApiError && error.status === 404 ? 'Phiếu này không còn tồn tại.' : 'Chưa tải được phiếu.'}</p>
          <button type="button" className="secondary-button" onClick={() => refetch()}>Thử lại</button>
        </div> : <>
          {data.sourceQuoteId && <Link to={'/sales/quotes?id='+data.sourceQuoteId} className="secondary-button">Mở báo giá gốc</Link>}
          <InvoiceSummary row={data}/>
        </>}
      </div>
      {data && !error && <footer>{actions(data)}</footer>}
    </div>
  </dialog>
}
