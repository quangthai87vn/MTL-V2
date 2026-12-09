import {VideoStudio} from '../components/VideoStudio'
import {useState, type FormEvent} from 'react'
import {useQuery} from '@tanstack/react-query'
import {CalendarDays, ChevronLeft, ChevronRight, Plus, Sparkles, Upload} from 'lucide-react'
import {api} from '../lib/api'
import {useAuth} from '../auth/AuthProvider'
import '../marketing.css'

type Idea={title:string;brief:string;source:string}
type Entry=Idea & {id?:string;kind:string;campaignId?:string;state:string;day?:string|null;goal:string;audience:string;platform:string;script:string;social:string;delivery?:string}
type History={actor:string;action:string;entityId:string;fields:string[];occurredAtUtc:string}
const path='/api/marketing'
const labels:Record<string,string>={active:'Hoạt động',paused:'Tạm dừng',archived:'Lưu trữ',idea:'Ý tưởng',planned:'Đã lên lịch',draft:'Bản nháp',review:'Chờ duyệt'}
const tabs=['Tổng quan','Chiến dịch','Ý tưởng','Lịch nội dung','Nhật ký','Video Studio']
const today=()=>new Date(Date.now()+7*3600000).toISOString().slice(0,10)
const shift=(s:string,n:number)=>new Date(Date.parse(s)+n*86400000).toISOString().slice(0,10)
const monday=(s:string)=>shift(s,-((new Date(s).getUTCDay()+6)%7))
const fmt=(s?:string|null)=>s?s.split('-').reverse().join('/'):'Chưa xếp lịch'
const norm=(s:string)=>s.normalize().toLowerCase().replace(/[^\p{L}\p{N}]/gu,'')
const blank=(campaignId?:string):Entry=>({campaignId,kind:'item',state:'idea',title:'',brief:'',source:'',goal:'',audience:'',platform:'',script:'',social:''})
const topics=['Laptop chạy chậm nên kiểm tra gì trước?','Đọc tên CPU laptop','Nâng RAM hay nâng SSD?','Kiểm tra màn hình khi mua máy cũ','Khi nào nên vệ sinh quạt?','Cách chọn sạc phù hợp','Chọn máy mang đi học','Pin laptop và thói quen sạc','Cổng USB-C có xuất hình được không?','Nhận biết khe RAM trống','Kiểm tra bàn phím trước khi mua','Ổ cứng gần đầy nên làm gì?','Chuẩn bị dữ liệu trước khi sửa máy','Ba tiêu chí chọn laptop văn phòng','So sánh màn hình 14 và 15 inch','Kiểm tra webcam khi học trực tuyến','Vì sao bản lề bị cứng?','Dấu hiệu cần thay pin','Kiểm tra kết nối Wi-Fi','Cách bảo quản laptop mùa mưa','Đọc thông số SSD NVMe','Chọn túi chống sốc đúng cỡ','Kiểm tra loa và mic','Có nên nâng cấp laptop cũ?','Bàn làm việc với hai màn hình','Chọn chuột khi đi học','Tại sao máy nhanh nóng?','Phân biệt RAM DDR4 và DDR5','Quy trình tiếp nhận máy tại cửa hàng','Giải đáp thắc mắc về bảo hành']

