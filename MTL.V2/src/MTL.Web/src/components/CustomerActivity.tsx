import { Eye, FileText, PackageOpen, Wrench, X } from 'lucide-react'
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import { currency, formatDateTime } from '../lib/displayFormat'
import type { Customer, CustomerLookup, CustomerValues, TradeInStatus } from '../types'
import './customerActivity.css'
import './customerValues.css'

type Kind = 'Sale' | 'Repair' | 'TradeIn' | 'All'
export type Activity = { customer: Customer; kind: Kind }

type Receipt = {
  number: string
  receivedAtUtc: string
  status: TradeInStatus
  totalAmount: number
  lines: { productName: string; quantity: number; unitName: string; lineTotal: number }[]
}

function categories(customer: Customer) {
  const hasOther = (customer.invoiceCount ?? 0) > (customer.saleCount ?? 0) + (customer.repairCount ?? 0)
  return [
    { kind: 'Sale', label: 'Khách mua', count: customer.saleCount, Icon: FileText },
    { kind: 'Repair', label: 'Sửa chữa', count: customer.repairCount, Icon: Wrench },
    { kind: 'TradeIn', label: 'Bán cho MTL', count: customer.tradeInCount, Icon: PackageOpen },
    { kind: 'All', label: 'Tất cả hóa đơn', count: hasOther ? customer.invoiceCount : 0, Icon: Eye },
  ] as const
}

function Values({ totals, count, trade }: { totals?: CustomerValues | null; count: number; trade: boolean }) {
  if (!totals) return null
  return <span className="crm-values">
    {count > totals.openCount && <span>{trade ? 'Hoàn tất' : 'Đã giao'} <b>{currency.format(totals.completed)}</b></span>}
    {totals.openCount > 0 && <span>{trade ? 'Đang xử lý' : 'Phiếu mở'} <b>{currency.format(totals.openAmount)}</b></span>}
  </span>
}

export function ActivityButtons({ customer, selected, onOpen }: {
  customer: Customer; selected?: Kind; onOpen: (activity: Activity) => void
}) {
  const available = categories(customer).filter(item => item.count)
  if (!available.length) return <span className="customer-no-invoices">{customer.tradeInCount == null ? 'Chưa có hóa đơn' : 'Chưa có giao dịch'}</span>
  return <div className={selected ? 'crm-activity' : 'crm-activity crm-summary'}>
    {available.map(({ kind, count, Icon, label }) => <button key={kind} type="button" data-kind={kind}
      aria-pressed={selected ? selected === kind : undefined}
      title={kind === 'TradeIn' ? 'Cửa hàng thu máy từ khách' : 'Xem phiếu ' + label.toLowerCase()}
      onClick={event => { event.stopPropagation(); onOpen({ customer, kind }) }}>
      <span className="crm-kind"><Icon size={15} />{label} <b>{count}</b></span>
      {!selected && kind !== 'All' && <Values trade={kind === 'TradeIn'} count={count ?? 0}
        totals={kind === 'Sale' ? customer.sales : kind === 'Repair' ? customer.repairs : customer.tradeIns}/>}
    </button>)}
  </div>
}

