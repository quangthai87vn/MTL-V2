import {useRef, useState} from 'react'
import {api} from '../lib/api'
import {repairStatusLabel} from './repairLabels'
import {awaitsPickup} from '../lib/invoiceStatus'
import type {SalesInvoiceDetails} from '../types'

function local(value?:string){
  if(!value)return ''
  const date=new Date(value)
  return new Date(date.getTime()-date.getTimezoneOffset()*60000).toISOString().slice(0,16)
}
function utc(value:string,original?:string){
  return value===local(original)?original??null:value?new Date(value).toISOString():null
}

type Props = {
  invoice: SalesInvoiceDetails
  close: () => void
  done: (value: SalesInvoiceDetails) => void
  pickup?: () => void
  cancelRepair?: () => void
  saleWorkflow?: () => void
}

export function AdminRevision({invoice,close,done,pickup,cancelRepair,saleWorkflow}:Props){
  const machines=invoice.repairs?.length?invoice.repairs:invoice.repair?[invoice.repair]:[]
  const [index,pick]=useState(0)
  const machine=machines[index]
  const [stage,select]=useState('keep')
  const [busy,wait]=useState(false)
  const request=useRef<{payload:string;key:string}|null>(null)
  const [error,fail]=useState('')
  const repair=invoice.type==='Repair'
  const posted=repair?['Delivered','Returned'].includes(invoice.repairStatus??''):invoice.salesOrderStatus==='Delivered'
  const delivery=repair?machine?.deliveredAtUtc:invoice.deliveredAtUtc
  const [openedAt]=useState(()=>new Date().toISOString())
  const workflow=stage==='pickup'||stage==='cancel'||stage==='saleWorkflow'
  const reopening=posted&&stage!=='keep'&&!workflow
  const beforeWork=['received','diagnosing','quoted','approval'].includes(stage)
  const finished=stage==='completed'||stage==='ready'
  const startValue=machine?.repairStartedAtUtc??(stage==='working'?openedAt:undefined)
  const finishValue=machine?.completedAtUtc??(finished?openedAt:undefined)
  const current=machine?repairStatusLabel(machine.status):invoice.salesOrderStatus&&({
    Draft:'Bản nháp', Confirmed:'Đã xác nhận', AwaitingDelivery:'Chờ giao hàng',
    Delivered:'Đã giao hàng', Cancelled:'Đã hủy', Returned:'Đã trả hàng'
  })[invoice.salesOrderStatus]
  function time(name:string,label:string,value?:string,required=false){
    return <label>{label}<input type="datetime-local" name={name} defaultValue={local(value)} required={required}/></label>
  }
  return <dialog className="admin-revision" aria-labelledby="revision-title" ref={d=>{if(d&&!d.open)d.showModal()}} onCancel={e=>{e.preventDefault();if(!busy)close()}}>
    <form onSubmit={async e=>{
      e.preventDefault()
      if(busy||workflow)return
      const form=new FormData(e.currentTarget)
      const read=(key:string)=>String(form.get(key)??'')
      if(invoice.status==='Cancelled'&&stage!=='keep'&&!confirm('Khôi phục phiếu đã hủy? Các máy khác bị hủy trên phiếu sẽ về Tiếp nhận.'))return
      if(reopening&&!confirm('Mở lại phiếu và đảo doanh thu, hoàn kho hàng đã xuất? Tiền đã thu vẫn giữ trên phiếu.'))return
      wait(true)
      try{
        const body={
          reason:read('reason').trim() || null,
          token:invoice.concurrencyToken,machineId:machine?.id,stage,
          invoiceDate:utc(read('date'),invoice.invoiceDateUtc),expected:utc(read('expected'),invoice.expectedReturnAtUtc),
          received:utc(read('received'),machine?.receivedAtUtc),started:utc(read('started'),startValue),
          completed:utc(read('completed'),finishValue),delivered:utc(read('delivered'),delivery),
          notes:read('notes'),printNotes:read('printNotes')
        }
        const payload=JSON.stringify(body)
        if(request.current?.payload!==payload)request.current={payload,key:crypto.randomUUID()}
        const result=await api.put<SalesInvoiceDetails>('/api/sales/'+invoice.id+'/admin-revision',body,{idempotencyKey:request.current.key})
        done(result)
      }catch(err){fail((err as Error).message);wait(false)}
    }}>
      <h2 id="revision-title">Điều chỉnh quản trị · {invoice.number}</h2>
      <fieldset disabled={busy}>
        {time('date','Ngày lập',invoice.invoiceDateUtc,true)}
        {repair&&time('expected','Dự kiến trả',invoice.expectedReturnAtUtc)}
        {machine&&<label>Máy sửa chữa<select value={index} onChange={e=>{pick(+e.target.value);select('keep');fail('')}}>{machines.map((m,i)=><option key={m.id} value={i}>{i+1}. {m.deviceModel}</option>)}</select></label>}
        <label>Trạng thái<select value={stage} onChange={e=>{select(e.target.value);fail('')}}>
          <option value="keep">Giữ nguyên{current && ' · '+current}</option>
          {machine&&<>
            <option value="received">Tiếp nhận</option>
            <option value="diagnosing">Đang chẩn đoán</option>
            <option value="quoted">Đã báo giá</option>
            <option value="approval">Chờ khách duyệt báo giá</option>
            <option value="working">Đang sửa</option>
            <option value="parts">Chờ linh kiện</option>
            <option value="completed">Chờ xác nhận hoàn tất</option>
            <option value="ready">Sửa xong · Chờ nhận</option>
            <option value="stopped">Ngừng sửa · Chờ nhận</option>
            <option value="pickup" disabled={!pickup||!awaitsPickup(machine.status)}>Đã trả máy</option>
            <option value="cancel" disabled={!cancelRepair}>Hủy phiếu</option>
          </>}
          {!repair&&(posted||invoice.salesOrderStatus==='Cancelled')&&<option value="pending">Chờ giao hàng</option>}
          {!repair&&saleWorkflow&&<option value="saleWorkflow">{posted?'Trả hàng và hoàn tiền':'Giao hàng và thanh toán'}</option>}
        </select></label>
        {workflow&&<p className="wide stage-note" role="status">
          {stage==='cancel'?'Kiểm tra phí và khoản hoàn cho cả phiếu trước khi hủy.':stage==='pickup'?'Chọn máy bàn giao và kiểm tra khoản thu ở bước tiếp theo.':'Kiểm tra giao dịch ở bước tiếp theo.'}
          {' '}Các thay đổi trong cửa sổ này sẽ không được lưu.
        </p>}
        {stage==='stopped'&&<p className="wide stage-note" role="status">
          Máy vẫn ở cửa hàng. Giữ nguyên giá trị phiếu và các khoản đã thu. Để tính phí kiểm tra hoặc hoàn tiền, dùng “Ngừng sửa, hủy hoặc xóa phiếu” trên phiếu đang sửa.
        </p>}
        {machine&&<div key={machine.id} style={{display:'contents'}}>
          {time('received','Tiếp nhận',machine.receivedAtUtc,true)}
          {!beforeWork&&time('started','Bắt đầu sửa',startValue,stage==='working')}
          {(finished||(stage==='keep'&&machine.status!=='Stopped'))&&time('completed','Hoàn thành sửa',finishValue,finished)}
        </div>}
        {stage==='keep'&&delivery&&time('delivered',repair?'Khách nhận máy':'Giao hàng',delivery,true)}
        <label className="wide">Nội dung nội bộ<textarea name="notes" maxLength={2000} defaultValue={invoice.notes??''}/></label>
        <label className="wide">Ghi chú trên phiếu in<textarea name="printNotes" maxLength={2000} defaultValue={invoice.printNotes??''}/></label>
        {!workflow&&<label className="wide">Lý do điều chỉnh{reopening ? ' *' : ''}<input name="reason" maxLength={400}
          placeholder="Ghi lý do để đối chiếu lịch sử" required={reopening} pattern={reopening ? '.*\\S.*' : undefined}/></label>}
        {reopening&&<strong className="wide">Mở lại sẽ đảo doanh thu và hoàn kho cả phiếu. Khoản đã thu được giữ nguyên.</strong>}
        {error&&<div className="form-alert wide" role="alert">{error}</div>}
        <button className="secondary-button" type="button" onClick={close}>Đóng</button>
        {workflow
          ? <button type="button" className="primary-button" onClick={()=>{
              if(stage==='pickup')pickup?.()
              else if(stage==='cancel')cancelRepair?.()
              else saleWorkflow?.()
            }}>{stage==='pickup'?'Mở trả máy':stage==='cancel'?'Mở hủy phiếu':'Mở giao hàng và thanh toán'}</button>
          : <button type="submit" className="primary-button">{busy?'Đang lưu…':'Lưu điều chỉnh'}</button>}
      </fieldset>
    </form>
  </dialog>
}