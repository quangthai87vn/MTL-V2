import { useContext, useEffect, useEffectEvent, useState } from 'react'
import { MobileLayout } from '../mobile/layout'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Download, Printer, ScanBarcode } from 'lucide-react'
import { api } from '../lib/api'
import { createPortal } from 'react-dom'
import { SaleA4Print, type SaleA4 } from './SaleA4Print'
import { PrintPreview } from './PrintPreview'
import { LabelPreview } from './LabelPreview'
import { BillPreview } from './BillPreview'
import './storePrint.css'

type StoreMode = 'store-a4' | 'store-bill' | 'store-label'
export type PrintMode = 'a4' | 'bill' | StoreMode
type Kind = 'a4' | 'bill' | 'label'
type Status = { online: boolean; invoice: boolean; tradeIn: boolean; label: boolean; a4: boolean; bill: boolean; barcode: boolean }
type Routes = Record<Kind, string> & { allowReaders: boolean }
type Settings = { machine: string; online: boolean; seen?: string; printers: string[]; routes: Routes; history: Job[] }
type Job = { id:string; status:string; error?:string; reference:string; printer:string; operator:string; created:string }
type Request = { kind:Kind; invoiceId?:string; tradeInId?:string; test?:boolean; products?:string[]; copies?:number }
const names = { a4:'A4', bill:'Bill 80 mm', label:'Tem mã vạch 50 × 30 mm' }
const stages:Record<string,string> = { queued:'Đang chờ máy in', claimed:'Agent đã nhận lệnh', spooled:'Đã chuyển cho Windows',
  expired:'Quá hạn, chưa chuyển lệnh', unknown:'Chưa rõ kết quả. Kiểm tra máy in trước khi in lại.', failed:'In lỗi' }

function useStation() {
  return useQuery({queryKey:['print-station'], queryFn:()=>api.get<Status>('/api/print/status'), retry:false, refetchInterval:10000})
}

function Progress({job,onClose,retry}:{job:Job;onClose?:()=>void;retry?:()=>void}) {
  const mobile = useContext(MobileLayout) !== 'web'
  const close = useEffectEvent(() => onClose?.())
  const query = useQuery({queryKey:['print-job',job.id], queryFn:()=>api.get<Job>('/api/print/jobs/'+job.id),
    initialData:job, refetchInterval:q=>['queued','claimed'].includes(q.state.data?.status ?? '') ? 1800 : false})
  const item = query.data
  const completed = mobile && !!onClose && !query.isError && item.status === 'spooled' && !item.error
  useEffect(() => {
    if (!completed) return
    const dismiss = window.setTimeout(() => close(), 900)
    return () => window.clearTimeout(dismiss)
  }, [completed, job.id])
  return <>
    <p role="status" className="station-message">{query.isError ? 'Chưa nhận được trạng thái. Kiểm tra máy in trước khi gửi lại.' :
      <>{stages[item.status]} · {item.printer} {item.error}</>}</p>
    {retry && !query.isError && ['failed','expired'].includes(item.status) &&
      <button type="button" className="secondary-button" onClick={retry}>Quay lại chọn tem</button>}
  </>
}

function StationButtons({data,choose,airPrint=false,repair=false}:{data:Status;choose:(kind:Kind)=>void;airPrint?:boolean;repair?:boolean}) {
  return <section className="station-choices">
    <strong>In tại cửa hàng</strong>
    {!data.online ? <p>MTL Print Agent đang ngoại tuyến</p> :
      <div>{(['a4','bill'] as const).map(kind=><button key={kind} type="button" className="secondary-button"
        disabled={!data[kind]} onClick={()=>choose(kind)}><Printer size={16}/>{names[kind]}</button>)}
        {repair && <button type="button" className="secondary-button repair-label-choice" disabled={!data.barcode}
          onClick={()=>choose('label')}><ScanBarcode size={19}/>In tem dán máy · 50 × 30 mm</button>}
      </div>}
    {repair && data.online && !data.barcode && <p>Chưa chọn máy in mã vạch trong Cấu hình.</p>}
    {data.online && !data.a4 && !data.bill && <p>Chưa chọn máy in A4 hoặc bill trong Cấu hình.</p>}
    {airPrint && <strong>AirPrint / Trình duyệt</strong>}
  </section>
}