export function CustomerActivityDialog({ initial, onInvoiceOpen, onClose }: {
  initial: Activity; onInvoiceOpen: (id: string, type: string) => void; onClose: () => void
}) {
  const { customer } = initial
  const [kind, setKind] = useState(initial.kind)
  const [offset, setOffset] = useState(0)
  const trades = kind === 'TradeIn'
  const invoices = useQuery({
    queryKey: ['customer-history', customer.id, kind, offset],
    queryFn: () => api.get<CustomerLookup>(`/api/customers/${customer.id}/history?offset=${offset}${kind === 'All' ? '' : '&type=' + kind}`),
    enabled: !trades,
  })
  const receipts = useQuery({
    queryKey: ['customer-trade-ins', customer.id],
    queryFn: () => api.get<Receipt[]>(`/api/customers/${customer.id}/trade-ins`),
    enabled: trades,
  })
  const count = categories(customer).find(item => item.kind === kind)?.count ?? 0
  const query = trades ? receipts : invoices
  const values = kind === 'Sale' ? invoices.data?.sales : kind === 'Repair' ? invoices.data?.repairs : undefined
  return <div className="modal-backdrop" onMouseDown={onClose}>
    <section role="dialog" aria-modal="true" aria-label="Lịch sử giao dịch" className="modal-card customer-history-dialog crm-history"
      onMouseDown={event => event.stopPropagation()} onKeyDown={e => { if (e.key === 'Escape') onClose() }}>
      <div className="modal-head"><div><span className="eyebrow accent">Lịch sử giao dịch</span>
        <h2>{customer.fullName}</h2><p>{[customer.code, customer.phone].filter(Boolean).join(' · ')}</p></div>
        <button type="button" className="secondary-button" autoFocus onClick={onClose}><X size={16} /> Đóng</button>
      </div>
      <ActivityButtons customer={customer} selected={kind} onOpen={item => { setKind(item.kind); setOffset(0) }} />
      {query.isLoading && <p role="status">Đang tải lịch sử…</p>}
      {query.isError && <div role="alert" className="form-alert">{query.error.message}</div>}
      {trades && receipts.data && <>
        <p className="crm-history-total">Khách bán cho MTL
          <Values totals={customer.tradeIns} count={count} trade/>
        </p>
        {receipts.data.map(t => <details className="crm-receipt" key={t.number}>
          <summary><strong>{t.number}</strong> · {formatDateTime(t.receivedAtUtc)} · {t.status === 'Completed' ? 'Đã hoàn tất' : 'Đang xử lý'}
            {' · '}<b className="crm-money">{currency.format(t.totalAmount)}</b></summary>
          {t.lines.map((line, i) => <div key={i}><span>{line.productName} × {line.quantity} {line.unitName}</span><b>{currency.format(line.lineTotal)}</b></div>)}
        </details>)}
        {!receipts.data.length && <p>Chưa có phiếu thu hàng.</p>}
      </>}
      {!trades && invoices.data && <div className="customer-history-list">
        {values ? <p className="crm-history-total">{kind === 'Sale' ? 'Khách mua' : 'Sửa chữa'}
          <Values totals={values} count={count} trade={false}/>
        </p> : <p>Mua + sửa đã giao <b className="crm-money">{currency.format(invoices.data.totalSpent)}</b>
          {invoices.data.lastPurchaseAtUtc && ' · Gần nhất ' + formatDateTime(invoices.data.lastPurchaseAtUtc)}</p>}
        {invoices.data.invoices.map(i => <button className="customer-history-invoice" key={i.id} onClick={() => onInvoiceOpen(i.id,i.type)}>
          <span className="history-invoice-icon"><FileText size={17} /></span>
          <span><strong>{i.number}</strong><small>{i.type === 'Sale' ? 'Mua hàng' : 'Sửa chữa'} · {formatDateTime(i.invoiceDateUtc)}</small></span>
          <span><strong>{currency.format(i.totalAmount)}</strong><small>{i.status === 'Cancelled' ? 'Đã hủy' : i.status === 'Refunded' ? 'Đã hoàn tiền' : i.status === 'Draft' ? 'Nháp' :
            i.open ? 'Phiếu đang mở' : i.included === false ? 'Không tính vào tổng' :
            i.outstandingAmount > 0 ? 'Còn phải thu ' + currency.format(i.outstandingAmount) : 'Đã thanh toán'}</small></span><Eye size={16} />
        </button>)}
        {!invoices.data.invoices.length && <p>Chưa có hóa đơn.</p>}
        {count > 30 && <div className="modal-actions">
          <button className="secondary-button" disabled={!offset} onClick={() => setOffset(offset - 30)}>Trang trước</button>
          <button className="secondary-button" disabled={offset + 30 >= count} onClick={() => setOffset(offset + 30)}>Trang sau</button>
        </div>}
      </div>}
    </section>
  </div>
}
