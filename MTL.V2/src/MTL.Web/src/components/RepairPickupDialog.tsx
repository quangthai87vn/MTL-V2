import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Banknote, Building2, X } from 'lucide-react'
import { repairStatusLabel } from './repairLabels'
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
  const [serials,setSerials] = useState<Record<string,string>>({})
  const products = invoice?.lines?.filter(line=>line.productId) ?? []
  const [selection, setSelection] = useState<string[] | null>(null)
  const remaining = machines.filter(item => !['Delivered', 'Returned', 'Cancelled'].includes(item.status))
  const eligible = remaining.filter(item => awaitsPickup(item.status))
  const ready = invoice?.type === 'Repair' && invoice.repairWorkflowEnabled && eligible.length > 0
  const ids = eligible.map(item => item.id).filter(id => selection === null || selection.includes(id))
  const finalPickup = ids.length > 0 && ids.length === remaining.length
  const amount = finalPickup ? invoice?.outstandingAmount ?? 0 : 0
  const banking = amount > 0 && method === 'BankTransfer'
  const accounts = useQuery({
    queryKey: ['sales-payment-accounts'],
    queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts'),
    enabled: banking,
  })
  const active = accounts.data?.filter(a => a.isActive) ?? []
  const valid = ready && ids.length > 0 && !details.isFetching && !details.isError && (amount === 0 ||
    (amount > 0 && (method === 'Cash' || (banking && !accounts.isFetching && !accounts.isError && active.some(a => a.id === accountId)))))
  const submit = useMutation({
    retry: false,
    mutationFn: async () => {
      if (!valid) throw new Error('Kiểm tra lại phiếu và phương thức nhận tiền.')
      const now = new Date().toISOString()
      await api.post(`/api/sales/${invoiceId}/repairs/deliver`, {
        productLines: finalPickup ? products.filter(line=>serials[line.id]?.trim()).map(line=>({
          salesInvoiceLineId:line.id, serialNumbers:(serials[line.id]??'').split(',').map(x=>x.trim()).filter(Boolean)
        })) : [],
        repairOrderIds: ids, concurrencyToken: invoice?.concurrencyToken,
        deliveredAtUtc: now,
        payments: amount > 0 ? [{ method, amount, paidAtUtc: now, paymentAccountId: banking ? accountId : null, reference: null, notes: null }] : [],
        reason: note.trim() || 'Bàn giao thiết bị cho khách',
        ...(finalPickup ? { debtReason: null, paymentDueDateUtc: null } : {}),
      }, { idempotencyKey: crypto.randomUUID() })
      return `${invoice?.number} · Đã trả ${ids.length} máy · Còn ${remaining.length - ids.length} máy` +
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
      <fieldset disabled={submit.isPending}>
        <legend>Máy bàn giao lần này ({ids.length}/{remaining.length} máy còn lại)</legend>
        {machines.map((item, index) => <label key={item.id} style={{gridTemplateColumns:'auto 1fr', alignItems:'center'}}>
          <input type="checkbox" disabled={!awaitsPickup(item.status)} checked={ids.includes(item.id)}
            onChange={event=>{
              setSelection(event.target.checked ? [...ids, item.id] : ids.filter(id=>id!==item.id))
              setMethod(null)
              setAccountId('')
            }}/>
          <span>{index+1}. {item.deviceModel} {item.serialNumber} · {repairStatusLabel(item.status)}</span>
        </label>)}
      </fieldset>
      {!ready ? <p role="alert">Không có máy đủ điều kiện bàn giao.</p> : <>
        {finalPickup && products.map(line=><label key={line.id}>
          {line.quantity} × {line.productName}
          <input placeholder="Serial nếu có, cách nhau bằng dấu phẩy" value={serials[line.id]??''}
            onChange={e=>setSerials({...serials,[line.id]:e.target.value})}/>
        </label>)}
        <div className="pickup-balance"><span>Tổng cộng <b>{money.format(invoice.totalAmount)}</b></span>
          <span>Đã ghi nhận <b>{money.format(invoice.paidAmount)}</b></span>
          <span>Còn phải thu cả phiếu <b>{money.format(invoice.outstandingAmount)}</b></span></div>
        {!ids.length ? <p>Chọn máy cần bàn giao.</p> : !finalPickup ?
          <p>Trả {ids.length} máy, còn {remaining.length - ids.length} máy tại cửa hàng. Số dư sẽ thu khi trả máy cuối cùng.</p> :
          amount > 0 ? <fieldset disabled={submit.isPending}><legend>Khách thanh toán bằng</legend>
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

        <button className="primary-button" disabled={!valid || submit.isPending} onClick={()=>submit.mutate()}>
          {submit.isPending ? 'Đang xử lý…' : amount ? 'Xác nhận thu tiền và trả '+ids.length+' máy' : 'Xác nhận trả '+ids.length+' máy'}
        </button>
      </>}
    </>}
    {submit.error && <p role="alert">{submit.error.message}</p>}
    {ready && amount>0 && <button className="pickup-more" disabled={submit.isPending} onClick={onDetails}>Thu một phần hoặc ghi nợ</button>}
  </dialog>
}
