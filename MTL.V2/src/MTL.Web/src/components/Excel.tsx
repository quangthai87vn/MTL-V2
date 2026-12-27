import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, Ellipsis, FileSpreadsheet, X } from 'lucide-react'
import { quoteLabels } from '../lib/quoteOptions'
import { api } from '../lib/api'
import { useAuth } from '../auth/AuthProvider'
import { usePhoneLayout } from '../mobile/layout'
import './excel.css'

const kinds = { quotes: 'Báo giá', products: 'Sản phẩm', trade: 'Thu hàng', sales: 'Bán hàng', repair: 'Sửa chữa', both: 'Bán hàng và sửa chữa · 2 sheet riêng' }
type Kind = keyof typeof kinds
type Props = { kind: Kind; params: URLSearchParams; selected?: string[]; disabled?: boolean }
type Job = { id:string; name:string; state:string; count:number }
const labels:Record<string,string> = { until:'Hạn đến',owner:'Phụ trách',min:'Tối thiểu',max:'Tối đa',converted:'Đã chuyển',customer:'Khách hàng',asc:'Tăng dần',stock:'Kho',search:'Tìm',brand:'Hãng',category:'Danh mục',categoryId:'Mã danh mục',status:'Trạng thái',from:'Từ',to:'Đến',paymentMethod:'Thanh toán',paymentAccountId:'Nguồn tiền',sort:'Sắp xếp',serviceTypeId:'Dịch vụ',createdByUserId:'Người lập',syncState:'Đồng bộ',outstandingOnly:'Còn nợ',debtStatus:'Công nợ',quick:'Lọc nhanh',saleMode:'Hình thức',repairProgress:'Tiến độ',recordView:'Phạm vi',paymentStatus:'Thanh toán',salesOrderStatus:'Giao hàng',warning:'Cảnh báo',exactSku:'SKU' }

const display:Record<string,string>={...quoteLabels,updated:'Cập nhật',issued:'Ngày lập',until:'Hạn',total:'Tổng tiền',false:'Không',InProgress:'Đang xử lý',Completed:'Đã hoàn tất',Cancelled:'Đã hủy',in_stock:'Còn hàng',out_of_stock:'Hết hàng',newest:'Mới nhất',oldest:'Cũ nhất',date:'Ngày lập',active:'Đang hoạt động',true:'Có',price_desc:'Giá giảm dần',price_asc:'Giá tăng dần',stock_desc:'Tồn giảm dần',BankTransfer:'Chuyển khoản',Cash:'Tiền mặt'}

export function ExcelButton(props: Props) {
  const phone = usePhoneLayout()
  const [stage,setStage] = useState<'menu'|'export'>()
  return <>
    <button className="secondary-button excel-open" disabled={props.disabled} type="button"
      aria-label={phone?'Thao tác danh sách':'Xuất Excel'} onClick={()=>setStage(phone?'menu':'export')}>
      {phone?<Ellipsis size={20}/>:<><FileSpreadsheet size={17}/> Xuất Excel</>}
    </button>
    {stage && createPortal(<ExportDialog {...props} menu={stage==='menu'} next={()=>setStage('export')} close={()=>setStage(undefined)}/>,document.body)}
  </>
}