export function MarketingPage(){
  const {user,hasPermission}=useAuth()
  const read=hasPermission('marketing.read'), manage=read&&hasPermission('marketing.manage')
  const params=new URLSearchParams(location.search)
  const source=['product','repair'].find(k=>params.has(k))
  const [studio,setStudio]=useState<string>()
  const [tab,setTab]=useState(source?2:0)
  const [group,setGroup]=useState('')
  const [date,setDate]=useState(today)
  const [period,setPeriod]=useState('Tháng')
  const [draft,setDraft]=useState<Entry>()
  const [batch,setBatch]=useState<Entry[]>([])
  const [importing,setImporting]=useState(false)
  const [status,setStatus]=useState('')
  const [search,setSearch]=useState('')
  const [busy,setBusy]=useState(false)
  const [message,msg]=useState('')
  const [picked,pick]=useState<Idea>()
  const scope=[user?.companyId,user?.id]
  const query=useQuery({queryKey:['marketing',...scope],enabled:read,queryFn:()=>api.get<{entries:Entry[];history:History[]}>(path)})
  const ideas=useQuery({queryKey:['marketing-ideas',...scope,location.search],enabled:manage,retry:false,
    queryFn:()=>api.get<Idea[]>(path+'/ideas'+(source?'?'+source+'='+encodeURIComponent(params.get(source)!):''))})
  if(!read)return <p>Bạn cần quyền xem Marketing AI. Nếu vừa được cấp quyền, hãy đăng nhập lại.</p>
  if(query.isError)return <p role="alert">{query.error.message}</p>
  if(!query.data)return <p>Đang tải chiến dịch…</p>
  const {entries,history}=query.data
  const groups=entries.filter(e=>e.kind==='campaign'), active=groups.filter(x=>x.state==='active')
  const current=active.find(x=>x.id===group)??(!group?active[0]:undefined)
  const items=entries.filter(x=>x.kind==='item'&&(!group||x.campaignId===group))
  const visible=items.filter(x=>(!status||x.state===status)&&norm(x.title+' '+x.brief).includes(norm(search)))
  const known=new Set(entries.map(e=>norm(e.title)))
  const names=new Map(entries.map(e=>[e.id,e.title]))
  const campaign=draft?.kind==='campaign'
  const update=(v:Partial<Entry>)=>setDraft(prev=>prev&&({...prev,...v}))
  const open=(row:Entry)=>{msg('');setDraft(row)}
  function add(idea?:Idea,day?:string){
    if(!current){pick(idea);open({...blank(),kind:'campaign',state:'active',platform:'TikTok, Facebook Reels, YouTube Shorts'});return}
    open({...blank(current.id),...idea,day,state:day?'planned':'idea'})
  }
  async function run(fn:()=>Promise<void>){
    msg('');setBusy(true)
    try{await fn()}catch(e){msg(e instanceof Error?e.message:'Thao tác thất bại')}finally{setBusy(false)}
  }
  function save(rows:Entry[],legacy=false){
    void run(async()=>{
      const res=await api.post<{saved:number;skipped:number}>(path+(legacy?'?import=true':''),rows)
      const next=await query.refetch()
      setDraft(undefined);setBatch([]);setImporting(false)
      msg('Đã lưu '+res.saved+' mục.'+(res.skipped?' Bỏ qua '+res.skipped+' mục đã nhập.':''))
      if(campaign&&!draft?.id){
        const g=next.data?.entries.find(x=>x.kind==='campaign'&&x.title===draft?.title.trim())
        setGroup(g?.id||'')
        if(picked&&g?.state==='active')setDraft({...blank(g.id),...picked})
        pick(undefined)
      }
    })
  }
  function plan(suggestions:string[]=[]){
    if(!current)return
    const seen=new Set(known)
    const stock=ideas.data||[]
    const queue=[...stock.filter(x=>x.source.startsWith('service:')).slice(0,3),...stock.filter(x=>x.source.startsWith('product:')).slice(0,3),
      ...suggestions.map(title=>({title,brief:'Đề xuất từ Ollama',source:''})),...topics.map(title=>({title,brief:'Kiến thức laptop',source:''}))]
      .filter(x=>{const key=norm(x.title);if(seen.has(key))return false;seen.add(key);return true})
    const dates=new Set(items.filter(x=>x.campaignId===current.id&&x.state!=='archived').map(x=>x.day))
    const rows:Entry[]=[]
    for(let i=0;i<30&&queue.length;i++){
      const day=shift(date,i)
      if(!dates.has(day))rows.push({...blank(current.id),...queue.shift()!,day,state:'planned'})
    }
    if(!rows.length){msg('Không còn ngày trống hoặc đề tài mới trong 30 ngày.');return}
    setImporting(false);setBatch(rows);msg('')
  }
  function generate(){
    if(!draft||!draft.title.trim())return
    if((draft.script||draft.social)&&!confirm('Thay kịch bản và bài đăng trong bản nháp hiện tại?'))return
    void run(async()=>{
      const result=await api.post<{script:string;social:string}>(path+'/generate',draft)
      update({...result,state:'draft'})
      msg('Đã tạo bản nháp. Kiểm tra thông tin và nhấn Lưu để giữ nội dung.')
    })
  }
  function submit(e:FormEvent){e.preventDefault();if(draft)save([{...draft,day:draft.day||null}])}
  const first=period==='Tháng'?monday(date.slice(0,7)+'-01'):period==='Tuần'?monday(date):date
  function move(d:number){
    if(period!=='Tháng'){setDate(shift(date,d*(period==='Tuần'?7:1)));return}
    const start=new Date(date.slice(0,7)+'-01')
    start.setUTCMonth(start.getUTCMonth()+d);setDate(start.toISOString().slice(0,10))
  }
  const list=(rows:Entry[])=><div className="mk-list">{rows.map(row=><button key={row.id} onClick={()=>open(row)}>
    <span><strong>{row.title}</strong><small>{row.kind==='campaign'?row.goal||row.platform:names.get(row.campaignId)} {row.delivery}</small></span>
    <span>{row.kind==='campaign'?entries.filter(e=>e.campaignId===row.id).length+' nội dung':fmt(row.day)}</span>
    <em data-state={row.state}>{labels[row.state]}</em></button>)}
    {!rows.length&&<p>Chưa có nội dung phù hợp.</p>}</div>
  const notice=message&&<p role="status" className="mk-note">{message}</p>
  const field=(label:string,k:'title'|'goal'|'brief'|'audience'|'platform'|'script'|'social',lines=0)=><label>{label}
    {lines?<textarea rows={lines} value={draft?.[k]||''} onChange={e=>update({[k]:e.target.value})}/>:
    <input required={k==='title'} maxLength={k==='title'?300:500} value={draft?.[k]||''} onChange={e=>update({[k]:e.target.value})}/>}</label>
  return <main className="mk">
    <header><div><h1>Marketing AI</h1><small>MỸ THO LAPTOP · Kế hoạch sản xuất video</small></div>
      {manage&&<div className="mk-actions">
        <label className="secondary-button"><Upload size={16}/>Nhập lịch cũ<input type="file" hidden accept=".json" onChange={e=>{
          const file=e.target.files?.[0];e.target.value=''
          if(file)void run(async()=>{const rows=JSON.parse(await file.text())
            if(!Array.isArray(rows)||!rows.length||rows.some(x=>typeof x?.title!=='string'||!x.external||!['item','campaign'].includes(x.kind)))throw Error('Chọn marketing-import.json do công cụ chuyển lịch tạo.')
            setImporting(true);setBatch(rows)})
        }}/></label>
        <button className="secondary-button" onClick={()=>open({...blank(),kind:'campaign',state:'active',platform:'TikTok, Facebook Reels, YouTube Shorts'})}>Tạo chiến dịch</button>
        <button className="primary-button" onClick={()=>add()}><Plus size={17}/>Thêm nội dung</button>
      </div>}
    </header>
    <section className="mk-stats">{[['Chiến dịch hoạt động',active.length,1],['Ý tưởng',items.filter(x=>x.state==='idea').length,2],['Đã lên lịch',items.filter(x=>x.state==='planned').length,3],['Bản nháp',items.filter(x=>x.state==='draft').length,0],['Chờ duyệt',items.filter(x=>x.state==='review').length,0]].map(([name,count,n])=>
      <button key={name} onClick={()=>{setTab(Number(n));setSearch('');setStatus(name==='Bản nháp'?'draft':name==='Chờ duyệt'?'review':name==='Đã lên lịch'?'planned':'')}}>{name}<strong>{count}</strong></button>)}</section>
    <section className="mk-board">
      <nav>{tabs.map((t,i)=><button key={t} aria-pressed={tab===i} onClick={()=>{setTab(i);setSearch('');setStatus('');msg('')}}>{t}</button>)}</nav>
      {!draft&&!batch.length&&notice}
      {tab!==5&&tab!==4&&tab!==1&&<div className="mk-actions">
        <select aria-label="Lọc chiến dịch" value={group} onChange={e=>setGroup(e.target.value)}><option value="">Tất cả chiến dịch</option>{groups.map(x=><option key={x.id} value={x.id}>{x.title}</option>)}</select>
        <select value={status} aria-label="Lọc trạng thái" onChange={e=>setStatus(e.target.value)}><option value="">Mọi trạng thái</option>{['idea','planned','draft','review','archived'].map(k=><option key={k} value={k}>{labels[k]}</option>)}</select>
        <input type="search" aria-label="Tìm nội dung đã lưu" placeholder="Tìm nội dung đã lưu…" value={search} onChange={e=>setSearch(e.target.value)}/>
      </div>}
      {tab===0&&<><h2>Nội dung cập nhật gần đây</h2>{list(visible)}</>}
      {tab===1&&<><h2>Chiến dịch</h2>{list(groups)}</>}
      {tab===2&&<>
        {manage&&<><h2>Đề xuất từ dữ liệu cửa hàng</h2>
        <small>Chọn đề tài để viết bằng Ollama hoặc chỉnh sửa thủ công. {source&&<a href="/marketing">Xem tất cả nguồn</a>}</small>
        {ideas.error&&<p>{ideas.error.message}</p>}
        {ideas.isLoading&&<p>Đang phân tích dữ liệu…</p>}
        {ideas.data?.length===0&&<p>Chưa có hàng đang bán hoặc loại dịch vụ đã lưu phù hợp.</p>}
        <div className="mk-cards">{ideas.data?.map(x=><article key={x.source}>
          <small>{x.source.startsWith('product:')?'Sản phẩm':'Sửa chữa'}</small><strong>{x.title}</strong><small>{x.brief}</small>
          <button className="secondary-button" onClick={()=>add(x)}><Sparkles size={15}/>{known.has(norm(x.title))?'Tạo góc nhìn khác':'Soạn nội dung'}</button>
        </article>)}</div></>}
        <h2>Ý tưởng đã lưu</h2>{list(visible.filter(x=>x.state==='idea'))}</>}
      {tab===3&&<>
        <div className="mk-actions">
          <button aria-label="Trước" onClick={()=>move(-1)}><ChevronLeft size={18}/></button>
          <input aria-label="Ngày bắt đầu" type="date" value={date} onChange={e=>{if(e.target.value)setDate(e.target.value)}}/>
          <button aria-label="Sau" onClick={()=>move(1)}><ChevronRight size={18}/></button>
          {['Tháng','Tuần','Ngày'].map(t=><button key={t} aria-pressed={period===t} onClick={()=>setPeriod(t)}>{t}</button>)}
          {manage&&<button className="secondary-button" disabled={!current||ideas.isLoading||busy} onClick={()=>plan()}><CalendarDays size={16}/>Lập lịch 30 ngày</button>}
          {manage&&current&&<button className="primary-button" disabled={busy||ideas.isLoading}
            onClick={()=>void run(async()=>plan(await api.post<string[]>(path+'/topics/'+current.id)))}>
            <Sparkles size={16}/>{busy?'Đang tạo…':'Đề xuất lịch bằng AI'}</button>}
        </div>
        {manage&&<small>{current?'Dự kiến từ '+fmt(date)+' · '+current.title+' · Bỏ qua ngày đã có lịch và chủ đề trùng.':'Hãy tạo hoặc chọn chiến dịch đang hoạt động.'}</small>}
        <div className="mk-scroll"><div className={'mk-calendar '+(period==='Ngày'?'single':'')}>
          {Array.from({length:period==='Tháng'?42:period==='Tuần'?7:1},(_,i)=>{
            const day=shift(first,i)
            return <div key={day} data-today={day===today()}>
              <button disabled={!manage||!current} onClick={()=>add(undefined,day)}>{['CN','T2','T3','T4','T5','T6','T7'][new Date(day).getUTCDay()]} · {fmt(day).slice(0,5)} {manage&&current?'＋':''}</button>
              {visible.filter(x=>x.day===day&&x.state!=='archived').map(x=><button key={x.id} data-state={x.state} onClick={()=>open(x)}>{x.title}</button>)}
            </div>
          })}</div></div></>}
      {tab===5&&<VideoStudio initial={studio} manage={manage} items={entries.filter(x=>x.kind==='item'&&x.state!=='archived'&&active.some(g=>g.id===x.campaignId))}/>}
      {tab===4&&<><h2>100 thay đổi gần nhất</h2>{history.map((h,i)=><p key={i}><b>{h.actor||'Hệ thống'}</b> · {new Date(h.occurredAtUtc).toLocaleString('vi-VN')} · {h.action==='Added'?'Tạo':'Cập nhật'} · {names.get(h.entityId)}<br/><small>{h.fields?.join(', ')}</small></p>)}</>}
    </section>
    {draft&&<div className="mk-overlay"><form role="dialog" aria-modal="true" onSubmit={submit}>
      <header><h2>{campaign?'Chiến dịch':'Biên tập nội dung'}</h2><button type="button" disabled={busy} className="secondary-button" onClick={()=>{setDraft(undefined);pick(undefined);msg('')}}>Đóng</button></header>
      {picked&&campaign&&<p>Tạo chiến dịch trước để tiếp tục với chủ đề đã chọn.</p>}
      <fieldset disabled={!manage||busy}>
        {field(campaign?'Tên chiến dịch':'Chủ đề','title')}
        {!campaign&&<label>Chiến dịch<select required value={draft.campaignId||''} onChange={e=>update({campaignId:e.target.value})}><option value="">Chọn chiến dịch</option>{groups.map(g=><option key={g.id} value={g.id} disabled={g.state!=='active'}>{g.title}</option>)}</select></label>}
        <div className="mk-actions"><label>Trạng thái<select value={draft.state} onChange={e=>update({state:e.target.value})}>{(campaign?['active','paused','archived']:['idea','planned','draft','review','archived']).map(k=><option key={k} value={k}>{labels[k]}</option>)}</select></label>
        <label>{campaign?'Ngày bắt đầu':'Ngày dự kiến đăng'}<input type="date" required={draft.state==='planned'} value={draft.day||''} onChange={e=>update({day:e.target.value})}/></label></div>
        {campaign&&<>{field('Mục tiêu','goal')}{field('Đối tượng','audience')}{field('Kênh đăng','platform')}</>}
        {field(campaign?'Mô tả':'Ý chính và lời kêu gọi hành động','brief',3)}
        {!campaign&&<>
          {draft.delivery&&<small>Gói video · {draft.delivery}</small>}
          {manage&&<button type="button" className="secondary-button" disabled={!draft.title.trim()} onClick={generate}><Sparkles size={16}/>Viết kịch bản và bài đăng bằng AI</button>}
          {field('Kịch bản video','script',7)}{field('Tiêu đề, caption và hashtag','social',5)}
        </>}
      </fieldset>
      {notice}
      {manage&&!campaign&&draft.id&&draft.state!=='archived'&&active.some(g=>g.id===draft.campaignId)&&<button type="button" disabled={busy} className="secondary-button" onClick={()=>{
        if(JSON.stringify(draft)!==JSON.stringify(entries.find(e=>e.id===draft.id))&&!confirm('Mở bản đã lưu và bỏ thay đổi chưa lưu?'))return
        setStudio(draft.id);setTab(5);setDraft(undefined);msg('')
      }}>Mở Video Studio</button>}
      {manage&&<button disabled={busy} className="primary-button">{busy?'Đang xử lý…':'Lưu'}</button>}
    </form></div>}
    {!!batch.length&&<div className="mk-overlay"><section role="dialog" aria-modal="true">
      <header><h2>{importing?'Nhập lịch và thư viện':'Lịch dự kiến · '+current?.title}</h2><button className="secondary-button" disabled={busy} onClick={()=>{setBatch([]);msg('')}}>Đóng</button></header>
      <p>{batch.length} mục · {importing?'Bỏ qua mục đã nhập, giữ nguyên bản đã sửa.':'Chỉ lưu kế hoạch, chưa đăng bài.'}</p>
      {batch.map((x,i)=><p key={i}>{fmt(x.day)} · {x.title} <small>{x.delivery||x.brief}</small></p>)}
      {notice}<button className="primary-button" disabled={busy} onClick={()=>save(batch,importing)}>Xác nhận lưu</button>
    </section></div>}
  </main>
}