import { AttachPhone, LaterChoice } from '../components/BillContact'
import { lookupCustomer, type Candidate } from '../lib/customerSearch'
import { usePhoneLayout } from './layout'
import { useRef, useState, type ReactNode } from 'react'
import { ArrowLeft, ChevronRight, CircleCheck, Minus, Plus, Printer, ScanBarcode, Search, Trash2, X } from 'lucide-react'
import { api, ApiError } from '../lib/api'
import { currency } from '../lib/displayFormat'
import { salesOrderLabel } from '../lib/invoiceStatus'
import type { CustomerDetails, Product, SalesInvoiceDetails, SalesOrderStatus, ServiceType } from '../types'
import type { CartLine, DiscountDraft } from '../components/SalesInvoiceDialog'
import { CustomerEditorDialog } from '../components/CustomerEditorDialog'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { MoneyInput } from '../components/InvoiceMoneyInput'
import { ScanDialog } from '../components/SaleScanner'
import { CustomerCard } from '../components/CustomerEditorDialog'
import { IntakeCustomer, type Client } from './IntakeCustomer'
import { IntakePicker, type Pick } from './IntakePicker'
import { canUseCustomer, initialSaleStep, lineError, stockError } from './saleDraft'
import { useWizardBack } from './useWizardBack'
import './repairIntake.css'
import './saleWizard.css'

type Props = {
  adminRevision?: () => void
  cardProps:React.ComponentProps<typeof CustomerCard>
  original?:SalesInvoiceDetails; copy:boolean; readonly:boolean; notesOnly:boolean; canSearch:boolean; canManageCustomer:boolean
  customer:Client; customerExtra:ReactNode; selectCustomer:(c:CustomerDetails)=>void
  later:React.ComponentProps<typeof LaterChoice>
  products:CartLine[]; setProducts:(lines:CartLine[])=>void; productLine:(p:Product)=>CartLine
  serviceTypes:ServiceType[]; warrantyOptions:string[]; unitOptions:string[]
  offers:ReactNode; discounts:DiscountDraft[]; voucherBusy:boolean; offerError:string; resetVouchers:()=>void
  recheck:()=>Promise<void>; snapshot:string; restore:()=>void
  total:number; received:number; outstanding:number; status:SalesOrderStatus
  savedPayment?: (canPost:boolean)=>ReactNode
  payment:ReactNode; summary:ReactNode; info:ReactNode; validate:()=>string
  save:(retry:boolean)=>Promise<SalesInvoiceDetails>; onClose:()=>void; onNew:()=>void; finish:(id:string,action:'view'|'close')=>void
}

const money = (n:number)=>currency.format(n)
const sum = (l:CartLine)=>money(l.unitPrice*l.quantity-l.discountAmount)
const titles = ['','Khách hàng','Giỏ hàng','Giao hàng & thu tiền']
const options = (values:string[],current:string)=>[...new Set([current,...values])].map(x=><option value={x} key={x}>{x || 'Chưa chọn'}</option>)

