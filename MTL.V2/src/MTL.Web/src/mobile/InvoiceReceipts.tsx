import { useId, useLayoutEffect, useRef } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Banknote, Landmark, X } from 'lucide-react'
import { ApiError, apiFetch } from '../lib/api'
import { currency, formatDateTime } from '../lib/displayFormat'
import { paymentMethodLabel } from '../lib/invoicePayment'
import { receiptBreakdown } from '../lib/receiptBreakdown'
import type { SalesInvoice, SalesInvoiceDetails, SalesPayment } from '../types'
import './invoiceReceipts.css'

function PaymentGroup({ title, items }: { title: string; items: SalesPayment[] }) {
  if (!items.length) return null
  return <section className="receipt-group">
    <h3>{title}</h3>
    <ul>{items.map((payment, index) => {
      const Icon = payment.method === 'Cash' ? Banknote : Landmark
      return <li key={payment.id + ':' + index}>
        <Icon size={17} aria-hidden="true"/>
        <div>{paymentMethodLabel([payment])}
          <time dateTime={payment.paidAtUtc}>{formatDateTime(payment.paidAtUtc)}</time>
        </div>
        <b>{payment.isRefund ? '− ' : ''}{currency.format(payment.amount)}</b>
      </li>
    })}</ul>
  </section>
}

function Breakdown({ invoice }: { invoice: SalesInvoiceDetails }) {
  const { receipts, scheduled, refunds, legacySchedule } = receiptBreakdown(invoice)
  return <>
    <div className="receipt-total">Tổng hóa đơn <b>{currency.format(invoice.totalAmount)}</b></div>
    <PaymentGroup title="Khoản thu" items={receipts}/>
    {!receipts.length && <p>{invoice.paidAmount > 0
      ? 'Chưa có chi tiết nguồn thu của phiếu này.' : 'Chưa ghi nhận khoản thu.'}</p>}
    <PaymentGroup title="Hoàn tiền" items={refunds}/>
    <PaymentGroup title="Dự kiến · Chưa thu" items={scheduled}/>
    {legacySchedule
      ? <p role="status">Phiếu cũ có lịch trả góp. Cần đối soát số đã thu và số còn phải thu.</p>
      : <dl>
        {invoice.refundedAmount > 0 && <div><dt>Đã hoàn</dt><dd>{currency.format(invoice.refundedAmount)}</dd></div>}
        <div><dt>{invoice.refundedAmount > 0 ? 'Thực thu sau hoàn' : 'Đã thu'}</dt><dd>{currency.format(invoice.paidAmount)}</dd></div>
        <div><dt>Còn phải thu</dt><dd>{currency.format(invoice.outstandingAmount)}</dd></div>
      </dl>}
  </>
}

export function InvoiceReceipts({ row, close }: { row: SalesInvoice; close: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const heading = useId()
  const { id } = row
  const query = useQuery({
    queryKey: ['sales-invoices', 'receipt-breakdown', id],
    queryFn: async ({ signal }) => {
      const invoice = await apiFetch<SalesInvoiceDetails>('/api/sales/' + encodeURIComponent(id), { signal, cache: 'no-store' })
      if (invoice.id !== id || !Array.isArray(invoice.payments) ||
          ![invoice.totalAmount, invoice.paidAmount, invoice.outstandingAmount].every(Number.isFinite)) {
        throw new Error('Thiếu dữ liệu thanh toán.')
      }
      return invoice
    },
    retry: false,
    gcTime: 0,
    refetchOnMount: 'always',
  })

  useLayoutEffect(() => {
    const node = dialog.current!
    const trigger = document.activeElement
    node.showModal()
    return () => {
      node.close()
      if (trigger instanceof HTMLElement && trigger.isConnected) trigger.focus({ preventScroll: true })
    }
  }, [])

  const status = query.error instanceof ApiError ? query.error.status : undefined
  return <dialog className="bill-preview invoice-receipts" ref={dialog} aria-labelledby={heading}
    onCancel={event => { event.preventDefault(); close() }}
    onClick={event => { if (event.target === dialog.current) close() }}>
    <div className="bill-sheet">
      <header>
        <h2 id={heading}>Chi tiết khoản thu</h2>
        <button type="button" aria-label="Đóng chi tiết khoản thu" onClick={close}><X size={21}/></button>
      </header>
      <div className="receipt-reference">{row.number}</div>
      <div className="bill-body" aria-busy={query.isFetching}>
        {query.isFetching ? <p role="status">Đang tải các khoản thu…</p>
          : query.isPaused || query.isError || !query.data || query.data.id !== id ? <div role="alert">
            <p>{status === 403 ? 'Tài khoản chưa có quyền xem phiếu.'
              : status === 404 ? 'Phiếu này không còn tồn tại.'
              : query.isPaused ? 'Chưa có kết nối mạng.' : 'Chưa tải được các khoản thu.'}</p>
            {status !== 403 && status !== 404 && <button type="button" className="secondary-button"
              onClick={() => void query.refetch()}>Thử lại</button>}
          </div>
          : <Breakdown invoice={query.data}/>}
      </div>
    </div>
  </dialog>
}
