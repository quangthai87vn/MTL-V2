import { AttachPhone, RecipientCheck } from './BillContact'
import { awaitsPickup } from '../lib/invoiceStatus'
import { RepairPickupTime, ReceiptReason } from './RepairPickupTime'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { pickupNow, pickupTimeError, pickupUtc, receiptError, useCanBackdateReceipt, type PickupDraft } from '../lib/pickupTime'
import { PaymentHistory } from './PaymentHistory'
import { useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { MoneyInput } from './InvoiceMoneyInput'
import { Banknote, Building2, Plus, X } from 'lucide-react'
import { repairStatusLabel } from './repairLabels'
import { api } from '../lib/api'
import type { PaymentAccount, SalesInvoiceDetails } from '../types'

const money = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND' })

type Props = {
  invoiceId: string
  onClose: () => void
  onDetails: (draft: PickupDraft) => void
  onDone: (message: string) => void
}

export function RepairPickupDialog({ invoiceId, onClose, onDetails, onDone }: Props) {
  const client = useQueryClient()
  const [method, setMethod] = useState<'Cash' | 'BankTransfer' | 'Mixed' | null>(null)
  const [mixedCash, setMixedCash] = useState(0)
  const [openedAt] = useState(() => pickupNow())
  const [receiptReason, setReceiptReason] = useState('')
  const canBackdate = useCanBackdateReceipt()
  const [pickupTime,setPickupTime]=useState(openedAt)
  const [paidTime,setPaidTime]=useState(openedAt)
  const [partial,setPartial]=useState('')
  const [skip,setSkip]=useState(false)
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
  const [verifiedToken,verify]=useState<string>()
  const [selection, setSelection] = useState<string[] | null>(null)
  const remaining = machines.filter(item => !['Delivered', 'Returned', 'Cancelled'].includes(item.status))
  const eligible = remaining.filter(item => awaitsPickup(item.status))
  const ready = invoice?.type === 'Repair' && invoice.repairWorkflowEnabled && !invoice.archived && !invoice.deliveredAtUtc && eligible.length > 0
  const ids = eligible.map(item => item.id).filter(id => selection === null ? machines.length === 1 : selection.includes(id))
  const finalPickup = ids.length > 0 && ids.length === remaining.length
  const balance=invoice?.outstandingAmount ?? 0
  const amount=finalPickup ? balance : skip || !balance ? 0 : Number(partial)
  const collecting=balance>0 && (finalPickup || !skip)
  const banking = collecting && (method === 'BankTransfer' || method === 'Mixed')
  const cashAmount = method === 'Cash' ? amount : method === 'Mixed' ? mixedCash : 0
  const transferAmount = banking ? amount - cashAmount : 0
  const validSplit = method !== 'Mixed' || (Number.isSafeInteger(mixedCash) && mixedCash > 0 && transferAmount > 0)
  const accounts = useQuery({
    queryKey: ['sales-payment-accounts'],
    queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts'),
    enabled: banking,
  })
  const active = accounts.data?.filter(a => a.isActive) ?? []
  const selected = eligible.filter(m => ids.includes(m.id))
  const backdated = collecting && !!paidTime && paidTime.slice(0,10) < pickupNow().slice(0,10)
  function validationMessage() {
    if (!ready) return 'Phiếu không còn máy chờ bàn giao. Vui lòng kiểm tra lại trạng thái.'
    if (!ids.length) return 'Chọn ít nhất một máy để bàn giao.'
    if (!invoice?.customerPhone && (!verifiedToken || verifiedToken!==invoice?.concurrencyToken)) return 'Bổ sung SĐT hoặc đối chiếu người nhận trước khi giao.'
    const timeError = pickupTimeError(pickupTime, selected)
    if (timeError || !collecting) return timeError
    if (amount <= 0 || amount > balance || !Number.isSafeInteger(amount)) return 'Kiểm tra số tiền thực thu.'
    if (!method && finalPickup && !invoice?.customerPhone) return 'Chọn cách nhận tiền để thu đủ ' + money.format(amount) + '.'
    if (!method) return finalPickup
      ? 'Chọn cách nhận tiền để thu ' + money.format(amount) + ' hoặc chọn “Thu một phần hoặc ghi nợ”.'
      : 'Chọn cách nhận tiền hoặc chọn “Chưa thu”.'
    if (!validSplit) return 'Nhập phần tiền mặt lớn hơn 0 và nhỏ hơn số tiền thu.'
    if (banking && (accounts.isFetching || accounts.isError || !active.some(a => a.id === accountId)))
      return 'Chọn tài khoản nhận tiền đang hoạt động.'
    return receiptError(paidTime, receiptReason, canBackdate)
  }
  const problem = validationMessage()
  const valid = !problem && !details.isFetching && !details.isError
  const sending = useRef(false)
  const last = useRef<{fingerprint:string; key:string} | null>(null)
  const [checking, setChecking] = useState(false)
  const submit = useMutation({
    retry: false,
    mutationFn: async () => {
      if (!valid) throw new Error('Kiểm tra lại phiếu và phương thức nhận tiền.')
      const paidAtUtc = collecting ? pickupUtc(paidTime) : null
      const notes = backdated ? receiptReason.trim() : null
      const payments = collecting ? [
        { method: 'Cash', amount: cashAmount, paidAtUtc, notes, paymentAccountId: null },
        { method: 'BankTransfer', amount: transferAmount, paidAtUtc, notes, paymentAccountId: accountId },
      ].filter(payment => payment.amount > 0) : []
      const request = {
        productLines: finalPickup ? products.filter(line=>serials[line.id]?.trim()).map(line=>({
          salesInvoiceLineId:line.id, serialNumbers:(serials[line.id]??'').split(',').map(x=>x.trim()).filter(Boolean)
        })) : [],
        repairOrderIds: ids, concurrencyToken: invoice?.concurrencyToken,
        recipientVerified: !invoice?.customerPhone && verifiedToken===invoice?.concurrencyToken,
        deliveredAtUtc: pickupUtc(pickupTime),
        payments,
        reason: note.trim() || 'Bàn giao thiết bị cho khách',
        ...(finalPickup ? { debtReason: null, paymentDueDateUtc: null } : {}),
      }
      const fingerprint = JSON.stringify(request)
      if (last.current?.fingerprint !== fingerprint) last.current = { fingerprint, key: crypto.randomUUID() }
      await api.post(`/api/sales/${invoiceId}/repairs/deliver`, request, { idempotencyKey: last.current.key })
      return `${invoice?.number} · Đã trả ${ids.length} máy · Còn ${remaining.length - ids.length} máy` +
        (amount ? ` · Đã thu ${money.format(amount)} ${method === 'Mixed' ? '(tiền mặt + chuyển khoản)' : banking ? 'qua chuyển khoản' : 'tiền mặt'}` : ' · Không thu thêm')
    },
    onSuccess: message => {
      void client.invalidateQueries({ queryKey: ['sales-invoice', invoiceId] })
      onDone(message)
    },
    onError: async () => {
      // After a lost response the selected machines may already be delivered.
      // Do not silently select remaining machines for a second submission.
      setSelection(ids)
      setChecking(true)
      const latest = await details.refetch()
      if (latest.isSuccess && latest.data.concurrencyToken === invoice?.concurrencyToken)
        setChecking(false)
    },
    onSettled: () => { sending.current = false },
  })
  return <dialog className="pickup-box" aria-labelledby="pickup-title"
    ref={node => { if (node && !node.open) node.showModal() }}
    onCancel={e => { e.preventDefault(); if (!submit.isPending) onClose() }}>
    <header><h2 id="pickup-title">Trả máy cho khách</h2>
      <button className="icon-button" aria-label="Đóng" disabled={submit.isPending} onClick={onClose}><X size={19}/></button></header>
    {details.isError ? <p role="alert">{details.error.message}</p> : !invoice || details.isFetching ? <p>Đang kiểm tra phiếu…</p> : <>
      <small>{invoice.number} · <CustomerPhone number={invoice.customerPhone}/></small>
      <strong>{invoice.customerName}</strong>
      <AttachPhone invoice={invoice} disabled={submit.isPending}/>
      {!invoice.customerPhone && ids.length>0 && <RecipientCheck checked={!!verifiedToken && verifiedToken===invoice.concurrencyToken}
        change={yes=>verify(yes?invoice.concurrencyToken:undefined)}/>}
      <div className="pickup-grid"><div>
      <fieldset disabled={submit.isPending}>
        <legend>Máy bàn giao lần này ({ids.length}/{remaining.length} máy còn lại)</legend>
        {machines.map((item, index) => <label key={item.id} style={{gridTemplateColumns:'auto 1fr', alignItems:'center'}}>
          <input type="checkbox" disabled={!awaitsPickup(item.status)} checked={ids.includes(item.id)}
            onChange={event=>{
              setSelection(event.target.checked ? [...ids, item.id] : ids.filter(id=>id!==item.id))
              verify(undefined)
              setSkip(false);setPartial('');setMixedCash(0);setMethod(null)
              setAccountId('')
            }}/>
          <span>{index+1}. {item.deviceModel} {item.serialNumber}{item.accessories && ' · '+item.accessories} · {repairStatusLabel(item.status)}</span>
        </label>)}
      </fieldset>
        {finalPickup && products.map(line=><label key={line.id}>
          {line.quantity} × {line.productName}
          <input disabled={submit.isPending} placeholder="Serial nếu có, cách nhau bằng dấu phẩy" value={serials[line.id]??''}
            onChange={e=>setSerials({...serials,[line.id]:e.target.value})}/>
        </label>)}
        <RepairPickupTime value={pickupTime} onChange={setPickupTime} machines={selected} disabled={submit.isPending} />
        <label className="pickup-note">Ghi chú bàn giao
          <textarea aria-label="Ghi chú bàn giao" rows={3} maxLength={1000} value={note} onChange={e=>setNote(e.target.value)} disabled={submit.isPending}/>
        </label>
      </div><div>
        <div className="pickup-balance"><span>Tổng cộng <b>{money.format(invoice.totalAmount)}</b></span>
          <span>Đã ghi nhận <b>{money.format(invoice.paidAmount)}</b></span>
          <span>Còn phải thu cả phiếu <b>{money.format(invoice.outstandingAmount)}</b></span></div>
        {!!invoice.payments?.length && <PaymentHistory payments={invoice.payments}/>}
        {!ready ? <p role="alert">Không có máy đủ điều kiện bàn giao.</p> : !ids.length ? <p>Chọn máy cần bàn giao.</p> : balance>0 ? <>
          {!finalPickup&&<fieldset disabled={submit.isPending}>
            <legend>Thanh toán lần này</legend>
            <div><button aria-pressed={!skip} onClick={()=>setSkip(false)}>Thu tiền</button>
              <button aria-pressed={skip} onClick={()=>setSkip(true)}>Chưa thu</button></div>
            {!skip&&<label>Số tiền thu (₫)<input inputMode="numeric" placeholder="Nhập số tiền thực thu" value={partial?Number(partial).toLocaleString('vi-VN'):''}
              onChange={e=>setPartial(e.target.value.replace(/[^0-9]/g,'').slice(0,15))}/></label>}
            {amount>balance?<small role="alert">Số tiền vượt quá số dư của phiếu.</small>:<small>Còn phải thu sau lần này {money.format(balance-amount)}</small>}
          </fieldset>}
          {collecting&&<fieldset disabled={submit.isPending}><legend>Khách thanh toán bằng</legend>
          <div className="pickup-methods"><button aria-pressed={method==='Cash'} onClick={()=>setMethod('Cash')}><Banknote size={20}/>Tiền mặt</button>
            <button aria-pressed={method === 'BankTransfer'} onClick={()=>setMethod('BankTransfer')}><Building2 size={20}/>Chuyển khoản</button>
            <button aria-pressed={method === 'Mixed'} onClick={()=>setMethod('Mixed')}><Plus size={18}/>Tiền mặt + chuyển khoản</button></div>
          {method === 'Mixed' && <>
            <label>Số tiền mặt<MoneyInput value={mixedCash} onChange={setMixedCash} ariaLabel="Số tiền mặt"/></label>
            <p>Chuyển khoản tự tính <b>{money.format(Math.max(0, transferAmount))}</b></p>
            {mixedCash >= amount && amount > 0 && <small role="alert">Số tiền mặt phải nhỏ hơn số tiền thu lần này.</small>}
          </>}
          {banking && <label>Tài khoản nhận tiền
            <select value={accountId} onChange={e=>setAccountId(e.target.value)}>
              <option value="">Chọn tài khoản…</option>
              {active.map(a=><option key={a.id} value={a.id}>{a.bankName} · {a.name} · {a.accountNumber}</option>)}
            </select>
            {accounts.isError ? accounts.error.message : accounts.isLoading ? 'Đang tải…' : !active.length ? 'Chưa có tài khoản đang hoạt động.' : 'Chỉ xác nhận khi đã nhận được tiền.'}
          </label>}
          <label>Ngày giờ thanh toán<input type="datetime-local" required value={paidTime} onChange={e=>setPaidTime(e.target.value)}/></label>
          {paidTime !== pickupTime && pickupTime && <button type="button" className="match-pickup-time"
            onClick={()=>setPaidTime(pickupTime)}>Dùng giờ trả máy cho khoản thu</button>}
          {backdated && <ReceiptReason value={receiptReason} onChange={setReceiptReason} disabled={submit.isPending}/>}
        </fieldset>}</> : <p>Đã thanh toán đủ, không thu thêm.</p>}
      </div></div>
      {problem && !pickupTimeError(pickupTime, selected) && <small role="status">{problem}</small>}
      {ready&&<>
        <button className="primary-button" disabled={!valid || submit.isPending || checking} onClick={()=>{
          if (sending.current || !valid || checking) return
          sending.current = true
          submit.mutate()
        }}>
          {submit.isPending ? 'Đang xử lý…' : amount ? 'Xác nhận thu tiền và trả '+ids.length+' máy' : 'Xác nhận trả '+ids.length+' máy'}
        </button>
      </>}
    </>}
    {submit.error && <p role="alert">{checking
      ? 'Chưa xác nhận được lần bàn giao trước hoặc phiếu đã thay đổi. Đóng và mở lại phiếu để kiểm tra máy và tiền đã thu.'
      : submit.error.message}</p>}
    {!checking && ready && invoice?.customerPhone && finalPickup && amount>0 && <button className="pickup-more" disabled={submit.isPending} onClick={()=>onDetails({ pickupTime, paidTime, receiptReason, note })}>Thu một phần hoặc ghi nợ</button>}
  </dialog>
}