function ExportDialog({kind,params,selected=[],menu,next,close}:Props & {menu:boolean;next:()=>void;close:()=>void}) {
  const ref=useRef<HTMLDialogElement>(null)
  const {user}=useAuth()
  const client=useQueryClient()
  const [type,set]=useState(kind)
  const [scope,select]=useState('filtered')
  const [confirm,agree]=useState(false)
  const [details,expand]=useState(false)
  useEffect(()=>{
    const dialog=ref.current!
    dialog.showModal()
    return ()=>dialog.close()
  },[])
  const filters=Object.fromEntries(params)
  for (const key of ['page','pageSize','type']) delete filters[key]
  const data={kind:type,scope,details,filters,confirm,ids:scope==='selected'?selected:undefined}
  const valid=scope!=='all'||confirm
  const pre=useQuery({queryKey:['excel-preview',data],enabled:valid&&!menu,retry:false,refetchOnWindowFocus:false,
    queryFn:()=>api.post<{count:number}>('/api/exports/preview',data)})
  const job=useMutation({mutationFn:()=>api.post<Job>('/api/exports',data),
    onSuccess:info=>{
      client.setQueryData<Job[]>(['excel-jobs',user?.id],old=>[info,...(old??[]).filter(x=>x.id!==info.id)])
      close()
    }})
  const summary=Object.entries(filters).filter(([k,v])=>!['all',''].includes(v)&&(k==='converted'||v!=='false')).map(([k,v])=>(labels[k]||k)+' · '+(display[v]||v)).join('  /  ')
  const error=pre.error||job.error
  return <dialog className="excel-dialog" ref={ref} onCancel={close} aria-label="Xuất Excel">
    <header><strong>{menu?'Thao tác danh sách':'Xuất Excel'}</strong><button className="icon-button" aria-label="Đóng" onClick={close}><X size={19}/></button></header>
    {menu?<button className="secondary-button" onClick={next}><FileSpreadsheet size={18}/> Xuất Excel</button>:<>
      {kind==='both'?<label>Loại phiếu<select value={type} onChange={e=>set(e.target.value as Kind)}>
        {(['both','sales','repair'] as const).map(k=><option key={k} value={k}>{kinds[k]}</option>)}</select></label>:<b>{kinds[kind]}</b>}
      <label>Phạm vi<select value={scope} onChange={e=>{select(e.target.value);agree(false)}}>
        <option value="filtered">Tất cả kết quả đang lọc</option>
        {!!selected.length && <option value="selected">Dòng đã chọn ({selected.length})</option>}
        {user?.roles.includes('Administrator') && <option value="all">Toàn bộ dữ liệu được phép</option>}
      </select></label>
      {scope==='filtered'?<small>{summary||'Không có điều kiện bổ sung'}{kind==='both' && '. Giữ bộ lọc khi đổi loại phiếu.'}</small>:scope==='all'?
        <label><input type="checkbox" checked={confirm} onChange={e=>agree(e.target.checked)}/> Tôi xác nhận bỏ các bộ lọc</label>:<small>Chỉ gồm các dòng đã chọn trên các trang.</small>}
      <label>Nội dung<select value={Number(details)} onChange={e=>expand(e.target.value==='1')}>
        <option value="0">Tổng hợp</option><option value="1">Kèm chi tiết</option></select></label>
      <small>{kind!=='products' && 'Lọc theo ngày chứng từ. '}Chốt số liệu khi tạo file theo giờ Việt Nam.</small>
      {error && <div role="alert">{error.message} <button onClick={()=>{job.reset();void pre.refetch()}}>Thử lại</button></div>}
      <button className="primary-button" disabled={!valid||!pre.data?.count||pre.isFetching||pre.isError||job.isPending} onClick={()=>job.mutate()}>
        {job.isPending?'Đang gửi…':pre.isFetching?'Đang đếm…':valid&&pre.data?'Tạo file · '+pre.data.count.toLocaleString('vi-VN')+' bản ghi':'Tạo file'}
      </button>
    </>}
  </dialog>
}

function Result({job,remove}:{job:Job;remove:()=>void}) {
  const {data,error,refetch}=useQuery({queryKey:['excel-status',job.id],queryFn:()=>api.get<Job>('/api/exports/'+job.id),
    retry:false,refetchInterval:q=>!q.state.error&&['queued','running'].includes(q.state.data?.state??'queued')?1500:false})
  return <div className="excel-result" role="status">
    {error?<><span>{error.message}</span><button onClick={()=>void refetch()}>Thử lại</button></>:data?.state==='ready'?
      <a href={'/api/exports/'+job.id+'?download=true'} download={job.name}><Download size={17}/> Tải {job.name} · {data.count.toLocaleString('vi-VN')} dòng</a>
      :data?.state.startsWith('EXCEL_')?<span>{data.state} · Mở Xuất Excel để thử lại</span>:<span>Đang tạo {job.name}</span>}
    <button className="icon-button" aria-label="Ẩn thông báo" onClick={remove}><X size={17}/></button>
  </div>
}

export function ExcelResults(){
  const {user}=useAuth()
  const client=useQueryClient()
  const key=['excel-jobs',user?.id]
  const {data=[]}=useQuery<Job[]>({queryKey:key,enabled:false})
  return createPortal(<div className="excel-results">{data.map(job=><Result key={job.id} job={job}
    remove={()=>client.setQueryData(key,data.filter(x=>x.id!==job.id))}/>)}</div>,document.body)
}
