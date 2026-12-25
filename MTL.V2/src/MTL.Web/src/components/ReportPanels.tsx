import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthProvider'
import { currency } from '../lib/displayFormat'
import { useState } from 'react'
import { PerformanceAction, type RowAction } from './PerformanceAction'
import { flushSync } from 'react-dom'
import { Download, Printer } from 'lucide-react'
import { exportWorkbook } from '../lib/reportExport'
import '../reportPrint.css'
import '../reports.css'

type Cell = string | number | null
type Sheet = { title:string; columns:string[]; rows:Cell[][]; hint?:string; actions?:(RowAction|null)[] }
export type Panel = { metrics:{ label:string; value:Cell; unit:string; hint?:string }[]; sheets:Sheet[] }
const num = new Intl.NumberFormat('vi-VN',{maximumFractionDigits:2})
const show = (v:Cell) => v==null?'—':typeof v==='number'?num.format(v):v
const norm = (v:Cell) => String(v??'').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g,'').replaceAll('đ','d')

export function ReportOutput({title,load}:{title:string;load:()=>Promise<Panel>}) {
  const [print,setPrint]=useState<Sheet[]>([])
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  async function output(pdf:boolean){
    setBusy(true)
    setError('')
    try{
      const {metrics,sheets}=await load()
      const all:Sheet[]=[{title:'Tổng hợp',columns:['Chỉ tiêu','Giá trị','Đơn vị','Ghi chú'],rows:metrics.map(m=>[m.label,m.value,m.unit,m.hint??''])},...sheets]
      if(pdf){
        flushSync(()=>setPrint(all))
        window.print()
        setPrint([])
      }else exportWorkbook(title,all.map(s=>({name:s.title,rows:[[title],[s.title],...(s.hint?[[s.hint]]:[]),s.columns,...s.rows.map(row=>row.map(x=>x??''))]})))
    }catch(e){setError(e instanceof Error?e.message:'Không thể xuất báo cáo.')}
    finally{setBusy(false)}
  }
  return <div className="rp-output">
    <button className="secondary-button" disabled={busy} onClick={()=>void output(false)}><Download size={16}/>Excel</button>
    <button className="secondary-button" disabled={busy} onClick={()=>void output(true)}><Printer size={16}/>In / PDF</button>
    {busy&&<small>Đang chuẩn bị…</small>}{error&&<span role="alert">{error}</span>}
    {!!print.length&&<div className="report-print-area"><h1>{title}</h1>{print.map((s,i)=><section key={i}><h2>{s.title}</h2>{s.hint&&<p>{s.hint}</p>}<table><thead><tr>{s.columns.map((c,j)=><th key={j}>{c}</th>)}</tr></thead><tbody>{s.rows.map((r,k)=><tr key={k}>{r.map((v,j)=><td key={j}>{show(v)}</td>)}</tr>)}</tbody></table></section>)}</div>}
  </div>
}