function LineSheet({initial,p,cancel,save}:{initial:CartLine;p:Props;cancel:()=>void;save:(l:CartLine)=>void}) {
  const [l,set] = useState(initial)
  const field = (v:Partial<CartLine>)=>set({...l,...v})
  const issue=lineError(l) || (l.product && stockError(l.product,p.products.filter(row=>row.key!==l.key),l.quantity))
  return <div className="ri-overlay"><section className="ri-sheet" role="dialog" aria-label="Sửa dòng hàng">
    <div className="ri-row"><h2>{l.productId?'Sản phẩm':'Dịch vụ nhập tay'}</h2><button onClick={cancel}>Hủy</button></div>
    <div className="ri-review ri-group">
      {l.productId ? <strong>{l.name}</strong> : <label>Tên dịch vụ<input autoFocus maxLength={250} value={l.name} onChange={e=>field({name:e.target.value})}/></label>}
      {l.serialText && <small>Serial · {l.serialText}</small>}
      <div className="ri-pair"><label>Đơn giá<MoneyInput value={l.unitPrice} ariaLabel="Đơn giá" onChange={unitPrice=>field({unitPrice})}/></label>
        <label>Số lượng<input type="number" min="0" inputMode="decimal" disabled={!!l.reserved || !!l.serialText} value={l.quantity || ''} onChange={e=>field({quantity:Number(e.target.value)})}/></label></div>
      <div className="ri-pair"><label>Đơn vị<select disabled={!!l.productId} value={l.unitName} onChange={e=>field({unitName:e.target.value})}>{options(p.unitOptions,l.unitName)}</select></label>
        <label>Bảo hành<select value={l.warrantyPeriod} onChange={e=>field({warrantyPeriod:e.target.value})}>{options(p.warrantyOptions,l.warrantyPeriod)}</select></label></div>
      {!p.original && <label>Loại dịch vụ<select value={l.serviceTypeId} onChange={e=>field({serviceTypeId:e.target.value})}>
        <option value="">Không chọn</option>{p.serviceTypes.filter(s=>s.isActive).map(s=><option value={s.id} key={s.id}>{s.name}</option>)}</select></label>}
      <label>Chiết khấu dòng<MoneyInput ariaLabel="Chiết khấu dòng" value={l.discountAmount} onChange={discountAmount=>field({discountAmount})}/></label>
      <label>Ghi chú<input value={l.notes??''} onChange={e=>field({notes:e.target.value})}/></label>
      {issue && l.name && <p role="alert">{issue}</p>}
    </div>
    <footer className="ri-foot"><div><span>Thành tiền<strong>{sum(l)}</strong></span>
      <button className="ri-primary" disabled={!!issue} onClick={()=>save(l)}>Xong</button></div></footer>
  </section></div>
}

