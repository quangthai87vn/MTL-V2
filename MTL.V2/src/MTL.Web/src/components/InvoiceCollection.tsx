import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Banknote, Pencil, X } from 'lucide-react'
import { api, ApiError } from '../lib/api'
import { currency } from '../lib/displayFormat'
import { receiptParts, type Level, type Sources } from '../lib/collection'
import { pickupNow, pickupUtc, receiptError, useCanBackdateReceipt } from '../lib/pickupTime'
import { useAuth } from '../auth/AuthProvider'
import type { PaymentAccount, SalesInvoiceDetails } from '../types'
import { PaymentHistory } from './PaymentHistory'
import { MoneyInput } from './InvoiceMoneyInput'
import { SourceChange } from './ReceiptCorrection'
import './invoiceCollection.css'

type Props = {
  invoice: SalesInvoiceDetails
  canPost: boolean
  beforeOpen?: () => boolean
  done: () => void
  // Quick collect opens a payment-only dialog. It must never deliver stock or a device.
  directClose?: () => void
}

export function InvoiceCollection({invoice: row, canPost, beforeOpen, done, directClose}: Props) {
  const {user,hasPermission} = useAuth()
  const admin = !!user?.roles.includes('Administrator')
  const [mode, show] = useState<'add'|'correct'|null>(directClose ? 'add' : null)
  const [pending, busy] = useState(false)
  const client = useQueryClient()
  const onBack = useRef(close)
  useEffect(() => { onBack.current = close })
  useEffect(() => {
    if (!mode) return
    const nested = !!history.state?.intakeGuard
    const guard = () => history.pushState({ ...history.state, [nested ? 'intakeGuard' : 'paymentGuard']: true }, '', location.href)
    if (!nested && !history.state?.paymentGuard) guard()
    function back(event: PopStateEvent) {
      event.stopImmediatePropagation()
      guard()
      onBack.current()
    }
    function reveal() {
      const field = document.activeElement
      if (field instanceof HTMLElement && field.closest('dialog.mtl-pay-dialog'))
        field.scrollIntoView({block:'nearest'})
    }
    window.addEventListener('popstate', back, true)
    window.visualViewport?.addEventListener('resize', reveal)
    return () => {
      window.removeEventListener('popstate', back, true)
      window.visualViewport?.removeEventListener('resize', reveal)
      queueMicrotask(() => {
        if (!nested && history.state?.paymentGuard && !document.querySelector('dialog.mtl-pay-dialog[open]'))
          history.back()
      })
    }
  }, [mode])
  const closed = !!row.archived || ['Cancelled','Refunded'].includes(row.status) ||
    (row.type === 'Sale' ? ['Cancelled','Returned','Draft'].includes(row.salesOrderStatus ?? '')
                        : ['Cancelled','Stopped'].includes(row.repairStatus ?? ''))
  const canManage = admin || (hasPermission('sales.manage') && hasPermission('finance.payments.post'))
  const blocked = !canManage ? 'Cần quyền thu tiền.' : !canPost ? 'Lưu hoặc hủy thay đổi trên phiếu trước khi thu hay điều chỉnh tiền.'
    : !row.repairWorkflowEnabled ? 'Sử dụng mục Chi tiết để thu theo chế độ sổ hiện tại.'
    : closed ? 'Phiếu ngừng xử lý hoặc chưa xác nhận. Kiểm tra trạng thái trước khi thu.'
    : row.isInstallment ? 'Khoản trả góp được đối soát riêng theo lịch nhận tiền.' : ''
  const canCorrect = !blocked && admin && row.paidAmount > 0
  const canCollect = !blocked && row.outstandingAmount > 0
  function open(next: 'add'|'correct') {
    if (beforeOpen && !beforeOpen()) {
      window.alert('Lưu hoặc hủy thay đổi trên phiếu trước khi thao tác thu tiền.')
      return
    }
    show(next)
  }
  function close(){
    if (pending) return
    show(null)
    directClose?.()
  }
  function success(){
    for (const key of ['sales-invoice','sales-invoices','sales-summary','receipt-editor','dashboard-summary','report-panel','revenue-report',
        'customers','customer-history','customer-details','sales-customer-history']) {
      void client.invalidateQueries({queryKey: key === 'sales-invoice' || key === 'receipt-editor' ? [key,row.id] : [key]})
    }
    show(null)
    done()
  }
  return <>
    {!directClose && <section className="mtl-balance ri-card">
      <h3><Banknote size={18}/> Khách hàng thanh toán</h3>
      <div className="mc-line"><span>Đã thu</span><b>{currency.format(row.paidAmount)}</b></div>
      <div className="mc-line"><span>Còn phải thu</span><b>{currency.format(row.outstandingAmount)}</b></div>
      {row.payments.length>0 && <PaymentHistory payments={row.payments}/>}
      {blocked ? <small>{blocked}</small> : <>
        {canCollect ? <button type="button" className="primary-button" onClick={()=>open('add')}>
          {row.paidAmount>0?'Thu thêm':'Thu tiền'}</button> : <strong>{row.paidAmount>row.totalAmount?'Đang thu dư':'Không còn phải thu'}</strong>}
        {canCorrect && <button type="button" className="secondary-button" onClick={()=>open('correct')}><Pencil size={16}/> Điều chỉnh khoản thu</button>}
        <small>Khoản thu được lưu riêng. Không tự giao hàng hoặc trả máy.</small>
      </>}
    </section>}
    {mode && createPortal(<dialog className="mtl-balance mtl-pay-dialog" aria-label="Khách hàng thanh toán"
      ref={node=>{if(node && !node.open) node.showModal()}} onCancel={event=>{event.preventDefault();close()}}
      onKeyDown={e=>e.stopPropagation()} onMouseDown={e=>e.stopPropagation()}
      onSubmit={e=>e.stopPropagation()}>
      <div className="mc-head"><strong>{mode==='correct'?'Điều chỉnh khoản thu':'Khách hàng thanh toán'}</strong>
        <button type="button" disabled={pending} aria-label="Đóng thanh toán" onClick={close}><X size={20}/></button></div>
      <div className="mc-body">
        <strong>{row.number} · {row.customerName}</strong>
        <div className="mc-line"><span>Tổng phiếu</span><b>{currency.format(row.totalAmount)}</b></div>
        <div className="mc-line"><span>Đã thu</span><b>{currency.format(row.paidAmount)}</b></div>
        <div className="mc-line"><span>Còn phải thu</span><b>{currency.format(row.outstandingAmount)}</b></div>
        {blocked ? <p role="alert">{blocked}</p> : mode==='correct' && canCorrect ?
          <SourceChange id={row.id} done={success} expanded busy={busy} version={row.concurrencyToken}/> :
          mode==='add' && canCollect ? <Collect key={row.concurrencyToken} invoice={row} success={success} close={close} busy={busy}/> :
          <p role="status">Phiếu không còn khoản cần thu.</p>}
      </div>
    </dialog>, document.body)}
  </>
}

