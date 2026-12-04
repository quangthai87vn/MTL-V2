import { Banknote, Building2, Save, X } from 'lucide-react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { api } from '../lib/api'
import type { PaymentAccount, PaymentMethod, PurchaseInvoice, PurchaseInvoiceDetails } from '../types'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })
const money = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })

export function PurchasePaymentDialog({
  invoice,
  onClose,
  onSaved,
}: {
  invoice: PurchaseInvoice
  onClose: () => void
  onSaved: () => void
}) {
  const [method, setMethod] = useState<PaymentMethod>('Cash')
  const [paymentAccountId, setPaymentAccountId] = useState('')
  const [amount, setAmount] = useState(invoice.outstandingAmount)
  const [paidAt, setPaidAt] = useState(toLocal(new Date()))
  const [notes, setNotes] = useState('')
  const requiresBackdateReason = isPastLocalDateTime(paidAt)
  const idempotencyKey = useRef(crypto.randomUUID())
  useEffect(() => {
    idempotencyKey.current = crypto.randomUUID()
  }, [method, paymentAccountId, amount, paidAt, notes])
  const accountsQuery = useQuery({
    queryKey: ['payment-accounts'],
    queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts'),
  })
  const mutation = useMutation({
    mutationFn: () => api.post<PurchaseInvoiceDetails>(`/api/purchases/${invoice.id}/payments`, {
      method,
      paymentAccountId: method === 'BankTransfer' ? paymentAccountId || null : null,
      amount,
      paidAtUtc: new Date(paidAt).toISOString(),
      notes: notes || null,
    }, { idempotencyKey: idempotencyKey.current }),
    onSuccess: onSaved,
  })

  function submit(event: FormEvent) {
    event.preventDefault()
    mutation.mutate()
  }

  return createPortal(<div className="modal-backdrop" onMouseDown={onClose}>
    <form className="modal-card purchase-payment-dialog" onSubmit={submit} onMouseDown={(event) => event.stopPropagation()}>
      <div className="modal-head">
        <div><span className="eyebrow accent">CHI NHÀ CUNG CẤP</span><h2>Ghi nhận thanh toán</h2><p>{invoice.number} · {invoice.supplierName}</p></div>
        <button type="button" className="icon-button" onClick={onClose} aria-label="Đóng"><X size={20} /></button>
      </div>
      {mutation.isError && <div className="form-alert">{mutation.error.message}</div>}
      <div className="purchase-payment-balance"><span>Công nợ hiện tại</span><strong>{currency.format(invoice.outstandingAmount)}</strong></div>
      <div className="purchase-payment-fields">
        <label><span>Phương thức *</span><select value={method} onChange={(event) => { setMethod(event.target.value as PaymentMethod); setPaymentAccountId('') }}><option value="Cash">Tiền mặt</option><option value="BankTransfer">Chuyển khoản</option></select></label>
        {method === 'BankTransfer' && <label><span>Tài khoản chi *</span><select value={paymentAccountId} onChange={(event) => setPaymentAccountId(event.target.value)} required><option value="">Chọn tài khoản…</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option value={account.id} key={account.id}>{account.name} · {account.bankName}</option>)}</select></label>}
        <label><span>Số tiền *</span><div className="payment-money-field">{method === 'Cash' ? <Banknote size={17} /> : <Building2 size={17} />}<input type="text" inputMode="numeric" value={money.format(Math.max(0, Math.round(amount || 0)))} onChange={(event) => setAmount(Number(event.target.value.replace(/\D/g, '')) || 0)} onFocus={(event) => event.currentTarget.select()} /></div></label>
        <label><span>Ngày thực chi *</span><input type="datetime-local" value={paidAt} onChange={(event) => setPaidAt(event.target.value)} required /></label>
        <label className="full"><span>{requiresBackdateReason ? 'Ghi chú / lý do nhập lùi ngày *' : 'Ghi chú'}</span><textarea rows={3} value={notes} onChange={(event) => setNotes(event.target.value)} required={requiresBackdateReason} placeholder={requiresBackdateReason ? 'Nhập lý do và căn cứ chứng từ của khoản chi lùi ngày' : undefined} /></label>
      </div>
      <div className="modal-actions"><button type="button" className="secondary-button" onClick={onClose}>Hủy</button><button className="primary-button" disabled={mutation.isPending || amount <= 0 || amount > invoice.outstandingAmount || (method === 'BankTransfer' && !paymentAccountId) || (requiresBackdateReason && !notes.trim())}><Save size={17} /> {mutation.isPending ? 'Đang ghi nhận…' : 'Xác nhận chi tiền'}</button></div>
    </form>
  </div>, document.body)
}

function toLocal(date: Date) {
  const offset = date.getTimezoneOffset()
  return new Date(date.getTime() - offset * 60_000).toISOString().slice(0, 16)
}

function isPastLocalDateTime(value: string) {
  return Boolean(value && value.slice(0, 10) < toLocal(new Date()).slice(0, 10))
}
