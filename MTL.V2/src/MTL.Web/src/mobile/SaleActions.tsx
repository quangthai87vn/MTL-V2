import { useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useAuth } from '../auth/AuthProvider'
import { MoneyInput } from '../components/InvoiceMoneyInput'
import { api, ApiError } from '../lib/api'
import { currency } from '../lib/displayFormat'
import { salesOrderLabel } from '../lib/invoiceStatus'
import { pickupNow, pickupUtc, receiptError, useCanBackdateReceipt } from '../lib/pickupTime'
import type { SalesInvoiceDetails, PaymentAccount } from '../types'
import { salePermissions } from './invoiceAction'
import { deliveryLines, saleDelivery, type SerialOptions } from './saleDraft'

type Mode='deliver'|'payments'|'reserve'|'confirm'
type Command={key:string;body:object;mode:Mode}
type Options={concurrencyToken:string;rows:SerialOptions[]}

export function SaleActions({row,accounts,busy,changed,close,initial}:{
  row:SalesInvoiceDetails; accounts:PaymentAccount[]; initial?:string
  busy:(v:boolean)=>void; changed:()=>void; close:()=>void
}) {
  const {user,hasPermission}=useAuth()
  const rights=salePermissions(user?.roles??[],hasPermission)
  const backdate=useCanBackdateReceipt()
  const client=useQueryClient()
  const [mode,choose]=useState<Mode|undefined>(initial==='deliver'||initial==='confirm'?initial:initial==='collect'?'payments':undefined)
  const [amount,receive]=useState(row.isInstallment?0:row.outstandingAmount)
  const [bank,transfer]=useState(false)
  const [account,select]=useState('')
  const [received,date]=useState(()=>pickupNow())
  const [reason,note]=useState('')
  const [due,setDue]=useState('')
  const [debt,setDebt]=useState('')
  const [serials,pick]=useState<Record<string,string[]>>({})
  const [error,fail]=useState('')
  const [pending,wait]=useState(false)
  const [retry,setRetry]=useState<Command>()
  const lock=useRef(false)
  const status=row.salesOrderStatus
  const path='/api/sales/'+row.id
  const open=!row.archived && !!status && !['Cancelled','Returned'].includes(status)
  const waiting=open && row.repairWorkflowEnabled && (status==='Confirmed'||status==='AwaitingDelivery')
  const allow={
    confirm:open && row.repairWorkflowEnabled && status==='Draft' && rights.confirm,
    deliver:waiting && rights.deliver,
    reserve:waiting && rights.reserve && row.lines.some(l=>l.productId) && !row.lines.some(l=>l.reserved),
    payments:open && status!=='Draft' && rights.collect && !row.isInstallment && row.outstandingAmount>0
  }
  const label={
    confirm:'Xác nhận đơn',deliver:row.outstandingAmount>0 && !row.isInstallment?'Bàn giao & thu tiền':'Bàn giao',
    reserve:'Giữ hàng',payments:waiting?'Thu thêm trước giao':'Thu tiền'
  }
  const options=useQuery({
    queryKey:['sale-delivery',row.id,row.concurrencyToken], enabled:mode==='deliver' && allow.deliver,
    gcTime:0,retry:false,refetchOnWindowFocus:false,
    queryFn:({signal})=>api.get<Options>(path+'/delivery-options',signal)
  })
  const balance=row.outstandingAmount-amount
  const pay=mode==='payments' || mode==='deliver'
  function command(action:Mode):Command {
    const now=new Date().toISOString()
    const key=crypto.randomUUID()
    if(action==='confirm')return {mode:action,key,body:{confirmedAtUtc:now,reason:'Xác nhận đơn bán hàng'}}
    if(action==='reserve')return {mode:action,key,body:{lines:null,reservedAtUtc:now,reason:'Giữ hàng cho đơn'}}
    if(balance<0 || (action==='payments' && !amount))throw new Error('Kiểm tra số tiền thu.')
    if(amount){
      const issue=receiptError(received,reason,backdate)
      if(issue)throw new Error(issue)
      if(bank && !accounts.some(a=>a.id===account && a.isActive))throw new Error('Chọn tài khoản nhận.')
    }
    const payment=amount?{amount,method:bank?'BankTransfer':'Cash',paymentAccountId:bank?account:null,
      paidAtUtc:pickupUtc(received),reference:null,notes:reason.trim()||null}:null
    if(action==='payments' && payment)return {mode:action,key,body:payment}
    if(balance && (!rights.debt || !due || !debt.trim()))throw new Error('Giao nợ cần quyền, hạn và lý do.')
    if(!options.data || options.data.concurrencyToken!==row.concurrencyToken)throw new Error('Mở lại đơn để kiểm tra tồn và serial.')
    const lines=deliveryLines(options.data.rows,serials,row.lines)
    return {mode:action,key,body:{...saleDelivery(lines,payment,balance,due?pickupUtc(due):'',debt,now),concurrencyToken:row.concurrencyToken}}
  }
  async function run(action:Mode){
    if(lock.current || (!retry && !allow[action]))return
    lock.current=true;wait(true);busy(true);fail('')
    let sent:Command|undefined
    try{
      const cmd=retry??command(action)
      if(!retry){
        const fresh=await api.get<SalesInvoiceDetails>(path)
        if(fresh.id!==row.id || fresh.archived || fresh.concurrencyToken!==row.concurrencyToken ||
          fresh.outstandingAmount!==row.outstandingAmount || fresh.salesOrderStatus!==status || fresh.repairWorkflowEnabled!==row.repairWorkflowEnabled)
          throw new ApiError('Phiếu đã thay đổi. Mở lại để kiểm tra.',409)
        if(!window.confirm(row.number+' · '+label[action]+(pay?' · Thu '+currency.format(amount):'')+'?'))return
      }
      sent=cmd
      const result=await api.post<SalesInvoiceDetails>(path+'/'+cmd.mode,cmd.body,{idempotencyKey:cmd.key})
      client.setQueryData(['sales-invoice',row.id],result)
      for(const k of ['invoice-print','products','intake-products'])void client.invalidateQueries({queryKey:[k]})
      changed();close()
    }catch(e){
      if(sent && (!(e instanceof ApiError)||e.status>=500)){
        setRetry(sent);fail('Mất kết nối. Thử lại đúng lệnh để kiểm tra kết quả.')
      }else{
        setRetry(undefined)
        if(e instanceof ApiError && e.status===409){
          choose(undefined);pick({});changed()
          await client.invalidateQueries({queryKey:['sales-invoice',row.id]})
        }
        fail(e instanceof Error?e.message:'Lỗi kết nối.')
      }
    }finally{lock.current=false;wait(false);busy(false)}
  }
  return <section className="sales-details-section sw-actions no-print">
    <strong>{salesOrderLabel(status)} · Còn {currency.format(row.outstandingAmount)}</strong>
    {row.isInstallment && <p>Trả góp · Đối soát khoản dự kiến riêng với đối tác.</p>}
    {error && <p role="alert">{error}</p>}
    {retry ? <button className="primary-button" disabled={pending} onClick={()=>void run(retry.mode)}>Thử lại lệnh</button> :
    <fieldset disabled={pending}>
      {(!mode || !allow[mode]) ? (Object.keys(allow) as Mode[]).map(k=>allow[k] && <button className="secondary-button" key={k} onClick={()=>{fail('');choose(k)}}>{label[k]}</button>) : <>
        {pay && row.outstandingAmount>0 && !row.isInstallment && <>
          <label>Thu lần này<MoneyInput value={amount} ariaLabel="Thu lần này" onChange={receive}/></label>
          {amount>0 && <>
            <label>Phương thức<select value={bank?'bank':'cash'} onChange={e=>transfer(e.target.value==='bank')}><option value="cash">Tiền mặt</option><option value="bank">Chuyển khoản</option></select></label>
            {bank && <label>Tài khoản nhận<select value={account} onChange={e=>select(e.target.value)}><option value="">Chọn tài khoản</option>{accounts.filter(a=>a.isActive).map(a=><option key={a.id} value={a.id}>{a.name}</option>)}</select></label>}
            <label>Ngày thực nhận<input type="datetime-local" value={received} onChange={e=>date(e.target.value)}/></label>
            {received.slice(0,10)<pickupNow().slice(0,10) && <label>Lý do lùi ngày<input value={reason} onChange={e=>note(e.target.value)}/></label>}
          </>}
        </>}
        {mode==='deliver' && <>
          {!amount && <p>Thu thêm 0 ₫ · Chỉ bàn giao hàng.</p>}
          {balance>0 && (rights.debt?<><label>Hạn thanh toán<input type="datetime-local" value={due} onChange={e=>setDue(e.target.value)}/></label>
            <label>Lý do giao nợ<input value={debt} onChange={e=>setDebt(e.target.value)}/></label></>:<p>Chưa có quyền giao nợ.</p>)}
          {options.isLoading && <p>Đang kiểm tra tồn và serial…</p>}
          {options.error && <p role="alert">{options.error.message}<button onClick={()=>void options.refetch()}>Thử lại</button></p>}
          {options.data?.rows.map(s=>{
            const line=row.lines.find(l=>l.id===s.lineId)
            const selected=serials[s.lineId]??s.reserved
            return <div key={s.lineId}><strong>{line?.productName} · Serial {selected.length}/{line?.quantity}</strong>
              <div className="sw-serials">{[...s.reserved,...s.available].map(number=><label key={number}>
                <input type="checkbox" checked={selected.includes(number)}
                  onChange={e=>pick({...serials,[s.lineId]:e.target.checked?[...selected,number]:selected.filter(x=>x!==number)})}/>
                {number}{s.reserved.includes(number)&&' · Đã giữ'}</label>)}</div>
            </div>
          })}
        </>}
        <button className="primary-button" disabled={mode==='deliver' && (!options.isSuccess || options.isFetching)}
          onClick={()=>void run(mode)}>{label[mode]}</button>
        <button className="secondary-button" onClick={()=>{choose(undefined);fail('')}}>Thao tác khác</button>
      </>}
    </fieldset>}
  </section>
}