function Collect({invoice: row, success, close, busy}: {
  invoice: SalesInvoiceDetails; success: () => void; close: () => void; busy: (flag:boolean)=>void
}) {
  const [level, pay] = useState<Level>('later')
  const [sources, choose] = useState<Sources>('cash')
  const [part, enter] = useState(0)
  const [cash, split] = useState(0)
  const [bank, account] = useState('')
  const [time, date] = useState(()=>pickupNow())
  const [note, reason] = useState('')
  const allowed = useCanBackdateReceipt()
  const query = useQuery({queryKey:['sales-payment-accounts'],queryFn:()=>api.get<PaymentAccount[]>('/api/sales/payment-accounts')})
  const banks = (query.data??[]).filter(x=>x.isActive)
  const parts = receiptParts(row.outstandingAmount, level, part, sources, cash, banks.some(b=>b.id===bank)?bank:'')
  const earlier = !!time && time.slice(0,10)<pickupNow().slice(0,10)
  const issue = parts.error || (parts.amount>0 && receiptError(time, note, allowed))
  const last = useRef<{body:string;key:string}|null>(null)
  const lock = useRef(false)
  // A failed transport can follow a committed receipt. Read the server version
  // before allowing any new attempt, never replay money on reconnect.
  const [reconcile,setReconcile] = useState('')
  const verify = useMutation({
    retry:false,
    mutationFn:()=>api.get<SalesInvoiceDetails>('/api/sales/'+row.id),
    onSuccess:latest=>{
      if(latest.concurrencyToken!==row.concurrencyToken || latest.outstandingAmount!==row.outstandingAmount) {
        setReconcile('Phiếu đã thay đổi. Còn thu '+currency.format(latest.outstandingAmount)+'. Mở lại phiếu để kiểm tra lịch sử trước khi thu tiếp.')
      } else setReconcile('')
    },
    onSettled:()=>busy(false),
  })
  const save = useMutation({
    retry:false,
    mutationFn: async () => {
      const body = {invoiceVersion:row.concurrencyToken, expectedBalance:row.outstandingAmount,
        receivedAtUtc:pickupUtc(time), cash:parts.cash, transfer:parts.transfer, bankId:parts.bankId, reason:earlier?note.trim():null}
      const fingerprint=JSON.stringify(body)
      if (last.current?.body!==fingerprint) last.current={body:fingerprint,key:crypto.randomUUID()}
      return api.post<SalesInvoiceDetails>('/api/sales/'+row.id+'/collections',body,{idempotencyKey:last.current.key})
    },
    onSuccess:success,
    onError:error=>{
      verify.reset()
      if(!(error instanceof ApiError) || [408,409].includes(error.status) || error.status>=500)
        setReconcile('Chưa thể xác định kết quả. Kiểm tra lại số dư trước khi thu tiếp.')
    },
    onSettled:()=>{lock.current=false;busy(false)}
  })
  const amount = parts.amount
  function post(){
    if (reconcile || !amount || issue || save.isPending || lock.current) return
    if (!window.confirm('Xác nhận thực nhận '+currency.format(amount)+' cho '+row.number+'?'))return
    lock.current=true;busy(true);save.mutate()
  }
  return <>
    <fieldset disabled={save.isPending || !!reconcile} onChange={()=>save.reset()}>
      <legend>Thu lần này</legend>
      <div className="mc-choice">{([['later','Thanh toán sau'],['part','Thu một phần'],['full','Thu đủ']] as const).map(([value,label])=>
        <button type="button" key={value} aria-pressed={level===value} onClick={()=>{pay(value);save.reset()}}>{label}</button>)}</div>
      {level==='part' && <label>Số tiền thực nhận<MoneyInput value={part} onChange={enter}/></label>}
      {level==='later' ? <small>Giữ nguyên số đã thu và số còn lại. Không tạo giao dịch mới.</small> : <>
        <div className="mc-choice">{([['cash','Tiền mặt'],['bank','Chuyển khoản'],['mixed','Kết hợp']] as const).map(([value,label])=>
          <button type="button" key={value} aria-pressed={sources===value} onClick={()=>{choose(value);save.reset()}}>{label}</button>)}</div>
        {sources==='mixed' && <><label>Phần tiền mặt<MoneyInput value={cash} onChange={split}/></label>
          <div className="mc-line">Chuyển khoản<b>{currency.format(Math.max(0,parts.transfer))}</b></div></>}
        {sources!=='cash' && <label>Ngân hàng nhận
          <select value={bank} onChange={e=>account(e.target.value)}>
            <option value="">Chọn ngân hàng…</option>
            {banks.map(b=><option key={b.id} value={b.id}>{b.bankName} · {b.name}</option>)}
          </select>{query.isError&&<button type="button" onClick={()=>void query.refetch()}>Tải lại tài khoản</button>}</label>}
        <label>Thời điểm thực nhận (giờ Việt Nam)<input type="datetime-local" value={time} onChange={e=>date(e.target.value)}/></label>
        {earlier && <label>Lý do thu lùi ngày<input maxLength={500} value={note} onChange={e=>reason(e.target.value)}/></label>}
        {!issue && <div className="mc-line">Còn lại sau khi thu<b>{currency.format(parts.remaining)}</b></div>}
        <small>Chỉ ghi nhận tiền. Trạng thái giao hàng và sửa chữa giữ nguyên.</small>
      </>}
    </fieldset>
    {issue && <p role="alert">{issue}</p>}
    {save.error && !reconcile && <p role="alert">{save.error.message} Kiểm tra lịch sử nếu kết nối bị gián đoạn.</p>}
    <div className="mc-footer">
      {reconcile ? <div>
        <p role="alert">{reconcile}</p>
        {verify.isError && <p role="alert">Chưa đọc được phiếu. Kiểm tra kết nối và thử lại.</p>}
        {verify.isSuccess ? <button type="button" className="secondary-button" onClick={success}>Mở lại phiếu</button>
          : <button type="button" className="secondary-button" disabled={verify.isPending}
            onClick={()=>{busy(true);save.reset();verify.mutate()}}>Kiểm tra số dư</button>}
      </div> : level==='later' ? <button type="button" className="secondary-button" onClick={close}>Đóng · Không thu</button> :
        <button type="button" className="primary-button" disabled={!!issue||!amount||save.isPending} onClick={post}>
          {save.isPending?'Đang ghi nhận…':issue?'Kiểm tra khoản thu':'Xác nhận thu '+currency.format(amount)}</button>}
    </div>
  </>
}