export function ReportPanels({panel,title,closing,mobile=false}:{panel:Panel;title:string;closing:boolean;mobile?:boolean}){
  const {hasPermission}=useAuth()
  const [index,select]=useState(0)
  const [search,query]=useState('')
  const [page,go]=useState(1)
  const [opening,setOpening]=useState('')
  const [counted,setCounted]=useState('')
  const cash=panel.metrics.find(m=>m.label==='Biến động tiền mặt')?.value
  const expected=typeof cash==='number'&&opening!==''?Number(opening)+cash:null
  const diff=expected!==null&&counted!==''?Number(counted)-expected:null
  const sheet=panel.sheets[index]??panel.sheets[0]
  const filter=norm(search.trim())
  const rows=sheet?.rows.map((cells,i)=>({cells,action:sheet.actions?.[i]}))
    .filter(({cells})=>!filter||cells.some(x=>norm(x).includes(filter)))??[]
  const actionable=!!sheet?.actions?.some(Boolean)
  const switchSheet=(i:number)=>{select(i);go(1);query('')}
  const pages=Math.max(1,Math.ceil(rows.length/25))
  const current=Math.min(page,pages)
  return <>
    <div className="rp-top"><h2>{title}</h2>
      <ReportOutput title={title} load={async()=>({...panel,metrics:diff==null?panel.metrics:[...panel.metrics,
        {label:'Tiền đầu kỳ',value:Number(opening),unit:'₫'},{label:'Tiền kiểm đếm',value:Number(counted),unit:'₫'},
        {label:'Chênh lệch quỹ',value:diff,unit:'₫'}]})}/></div>
    <div className="rp-metrics">{panel.metrics.map((m,i)=><article key={i}><span>{m.label}</span><strong className={m.unit==='₫'?'money-value':undefined}>{m.unit==='₫' && typeof m.value==='number' ? currency.format(m.value) : <>{show(m.value)} {typeof m.value==='number'&&m.unit}</>}</strong>{m.hint&&<small>{m.hint}</small>}</article>)}</div>
    {closing&&typeof cash==='number'&&<details><summary>Đối chiếu tiền mặt thủ công</summary><div className="panel rp-cash">
      <div><b>Kiểm đếm tiền mặt</b><small>Chỉ dùng để đối chiếu và in, không ghi sổ.</small></div>
      <label>Đầu kỳ (₫)<input inputMode="numeric" value={opening} onChange={e=>setOpening(e.target.value.replace(/\D/g,''))}/></label>
      <label>Kiểm đếm cuối kỳ (₫)<input inputMode="numeric" value={counted} onChange={e=>setCounted(e.target.value.replace(/\D/g,''))}/></label>
      <span>Dự kiến <b>{show(expected)}</b></span><span>Chênh lệch <b className={diff?'late':''}>{show(diff)}</b></span>
    </div></details>}
    {sheet&&<section className="panel rp-grid">
      {mobile?<select className="rp-sheet" aria-label="Bảng chi tiết" value={index} onChange={e=>switchSheet(Number(e.target.value))}>
        {panel.sheets.map((s,i)=><option key={i} value={i}>{s.title} ({s.rows.length})</option>)}
      </select>:<nav aria-label="Bảng chi tiết">{panel.sheets.map((s,i)=><button key={i} aria-pressed={i===index} onClick={()=>switchSheet(i)}>{s.title} <small>{s.rows.length}</small></button>)}</nav>}
      <div className="rp-top"><div><h3>{sheet.title}</h3>{sheet.hint&&<small>{sheet.hint}</small>}</div>
        <input type="search" placeholder="Tìm trong bảng…" aria-label="Tìm trong bảng" value={search} onChange={e=>{query(e.target.value);go(1)}}/></div>
      <div className="report-table-wrap"><table className="data-table report-table"><thead><tr>
        {actionable&&<th>Thao tác</th>}{sheet.columns.map((c,i)=><th key={i}>{c}</th>)}</tr></thead>
        <tbody>{rows.slice((current-1)*25,current*25).map(({cells,action},k)=><tr key={k}>
          {actionable&&<td>{action&&<PerformanceAction key={action.id+(action.revision??'')} action={action} row={cells}/>}</td>}
          {cells.map((v,j)=><td data-label={sheet.columns[j]} className={typeof v==='number'?'money':''} key={j}>
            {sheet.columns[j]==='Hóa đơn'&&v&&hasPermission('sales.read')
              ?<Link to={'/sales?invoice='+encodeURIComponent(v)}>{v}</Link>
              :sheet.columns[j]==='Điện thoại'&&typeof v==='string'&&hasPermission('customers.read')&&/^\+?[0-9 .()-]{7,20}$/.test(v)
                ?<a href={'tel:'+v.replace(/[^0-9+]/g,'')}>{v}</a>:show(v)}
          </td>)}</tr>)}
        {!rows.length&&<tr><td className="empty-cell" colSpan={sheet.columns.length+Number(actionable)}>Không có dữ liệu phù hợp.</td></tr>}
      </tbody></table></div>
      <ReportPager page={current} total={rows.length} size={25} go={go}/>
    </section>}
  </>
}
export function ReportPager({page,total,size,go}:{page:number;total:number;size:number;go:(n:number)=>void}){
  const pages=Math.max(1,Math.ceil(total/size))
  return <div className="rp-pager"><span>{num.format(total)} dòng · Trang {page}/{pages}</span>
    <button className="secondary-button" disabled={page<=1} onClick={()=>go(page-1)}>Trước</button>
    <button className="secondary-button" disabled={page>=pages} onClick={()=>go(page+1)}>Sau</button></div>
}
