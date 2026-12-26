import { useEffect, useRef, useState, type ReactNode } from 'react'
import { ArrowLeft, CircleCheck, Printer, X } from 'lucide-react'
import {useCustomerDiff} from '../components/CustomerDiff'
import { api, apiFetch, ApiError } from '../lib/api'
import type { TradeInCustomer, TradeInDetails } from '../types'
import { StoreTradeIn } from '../components/StorePrint'
import { createPortal } from 'react-dom'
import { usePhoneLayout } from './layout'
import type { Candidate } from '../lib/customerSearch'
import { useWizardBack } from './useWizardBack'
import { allocate, changeSeller, draft, fields, identityError, invalidLine, lineCents, localTime, price, sideName, sides,
  suggestions, type Draft, type Options, type Side } from './tradeInDraft'
import { Capture, Check, Goods, PayoutStep, Seller } from './TradeInSteps'
import { scanPhoto } from './tradePhoto'
import './repairIntake.css'
import './tradeIn.css'

const base='/api/trade-ins'
const titles=['Tóm tắt phiếu','Người bán','Ảnh căn cước','Đối chiếu hồ sơ','Hàng hóa','Chi trả người bán']
const none:Options={post:false,identity:false,core:false,backdate:false,accounts:[]}
type Props={receiptId?:string;canManage:boolean;onClose:()=>void;onSaved:(result:TradeInDetails)=>void}
type Mode='view'|'edit'|'done'
type Secrets={front?:string;back?:string;citizenId?:string;revision:string}
const date=(s:string)=>s.slice(0,10).split('-').reverse().join('/')
const label={InProgress:'Đang xử lý',Completed:'Đã hoàn tất',Cancelled:'Đã hủy'}