export function StoreChoices({choose,repair=false}:{choose:(mode:StoreMode)=>void;repair?:boolean}) {
  const {data} = useStation()
  return data?.invoice ? <StationButtons data={data} airPrint repair={repair} choose={kind=>choose(`store-${kind}`)}/> : null
}

type Proof = {
  billPng?: string[]
  previewKey: string; printer: string
  document: {
    reference: string; copies: number; saleA4?: SaleA4
    labels: { name: string; sku: string; price: string }[]
    lines: { text: string; amount?: string; style: string }[]
  }
}

function StoreProof({request, onClose}: {request: Request; onClose:()=>void}) {
  // A request ID belongs to one preview, including any duplicate HTTP attempts.
  const [id] = useState(()=>crypto.randomUUID())
  const preview = useQuery({
    queryKey: ['station-preview',id,request], queryFn:()=>api.post<Proof>('/api/print/preview',{...request,id}),
    gcTime:0, staleTime:Infinity, retry:false, networkMode:'always', refetchOnWindowFocus:false, refetchOnReconnect:false
  })
  const send = useMutation({
    mutationFn:(previewKey:string)=>api.post<Job>('/api/print/jobs',{...request,id,previewKey}),
    // Never pause a print command for automatic dispatch when connectivity returns.
    networkMode:'always', retry:false, gcTime:0
  })
  const proof=preview.data
  const kind=request.kind
  const error=preview.error ?? send.error
  if (!proof?.previewKey || !send.isIdle) return createPortal(
    <div className="modal-backdrop save-print-backdrop" role="dialog" aria-modal="true" style={{zIndex:10000}}
      onMouseDown={e=>e.stopPropagation()} onClick={e=>e.stopPropagation()}>
      <section className="modal-card save-print-dialog">
        <h3>{names[kind]} · Tại cửa hàng</h3>
        {send.data ? <Progress job={send.data} onClose={onClose}/> : error ?
          <p role="alert">{error.message}</p> : <p role="status">{send.isPending ? 'Đang gửi lệnh in…' :
            proof ? 'Thiếu mã xác nhận bản in. Hãy kiểm tra phiên bản API.' : 'Đang tải bản xem trước…'}</p>}
        <button type="button" className="secondary-button" onClick={onClose}>Đóng</button>
      </section>
    </div>,document.body)
  const doc=proof.document
  const confirm=()=>send.mutate(proof.previewKey)
  const destination=proof.printer || 'Chưa chọn máy in'
  if (kind==='bill' && proof.billPng) return <BillPreview
    bill={{reference:doc.reference,lines:doc.lines,billPng:proof.billPng}}
    station={{printer:proof.printer,confirm}} onClose={onClose}/>
  const data=doc.saleA4
  if (kind==='a4' && data && ((data.version===1 && !data.handover) || (data.version===2 && data.handover))) {
    return createPortal(<SaleA4Print data={data} logo={data.logoPng ? 'data:image/png;base64,'+data.logoPng : null}
      onClose={onClose} destination={destination} onConfirm={confirm} disabled={!proof.printer}/>,document.body)
  }
  return <PrintPreview format={kind} reference={doc.reference}
    destination={kind==='bill' ? destination+' · Trạm cũ, bill dạng chữ' : destination}
    disabled={!proof.printer || (kind==='label' ? !doc.labels.length : !doc.lines.length)}
    onClose={onClose} onPrint={confirm} warning={doc.lines.some(l=>l.text==='CẦN ĐỐI SOÁT')}>
    {kind==='label' ? <LabelPreview labels={doc.labels} copies={doc.copies}/> :
      <div className="mtl-pv-lines">{doc.lines.map((line,index)=>
        <div className={'pv-row pv-'+line.style} key={index}><span>{line.text}</span>
          {line.amount && <b>{line.amount}</b>}</div>)}</div>}
  </PrintPreview>
}

