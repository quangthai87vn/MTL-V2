import {useState} from 'react'
import {api} from '../lib/api'
import type {SalesInvoiceDetails} from '../types'

function local(value?:string){
  if(!value)return ''
  const date=new Date(value)
  return new Date(date.getTime()-date.getTimezoneOffset()*60000).toISOString().slice(0,16)
}
function utc(value:string,original?:string){
  return value===local(original)?original??null:value?new Date(value).toISOString():null
}

export function AdminRevision({invoice,close,done}:{invoice:SalesInvoiceDetails;close:()=>void;done:(value:SalesInvoiceDetails)=>void}){
  const machines=invoice.repairs?.length?invoice.repairs:invoice.repair?[invoice.repair]:[]
  const [index,pick]=useState(0)
  const machine=machines[index]
  const [stage,select]=useState('keep')
  const [busy,wait]=useState(false)
  const [error,fail]=useState('')
  const repair=invoice.type==='Repair'
  const posted=repair?['Delivered','Returned'].includes(invoice.repairStatus??''):invoice.salesOrderStatus==='Delivered'
  const delivery=repair?machine?.deliveredAtUtc:invoice.deliveredAtUtc
  const reopening=posted&&stage!=='keep'
  function time(name:string,label:string,value?:string,required=false){
    return <label>{label}<input type="datetime-local" name={name} defaultValue={local(value)} required={required}/></label>
  }
  return <dialog className="admin-revision" ref={d=>{if(d&&!d.open)d.showModal()}} onCancel={e=>{e.preventDefault();if(!busy)close()}}>
    <form onSubmit={async e=>{
      e.preventDefault()
      if(busy)return
      const form=new FormData(e.currentTarget)
      const read=(key:string)=>String(form.get(key)??'')
      if(invoice.status==='Cancelled'&&stage!=='keep'&&!confirm('Khôi phục phiếu đã hủy? Các máy khác bị hủy trên phiếu sẽ về Tiếp nhận.'))return
      if(reopening&&!confirm('Mở lại phiếu và đảo doanh thu, hoàn kho hàng đã xuất? Tiền đã thu vẫn giữ trên phiếu.'))return
      wait(true)
      try{
        const result=await api.put<SalesInvoiceDetails>('/api/sales/'+invoice.id+'/admin-revision',{
          token:invoice.concurrencyToken,reason:read('reason'),machineId:machine?.id,stage,
          invoiceDate:utc(read('date'),invoice.invoiceDateUtc),expected:utc(read('expected'),invoice.expectedReturnAtUtc),
          received:utc(read('received'),machine?.receivedAtUtc),started:utc(read('started'),machine?.repairStartedAtUtc),
          completed:utc(read('completed'),machine?.completedAtUtc),delivered:utc(read('delivered'),delivery),
          notes:read('notes'),printNotes:read('printNotes')
        },{idempotencyKey:crypto.randomUUID()})
        done(result)
      }catch(err){fail((err as Error).message);wait(false)}
    }}>
      <h2>Điều chỉnh quản trị · {invoice.number}</h2>
      <fieldset disabled={busy}>
        {time('date','Ngày lập',invoice.invoiceDateUtc,true)}
        {repair&&time('expected','Dự kiến trả',invoice.expectedReturnAtUtc)}
        {machine&&<label>Máy sửa chữa<select value={index} onChange={e=>{pick(+e.target.value);select('keep')}}>{machines.map((m,i)=><option key={m.id} value={i}>{i+1}. {m.deviceModel}</option>)}</select></label>}
        <label>Trạng thái<select value={stage} onChange={e=>select(e.target.value)}>
          <option value="keep">Giữ nguyên</option>
          {machine&&<><option value="received">Tiếp nhận</option><option value="working">Đang sửa</option><option value="ready">Sửa xong · Chờ nhận</option></>}
          {!repair&&(posted||invoice.salesOrderStatus==='Cancelled')&&<option value="pending">Chờ giao hàng</option>}
        </select></label>
        {machine&&<div key={machine.id} style={{display:'contents'}}>
          {time('received','Tiếp nhận',machine.receivedAtUtc,true)}
          {stage!=='received'&&time('started','Bắt đầu sửa',machine.repairStartedAtUtc??(stage==='working'?new Date().toISOString():undefined),stage==='working')}
          {stage!=='received'&&stage!=='working'&&time('completed','Hoàn thành sửa',machine.completedAtUtc??(stage==='ready'?new Date().toISOString():undefined),stage==='ready')}
        </div>}
        {stage==='keep'&&delivery&&time('delivered',repair?'Khách nhận máy':'Giao hàng',delivery,true)}
        <label className="wide">Nội dung nội bộ<textarea name="notes" maxLength={2000} defaultValue={invoice.notes??''}/></label>
        <label className="wide">Ghi chú trên phiếu in<textarea name="printNotes" maxLength={2000} defaultValue={invoice.printNotes??''}/></label>
        <label className="wide">Lý do điều chỉnh *<input name="reason" required maxLength={400}/></label>
        {reopening&&<strong className="wide">Mở lại sẽ đảo doanh thu và hoàn kho cả phiếu. Khoản đã thu được giữ nguyên.</strong>}
        {error&&<div className="form-alert wide" role="alert">{error}</div>}
        <button className="secondary-button" type="button" onClick={close}>Đóng</button>
        <button className="primary-button">{busy?'Đang lưu…':'Lưu điều chỉnh'}</button>
      </fieldset>
    </form>
  </dialog>
}