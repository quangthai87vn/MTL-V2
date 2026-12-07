import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Banknote, Building2, X } from 'lucide-react'
import { api } from '../lib/api'
import type { PaymentAccount, SalesInvoiceDetails } from '../types'

const money = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND' })

export function awaitsPickup(status?: string) {
  return ['AwaitingPickup', 'ReadyForReturn', 'Stopped'].includes(status ?? '')
}

type Props = {
  invoiceId: string
  onClose: () => void
  onDetails: () => void
  onDone: (message: string) => void
}

export function RepairPickupDialog({ invoiceId, onClose, onDetails, onDone }: Props) {
  const client = useQueryClient()
  const [method, setMethod] = useState<'Cash' | 'BankTransfer' | null>(null)
  const [note, setNote] = useState('')
  const [accountId, setAccountId] = useState('')
  const details = useQuery({
    queryKey: ['sales-invoice', invoiceId],
    queryFn: () => api.get<SalesInvoiceDetails>(`/api/sales/${invoiceId}`),
    refetchOnMount: 'always',
    refetchOnWindowFocus: false,
  })
  const invoice = details.data
  const machines = invoice?.repairs?.length ? invoice.repairs : invoice?.repair ? [invoice.repair] : []
  const ready = invoice?.type === 'Repair' && invoice.repairWorkflowEnabled && machines.length > 0 &&
    machines.every(item => awaitsPickup(item.status))
  const amount = invoice?.outstandingAmount ?? 0
  const banking = amount > 0 && method === 'BankTransfer'
  const accounts = useQuery({
    queryKey: ['sales-payment-accounts'],
    queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts'),
    enabled: banking,
  })
  const active = accounts.data?.filter(a => a.isActive) ?? []
  const valid = ready && !details.isFetching && !details.isError && (amount === 0 ||
    (amount > 0 && (method === 'Cash' || (banking && !accounts.isFetching && !accounts.isError && active.some(a => a.id === accountId)))))
  const submit = useMutation({
    retry: false,
    mutationFn: async () => {
      if (!valid) throw new Error('Kiểm tra lại phiếu và phương thức nhận tiền.')
      const now = new Date().toISOString()
      await api.post(`/api/sales/${invoiceId}/repairs/deliver`, {
        deliveredAtUtc: now,
        payments: amount > 0 ? [{ method, amount, paidAtUtc: now, paymentAccountId: banking ? accountId : null, reference: null, notes: null }] : [],
        reason: note.trim() || 'Bàn giao thiết bị cho khách',
        debtReason: null, paymentDueDateUtc: null,
      }, { idempotencyKey: crypto.randomUUID() })
      return `${invoice?.number} · Đã trả ${machines.length} máy` +
        (amount ? ` · Đã thu ${money.format(amount)} ${banking ? 'qua chuyển khoản' : 'tiền mặt'}` : ' · Không thu thêm')
    },
    onSuccess: message => {
      void client.invalidateQueries({ queryKey: ['sales-invoice', invoiceId] })
      onDone(message)
    },
    onError: () => { void details.refetch() },
  })
  return <dialog className="pickup-box" aria-labelledby="pickup-title"
    ref={node => { if (node && !node.open) node.showModal() }}
    onCancel={e => { e.preventDefault(); if (!submit.isPending) onClose() }}>
    <header><h2 id="pickup-title">Trả máy cho khách</h2>
      <button className="icon-button" aria-label="Đóng" disabled={submit.isPending} onClick={onClose}><X size={19}/></button></header>
    {details.isError ? <p role="alert">{details.error.message}</p> : !invoice || details.isFetching ? <p>Đang kiểm tra phiếu…</p> : <>
      <small>{invoice.number} · {invoice.customerPhone}</small>
      <strong>{invoice.customerName}</strong>
      <p>{machines.map(item=>item.deviceModel).join(' · ')}</p>
      {!ready ? <p role="alert">Phiếu chưa đủ điều kiện trả toàn bộ máy hoặc đã được xử lý.</p> : <>
        <div className="pickup-balance"><span>Tổng cộng <b>{money.format(invoice.totalAmount)}</b></span>
          <span>Đã ghi nhận <b>{money.format(invoice.paidAmount)}</b></span>
          <span>Còn phải thu <b>{money.format(amount)}</b></span></div>
        {amount > 0 ? <fieldset disabled={submit.isPending}><legend>Khách thanh toán bằng</legend>
          <div><button aria-pressed={method==='Cash'} onClick={()=>setMethod('Cash')}><Banknote size={20}/>Tiền mặt</button>
            <button aria-pressed={banking} onClick={()=>setMethod('BankTransfer')}><Building2 size={20}/>Chuyển khoản</button></div>
          {banking && <label>Tài khoản nhận tiền
            <select value={accountId} onChange={e=>setAccountId(e.target.value)}>
              <option value="">Chọn tài khoản…</option>
              {active.map(a=><option key={a.id} value={a.id}>{a.bankName} · {a.name} · {a.accountNumber}</option>)}
            </select>
            {accounts.isError ? accounts.error.message : accounts.isLoading ? 'Đang tải…' : !active.length ? 'Chưa có tài khoản đang hoạt động.' : 'Chỉ xác nhận khi đã nhận được tiền.'}
          </label>}
        </fieldset> : <p>Đã thanh toán đủ, không thu thêm.</p>}
        <details className="pickup-note"><summary>Ghi chú bàn giao</summary>
          <textarea aria-label="Ghi chú bàn giao" rows={2} value={note} onChange={e=>setNote(e.target.value)} disabled={submit.isPending}/>
        </details>
        {machines.length>1 && <p>Thao tác này trả cả {machines.length} máy trên phiếu.</p>}
        <button className="primary-button" disabled={!valid || submit.isPending} onClick={()=>submit.mutate()}>
          {submit.isPending ? 'Đang xử lý…' : amount ? 'Xác nhận thu tiền và trả máy' : 'Xác nhận trả máy'}
        </button>
      </>}
    </>}
    {submit.error && <p role="alert">{submit.error.message}</p>}
    {ready && amount>0 && <button className="pickup-more" disabled={submit.isPending} onClick={onDetails}>Thu một phần hoặc ghi nợ</button>}
  </dialog>
}
