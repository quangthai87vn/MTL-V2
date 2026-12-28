import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQueryClient } from '@tanstack/react-query'
import { X } from 'lucide-react'
import { useAuth } from '../auth/AuthProvider'
import { apiFetch } from '../lib/api'
import { localPhone } from '../lib/customerProfile'
import type { Candidate } from '../lib/customerSearch'
import type { SalesInvoiceDetails } from '../types'
import { CustomerPicker } from './CustomerPicker'
import './billContact.css'

export function LaterChoice({repair,checked,change,name,rename,disabled}:{
  repair?:boolean;checked:boolean;change:(next:boolean)=>void;name:string;rename:(s:string)=>void;disabled?:boolean
}){
  return <div className="bill-later">
    <label><input type="checkbox" checked={checked} disabled={disabled} onChange={e=>change(e.target.checked)}/>
      {repair?'Nhận máy trước':'Khách lẻ'} · Bổ sung SĐT sau</label>
    {checked && <label>Tên gợi nhớ (tùy chọn)<input value={name} maxLength={100} disabled={disabled}
      onChange={e=>rename(e.target.value)} placeholder={repair?'Ví dụ: Anh áo xanh':'Khách lẻ'}/></label>}
  </div>
}

export function AttachPhone({invoice,disabled,done}:{invoice:SalesInvoiceDetails;disabled?:boolean;done?:()=>void}){
  const {hasPermission,user}=useAuth()
  const [open,show]=useState(false)
  if(invoice.customerPhone?.trim())return null
  const canEdit=(hasPermission('sales.manage')||user?.roles.includes('Administrator'))&&hasPermission('customers.read')&&
    !invoice.archived && !['Cancelled','Refunded'].includes(invoice.status) &&
    invoice.repairStatus!=='Cancelled' && !['Cancelled','Returned'].includes(invoice.salesOrderStatus??'')
  return <div className="bill-missing no-print"><strong>Chưa có SĐT</strong>
    {canEdit && <button type="button" disabled={disabled} onClick={()=>show(true)}>Bổ sung SĐT</button>}
    {open && createPortal(<ContactForm key={invoice.id} invoice={invoice} close={()=>show(false)} done={done}/>,document.body)}
  </div>
}

function ContactForm({invoice,close,done}:{invoice:SalesInvoiceDetails;close:()=>void;done?:()=>void}){
  const {hasPermission}=useAuth()
  const query=useQueryClient()
  const dialog=useRef<HTMLDialogElement>(null)
  const [target,setTarget]=useState<Candidate>()
  const [creating,create]=useState('')
  const [name,rename]=useState('')
  const [error,fail]=useState('')
  const [busy,wait]=useState(false)
  const [token]=useState(invoice.concurrencyToken)
  useEffect(()=>{const d=dialog.current!;d.showModal();return ()=>d.close()},[])
  const phone=target?localPhone(target.phone):creating
  function reset(){setTarget(undefined);create('');fail('');rename('')}
  async function save(){
    if(busy||!phone)return
    wait(true);fail('')
    try{
      const result=await apiFetch<SalesInvoiceDetails>('/api/sales/'+invoice.id+'/contact',{
        method:'PATCH',body:JSON.stringify({token,phone,customerId:target?.id,createNew:!!creating,name:creating?name.trim():undefined})})
      query.setQueryData(['sales-invoice',invoice.id],result)
      query.setQueryData(['mobile-editor',invoice.id],result)
      void query.invalidateQueries({predicate:q=>/^(customers?|sales-invoices|sales-summary|invoice-activity|invoice-history|invoice-print|browser-bill|report-panel|print)/.test(String(q.queryKey[0]))})
      close();done?.()
    }catch(e){wait(false);fail(e instanceof Error?e.message:'Chưa lưu được. Kiểm tra lại phiếu.')}
  }
  return <dialog className="bill-dialog" ref={dialog} aria-label="Bổ sung SĐT" onCancel={e=>{e.preventDefault();if(!busy)close()}}>
    <header><strong>Liên hệ · {invoice.number}</strong><button type="button" disabled={busy} aria-label="Đóng" onClick={close}><X size={18}/></button></header>
    <CustomerPicker scanPhone busy={busy} change={reset} select={row=>{reset();setTarget(row)}}
      add={digits=>hasPermission('customers.manage') && !invoice.customerId && !creating &&
        <button type="button" disabled={busy} onClick={()=>{reset();create(digits)}}>Tạo hồ sơ mới · {digits}</button>}/>
    {creating && <label>Tên khách hàng<input maxLength={150} value={name} disabled={busy} onChange={e=>rename(e.target.value)}/></label>}
    {phone && <p><strong>{target?.fullName ?? 'Tạo khách hàng mới'} · {phone}</strong></p>}
    {error && <p role="alert">{error}</p>}
    <button className="primary-button" type="button" disabled={busy || !phone || (!!creating && !name.trim())}
      onClick={()=>void save()}>{busy?'Đang lưu…':'Lưu liên hệ'}</button>
  </dialog>
}

export function RecipientCheck({checked,change}:{checked:boolean;change:(value:boolean)=>void}){
  return <div className="bill-later"><label><input type="checkbox" checked={checked} onChange={e=>change(e.target.checked)}/>
    Khách không cung cấp SĐT. Tôi đã đối chiếu người nhận, phiếu và thiết bị.</label></div>
}
