import {useState} from 'react'
import {useQuery} from '@tanstack/react-query'
import {Play, Clapperboard, Plus, Trash2} from 'lucide-react'
import {api} from '../lib/api'
import {useAuth} from '../auth/AuthProvider'

type Item={id?:string;title:string;script:string;source:string;campaignId?:string}
type Cue={display:string;spoken:string}
type Job={id:string;item:string;headline:string;lines:Cue[];template:string;created:string;state:string;note:string;mode:string}
const templates:Record<string,string>={education:'Kiến thức',product:'Tư vấn chọn máy',repair:'Góc kỹ thuật'}
const path='/api/marketing/studio'
const pronounce=(s:string)=>s.replace(/\blaptop\b/gi,'láp tóp').replace(/\bSSD\b/g,'ét ét đi').replace(/\bCPU\b/g,'xi pi diu').replace(/\bRAM\b/g,'ram')
function split(text:string){
  const lines:Cue[]=[]
  for(const sentence of text.trim().split(/\n+|(?<=[.!?])\s+/)){
    let display=''
    for(const word of sentence.split(/\s+/)){
      if(display&&display.length+word.length>=60){lines.push({display,spoken:pronounce(display)});display=''}
      display=(display+' '+word).trim()
    }
    if(display)lines.push({display,spoken:pronounce(display)})
  }
  return lines.length?lines:[{display:'',spoken:''}]
}
export function VideoStudio({items,manage,initial}:{items:Item[];manage:boolean;initial?:string}){
  const {user}=useAuth()
  const query=useQuery({queryKey:['studio',user?.companyId,user?.id],queryFn:()=>api.get<{configured:boolean;online:boolean;jobs:Job[]}>(path),refetchInterval:4000,retry:false})
  const [item,select]=useState(initial||items[0]?.id||'')
  const [version,setVersion]=useState('')
  const [all,showAll]=useState(true)
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  const [approved,approve]=useState(false)
  const row=items.find(x=>x.id===item)
  const [headline,title]=useState(row?.title.slice(0,78)||'')
  const [template,choose]=useState(row?.source.startsWith('product:')?'product':row?.source.startsWith('service:')?'repair':'education')
  const [lines,edit]=useState(()=>split(row?.script||''))
  const jobs=query.data?.jobs||[]
  const current=jobs.find(x=>x.id===version)??jobs.find(x=>x.item===item)
  const ready=current?.state==='review'
  const matches=ready&&current.mode==='preview'&&current.item===item&&current.headline===headline&&current.template===template&&
    current.lines.length===lines.length&&current.lines.every((v,i)=>v.display===lines[i]?.display&&v.spoken===lines[i]?.spoken)
  const running=jobs.some(j=>j.item===item&&!['review','failed'].includes(j.state))
  const valid=!!row&&!!headline.trim()&&lines.length<=60&&lines.every(x=>x.display.trim()&&x.spoken.trim()&&x.display.length<=60&&x.spoken.length<=120)
  function load(id:string,job?:Job){
    if(dirty&&!window.confirm('Thay phần lời đang chỉnh bằng phiên bản đã lưu?'))return
    const next=items.find(x=>x.id===id)
    select(id);setVersion(job?.id||'');approve(false);setError('');mark(false)
    title(job?.headline??next?.title.slice(0,78)??'')
    choose(job?.template??(next?.source.startsWith('product:')?'product':next?.source.startsWith('service:')?'repair':'education'))
    edit(job?.lines||split(next?.script||''))
  }
  const [dirty,mark]=useState(false)
  const change=(next:Cue[])=>{edit(next);mark(true);approve(false)}
  async function queue(full:boolean){
    setBusy(true);setError('')
    try{
      const {id}=await api.post<{id:string}>(path,{item,headline,template,lines,approvedPreview:full?current?.id:null})
      setVersion(id);approve(false);mark(false);await query.refetch()
    }catch(e){setError((e as Error).message)}finally{setBusy(false)}
  }
  const base=path+'/'+current?.id+'/'
  return <>
    <header><h2>Video Studio</h2><b className={query.data?.online?'vs-online':''}>{query.isError?query.error.message:!query.data?'Đang kết nối…':!query.data.configured?'Chưa cấu hình máy dựng':query.data.online?'● Máy dựng đang hoạt động':'○ Máy dựng ngoại tuyến · Sẽ xử lý khi kết nối lại'}</b></header>
    <div className="vs-layout">
      {manage&&<div className="vs-editor">
        <label>Nội dung đã lưu<select disabled={busy} value={item} onChange={e=>load(e.target.value)}>
          {!row&&<option value="">Chọn nội dung của chiến dịch đang hoạt động</option>}
          {items.map(x=><option key={x.id} value={x.id}>{x.title}</option>)}</select></label>
        {row&&<>
        <label>Tiêu đề trên video<input maxLength={78} value={headline} onChange={e=>{title(e.target.value);mark(true);approve(false)}}/></label>
        <div className="mk-actions">{Object.entries(templates).map(([id,name])=><button key={id} aria-pressed={template===id} onClick={()=>{choose(id);mark(true);approve(false)}}>{name}</button>)}</div>
        <details><summary>Kịch bản gốc · Xem để chọn lời thoại</summary><p style={{whiteSpace:'pre-wrap'}}>{row.script||'Chưa có kịch bản. Bạn có thể nhập lời thoại bên dưới.'}</p>
          <button className="secondary-button" onClick={()=>change(split(''))}>Nhập lại lời thoại</button></details>
        <small>Chỉ giữ lời nói, bỏ mốc thời gian và chỉ dẫn cảnh. Mỗi câu tối đa 60 ký tự hiển thị và 120 ký tự lời đọc. Kiểm tra cách đọc tên máy. Bản đầy đủ thêm 7 giây liên hệ cuối video.</small>
        <div className="vs-lines">{lines.map((x,i)=><div key={i}>
          <label>Phụ đề {i+1} · {x.display.length}/60<textarea rows={2} value={x.display} onChange={e=>change(lines.map((v,k)=>k!==i?v:{display:e.target.value,spoken:pronounce(e.target.value)}))}/></label>
          <label>Giọng Hải Đăng · {x.spoken.length}/120<textarea rows={2} value={x.spoken} onChange={e=>change(lines.map((v,k)=>k!==i?v:{...v,spoken:e.target.value}))}/></label>
          <button aria-label={'Xóa câu '+(i+1)} className="icon-button" onClick={()=>change(lines.length===1?split(''):lines.filter((_,k)=>k!==i))}><Trash2 size={16}/></button>
        </div>)}</div>
        <div className="mk-actions">
          <button className="secondary-button" disabled={lines.length>=60} onClick={()=>change([...lines,...split('')])}><Plus size={16}/>Thêm câu</button>
          <button className="primary-button" disabled={!valid||running||busy||!query.data?.configured} onClick={()=>void queue(false)}><Play size={16}/>{running?'Đang xử lý':'Dựng thử'}</button>
        </div>
        <small>9:16 · 1080 × 1920 · 30 fps · Không nhạc nền. Lời thoại được lưu theo phiên bản khi bấm dựng. {lines.length>60?'Hãy rút gọn còn tối đa 60 câu.':''}</small>
        </>}
        {error&&<p role="alert" className="mk-note">{error}</p>}
      </div>}
      <div className="vs-player">
        {ready?<video key={current.id} controls preload="metadata" poster={base+'thumbnail.jpg'} src={base+'video.mp4'}/>:<div className="vs-empty"><Clapperboard size={42}/><p>{current?.note||'Bản xem trước sẽ xuất hiện ở đây'}</p></div>}
        {current&&<><strong>{current.mode==='preview'?'Bản thử':'Bản đầy đủ'} · {current.headline}</strong>
          <small>{new Date(current.created).toLocaleString('vi-VN')} · {current.note}</small></>}
        {ready&&<div className="mk-actions">{['video.mp4','thumbnail.jpg','video.srt','report.json','social.txt'].map(name=><a key={name} download={current.id+'-'+name} href={base+name}>{name}</a>)}</div>}
        {matches&&manage&&row&&<>
          <label><input type="checkbox" checked={approved} onChange={e=>approve(e.target.checked)}/> Tôi đã xem thử, nghe giọng và kiểm tra toàn bộ lời thoại.</label>
          <button className="primary-button" disabled={!approved||busy||running} onClick={()=>void queue(true)}>Dựng bản đầy đủ</button>
        </>}
      </div>
    </div>
    <header><h2>Hàng đợi và phiên bản</h2><button className="secondary-button" onClick={()=>showAll(!all)}>{all?'Chỉ nội dung đang chọn':'Tất cả phiên bản'}</button></header>
    <div className="mk-list">{jobs.filter(x=>all||x.item===item).map(job=><button key={job.id} onClick={()=>load(job.item,job)}>
      <span>{job.headline}<small>{job.note} · {new Date(job.created).toLocaleString('vi-VN')}</small></span>
      <span>{job.mode==='preview'?'Bản thử':'Bản đầy đủ'}</span>
      <em data-state={job.state}>{({queued:'Chờ dựng',voice:'Tạo giọng',rendering:'Đang dựng',checking:'Kiểm tra',review:'Chờ duyệt',failed:'Lỗi'} as Record<string,string>)[job.state]}</em>
    </button>)}{jobs.length===0&&<small>Chưa có phiên bản nào.</small>}</div>
  </>
}