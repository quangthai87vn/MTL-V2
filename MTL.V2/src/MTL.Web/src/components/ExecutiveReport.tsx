import { useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { ArrowUpRight, ChevronRight, Clock3, Package, RefreshCw, Wallet, Wrench } from 'lucide-react'
import { api } from '../lib/api'
import { currency, formatDateTime } from '../lib/displayFormat'
import { useAuth } from '../auth/AuthProvider'
import { InvoicePreview } from '../mobile/Orders'
import { ReportOutput, ReportPager, type Panel } from './ReportPanels'

const warnings = {
  late:['Quá hẹn trả máy', Clock3,'red'], long:['Sửa từ 3 ngày',Wrench,'purple'],
  pickup:['Chờ nhận từ 48 giờ',Wrench,'purple'], due:['Nợ quá hạn',Wallet,'red'], stock:['Tồn từ 90 ngày',Package,'blue']
} as const
type Fund = {id:string;name:string;opening:number|null;change:number;expected:number|null;review:number}
type Summary = {
  now:string;value:number;previousValue:number;count:number;estimated:number;sales:boolean;devices:number
  alerts:{key:keyof typeof warnings;count:number;total:number}[]
  bars:{key:string;delivered:number;received:number|null}[]
  finance:null|{
    received:number;spent:number;previousIn:number;previousOut:number;prior:number;debts:number;deposits:number
    unpaid:number;review:number;legacy:boolean;revenue:number;funds:Fund[]
    sources:{key:string;label:string;amount:number;count:number}[]
  }
}
type Drill = {detail:string;title:string;source?:string;invoice?:string;bucket?:string}
type Detail = {count:number;total:number;page:number;size:number;items:{
  id:string;at:string;number:string;label:string;amount:number|null;invoiceId?:string;phone?:string;account?:string;review:boolean
}[]}
const money=(n:number|null)=>n==null?'Chưa đủ dữ liệu':currency.format(n)
const rules:Record<string,string>={
  delivered:'Theo ngày giao xong cả phiếu. Thiếu ngày giao dùng ngày lập. Loại phiếu hủy và bán trả lại.',
  in:'Theo lần nhận thực tế, gồm cọc và thu nợ. Loại chuyển quỹ và lịch hẹn.',
  out:'Theo ngày chi thực tế, gồm hoàn tiền. Loại chuyển quỹ.',
  net:'Thực thu trừ thực chi bên ngoài. Khoản đảo điều chỉnh vào ngày đảo.',
  history:'Mọi lần thu phân bổ cho phiếu đến lúc cập nhật, kể cả ngoài kỳ chọn.',
  late:'Theo hạn trả máy.', long:'Từ lúc bắt đầu sửa, thiếu mốc dùng ngày nhận.',
  pickup:'Từ khi máy sẵn sàng trả.', stock:'Theo ngày nhập serial còn trong kho.',due:'Số còn phải thu của phiếu đã giao, theo hạn thanh toán.'
}
function comparison(n:number,prev:number){
  if(!prev)return 'Chưa có kỳ đối chiếu'
  return ((n-prev)/Math.abs(prev)).toLocaleString('vi-VN',{style:'percent',maximumFractionDigits:1,signDisplay:'exceptZero'})+' so với kỳ trước'
}

function Details({query,drill,close,scope,sales,finance,range}:{
  query:string;drill:Drill;close:()=>void;scope:unknown[];sales:boolean;finance:boolean;range:string
}){
  const dialog=useRef<HTMLDialogElement>(null)
  const [page,go]=useState(1)
  const [invoice,preview]=useState('')
  const [history,show]=useState<Drill>()
  useEffect(()=>{
    const el=dialog.current!
    el.showModal()
    return ()=>el.close()
  },[])
  const {title,...params}=drill
  const url=query+'&'+new URLSearchParams(params)
  const {data,error,isPending,refetch}=useQuery({
    queryKey:['executive-detail',...scope,url,page],
    queryFn:({signal})=>api.get<Detail>(url+'&page='+page,signal),gcTime:0,retry:false
  })
  const monetary=['delivered','in','out','net','history','due'].includes(drill.detail)
  async function exportRows():Promise<Panel>{
    if(!data)throw Error('Chưa tải dữ liệu')
    const rows:Detail['items']=[]
    for(let i=1;rows.length<data.count;i++){
      const part=await api.get<Detail>(url+'&page='+i+'&size=100')
      if(!part.items.length||part.count!==data.count||part.total!==data.total)throw Error('Dữ liệu đã thay đổi. Vui lòng làm mới.')
      rows.push(...part.items)
    }
    if(new Set(rows.map(r=>r.id)).size!==data.count||rows.reduce((sum,r)=>sum+(r.amount??0),0)!==data.total)
      throw Error('Chi tiết chưa khớp tổng, hãy tải lại.')
    return {metrics:[{label:title,value:monetary?data.total:data.count,unit:monetary?'₫':'dòng',hint:rules[drill.detail]}],
      sheets:[{title:'Chứng từ',columns:['Thời gian VN','Mã','Nội dung','Nguồn','Số tiền','Ghi chú'],
        rows:rows.map(r=>[formatDateTime(r.at),r.number,r.label,r.account??'',r.amount,r.review?'Cần đối chiếu':''])}]}
  }
  return <dialog ref={dialog} className="er-dialog" aria-label={title} onCancel={e=>{e.preventDefault();e.stopPropagation();close()}}>
    <div className="er-between"><button className="er-link" onClick={close}>← Quay lại</button>
      {!!data?.count&&<ReportOutput title={title+' · '+range} load={exportRows}/>}</div>
    <h2>{title}</h2><small>{range} · {rules[drill.detail]}</small>
    {isPending&&<p role="status">Đang tải chi tiết…</p>}
    {error&&<button className="er-link" onClick={()=>void refetch()}>Chưa tải được. Thử lại</button>}
    {data&&<>
      <div className="er-between er-total"><strong>{data.count} kết quả</strong>{monetary&&<b>{money(data.total)}</b>}</div>
      {!data.count&&<p>Không có dữ liệu phù hợp.</p>}
      {data.items.map(r=><article key={r.id} className="er-item">
        <div className="er-between"><strong>{r.number}</strong>{r.amount!=null&&<b>{money(r.amount)}</b>}</div>
        <div>{r.label}{r.account&&' · '+r.account}</div>
        <small>{formatDateTime(r.at)}{r.review&&' · Cần đối chiếu'}</small>
        {sales&&<div className="er-actions">
          {r.invoiceId&&<button onClick={()=>preview(r.invoiceId!)}>Xem phiếu</button>}
          {finance&&r.invoiceId&&<button onClick={()=>show({detail:'history',title:'Lịch sử thu · '+r.number,invoice:r.invoiceId})}>Các lần thu</button>}
          {r.phone&&<a href={'tel:'+r.phone.replace(/[^+0-9]/g,'')}>Gọi {r.phone}</a>}
        </div>}
      </article>)}
      {data.count>data.size&&<ReportPager page={page} total={data.count} size={data.size} go={n=>{go(n);dialog.current?.scrollTo(0,0)}}/>}
    </>}
    {history&&<Details {...{query,scope,sales,finance}} range="Tất cả các kỳ" drill={history} close={()=>show(undefined)}/>}
    {invoice&&<InvoicePreview id={invoice} close={()=>preview('')} actions={()=>null}/>}
  </dialog>
}

function Reconcile({funds,title}:{funds:Fund[];title:string}){
  const [counts,set]=useState<Record<string,string>>({})
  return <section className="er-box">
    <div className="er-between"><h2>Đối soát thử từng quỹ</h2>
      {!!funds.length&&<ReportOutput title={title} load={async()=>({metrics:[],sheets:[{
        title:'Đối soát thử',hint:'Chỉ đối chiếu trong phiên, chưa chốt sổ.',columns:['Quỹ','Đầu kỳ','Biến động','Dự kiến','Thực đếm','Chênh lệch','Chưa xác minh'],
        rows:funds.map(f=>{
          const actual=counts[f.id]?Number(counts[f.id]):null
          return [f.name,f.opening,f.change,f.expected,actual,actual!=null&&f.expected!=null?actual-f.expected:null,f.review]
        })
      }]})}/>}</div>
    <small>Chỉ trong phiên xem này. Số dự kiến gồm chuyển nội bộ, chỉ tính khoản đã xác minh. Không ghi sổ.</small>
    {!funds.length&&<p>Chưa có số dư đầu kỳ đủ căn cứ để đối soát.</p>}
    {funds.map(f=>{
      const input=counts[f.id]??''
      const delta=input!==''&&f.expected!=null?Number(input)-f.expected:null
      return <article className="er-item" key={f.id}>
        <strong>{f.name}</strong>
        <p>Đầu kỳ {money(f.opening)} · Biến động {money(f.change)}</p>
        <div className="er-between"><b>Dự kiến {money(f.expected)}</b>
          {f.expected!=null&&<input inputMode="numeric" aria-label={'Thực đếm '+f.name} placeholder="Thực đếm / sao kê" value={input}
            onChange={e=>set({...counts,[f.id]:e.target.value.replace(/\D/g,'').slice(0,15)})}/>}</div>
        {delta!=null&&<strong className={delta?'red':'green'} role="status">{delta===0?'Khớp quỹ':(delta<0?'Thiếu ':'Thừa ')+money(Math.abs(delta))}</strong>}
        {!!f.review&&<p>{f.review} giao dịch cần đối chiếu</p>}
      </article>
    })}
  </section>
}

type Props={from:string;to:string;title:string;closing:boolean;mobile:boolean}
export function ExecutiveReport({from,to,title,closing,mobile}:Props){
  const {user}=useAuth()
  const scope=[user?.companyId,user?.id,user?.roles,user?.permissions]
  const [drill,open]=useState<Drill>()
  const query='/api/reports/executive?'+new URLSearchParams({from,to})
  const {data:d,error,isPending,refetch,isFetching}=useQuery({
    queryKey:['executive',...scope,query],queryFn:({signal})=>api.get<Summary>(query,signal),
    gcTime:0,retry:false,refetchOnWindowFocus:false
  })
  if(isPending)return <p role="status">Đang tổng hợp số liệu…</p>
  if(error||!d)return <div role="alert">Không thể tải báo cáo. {error?.message} <button className="er-link" onClick={()=>void refetch()}>Thử lại</button></div>
  const f=d.finance
  if(closing)return f?<Reconcile funds={f.funds} title={title+' · '+formatDateTime(d.now)} />:null
  const cards=[
    {detail:'delivered',label:'Giá trị bàn giao',value:d.value,prev:d.previousValue,color:'blue'},
    ...f?[
      {detail:'in',label:'Thực thu',value:f.received,prev:f.previousIn,color:'green'},
      {detail:'out',label:'Thực chi',value:f.spent,prev:f.previousOut,color:'red'},
      {detail:'net',label:'Dòng tiền ròng',value:f.received-f.spent,prev:f.previousIn-f.previousOut,color:'ink'}
    ]:[]
  ]
  const values=d.bars.flatMap(b=>[b.delivered,b.received??0])
  const lo=Math.min(0,...values),hi=Math.max(1,...values)
  const scale=(n:number)=>100*n/(hi-lo)
  const stamp=formatDateTime(d.now)+' VN'
  async function output():Promise<Panel>{
    return {metrics:cards.map(c=>({label:c.label,value:c.value,unit:'₫',hint:rules[c.detail]})),
      sheets:[{title:'Theo thời gian',columns:['Mốc','Bàn giao','Thực thu'],rows:d!.bars.map(b=>[b.key,b.delivered,b.received])},
        {title:'Cần xử lý hiện tại',columns:['Nhóm','Số lượng'],rows:d!.alerts.map(a=>[warnings[a.key][0],a.count])},
        ...f?[{title:'Theo lần nhận',columns:['Nguồn','Số lần','Thực thu'],rows:f.sources.map(s=>[s.label,s.count,s.amount])}]:[]]}
  }
  return <div className="er">
    <div className="er-between">
      <button className="er-refresh" disabled={isFetching} onClick={()=>void refetch()}><RefreshCw size={14}/>{isFetching?'Đang cập nhật…':'Cập nhật '+stamp}</button>
      {!mobile&&<ReportOutput title={title+' · '+stamp} load={output}/>}
    </div>
    <div className="er-cards">{cards.map(c=><button key={c.detail} disabled={c.detail==='delivered'&&!d.sales}
      onClick={()=>open({detail:c.detail,title:c.label})} className="er-box">
      <span>{c.label}</span><ArrowUpRight size={14}/>
      <strong className={c.color}>{money(c.value)}</strong><small>{comparison(c.value,c.prev)}</small>
    </button>)}</div>
    {(!!d.estimated||!!f?.review||f?.legacy)&&<small role="status">{d.estimated} phiếu dùng ngày lập thay ngày giao. {f&&f.review+' giao dịch cần đối chiếu.'} {f?.legacy&&'Dữ liệu cũ chỉ phản ánh các phiếu có thanh toán, chưa đủ sổ quỹ.'}</small>}
    <div className="er-body">
      {!!d.alerts.length&&<section className="er-box er-alerts"><div className="er-between"><h2>Cần xử lý</h2><span className="er-tag">Hiện tại</span></div>
        {d.alerts.filter(a=>a.count).map(a=>{
          const [label,Icon,tone]=warnings[a.key]
          return <button className="er-row" key={a.key} onClick={()=>open({detail:a.key,title:label})}>
            <i className={tone}><Icon size={17}/></i><span>{label}{a.key==='due'&&<small>{a.count} phiếu đã giao</small>}</span>
            <b className={tone}>{a.key==='due'?money(a.total):a.count+' máy'}</b><ChevronRight size={15}/>
          </button>
        })}
        {!d.alerts.some(a=>a.count)&&<p>Không có cảnh báo.</p>}
        {!!d.devices&&<small>{d.devices} máy sửa cần xử lý, đã loại trùng.</small>}
      </section>}
      {f&&<section className="er-box er-sources">
        <div className="er-between"><h2>Tiền về từng nguồn</h2><b className="green">{money(f.received)}</b></div>
        {!f.sources.length&&<p>Chưa có khoản thu trong kỳ.</p>}
        {f.sources.map(s=><button className="er-row" key={s.key} onClick={()=>open({detail:'in',source:s.key,title:'Theo lần thu · '+s.label})}>
          <span>{s.label}<small>{s.count} lần thu</small></span><b>{money(s.amount)}</b><ChevronRight size={15}/>
        </button>)}
      </section>}
      <section className="er-box er-chart">
        <div className="er-between"><h2>Bàn giao và tiền về</h2><small>{d.count} phiếu</small></div>
        <p><b className="blue">● Bàn giao</b> {f&&<b className="green"> ● Thực thu</b>}</p>
        {!d.bars.length&&<p>Chưa có dữ liệu trong kỳ.</p>}
        {!!d.bars.length&&<div className="er-plot">{d.bars.map(b=><div key={b.key}>
          <div className="er-pair" style={{backgroundPosition:'0 '+scale(hi)+'%'}}>{[b.delivered,b.received].map((v,i)=>{
            if(v==null)return null
            const label=(i?'Thực thu':'Bàn giao')+' · '+b.key+' · '+money(v)
            return <button key={i} disabled={!i&&!d.sales} title={label} aria-label={label}
              onClick={()=>open({detail:i?'in':'delivered',bucket:b.key,title:label})}>
              <i style={{height:scale(Math.abs(v))+'%',bottom:scale(Math.min(0,v)-lo)+'%'}}/>
            </button>
          })}</div><small>{b.key.length===10?b.key.slice(0,5):b.key}</small>
        </div>)}</div>}
        {f&&<><div className="er-why">
          <span>Đã nhận trước kỳ<b>{money(f.prior)}</b></span><span>Chưa thu cuối kỳ<b>{money(f.unpaid)}</b></span>
          <span>Cọc mới chưa giao<b>{money(f.deposits)}</b></span><span>Thu nợ cũ<b>{money(f.debts)}</b></span>
        </div><small>Doanh thu theo sự kiện {money(f.revenue)} · Thu khác và khoản đảo có thể tạo chênh lệch.</small></>}
      </section>
    </div>
    <small>Kỳ trước cùng độ dài, đến cùng giờ nếu hôm nay chưa kết thúc. Giờ Việt Nam.</small>
    {mobile&&<ReportOutput title={title+' · '+stamp} load={output}/>}
    {drill&&<Details {...{drill,scope}} query={query+'&asOf='+encodeURIComponent(d.now)} sales={d.sales} finance={!!f}
      range={drill.detail in warnings?'Hiện tại · '+stamp:title} close={()=>open(undefined)}/>}
  </div>
}