export function StoreTradeIn({receipt,onClose}:{receipt:{id:string;number:string};onClose:()=>void}) {
  const station=useStation()
  const [kind,select]=useState<Kind>()
  if (kind) return <StoreProof request={{kind,tradeInId:receipt.id}} onClose={onClose}/>
  return <div className="modal-backdrop save-print-backdrop" role="dialog" aria-modal="true" aria-label="In phiếu thu hàng">
    <section className="modal-card save-print-dialog">
      <h3>In phiếu thu hàng</h3>
      <span>{receipt.number}</span>
      {station.isError ? <p role="alert">{station.error.message}</p>
        : !station.data ? <p role="status">Đang kiểm tra máy in…</p>
        : !station.data.tradeIn ? <p>Chưa có quyền in phiếu thu hàng.</p>
        : <StationButtons data={station.data} choose={select}/>}
      <button type="button" className="secondary-button" onClick={onClose}>Đóng</button>
    </section>
  </div>
}

export function StoreInvoice({invoiceId,mode,onClose}:{invoiceId:string; mode:StoreMode; onClose:()=>void}) {
  const kind=mode==='store-label'?'label':mode==='store-a4'?'a4':'bill'
  return <StoreProof key={invoiceId+mode} request={{kind,invoiceId}} onClose={onClose}/>
}

export function StoreLabels({ids,copies,onClose}:{ids:string[];copies:number;onClose:()=>void}) {
  const {data}=useStation()
  const [selection,select]=useState<Request>()
  if (selection) return <StoreProof request={selection} onClose={()=>{select(undefined);onClose()}}/>
  if (!data?.label) return null
  return <section className="station-labels">
    <button type="button" className="primary-button" disabled={!data.online||!data.barcode||!ids.length||copies<1||ids.length*copies>100}
      onClick={()=>select({kind:'label',products:[...ids],copies})}>
      <Printer size={16}/>Xem trước tem tại cửa hàng
    </button>
    <small>{!data.online?'Agent ngoại tuyến':!data.barcode?'Chưa chọn máy in tem':ids.length*copies>100?'Tối đa 100 tem':'Code 128 theo SKU · 50 × 30 mm'}</small>
  </section>
}