export function SaleWizard(p:Props) {
  const {customer:c,original,products,discounts}=p
  const valid=c.deferred || canUseCustomer(c.id,c.name,c.phone)
  const [initial]=useState(p.snapshot)
  const [step,go]=useState<number>(()=>initialSaleStep(!!original,p.copy,valid))
  const [confirm,review]=useState(false)
  const [returnTo,target]=useState<number>()
  const [phone,search]=useState(c.phone)
  const [profile,editProfile]=useState<string>()
  const [picker,pick]=useState(false)
  const [scan,openScan]=useState(false)
  const [line,edit]=useState<CartLine>()
  const [undo,removed]=useState<{line:CartLine;index:number}>()
  const [notice,notify]=useState('')
  const [error,fail]=useState('')
  const [busy,wait]=useState(false)
  const [retry,retryPrint]=useState<boolean>()
  const [saved,complete]=useState<SalesInvoiceDetails>()
  const [printing,print]=useState(false)
  const lock=useRef(false)
  const restore=useRef<(()=>void)|null>(null)
  const root=useRef<HTMLDivElement>(null)
  const changed=initial!==p.snapshot
  const working=busy || p.voucherBusy
  const restricted=p.readonly || p.notesOnly
  const count=products.reduce((s,l)=>s+l.quantity,0)
  const status=original || p.status==='Draft' || p.status==='AwaitingDelivery' ? salesOrderLabel(p.status) : p.status==='Delivered'?'Giao ngay':'Chờ giao'
  const pending=retry!==undefined
  const deliveryError=!original && p.status==='Delivered' && products.some(l=>l.product?.trackInventory && l.product.hasSerials)
    ? 'Sản phẩm có serial. Chọn Chờ giao, sau đó chọn serial khi bàn giao.' : ''
  const cartError=(!products.length && 'Thêm sản phẩm hoặc dịch vụ.') || products.map(l=>lineError(l) || (l.product && stockError(l.product,products))).find(Boolean) || p.offerError
  const invalid=(!valid && !original && 'Chọn khách hàng có số điện thoại hợp lệ.') || (!restricted && cartError) || deliveryError || p.validate()
  const group = returnTo!==undefined
  const inReview = step===0 || confirm
  const wide = !usePhoneLayout() && !saved && step>0 && !group && !restricted
  const direct = wide && valid && phone===c.phone && step>1
  const unsaved = changed || phone!==c.phone || !!line || !!p.offerError || pending

  function move(n:number) {
    fail('');removed(undefined);go(n)
    if(!wide) root.current?.querySelector('.ri-scroll')?.scrollTo(0,0)
  }
  function start(n:number) {
    restore.current=p.restore
    target(inReview ? 0 : step)
    review(false)
    if(n===1)search('')
    notify('')
    move(n)
  }
  function finishGroup(cancel=false) {
    if(cancel){restore.current?.();notify('');search(c.phone)}
    if(returnTo===0 && !original){move(3);review(true)}
    else move(returnTo ?? 0)
    target(undefined);restore.current=null
  }
  function close(){
    if(working)return
    if(saved)return p.finish(saved.id,'close')
    if(!unsaved || window.confirm(pending?'Chưa xác minh kết quả. Đóng và kiểm tra danh sách trước khi tạo lại?':'Bỏ thay đổi chưa lưu?'))p.onClose()
  }
  function back(){
    if(working)return
    if(printing)return print(false)
    if(saved || pending)return close()
    if(profile!==undefined)return editProfile(undefined)
    if(scan)return openScan(false)
    if(picker)return pick(false)
    if(line)return edit(undefined)
    if(confirm){review(false);fail('');return}
    if(group)return finishGroup(true)
    if(step>1)return move(step-1)
    if(original && step===1)return move(0)
    close()
  }
  useWizardBack(root,back,!saved && (unsaved || working))
  function clearVoucher(){
    if(discounts.some(d=>d.source==='Voucher')){
      p.resetVouchers()
      notify('Đã bỏ voucher do thay đổi giá trị giỏ. Hãy áp dụng lại mã.')
    }
  }
  async function choose(row:Candidate){
    if(working)return
    wait(true);fail('')
    try { await customer(await lookupCustomer(row)) }
    catch {fail('Không tải được hồ sơ. Hãy chọn lại khách hàng.')}
    finally {wait(false)}
  }
  async function customer(row:CustomerDetails){
    if(!canUseCustomer(row.id,row.fullName,row.phone)){fail('Hồ sơ cần có tên và số điện thoại từ 8 chữ số.');return}
    if(row.id!==c.id && discounts.length){
      wait(true)
      try { await p.recheck() }
      catch(e) {fail(e instanceof Error?e.message:'Chưa đổi khách. Kiểm tra lại ưu đãi.');return}
      finally {wait(false)}
    }
    p.selectCustomer(row);search(row.phone??'');editProfile(undefined)
    if(group)finishGroup()
    else move(2)
  }
  function update(lines:CartLine[]){
    const issue=lines.map(l=>lineError(l) || (l.product && stockError(l.product,lines))).find(Boolean)
    if(issue){fail(issue);return}
    if(lines.reduce((s,l)=>s+l.unitPrice*l.quantity-l.discountAmount,0)!==products.reduce((s,l)=>s+l.unitPrice*l.quantity-l.discountAmount,0))clearVoucher()
    p.setProducts(lines);fail('');removed(undefined);edit(undefined)
  }
  function add(items:Pick[]){
    pick(false);openScan(false)
    if(items.length)update([...products,...items.map(({product,quantity})=>({...p.productLine(product),product,quantity}))])
  }
  function saveLine(row:CartLine){
    update(products.some(l=>l.key===row.key)?products.map(l=>l.key===row.key?row:l):[...products,row])
  }
  function advance(){
    if((direct || step===2) && cartError){move(2);return fail(cartError)}
    if(direct && !original && invalid){move(3);return fail(invalid)}
    if(direct && !original){fail('');return review(true)}
    if(direct && original)return move(0)
    if(group && step===3 && !original && invalid)return fail(invalid)
    if(group)return finishGroup()
    if(step<3)return move(step+1)
    if(original)return move(0)
    if(invalid)return fail(invalid)
    fail('');review(true)
  }
  async function submit(withPrint:boolean){
    if(lock.current || saved || p.readonly)return
    if(!pending && invalid)return fail(invalid)
    lock.current=true;wait(true);fail('')
    let sending=false
    try{
      if(!pending){
        await p.recheck()
        if(!original)for(const item of new Map(products.filter(l=>l.productId).map(l=>[l.productId,l])).values()){
          const params=new URLSearchParams({sort:'repair',exactSku:item.sku,status:'Active',stock:'in_stock',pageSize:'2'})
          const result=await api.get<{items:Product[]}>('/api/products?'+params)
          const found=result.items.find(x=>x.id===item.productId && x.sku===item.sku)
          if(!found)throw new Error(item.name+' không còn bán. Hãy kiểm tra giỏ.')
          const issue=stockError(found,products)
          if(issue)throw new Error(issue)
          if(found.trackInventory && found.hasSerials && p.status==='Delivered')throw new Error('Chọn Chờ giao để bàn giao theo serial.')
          if((p.copy || (item.product && item.product.salePrice!==found.salePrice)) && item.unitPrice!==found.salePrice &&
            !window.confirm(item.name+' có giá hiện tại '+money(found.salePrice)+'. Giữ giá '+money(item.unitPrice)+' trên đơn này?'))return
        }
      }
      sending=true
      const result=await p.save(pending)
      retryPrint(undefined);complete(result);print(withPrint)
    }catch(e){
      if(sending && (e instanceof TypeError || e instanceof SyntaxError || (e instanceof ApiError && e.status>=500))){
        retryPrint(withPrint);fail('Chưa rõ kết quả lưu. Thử lại đúng yêu cầu hoặc kiểm tra danh sách.')
      }else{
        retryPrint(undefined);fail(e instanceof Error?e.message:'Chưa lưu được phiếu.')
      }
    }finally{lock.current=false;wait(false)}
  }
  const contact=c.deferred ? <p className="bill-later">{c.name || 'Khách lẻ'} · Chưa có SĐT</p> : <CustomerCard {...p.cardProps} source="sale" save={(row,old)=>{p.cardProps.save(row,old);search(row.phone??'')}} change={original?undefined:()=>{start(1);search('')}}/>
  const more=<details className="ri-card"><summary>Thông tin khác</summary><div className="ri-group">
    <fieldset disabled={p.readonly} className="ri-group">{p.info}</fieldset>{p.customerExtra}
  </div></details>
  const goods=products.map(l=><div className="sw-goods" key={l.key}>
    <div><strong>{l.quantity} × {l.name}</strong><small>{l.unitName} · {l.warrantyPeriod || "Chưa ghi bảo hành"}{l.discountAmount>0 && ' · Giảm '+money(l.discountAmount)}</small></div>
    <b>{sum(l)}</b></div>)
  const offers=discounts.map(d=><p key={d.key}>{d.name} · {d.amount?'−'+money(d.amount):'Tặng kèm'}</p>)
  const summary=<>
    {original && p.adminRevision && <section className="ri-card ri-group">
      <button className="ri-outline" type="button" disabled={changed || working || pending} onClick={p.adminRevision}>Điều chỉnh quản trị</button>
      {changed && <small>Lưu thay đổi trên phiếu trước khi điều chỉnh ngày hoặc trạng thái.</small>}
    </section>}
    {original && restricted && <p className="sw-info">{p.readonly?'Phiếu đã khóa. Chỉ có thể xem thông tin.':'Phiếu đã ghi sổ. Bạn chỉ có thể sửa ghi chú trong Thông tin khác.'}</p>}
    <section className="ri-card"><div className="ri-row"><h2>1 · Khách hàng</h2>
      {!original && <button onClick={()=>start(1)}>Sửa</button>}</div>
      <strong>{c.name || 'Khách lẻ'}{c.phone && ' · '+c.phone}</strong>
      {original ? <AttachPhone invoice={original} disabled={changed||working} done={p.onClose}/> :
        c.deferred && <span className="bill-missing-tag">Chưa có SĐT</span>}</section>
    <section className="ri-card"><div className="ri-row"><h2>2 · Giỏ hàng & ưu đãi</h2>
      {!restricted && <button onClick={()=>start(2)}>Sửa</button>}</div>
      {goods}{offers}<div className="ri-row sw-total"><strong>Tổng cộng</strong><b>{money(p.total)}</b></div>
    </section>
    <section className="ri-card"><div className="ri-row"><h2>3 · Khách hàng thanh toán</h2>
      <button onClick={()=>start(3)}>{original?'Thanh toán':'Sửa'}</button></div>
      <strong>{status}</strong>{p.summary}
      {original && <button className="ri-text" disabled={changed} onClick={()=>p.finish(original.id,'view')}>Xem phiếu và thao tác</button>}
    </section>
    {more}
    {original && !restricted && <button className="ri-outline" onClick={()=>move(1)}>Duyệt 3 bước</button>}
  </>
  const issue=error || (step===3 && !confirm && deliveryError) || (inReview && changed && invalid)
  const actions=<footer className="ri-foot">
    {issue && <p role="alert">{issue}</p>}
    {pending ? <button className="ri-primary" disabled={working} onClick={()=>void submit(retry)}>Thử lại yêu cầu</button>
      : inReview ? <div>{original ? !p.readonly && <button className="ri-primary" disabled={!changed || !!invalid || working} onClick={()=>void submit(false)}>Lưu thay đổi</button>
        : <><button disabled={working} onClick={()=>void submit(false)}>Chỉ lưu</button>
          <button className="ri-primary" disabled={working} onClick={()=>void submit(true)}><Printer size={18}/>Lưu & in phiếu</button></>}</div>
      : step===1 && !original && !valid && !group ? null
      : <div>{group && <button onClick={()=>finishGroup(true)} disabled={working}>Hủy</button>}
        {!group && step===2 && !direct && <span>Tổng tạm tính<strong>{money(p.total)}</strong></span>}
        {!group && !original && (step===3 || direct) && <span>Dự thu lần này<strong>{money(p.received)}</strong><small>Còn lại {money(p.outstanding)}</small></span>}
        <button disabled={working || (step===1 && (!valid || phone!==c.phone)) || (step===2 && !products.length)}
          className="ri-primary" onClick={advance}>{group?'Xong':direct || step===3?(original?'Về tóm tắt':'Xem phiếu'):'Tiếp tục'}</button></div>}
  </footer>
  const overlay=picker || !!line || scan || profile!==undefined || confirm
  return <>
    <div data-wide={wide || undefined} className="ri-root ri-adaptive sw-root no-print" role="dialog" aria-label="Hóa đơn bán hàng" ref={root} hidden={printing || profile!==undefined}>
      <div className="ri-frame" inert={!saved && overlay}>
        <header className="ri-head">
          {!saved && step>0 && <button aria-label="Quay lại" disabled={working} onClick={back}><ArrowLeft/></button>}
          <h1>{saved || wide?'Hóa đơn bán hàng':step?titles[step]:'Sửa phiếu '+original?.number}</h1>
          {!saved && step>0 && <span>Bước {step}/3</span>}
          <button aria-label="Đóng phiếu" disabled={working} onClick={close}><X/></button>
          {!saved && step>0 && <progress max="3" value={step} aria-label="Tiến trình bán hàng"/>}
        </header>
        <div className="ri-scroll" key={saved?.id} inert={working || pending}>
          <div className="ri-content">
            {saved ? <section className="ri-card ri-done"><CircleCheck size={48}/><h2>Đã lưu {saved.number}</h2>
              <strong>{saved.customerName} · {money(saved.totalAmount)}</strong>
              <p>{salesOrderLabel(saved.salesOrderStatus)} · Còn {money(saved.outstandingAmount)}</p>
              <button className="ri-primary" onClick={()=>p.finish(saved.id,'view')}>Xem phiếu</button>
              <button className="ri-outline" onClick={()=>print(true)}><Printer size={17}/>In lại</button>
              <button onClick={p.onNew}><Plus size={17}/>Bán đơn mới</button>
            </section> : <>
              {p.copy && step===1 && <p>Nhân bản thành đơn nháp · Kiểm tra lại khách và giá bán.</p>}
              {step===0 && summary}
              <div className="ri-left ri-stage"><h2>Khách hàng</h2>
              {step===1 && (original ? <>{contact}{p.customerExtra}</> : <>
                <LaterChoice {...p.later} disabled={working} change={next=>{p.later.change(next);search('');fail('')}}/>
                {valid && !group && !c.deferred && contact}
                {!c.deferred && <IntakeCustomer key={group?'change':'search'} phone={phone} name="" setPhone={search} setName={()=>{}} footer={null} busy={working}
                  select={row=>{if(row)void choose(row)}} create={p.canManageCustomer?editProfile:undefined}/>}
              </>)}
              {step>1 && contact}
              {notice && <p role="status">{notice}</p>}
              </div>
              {(wide || step===2) && <div className="ri-center ri-stage"><h2>Giỏ hàng & ưu đãi</h2>
                {p.canSearch && <div className="sw-search">
                  <button onClick={()=>pick(true)}><Search size={18}/>Tìm tên hoặc mã sản phẩm</button>
                  <button onClick={()=>openScan(true)}><ScanBarcode size={19}/> Quét mã</button>
                </div>}
                <button className="ri-text" onClick={()=>edit({key:crypto.randomUUID(),sku:'DICH-VU',name:'',quantity:1,unitName:'Dịch vụ',unitPrice:0,warrantyPeriod:'Không BH',serviceTypeId:'',discountAmount:0})}>
                  <Plus size={17}/> Dịch vụ nhập tay</button>
                {!products.length && <section className="ri-card sw-empty"><strong>Giỏ hàng trống</strong><p>Tìm hàng, quét tem hoặc thêm dịch vụ.</p></section>}
                {products.map((l,index)=><section key={l.key} className="ri-card sw-item">
                  <button className="sw-line" onClick={()=>edit(l)}><span><strong>{l.name}</strong>
                    <small>{l.unitName} · {l.warrantyPeriod || 'Chưa đặt bảo hành'}{l.reserved && ' · Đang giữ hàng'}</small>
                    {l.discountAmount>0 && <small>Giảm {money(l.discountAmount)}</small>}{l.notes && <small>{l.notes}</small>}</span><ChevronRight size={18}/></button>
                  <div className="ri-row">
                    <button aria-label={'Xóa '+l.name} disabled={l.reserved} onClick={()=>{update(products.filter(x=>x.key!==l.key));removed({line:l,index})}}><Trash2 size={17}/></button>
                    <div className="sw-quantity">
                      <button aria-label={'Giảm '+l.name} disabled={!!l.serialText||l.reserved||l.quantity<=1} onClick={()=>saveLine({...l,quantity:l.quantity-1})}><Minus size={16}/></button>
                      <strong>{l.quantity}</strong>
                      <button aria-label={'Tăng '+l.name} disabled={!!l.serialText||l.reserved} onClick={()=>saveLine({...l,quantity:l.quantity+1})}><Plus size={16}/></button>
                    </div><b>{sum(l)}</b>
                  </div>
                </section>)}
                {undo && <button className="ri-text" onClick={()=>{const rows=products.slice();rows.splice(undo.index,0,undo.line);update(rows)}}>Hoàn tác xóa {undo.line.name}</button>}
                <details className="ri-card ri-addons"><summary>Ưu đãi & voucher</summary>{p.offers}</details>
                {p.offerError && !error && <p role="alert">{p.offerError}</p>}
                {offers}
              </div>}
              {(wide || step===3) && <div className="ri-right ri-stage"><h2>Giao hàng & thu tiền</h2>
                <button className="ri-card ri-collapsed" onClick={()=>group && original?finishGroup():move(2)}><strong>{count} món · {money(p.total)}</strong><ChevronRight size={17}/></button>
                {original && <strong>{status}</strong>}
                {original && p.savedPayment ? p.savedPayment(!changed && !working && !pending) : p.payment}{!original && more}
              </div>}
            </>}
          </div>
        </div>
        {!saved && !confirm && actions}
      </div>
      {!saved && confirm && <div className="ri-overlay"><section className="ri-sheet" role="dialog" aria-label="Xác nhận bán hàng">
        <div className="ri-row"><h2>Xác nhận bán hàng</h2><button disabled={working} onClick={back} aria-label="Đóng xác nhận" title="Đóng xác nhận"><X/></button></div>
        <div className="ri-review ri-group" inert={working || pending}>{summary}</div>
        {actions}
      </section></div>}
      {picker && <IntakePicker sale lines={products} done={add} cancel={()=>pick(false)}/>}
      {scan && <ScanDialog sale cart={products} onClose={()=>openScan(false)} onMatch={product=>add([{product,quantity:1}])}/>}
      {line && <LineSheet initial={line} p={p} cancel={()=>edit(undefined)} save={saveLine}/>}
    </div>
    {profile!==undefined && <CustomerEditorDialog customerId={profile?undefined:c.id} initialValues={{phone:profile||c.phone,fullName:profile?'':c.name}}
      onSaved={customer} onClose={()=>editProfile(undefined)}/>}
    {saved && printing && <InvoicePrintDialog invoiceId={saved.id} onClose={()=>print(false)}/>}
  </>
}
