import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Bell, CheckCircle2, CircleAlert, Clock, DownloadCloud, LoaderCircle, X } from 'lucide-react'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import { wooFailure } from '../lib/wooFeedback'
import { jobsPath, openWoo, statuses, useWooJobs, type Feed, type Job } from '../lib/useWooJobs'
import { ProductEditorDialog } from './ProductEditorDialog'
import './wooCenter.css'

const count=(n?:number)=>n?.toLocaleString('vi-VN')??'…'
const time=(s?:string)=>s?new Date(s).toLocaleString('vi-VN'):'—'
const direction=(j:Job)=>j.direction==='pull'?'WordPress → MTL':'MTL → WordPress'
const percent=(j:Job)=>j.percent==null?'':count(j.percent)+'%'
const success=(j:Job)=>j.created+j.updated
function duration(j:Job) {
  const seconds=Math.max(0,Math.floor((Date.parse(j.completedAtUtc||'')||Date.now())/1000-Date.parse(j.startedAtUtc||j.createdAtUtc)/1000))
  return Math.floor(seconds/60)+' phút '+seconds%60+' giây'
}
function title(j:Job) {
  switch(j.status) {
    case 'Succeeded':return 'Đồng bộ WooCommerce thành công'
    case 'PartiallySucceeded':return j.failed?'Đồng bộ hoàn tất với '+j.failed+' lỗi':'Đồng bộ chưa hoàn tất'
    case 'Failed':return 'Đồng bộ WooCommerce thất bại'
    default:return statuses[j.status]+' · WooCommerce'
  }
}
function Sheet({name,close,children}:{name:string;close:()=>void;children:ReactNode}) {
  const dialog=useRef<HTMLDialogElement>(null)
  useEffect(()=>{const d=dialog.current!;d.showModal();return ()=>d.close()},[])
  return createPortal(<dialog className="wj" ref={dialog} aria-label={name} onCancel={close} onClick={e=>{if(e.target===dialog.current) close()}}>
    <div><div className="wj-head"><strong>{name}</strong><button aria-label="Đóng" onClick={close}><X size={19}/></button></div>{children}</div>
  </dialog>,document.body)
}
function Copy({text}:{text:string}) {
  const [result,set]=useState('')
  return <button onClick={()=>navigator.clipboard.writeText(text).then(()=>set('Đã sao chép'),()=>set('Không thể sao chép'))}>{result||'Sao chép lỗi'}</button>
}
function Summary({job:j,children,compact=false}:{job:Job;children?:ReactNode;compact?:boolean}) {
  const [now,tick]=useState(Date.now)
  useEffect(()=>{
    if(j.completedAtUtc)return
    const t=setInterval(()=>tick(Date.now()),1000)
    return ()=>clearInterval(t)
  },[j.completedAtUtc])
  const Icon=j.status==='Succeeded'?CheckCircle2:j.status==='Cancelled'||j.status==='Queued'?Clock:j.completedAtUtc?CircleAlert:LoaderCircle
  return <article className={'wj-card '+j.status}>
    <div className="wj-row"><strong><Icon className={Icon===LoaderCircle?'wj-spin':''} size={17}/>{title(j)}</strong><b>{percent(j)}</b></div>
    {!j.completedAtUtc && <progress aria-label="Tiến trình WooCommerce" max="100" value={j.percent??undefined}/>}
    <div className="wj-row"><span>{direction(j)} · {count(j.processed)} / {count(j.total)} sản phẩm</span><span>{duration(j)}</span></div>
    {!compact && <>
      <div>Thêm mới {count(j.created)} · Cập nhật {count(j.updated)} · Sao lưu {count(j.backedUp)} · Bỏ qua {count(j.skipped)} · Lỗi {count(j.failed)}</div>
      {!j.completedAtUtc && <div>Trang {j.page} / {count(j.pages)} {j.current} · Thử lại {j.retries}
        {now-Date.parse(j.createdAtUtc)>60000 && <div>Đồng bộ đang mất nhiều thời gian. Bạn có thể rời trang và xem lại ở chuông thông báo.</div>}</div>}
      {j.errorCode && <div role="alert">{j.errorCode} · {j.errorMessage}<br/>Truy vết {j.traceId}</div>}
    </>}
    <div className="wj-actions">{children}</div>
  </article>
}
function useCommand() {
  const client=useQueryClient()
  return useMutation({mutationFn:({path,data}:{path:string;data?:unknown})=>api.post(jobsPath+path,data),
    onSettled:()=>client.invalidateQueries({queryKey:['woo-jobs']})})
}
function Failure({error}:{error:unknown}) {
  return error?<p role="alert">{wooFailure(error,'Không thể cập nhật tác vụ. Kiểm tra kết nối và thử lại.')}</p>:null
}
export function WooMenu({busy,start,phone}:{phone:boolean;busy:boolean;start:(mode:'quick'|'full')=>void}) {
  const [menu,setMenu]=useState(false)
  const active=useWooJobs().data?.active
  return <>
    <button className="secondary-button wj-pull" aria-label="Lấy từ Woo" title={active?statuses[active.status]+' '+percent(active):'Lấy từ Woo'} disabled={busy||!!active} aria-busy={!!active} onClick={()=>setMenu(true)}>
      {phone?(active?<span className="wj-small"><LoaderCircle className="wj-spin" size={15}/>{percent(active)}</span>:<DownloadCloud size={18}/>):active?<><LoaderCircle className="wj-spin" size={16}/><span className="wj-caption">Đang đồng bộ</span> {percent(active)}</>:<><DownloadCloud size={18}/><span className="wj-caption">Lấy từ Woo ▾</span></>}
    </button>
    {menu && <Sheet name="Lấy từ Woo" close={()=>setMenu(false)}>
      <div className="wj-menu">
        <button disabled={busy||!!active} onClick={()=>{setMenu(false);start('quick')}}>Đồng bộ nhanh</button>
        <button disabled={busy||!!active} onClick={()=>{setMenu(false);start('full')}}>Đồng bộ toàn bộ</button>
        <button onClick={()=>{setMenu(false);openWoo('errors')}}>Đồng bộ lại sản phẩm lỗi</button>
        <button onClick={()=>{setMenu(false);openWoo()}}>Lịch sử đồng bộ</button>
      </div>
    </Sheet>}
  </>
}
export function WooProgress() {
  const {user,hasPermission}=useAuth()
  const {data,error}=useWooJobs()
  const [compact,set]=useState(false)
  const stop=useCommand()
  const j=data?.active, last=data?.last
  if(!hasPermission('woocommerce.manage')&&!hasPermission('products.manage'))return null
  return <div className="wj wj-progress">
    {j && <Summary job={j} compact={compact}>
      {(j.requestedByUserId===user?.id||hasPermission('woocommerce.manage'))&&<button onClick={()=>openWoo(j.jobId)}>Xem chi tiết</button>}
      <button onClick={()=>set(!compact)}>{compact?'Mở rộng':'Thu gọn'}</button>
      {j.requestedByUserId===user?.id && <button disabled={stop.isPending||j.status==='CancelRequested'} onClick={()=>{
        if(confirm('Dừng sau lượt đang xử lý? Dữ liệu đã lưu được giữ lại.'))stop.mutate({path:'/'+j.jobId+'/cancel'})
      }}>Dừng đồng bộ</button>}
    </Summary>}
    <Failure error={stop.error||error}/>
    <div className="wj-row"><span>{last?'Lần thành công '+time(last.completedAtUtc)+' · '+duration(last):'Chưa có mốc đồng bộ'} · Còn {count(data?.remaining)} lỗi</span>
      <button onClick={()=>openWoo()}>Lịch sử đồng bộ</button></div>
  </div>
}
function History({errors,open}:{errors:boolean;open:(id:string)=>void}) {
  const [offset,page]=useState(0)
  const [query,filter]=useState('')
  const {user}=useAuth()
  const res=useQuery({queryKey:['woo-jobs','history',user?.companyId,user?.id,query,offset,errors],
    queryFn:()=>api.get<Feed>(jobsPath+'?history=true&onlyErrors='+errors+'&offset='+offset+'&'+query)})
  return <>
    <form className="wj-fields" onSubmit={e=>{
      e.preventDefault()
      const q=new URLSearchParams()
      new FormData(e.currentTarget).forEach((v,key)=>{
        if(!v)return
        if(key==='from'||key==='until'){
          const date=new Date(v+'T00:00:00')
          if(key==='until')date.setDate(date.getDate()+1)
          q.set(key,date.toISOString())
        }else q.set(key,String(v).trim())
      })
      page(0);filter(q.toString())
    }}>
      <label>Từ ngày<input type="date" name="from"/></label><label>Đến ngày<input type="date" name="until"/></label>
      <label>Trạng thái<select name="status"><option value="">Tất cả</option>{Object.entries(statuses).map(([key,label])=><option key={key} value={key}>{label}</option>)}</select></label>
      <label>Chiều<select name="direction"><option value="">Hai chiều</option><option value="push">MTL → Woo</option><option value="pull">Woo → MTL</option></select></label>
      <label>Người thực hiện<input name="person"/></label><label>Mã lỗi<input name="code"/></label><label>SKU hoặc Woo ID<input name="search"/></label>
      <button>Lọc lịch sử</button>
    </form>
    <Failure error={res.error}/>
    {res.isFetching?<p>Đang tải…</p>:res.data?.items.length===0?<p>Chưa có tác vụ phù hợp.</p>:null}
    {res.data?.items.map(j=><button className="wj-log" key={j.jobId} onClick={()=>open(j.jobId)}>
      <span>{time(j.startedAtUtc||j.createdAtUtc)} · {j.requestedBy}<small>{j.jobId}</small></span>
      <span>{direction(j)} · {duration(j)}<small>Tổng {count(j.total)} · Thành công {count(success(j))} · Lỗi {j.failed}</small></span>
      <b>{statuses[j.status]} ›</b>
    </button>)}
    <div className="wj-actions"><button disabled={!offset} onClick={()=>page(offset-50)}>Trước</button><button disabled={res.data?.items.length!==50} onClick={()=>page(offset+50)}>Sau</button></div>
  </>
}
type Details={job:Job;links:{wooProductId:number;productId?:string;wooPermalink?:string}[]}
function Detail({id,open}:{id:string;open:(id:string)=>void}) {
  const {user,hasPermission}=useAuth()
  const res=useQuery({queryKey:['woo-jobs','detail',user?.companyId,user?.id,id],queryFn:()=>api.get<Details>(jobsPath+'/'+id),
    refetchInterval:q=>q.state.data?.job.completedAtUtc?false:2000})
  const [selection,select]=useState<number[]>([])
  const retry=useCommand()
  const j=res.data?.job
  if(!j)return res.error?<Failure error={res.error}/>:<p>Đang tải…</p>
  const errors=j.errors||[]
  const canRetry=hasPermission(j.direction==='pull'?'woocommerce.manage':'products.manage')
  const allowed=errors.flatMap((e,i)=>(j.direction==='pull'?e.wooId:e.productId)?[i]:[])
  return <>
    <Summary job={j}>
      <button onClick={()=>open('history')}>Lịch sử đồng bộ</button>
      <Copy text={[j.errorCode,j.errorMessage,j.traceId,...errors.map(e=>[e.sku,e.wooId,e.code,e.message].join(' '))].join('\n')}/>
      {!!errors.length && <button onClick={async()=>{
        const {exportWorkbook}=await import('../lib/reportExport')
        exportWorkbook('Lỗi WooCommerce',[{name:'Woo', rows:[['SKU','Woo ID','Mã lỗi','Nguyên nhân','Thời gian','Truy vết'],
          ...errors.map(e=>[e.sku||'',String(e.wooId||''),e.code,e.message,time(e.at),j.traceId])]}])
      }}>Xuất Excel</button>}
    </Summary>
    <p>{j.requestedBy} · {time(j.startedAtUtc||j.createdAtUtc)} · {({quick:'Đồng bộ nhanh',full:'Toàn bộ',selected:'Đã chọn',publish:'Đăng bán',draft:'Bản nháp',push:'Đẩy sản phẩm'} as Record<string,string>)[j.mode]}<br/>Mã tác vụ {id}<br/>Truy vết {j.traceId}</p>
    {canRetry && j.completedAtUtc && j.status!=='Succeeded' && <div className="wj-actions">
      {j.status==='Cancelled'&&!!errors.length&&<button disabled={retry.isPending} onClick={()=>retry.mutate({path:'/'+id+'/retry',data:{indices:[]}},{onSuccess:()=>open('center')})}>Tiếp tục tác vụ</button>}
      {!!allowed.length && <button onClick={()=>select(selection.length===allowed.length?[]:allowed)}>{selection.length===allowed.length?'Bỏ chọn':'Chọn tất cả'}</button>}
      <button disabled={retry.isPending||!!errors.length&&!selection.length} onClick={()=>{
        if(confirm('Xác nhận '+direction(j)+' · '+(selection.length?selection.length+' sản phẩm đã chọn':j.errorCode==='WOO_PAGE_CHANGED'?'đồng bộ lại toàn bộ':'tiếp tục tác vụ')+'?'))
          retry.mutate({path:'/'+id+'/retry',data:{indices:selection}},{onSuccess:()=>open('center')})
      }}>{errors.length?'Đồng bộ lại '+selection.length+' sản phẩm':j.errorCode==='WOO_PAGE_CHANGED'?'Đồng bộ lại toàn bộ':'Tiếp tục tác vụ'}</button>
    </div>}
    <Failure error={retry.error}/>
    {errors.map((e,i)=>{
      const link=res.data?.links.find(l=>l.wooProductId===e.wooId)
      const product=e.productId||link?.productId
      return <section className="wj-error" key={i}>
        <label><input type="checkbox" disabled={!allowed.includes(i)||!canRetry} checked={selection.includes(i)} onChange={ev=>select(ev.target.checked?[...selection,i]:selection.filter(x=>x!==i))}/>
          {e.sku} {e.wooId?'#'+e.wooId:''} · {e.code}</label>
        <div>{time(e.at)} · {e.message}</div>
        <div className="wj-actions"><Copy text={e.code+' · '+e.message+' · '+j.traceId}/>
          {product&&hasPermission('products.manage')&&<button onClick={()=>open('product:'+product)}>Xem trên MTL</button>}
          {link?.wooPermalink?.startsWith('https://')&&<a target="_blank" rel="noopener noreferrer" href={link.wooPermalink}>Kiểm tra lại trên Woo</a>}
        </div>
      </section>
    })}
  </>
}
function Inbox({data,open}:{data?:Feed;open:(id:string)=>void}) {
  const read=useCommand()
  const {user,hasPermission}=useAuth()
  const active=data?.active
  return <>
    <div className="wj-row"><strong>Đang xử lý · {active?1:0}</strong><button onClick={()=>open('history')}>Lịch sử đồng bộ</button></div>
    {active&&<Summary job={active}>{(active.requestedByUserId===user?.id||hasPermission('woocommerce.manage'))&&<button onClick={()=>open(active.jobId)}>Xem chi tiết</button>}</Summary>}
    <Failure error={read.error}/>
    {[false,true].map(seen=><div key={String(seen)}>
      <div className="wj-row"><strong>{seen?'Lịch sử thông báo':'Chưa đọc · '+(data?.unread||0)}</strong>
        {!seen&&!!data?.unread&&<button onClick={()=>read.mutate({path:'/read'})}>Đọc tất cả</button>}</div>
      {data?.items.filter(j=>j.completedAtUtc&&!!j.readAt===seen).map(j=><Summary key={j.jobId} job={j}>
        <small>{time(j.completedAtUtc)}</small><button onClick={()=>open(j.jobId)}>Xem chi tiết</button>
        {!seen&&<button onClick={()=>read.mutate({path:'/read?id='+j.jobId})}>Đánh dấu đã đọc</button>}
      </Summary>)}
    </div>)}
  </>
}
export function WooBell() {
  const {user,hasPermission}=useAuth()
  const {data,error}=useWooJobs()
  const client=useQueryClient()
  const [panel,open]=useState('')
  const [toast,show]=useState<Job>()
  const enabled=hasPermission('woocommerce.manage')||hasPermission('products.manage')
  const identity=user?.companyId+'-'+user?.id
  const seen=useRef(new Set<string>())
  const previous=useRef<string|undefined>(undefined)
  useEffect(()=>{
    if(!enabled)return
    let disposed=false
    let stop:()=>void
    const receiver=(e:Event)=>open((e as CustomEvent<string>).detail)
    window.addEventListener('woo-open',receiver)
    void import('@microsoft/signalr').then(({HubConnectionBuilder,LogLevel})=>{
      if(disposed)return
      const hub=new HubConnectionBuilder().withUrl('/api/woo-progress').configureLogging(LogLevel.None).withAutomaticReconnect().build()
      const refresh=()=>client.invalidateQueries({queryKey:['woo-jobs']})
      hub.on('WooChanged',refresh)
      hub.onreconnected(refresh)
      stop=()=>{void hub.stop()}
      return hub.start()
    }).catch(()=>undefined)
    return ()=>{disposed=true;stop?.();window.removeEventListener('woo-open',receiver)}
  },[client,enabled,identity])
  useEffect(()=>{
    if(!data?.items)return
    const current=data.active?.jobId
    const refresh=!!previous.current&&current!==previous.current
    previous.current=current
    const job=data.items.find(j=>j.completedAtUtc&&!j.readAt)
    if(job){
      const key='woo-toast-'+identity+'-'+job.jobId
      let shown=seen.current.has(key)
      try{shown=shown||!!localStorage.getItem(key)}catch{/* private browsing */}
      if(!shown){
        const t=setTimeout(()=>{
          seen.current.add(key)
          try{localStorage.setItem(key,'1')}catch{/* private browsing */}
          show(job)
        },0)
        for(const k of ['products','product-filter-options','product-details'])void client.invalidateQueries({queryKey:[k]})
        return ()=>clearTimeout(t)
      }
    }
    if(refresh)for(const k of ['products','product-filter-options','product-details'])void client.invalidateQueries({queryKey:[k]})
  },[client,data,identity])
  useEffect(()=>{
    if(toast?.status!=='Succeeded')return
    const t=setTimeout(()=>show(undefined),5000)
    return ()=>clearTimeout(t)
  },[toast])
  const retry=useCommand()
  if(!enabled)return null
  const close=()=>open('')
  const countActive=data?.active?1:0
  const unread=data?.unread||0
  const edit=panel.startsWith('product:')
  const finish=()=>{close();void client.invalidateQueries({queryKey:['products']})}
  return <>
    <button className="wj-bell" aria-label={'Thông báo · '+countActive+' đang chạy · '+unread+' chưa đọc'} onClick={()=>open('center')}>
      <Bell size={21}/>{!!countActive&&<i>1</i>}{!!unread&&<b>{unread>99?'99+':unread}</b>}
    </button>
    {edit?<ProductEditorDialog productId={panel.slice(8)} onClose={close} onSaved={finish} onDeleted={finish}/>:
      panel&&<Sheet name={panel==='center'?'Thông báo':panel==='history'?'Lịch sử đồng bộ':panel==='errors'?'Tác vụ có lỗi':'Chi tiết đồng bộ'} close={close}>
        <Failure error={error}/>
        {panel==='center'?<Inbox data={data} open={open}/>:panel==='history'||panel==='errors'?<History key={panel} errors={panel==='errors'} open={open}/>:<Detail key={panel} id={panel} open={open}/>}
      </Sheet>}
    {toast&&toast.companyId===user?.companyId&&toast.requestedByUserId===user?.id&&createPortal(<div role="status" className="wj wj-toast">
      <Summary job={toast}>
        <button onClick={()=>{open(toast.jobId);show(undefined)}}>{toast.failed?'Xem sản phẩm lỗi':'Xem chi tiết'}</button>
        {toast.failed>0?<button onClick={()=>{open(toast.jobId);show(undefined)}}>Đồng bộ lại {toast.failed} sản phẩm</button>:toast.status==='Failed'&&
          <button disabled={retry.isPending} onClick={()=>retry.mutate({path:'/'+toast.jobId+'/retry',data:{indices:[]}},{onSuccess:()=>show(undefined)})}>Thử lại</button>}
        {toast.errorCode&&<Copy text={toast.errorCode+' · '+toast.errorMessage+' · '+toast.traceId}/>}
        <button onClick={()=>show(undefined)}>Đóng</button>
        <Failure error={retry.error}/>
      </Summary>
    </div>,document.body)}
  </>
}