export function PrintSettings({onSaved}:{onSaved:()=>void}) {
  const path='/api/print/settings'
  const station=useQuery({queryKey:['print-settings'],queryFn:()=>api.get<Settings>(path),refetchInterval:6000})
  const [draft,setDraft]=useState<Routes>()
  const [key,showKey]=useState('')
  const pair=useMutation({mutationFn:()=>api.post<{token:string}>('/api/print/pair'),onSuccess:r=>{
    showKey(r.token); setDraft(undefined); onSaved(); void station.refetch()
  },gcTime:0})
  const save=useMutation({mutationFn:(routes:Routes)=>api.put<void>(path,routes),onSuccess:async()=>{
    await station.refetch(); setDraft(undefined); onSaved()
  }})
  const [trial, setTrial]=useState<Kind>()
  const s=station.data
  if (!s) return <section className="panel station-settings">{station.error?.message ?? 'Đang kiểm tra máy in…'}</section>
  const routes=draft??s.routes
  return <section className="panel station-settings">
    {trial && <StoreProof request={{test:true,kind:trial}} onClose={()=>setTrial(undefined)}/>}
    <header><h2>Máy in cửa hàng</h2><strong className={s.online?'is-connected':''}>{s.online?'Đã kết nối':'Ngoại tuyến'} {s.machine}</strong></header>
    <div className="station-installer">
      <div>
        <strong>MTL Print Agent · Windows 64-bit</strong>
        <p>Dịch vụ tự chạy khi bật máy, kể cả trước khi đăng nhập Windows. Giữ máy tính kết nối Internet và tắt chế độ ngủ.</p>
      </div>
      <a className="primary-button" href="/api/print/installer" download="MTL-Print-Agent-Service-win-x64.zip">
        <Download size={18} aria-hidden="true"/> Tải bộ cài (.zip)
      </a>
    </div>
    <details><summary>Ghép nối máy tính Windows</summary>
      <ol>
        <li>Cài driver cho máy A4, máy bill và máy tem. Giải nén bộ cài rồi chạy <b>Kiem-tra.cmd</b>.</li>
        <li>Nhấp phải <b>Cai-dat.cmd</b>, chọn <b>Run as administrator</b> và kiểm tra tên ba máy in.</li>
        <li>Khi bộ cài yêu cầu, tạo khóa và dán vào cửa sổ cài đặt. Sau đó chọn lại ba máy in bên dưới và lưu.</li>
      </ol>
      <p>Cập nhật trên cùng máy sẽ giữ khóa hiện tại. Tạo khóa mới sẽ ngắt máy cũ, xóa lựa chọn máy in và hủy các lệnh chưa nhận.</p>
      <button type="button" className="secondary-button" disabled={pair.isPending} onClick={()=>{
        if(window.confirm('Khóa mới sẽ ngắt máy cũ, xóa lựa chọn máy in và hủy các lệnh chưa nhận. Tiếp tục?')) {showKey('');pair.mutate()}
      }}>Tạo khóa kết nối mới</button>
      {key && <p>Giữ kín khóa này và nhập vào trình cài đặt. <code>{key}</code> <button type="button" onClick={()=>{showKey('');pair.reset()}}>Ẩn khóa</button></p>}
    </details>
    {(['a4','bill','label'] as const).map(kind=><div className="station-route" key={kind}>
      <label>{names[kind]}<select disabled={!s.online||save.isPending} value={routes[kind]} onChange={e=>setDraft({...routes,[kind]:e.target.value})}>
        <option value="">Không sử dụng</option>
        {routes[kind]&&!s.printers.includes(routes[kind])&&<option disabled value={routes[kind]}>Mất kết nối · {routes[kind]}</option>}
        {s.printers.map(p=><option key={p}>{p}</option>)}
      </select></label>
      <button className="secondary-button" type="button" disabled={!s.online||!!draft||!s.printers.includes(routes[kind])||!!trial}
        onClick={()=>setTrial(kind)}>In thử</button>
    </div>)}
    <label><input type="checkbox" checked={routes.allowReaders} disabled={!s.online||save.isPending} onChange={e=>setDraft({...routes,allowReaders:e.target.checked})}/> Cho phép cả nhân viên chỉ có quyền xem hóa đơn in A4 và bill tại cửa hàng</label>
    <p>In phiếu thu hàng cần quyền xem và quản lý Thu hàng. In tem cần quyền quản lý sản phẩm. Quản trị viên có thể in thử.</p>
    <button type="button" className="primary-button" disabled={!draft||!s.online||save.isPending} onClick={()=>save.mutate(routes)}>Lưu cấu hình</button>
    {save.isSuccess&&!draft&&<strong>Đã lưu</strong>}
    {(save.error||pair.error||station.error)&&<p role="alert">{(save.error||pair.error||station.error)?.message}</p>}
    <h3>Lịch sử in gần đây</h3>
    {!s.history.length && <p>Chưa có lệnh in.</p>}
    {s.history.map(j=><article key={j.id}><div><strong>{j.reference}</strong> · {j.printer}<br/><small>{new Date(j.created).toLocaleString('vi-VN')} · {j.operator}</small></div>
      <span>{stages[j.status]} {j.error}</span></article>)}
  </section>
}