export function TradeInWizard({receiptId,canManage,onClose,onSaved}:Props) {
  const [row,setRow]=useState<TradeInDetails>()
  const [options,setOptions]=useState(none)
  const [d,set]=useState(()=>draft())
  const [mode,setMode]=useState<Mode>(receiptId?'view':'edit')
  const [step,move]=useState(receiptId?0:1)
  const [review,showReview]=useState(false)
  const [group,setGroup]=useState<Draft>()
  const [printing,print]=useState(false)
  const [zoomed,zoom]=useState<Side>()
  const [error,fail]=useState('')
  const [dirty,mark]=useState(false)
  const [saving,busy]=useState(false)
  const [result,announce]=useState('')
  const [retry,pending]=useState(false)
  const [loaded,ready]=useState(false)
  const [attempt,tryLoad]=useState(0)
  const [cancelReceipt,cancelMode]=useState(false)
  const request=useRef<{url:string;key:string;body:unknown}|undefined>(undefined)
  const tasks=useRef(new Map<Side,AbortController>())
  const automatic=useRef(!receiptId)
  const root=useRef<HTMLDivElement>(null)
  const posting=useRef(false)
  const view=mode==='view',done=mode==='done'
  const position=row?.position
  const locked=!!row && (row.status!=='InProgress'||position?.hasHistory)
  const paid=position?.payments.reduce((sum,p)=>sum+p.amount,0)??0
  const total=locked||view?row?.totalAmount??0:d.lines.reduce((n,l)=>n+lineCents(l),0)/100
  const due=locked||view?position?.outstanding??0:total
  const phoneLayout=usePhoneLayout()
  const wide=!phoneLayout && step>0 && !locked && !group
  const canPay=d.status==='InProgress' && (!row || due>0)
  const payout=allocate(d.pay,due,options)
  const reading=sides.some(s=>d[s].busy)
  const person=Object.fromEntries(fields.map(field=>[field,suggestions(d,field).value])) as Record<typeof fields[number],string>
  const id=person.citizenId|| (d.id && d.id===row?.customer.id ?row.customer.citizenId:'')
  const diff=useCustomerDiff({id:d.id,row,allowed:options.identity,seller:{...person,phone:d.phone},
    confirmed:d.confirmed,manual:d.manual,syncOnly:view||!!locked,busy:saving||retry})
  const invalid=(!d.selected?'Hãy chọn người bán.':d.phone.length<9?'Kiểm tra số điện thoại người bán.':!d.confirmed?'Xác nhận lại thông tin ở bước 3.':
    !d.lines.length||d.lines.some(invalidLine)?'Kiểm tra hàng hóa ở bước 4.':!d.date?'Chọn ngày thu hàng.':'')
  const keep=(s:Side)=>d[s].action==='Delete'?false:(d.retain && !!d[s].url)||!!d[s].saved
  const photoCount=sides.filter(keep).length
  function halt(){tasks.current.forEach(c=>c.abort());tasks.current.clear()}
  useEffect(()=>{
    const controller=new AbortController(), active=tasks.current
    void Promise.all([canManage?api.get<Options>(base+'/options',controller.signal):none,
      receiptId?api.get<TradeInDetails>(base+'/'+receiptId,controller.signal):undefined])
      .then(([opts,record])=>{
        if(controller.signal.aborted)return
        if(record?.id!==receiptId)throw Error()
        setOptions(opts);setRow(record);set(draft(record));ready(true);fail('')
      }).catch(()=>{if(!controller.signal.aborted)fail('Không tải được phiếu và cấu hình. Thử lại.')})
    return ()=>{controller.abort();active.forEach(c=>c.abort());active.clear()}
  },[receiptId,canManage,attempt])
  function patch(update:Partial<Draft>){
    set(prev=>{
      const changed=update.lines && update.lines.reduce((sum,l)=>sum+lineCents(l),0)!==prev.lines.reduce((sum,l)=>sum+lineCents(l),0)
      return {...prev,...update,...(changed?{pay:{...prev.pay,cash:0,cashId:'',bankId:'',reference:''}}:{})}
    })
    mark(true);fail('')
  }
  function go(n:number){
    fail('');move(n);showReview(false)
    root.current?.querySelector('.ri-scroll')?.scrollTo(0,0)
  }
  function showSection(n:number){
    if(!wide)return go(n)
    move(n)
    root.current?.querySelector<HTMLElement>('[data-step="'+n+'"]')?.scrollIntoView({block:'nearest'})
  }
  function close(){
    if(saving)return
    if((dirty || retry) && !window.confirm(retry?'Chưa xác định kết quả. Đóng và đối chiếu danh sách trước khi lập lại?':'Bỏ thay đổi chưa lưu?'))return
    halt();request.current=undefined;onClose()
  }
  function finish(cancel=false){
    if(cancel && group){halt();set(group)}
    setGroup(undefined);go(0)
  }
  function back(){
    if(saving || posting.current)return
    if(cancelReceipt && !retry)return cancelMode(false)
    if(printing)return print(false)
    if(zoomed)return zoom(undefined)
    if(retry)return close()
    if(review)return showReview(false)
    if(group)return finish(true)
    if(wide)return row?go(0):close()
    if(step>1 && locked)return go(0)
    if(step>1){automatic.current=false;return go(step-1)}
    if(step===1 && row)return go(0)
    if(row && mode==='edit'){
      if(dirty && !window.confirm('Hủy chỉnh sửa phiếu?'))return
      halt();set(draft(row));mark(false);setMode('view');return go(0)
    }
    close()
  }
  useWizardBack(root,back,dirty || saving || retry)
  async function edit(){
    if(!row)return
    busy(true)
    try{
      const next=draft(row)
      if(options.identity && !locked){
        const info=await api.get<Secrets>(base+'/'+row.id+'/identity')
        if(info.revision!==row.revision)throw Error()
        next.profile.citizenId=info.citizenId
        for(const side of sides) next[side].url=info[side]
      }
      set(next);setMode('edit');go(0)
    }catch{fail('Không mở được dữ liệu chỉnh sửa. Đóng và tải lại phiếu.')}
    finally{busy(false)}
  }
  function change(phone:string){
    if(!d.selected){if(phone!==d.phone)patch({phone});return}
    if(d.selected && !options.identity && (d.front.saved||d.back.saved))return fail('Cần quyền quản lý khách hàng để đổi hồ sơ có ảnh.')
    if(d.selected && !window.confirm('Đổi người bán sẽ bỏ ảnh và thông tin cá nhân. Giữ lại hàng hóa?'))return
    diff.refresh();halt();automatic.current=true;patch(changeSeller(d,phone));move(1)
  }
  async function select(phone:string,item?:Candidate){
    busy(true)
    try{
      const c=item?await apiFetch<TradeInCustomer>(base+'/customers/'+item.id,{
        method:'POST',cache:'no-store',body:JSON.stringify({phone}),
      }):undefined
      patch({selected:true,phone,confirmed:false,id:c?.id,profile:{fullName:c?.fullName,address:c?.address,citizenId:c?.citizenId}})
      if(group)finish();else if(wide)move(2);else go(2)
    }catch{fail('Không tải được hồ sơ. Vui lòng chọn lại.')}
    finally{busy(false)}
  }
  function stopReading(side:Side){
    tasks.current.get(side)?.abort()
    patch({[side]:{...d[side],busy:false,error:'Đã dừng đọc. Có thể nhập tay.'},confirmed:false})
  }
  function remove(side:Side){
    if(d[side].saved && !window.confirm('Xóa ảnh hồ sơ này khi lưu phiếu?'))return
    tasks.current.get(side)?.abort()
    patch({[side]:{action:d[side].saved?'Delete':'Keep',saved:d[side].saved},confirmed:false})
  }
  function scan(side:Side,file:Blob,again=false){
    tasks.current.get(side)?.abort()
    const ctrl=new AbortController()
    tasks.current.set(side,ctrl)
    patch({[side]:{...d[side],busy:true,error:''},confirmed:false})
    const other=side==='front'?'back':'front'
    const auto=!wide && automatic.current && !again && !group && step===2 && !d[side].url && d[other].url
    void scanPhoto(file,ctrl.signal,p=>{
      if(ctrl.signal.aborted)return
      set(prev=>({...prev,[side]:{...prev[side],...p,...(again?{url:prev[side].url,action:prev[side].action}:{})},confirmed:false}))
      if(p.url && auto && automatic.current){automatic.current=false;go(3)}
    },id=>!![d.profile.citizenId,...(d[other].readings??[]).map(r=>r.citizenId)].some(n=>n && n!==id))
  }
  const face={options,d,patch,scan,zoom,remove}
  function confirmProfile(){
    const issue=d.phone.length<9?'Kiểm tra số điện thoại người bán.':identityError(d)
    if(issue){showSection(3);fail(issue);return false}
    patch({confirmed:true})
    return true
  }
  function preview(){
    if(!d.selected || d.phone.length<9){showSection(1);return fail('Chọn người bán và kiểm tra số điện thoại.')}
    if(!d.confirmed){showSection(3);return fail('Vui lòng đối chiếu và xác nhận thông tin người bán.')}
    if(invalid){showSection(!d.date?5:4);return fail(invalid)}
    fail('');showReview(true)
  }
  function advance(){
    automatic.current=false
    if(step===1 && (!d.selected || d.phone.length<9))return fail('Chọn người bán có số điện thoại hợp lệ.')
    if(step===2 && reading && !d.front.url && !d.back.url)return fail('Chờ xử lý ảnh hoặc xóa ảnh để nhập tay.')
    if(step===3 && !confirmProfile())return
    if(step===4 && (!d.lines.length || d.lines.some(invalidLine)))return fail('Cần có tên hàng, số lượng dương và giá hợp lệ.')
    if(step===5 && !d.date)return fail('Chọn ngày thu hàng.')
    if(group) return finish()
    if(step===5)preview();else go(step+1)
  }
  function start(n:number){
    if(reading)return
    automatic.current=false;setGroup(d);go(n)
  }
  function imageFields(side:Side){
    const photo=d[side]
    const replace=photo.action==='Replace' && d.retain
    const action=replace?'Replace':photo.action==='Delete' || (photo.saved && d.id!==row?.customer.id)?'Delete':'Keep'
    return { [side+'Action']:action,['citizenId'+(side==='front'?'Front':'Back')+'ImageDataUrl']:replace?photo.url:undefined }
  }
  async function save(pay=false){
    if(posting.current)return
    if(!retry){
      if(!cancelReceipt && !locked && invalid)return fail(invalid)
      if(pay && payout.error)return fail(payout.error)
      if(pay && !window.confirm('Đã thực trả '+price.format(due)+' cho '+person.fullName+'?\n'+payout.payments.map(x=>
        options.accounts.find(a=>a.id===x.financialAccountId)?.name+' · '+price.format(x.amount)).join('\n')))return
      const body={
        customer:{...person,citizenId:diff.payload.customerUpdate.citizenIdSource==="storedReceipt"?undefined:person.citizenId,id:d.id,phone:d.phone},revision:row?.revision,...(!locked&&!cancelReceipt?diff.payload:{}),
        receivedAtUtc:row && d.date===localTime(Date.parse(row.receivedAtUtc)).slice(0,10)?row.receivedAtUtc:new Date(d.date+'T12:00:00+07:00').toISOString(),
        status:locked?'InProgress':d.status,notes:d.notes, ...imageFields('front'),...imageFields('back'),
        lines:d.lines.map(l=>({category:l.category,productName:l.productName,quantity:Number(l.quantity),unitName:l.unitName,unitPrice:l.unitPrice,notes:l.notes})),
        intent:cancelReceipt?'Cancel':pay?'ConfirmPaid':locked?'NotesOnly':d.status==='InProgress'?'SaveOnly':'Desktop',balanceOnly:!!locked && pay,expectedOutstanding:position?.outstanding??0,
        payments:pay?payout.payments:[],
      }
      if(new Blob([JSON.stringify(body)]).size>8000000)return fail('Ảnh và phiếu vượt 8 MB. Giảm kích thước ảnh.')
      request.current={url:base+(row?'/'+row.id:''),key:crypto.randomUUID(),body}
    }
    const req=request.current!
    posting.current=true;busy(true);fail('')
    try{
      const send=row?api.put:api.post
      const record=await send<TradeInDetails>(req.url,req.body,{idempotencyKey:req.key})
      announce(cancelReceipt||locked?"":diff.result);diff.done();diff.refresh();halt();request.current=undefined;cancelMode(false);pending(false);mark(false);setGroup(undefined);setRow(record);set(draft(record))
      setMode('done');go(0);onSaved(record)
    }catch(ex){
      if(!(ex instanceof ApiError)||ex.status>=500 || ex.status===408){pending(true);fail('Chưa nhận được kết quả. Thử lại đúng yêu cầu này.')}
      else{cancelMode(false);pending(false);request.current=undefined;fail(ex.status===403?'Không đủ quyền thực hiện.':ex.message)}
    }finally{posting.current=false;busy(false)}
  }
  function section(n:number,content:ReactNode) {
    return <section className="ri-card" key={n}><div className="ri-row"><h2>{n} · {titles[n]}</h2>
      {!view && !retry && !saving && (!locked || (n===5&&canPay)) && <button disabled={reading} onClick={()=>start(n)}>Sửa</button>}</div>{content}</section>
  }
  const status=row && <div className="ri-row"><strong>{label[row.status]}</strong>
    {row.status==='Completed' && !position?.hasHistory && <b>Chưa đối soát</b>}</div>
  const summary=<>
    {row && <section className="ri-card">{status}{locked && !view && <small>Đã khóa thông tin và hàng hóa. Bạn có thể sửa ghi chú.</small>}</section>}
    {section(1,<div className="ri-row"><strong>{person.fullName}</strong>{d.phone}
      {options.identity && !locked && !view&&<button type="button" onClick={()=>root.current?.querySelector('.kh-diff')?.scrollIntoView({block:'center'})}>Đối chiếu</button>}</div>)}
    {section(2,<small>{photoCount} ảnh lưu hồ sơ{!d.retain && sides.some(s=>d[s].action==='Replace')?' · Ảnh mới chỉ dùng tạm':''}</small>)}
    {section(3,<><strong>{id?'•••• '+id.slice(-4):'Chưa có số căn cước'}</strong><small>{person.address||'Chưa có địa chỉ'}</small>
      {!d.confirmed && <p role="alert">Cần xác nhận lại thông tin</p>}</>)}
    {(view || !locked) && diff.panel}
    {section(4,<>{d.lines.map(l=><div key={l.key}><strong>{l.productName}</strong>
      <div className="ri-row"><small>{l.quantity} {l.unitName} × {price.format(l.unitPrice)}</small><b>{price.format(lineCents(l)/100)}</b></div>
      {l.notes && <p>{l.notes}</p>}</div>)}<div className="ri-row">Tổng giá thu<b>{price.format(total)}</b></div>
      {locked && !view?<label>Ghi chú chung<textarea disabled={retry||saving} value={d.notes} maxLength={2000} onChange={e=>patch({notes:e.target.value})}/></label>:d.notes && <p>{d.notes}</p>}</>)}
    {section(5,<>{!locked && !view && <div className="ri-row">Nếu chỉ lưu<strong>{label[d.status]} · Không chi tiền</strong></div>}
      <div className="ri-row">Ngày thu hàng<strong>{date(d.date)}</strong></div>
      {!!position?.offset && <div className="ri-row">Đã đối trừ<strong>{price.format(position.offset)}</strong></div>}
      {!!position?.hasHistory && <><div className="ri-row">Đã chi<b>{price.format(paid)}</b></div>
        {position.payments.map(p=><small key={p.id}>{p.financialAccountName} · {price.format(p.amount)} · {localTime(Date.parse(p.effectiveAtUtc)).replace('T',' ')}</small>)}</>}
      {canPay && <div className="ri-row">Cửa hàng cần trả<b>{price.format(due)}</b></div>}
      {canPay && !view && <><small>Dự kiến · {date(d.pay.time)} {d.pay.time.slice(11)}</small>
        {payout.payments.map(p=><div className="ri-row" key={p.method}>{options.accounts.find(a=>a.id===p.financialAccountId)?.name||'Chưa chọn nguồn'}<strong>{price.format(p.amount)}</strong></div>)}
        {payout.error && <small>{payout.error}</small>}</>}</>)}
    {view && canManage && !locked && <button disabled={saving} className="ri-text" onClick={()=>cancelMode(true)}>Hủy phiếu thu hàng</button>}
    {!view && !locked && !retry && <button className="ri-outline" onClick={()=>go(1)}>Duyệt 5 bước</button>}
  </>
  const submit=<footer className="ri-foot">
    {(error || invalid) && <p role="alert">{error || invalid}</p>}
    <div>{retry?<button className="ri-primary" disabled={saving} onClick={()=>void save()}>Thử lại yêu cầu</button>:<>
      <button disabled={saving || diff.loading || reading || !!invalid} className={!canPay?'ri-primary':''} onClick={()=>void save()}>{locked?'Lưu ghi chú':diff.label}</button>
      {canPay && <button className="ri-primary" disabled={saving||diff.loading||reading||!!invalid||!!payout.error} onClick={()=>void save(true)}>Xác nhận đã chi</button>}
    </>}</div></footer>
  const printAction=row && canManage && <button onClick={()=>print(true)}><Printer size={17}/>In phiếu</button>
  const home=done && row?<section className="ri-card ti-success">
    <CircleCheck size={48}/><h2>Đã lưu {row.number}</h2>{result&&<p role="status">{result}</p>}{status}<b>{price.format(total)}</b>
    <button className="ri-outline" onClick={()=>setMode('view')}>Xem phiếu</button>{printAction}
    <button className="ri-primary" onClick={()=>{setRow(undefined);set(draft());setMode('edit');diff.refresh();automatic.current=true;go(1)}}>Thu đơn mới</button></section>:summary
  const title=wide?(row?'Sửa phiếu '+row.number:'Tạo phiếu thu hàng'):done?'Thu hàng':step?titles[step]:(view?'Phiếu ':'Sửa phiếu ')+(row?.number??'')
  // A breakpoint only changes visibility. Keep inputs (including file pickers) and OCR tasks mounted.
  function stage(n:number,content:ReactNode){
    return <div className="ri-stage" data-step={n} hidden={!wide && step!==n}
      onFocus={()=>{if(wide && step!==n)move(n)}}>
      <h2>{n} · {titles[n]}</h2>{content}
    </div>
  }
  const form=<>
    <div className="ri-left">
      {stage(1,<Seller d={d} busy={saving} editPhone={options.identity?phone=>patch({phone,confirmed:false,manual:{...d.manual,phone:true}}):undefined}
        change={change} select={select}/>)}
      {d.selected && <>
        {stage(2,<Capture {...face}/>)}
        {stage(3,<><Check {...face} stopReading={stopReading} retake={()=>showSection(2)}/>
          {wide && <button className={d.confirmed?'ri-outline':'ri-primary'} disabled={reading || d.confirmed}
            onClick={confirmProfile}>{d.confirmed?'Đã xác nhận thông tin':'Xác nhận thông tin'}</button>}</>)}
      </>}
    </div>
    <div className="ri-center">{stage(4,<Goods d={d} patch={patch}/>)}</div>
    <div className="ri-right">{stage(5,<PayoutStep {...{d,patch,options,due,locked:!!locked}}/>)}</div>
  </>
  return createPortal(<>
    <div ref={root} role="dialog" aria-modal="true" aria-label="Thu hàng" data-wide={wide||undefined}
      className="ri-root ri-adaptive ti-root no-print" hidden={printing}>
      <div className="ri-frame" inert={review||!!zoomed||cancelReceipt}>
        <header className="ri-head">{!done && <button aria-label="Quay lại" onClick={back}><ArrowLeft/></button>}
          <h1>{title}</h1>{step>0 && <span>Bước {step}/5</span>}<button aria-label="Đóng phiếu" onClick={close}><X/></button>
          {step>0 && <progress max="5" value={step}/>}</header>
        <div className="ri-scroll" key={mode} inert={saving}><div className="ri-content">
          {!loaded?error?<button onClick={()=>tryLoad(attempt+1)}>Thử lại</button>:<small>Đang tải…</small>:
            step===0?home:form}
        </div></div>
        {step===0 && !view && !done?submit:<footer className="ri-foot">
          {error && <p role="alert">{error}</p>}
          <div>{loaded && view && canManage?<>{printAction}<button className="ri-primary" disabled={saving} onClick={edit}>Sửa phiếu</button></>:
            loaded && wide ? <>
              <span className="ri-running">{d.lines.length} món · Tổng giá thu<strong>{price.format(total)}</strong></span>
              <button className="ri-primary" onClick={preview} disabled={saving||reading}>Xem phiếu</button>
            </> : loaded && step>0 && <>
              {group && <button disabled={saving} onClick={()=>finish(true)}>Hủy</button>}
              {!group && step===4 && <span>{d.lines.length} món<b>{price.format(total)}</b></span>}
              {(step!==1||(d.selected && d.phone.length>=9)) && <button className="ri-primary" onClick={advance} disabled={saving||((step===3 || !!group) && reading)}>
                {step===3?reading?'Đang xử lý…':'Xác nhận thông tin':group?'Xong':step===5?'Xem phiếu':step===2&&!d.back.url?'Nhập tay':'Tiếp tục'}</button>}
            </>}</div>
        </footer>}
      </div>
      {review && <div className="ri-overlay"><div className="ri-sheet"><div className="ri-row"><h2>Xác nhận phiếu thu hàng</h2><button aria-label="Đóng xác nhận" onClick={back}><X/></button></div>
        <div className="ri-review ri-content">{summary}</div>{submit}</div></div>}
      {cancelReceipt && <div className="ri-overlay"><div className="ri-sheet"><h2>Hủy phiếu {row?.number}?</h2>
        <p>Phiếu sẽ chuyển sang trạng thái đã hủy. Không ghi nhận khoản chi.</p>
        <footer className="ri-foot">{error && <p role="alert">{error}</p>}<div>
          <button disabled={saving} onClick={()=>retry?close():cancelMode(false)}>{retry?'Đóng':'Quay lại'}</button>
          <button className="ri-primary" disabled={saving} onClick={()=>void save()}>{retry?'Thử lại yêu cầu':'Xác nhận hủy'}</button>
        </div></footer></div></div>}
      {zoomed && <div className="ri-overlay"><div className="ri-sheet"><div className="ri-row"><h2>{sideName[zoomed]}</h2><button onClick={()=>zoom(undefined)}>Đóng</button></div>
        <div className="ti-zoom"><img src={d[zoomed].url} alt={sideName[zoomed]}/></div></div></div>}
    </div>
    {printing && row && <StoreTradeIn receipt={row} onClose={()=>print(false)}/>}
  </>,document.body)
}
