import { useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api, ApiError } from '../lib/api'
import './staffBot.css'

const root = '/api/staff-bot'
const events = { Sale: 'Hóa đơn bán hàng', Intake: 'Tiếp nhận sửa chữa', Ready: 'Sửa xong, chờ nhận',
  Pickup: 'Trả máy', Payment: 'Thu tiền công nợ', Edit: 'Sửa phiếu và điều chỉnh thanh toán',
  Cancel: 'Hủy hóa đơn', Trade: 'Thu hàng' }
const templates = { ...events, Daily: 'Tổng kết cuối ngày' }
const kinds: Record<string,string> = { ...templates, Test: 'Gửi thử' }
const fields = { customer: 'Tên khách hàng', phone: 'Số điện thoại', mask: 'Che một phần số điện thoại',
  products: 'Sản phẩm và thiết bị', services: 'Dịch vụ sửa chữa', money: 'Số tiền',
  sources: 'Phương thức thanh toán', staff: 'Nhân viên thực hiện', link: 'Đường dẫn chi tiết phiếu' }
const states: Record<string,string> = { Pending: 'Chờ gửi', Processing: 'Đang gửi', Sent: 'Zalo đã tiếp nhận',
  RetryScheduled: 'Chờ gửi lại', Failed: 'Thất bại', Cancelled: 'Đã hủy', Unverified: 'Chưa xác minh' }
type Options = Record<string,boolean|string|null> & { daily:boolean; dailyTime:string }
type Entry = { id:number; created:string; number:string; kind:string; actor:string; groupName:string; status:string
  attempts:number; sent:string; messageId:string; error:string; apiCode:number; detail:string; due:string }
type Settings = { revision:string|null; connected:boolean; name:string; botId:string; plan:string; groups:boolean
  checkedAt:string; chat:string; groupName:string; candidate:string; candidateName:string; expires:string
  enabled:boolean; tested:boolean; options:Options; test?:Entry
  stats?:{today:number;month:number;pending:number;failed:number;uncertain:number;last:string} }
const stamp = (s?:string) => s ? new Date(s).toLocaleString('vi-VN',{timeZone:'Asia/Ho_Chi_Minh'}) : '—'
const failure = (e:unknown) => e instanceof Error ? e.message : 'Kiểm tra kết nối và thử lại.'
const lower = (key:string) => key.charAt(0).toLowerCase() + key.slice(1)
const sending = ['Processing','Pending','RetryScheduled']

function Switch({label,on,change,disabled}:{label:string;on:boolean;change:(on:boolean)=>void;disabled?:boolean}) {
  return <button type="button" role="switch" aria-checked={on} disabled={disabled} onClick={()=>change(!on)}>
    {label}<span aria-hidden="true"/></button>
}

export function StaffBotPanel({company,dirty}:{company:string;dirty:(value:boolean)=>void}) {
  const token = useRef<HTMLInputElement>(null)
  const [log,setLog] = useState(false)
  const [busy,setBusy] = useState(false)
  const [message,setMessage] = useState('')
  const [err,setErr] = useState('')
  const [code,setCode] = useState('')
  const [name,setName] = useState<string>()
  const [kind,setKind] = useState('Sale')
  const [draft,setDraft] = useState<Pick<Settings,'revision'|'options'|'enabled'>>()
  const query = useQuery({queryKey:['staff-bot',company],queryFn:()=>api.get<Settings>(root),gcTime:0,
    refetchInterval:q=>(q.state.data?.expires && Date.parse(q.state.data.expires)>q.state.dataUpdatedAt) || sending.includes(q.state.data?.test?.status ?? '') ? 3000 : 30000})
  const data = query.data
  const opts = draft?.options ?? data?.options
  const preview = useQuery({queryKey:['bot-preview',kind,opts], enabled:!!opts && !log,
    queryFn:()=>api.post<{text:string}>(root+'/preview/'+kind,opts),gcTime:0})
  if (!data || !opts) return <p role="status">{query.error ? failure(query.error) : 'Đang tải Zalo Bot…'}</p>
  const form = draft ?? data
  const pairing = data.expires && Date.parse(data.expires)>query.dataUpdatedAt
  function edit(patch:Partial<typeof form>) {
    setDraft({revision:form.revision,options:form.options,enabled:form.enabled,...patch})
    dirty(true)
    setMessage('')
  }
  async function act(command:string,extra:object={}) {
    if (!data || busy) return
    if (command==='disconnect' && !confirm('Ngắt nhóm và hủy các tin đang chờ gửi?')) return
    if (command==='check' && token.current?.value && data.chat && !confirm('Thay Token sẽ tắt thông báo và hủy tin đang chờ. Tiếp tục?')) return
    if (command==='save' && form.enabled && !data.enabled && !confirm('Anh đã thấy tin thử trong đúng nhóm '+data.groupName+' và muốn bật gửi tự động?')) return
    if (command==='save' && !form.enabled && data.enabled && !confirm('Tắt gửi tự động và hủy các tin đang chờ?')) return
    setBusy(true); setMessage(''); setErr('')
    try {
      const submit = (confirmFirstWebhook=false) => api.post<{pairing?:string}>(root+'/actions/'+command,{
        ...(confirmFirstWebhook ? {confirmFirstWebhook:true} : {}),
        revision:command==='save'?form.revision:data.revision,...extra,
        ...(command==='check'?{token:token.current?.value.trim()}:{}),
        ...(command==='save'?{options:form.options,enabled:form.enabled}:{})})
      let result
      try {
        result = await submit()
      } catch (e) {
        if (command!=='pair' || !(e instanceof ApiError) || e.status!==409 ||
            (e.details as {code?:string}|null)?.code!=='ZALO_WEBHOOK_NOT_FOUND') throw e
        if (!confirm(e.message+'\n\nĐăng ký webhook cho '+data.name+' tại admin.mtl.vn?')) {
          setMessage('Đã bỏ qua đăng ký. Webhook được giữ nguyên.')
          return
        }
        result = await submit(true)
      }
      if (command==='check' && token.current) token.current.value=''
      if (command==='pair' || command==='disconnect' || command==='confirm') {setCode(result.pairing??'');setName(undefined)}
      setMessage(({check:'Đã xác minh và lưu Bot Token.',pair:'Đang chờ tin nhắn từ nhóm.',confirm:'Đã ghép nhóm. Hãy gửi thử.',
        test:'Đã xếp hàng gửi thử. Kiểm tra tin trong nhóm.',disconnect:'Đã ngắt nhóm.',save:'Đã lưu cấu hình.'} as Record<string,string>)[command] ?? '')
      setDraft(undefined); dirty(false)
    } catch (e) {setErr(failure(e))}
    finally {await query.refetch();setBusy(false)}
  }
  const stats=data.stats
  const group=name ?? data.candidateName ?? 'Mỹ Tho Laptop'
  const toggles=(items:Record<string,string>)=>Object.entries(items).map(([k,label])=>{
    const key=lower(k)
    return <Switch key={k} label={label} on={!!opts[key]} disabled={key==='mask'&&!opts.phone}
      change={on=>edit({options:{...opts,[key]:on}})}/>
  })
  return <section className="staff-bot">
    <header><h2>Zalo Bot</h2><strong>{data.enabled?'Đang bật':'Đang tắt'}</strong>
      <button disabled={!!draft || busy} onClick={()=>setLog(!log)}>{log?'Về cấu hình':'Nhật ký gửi tin'}</button></header>
    <div className="sb-stats">{[['Hôm nay',stats?.today],['Tháng này',stats?.month],['Chờ gửi',stats?.pending],
      ['Thất bại',stats?.failed],['Chưa rõ',stats?.uncertain]].map(([title,n])=><div key={title}>{title}<b>{n??0}</b></div>)}</div>
    <small>Số liệu nội bộ, gồm tin thử. Lần gửi gần nhất {stamp(stats?.last)} · Giờ Việt Nam</small>
    {query.error && <p role="alert">{failure(query.error)}</p>}
    {log ? <BotLog company={company} refresh={()=>void query.refetch()}/> : <>
      <fieldset disabled={busy || !!draft}>
        <h3>1. Kết nối Bot</h3>
        <div className="sb-line"><label>Bot Token<input type="password" ref={token} autoComplete="new-password"
          placeholder={data.botId?'Đã lưu · bỏ trống để kiểm tra lại':'Dán Token từ Bot Creator'}/></label>
          <button onClick={()=>act('check')}>Kiểm tra kết nối</button></div>
        <p>{data.connected?'Đã xác minh':'Chưa kết nối'} · {data.name || 'Chưa có Bot'} · ID {data.botId || '—'} · {data.plan || '—'}</p>
        <small>Kiểm tra gần nhất {stamp(data.checkedAt)} · Quyền vào nhóm {data.groups?'có':data.botId?'không':'chưa rõ'}</small>
        {data.connected && !data.groups && <p role="alert">ZALO_GROUP_PERMISSION_DENIED · Bot chưa được vào nhóm. Kiểm tra quyền trong Bot Creator rồi kiểm tra kết nối lại.</p>}
        <h3>2. Nhóm nhận tin</h3>
        {data.chat ? <>
          <p><b>{data.groupName}</b> · Chat ID {data.chat} · {data.tested?'Đã thử thành công':'Chưa xác minh gửi chủ động'}</p>
          <div className="sb-line"><button disabled={!data.connected || sending.includes(data.test?.status??'')} onClick={()=>act('test')}>Gửi tin thử nghiệm</button>
            <button onClick={()=>act('disconnect')}>Ngắt kết nối</button></div>
          {data.test && <p role="status">{states[data.test.status]} {data.test.error} {data.test.apiCode} {data.test.detail}</p>}
        </> : pairing && data.candidate ? <>
          <p>Đã nhận mã từ Chat ID <b>{data.candidate}</b>. Hãy đối chiếu nhóm trước khi xác nhận.</p>
          <div className="sb-line"><label>Tên nhóm {data.candidateName?'':'(tự đặt trong MTL)'}<input value={group} onChange={e=>setName(e.target.value)} maxLength={100}/></label>
          <button disabled={!group.trim()} onClick={()=>act('confirm',{candidate:data.candidate,name:group})}>Xác nhận nhóm</button>
          <button onClick={()=>act('disconnect')}>Bỏ qua</button></div>
        </> : <>
          {pairing && code && <p>Trong nhóm Mỹ Tho Laptop, gõ @ và chọn <b>{data.name}</b>, rồi gửi mã <b>{code}</b> trước {stamp(data.expires)}.</p>}
          <button disabled={!data.groups || !data.connected} onClick={()=>act('pair')}>{data.expires?'Tạo mã mới':'Kết nối nhóm'}</button>
          <small> Mã dùng một lần, có hiệu lực 5 phút.</small>
        </>}
        <p>Gói Basic hỗ trợ tối đa 3.000 tin mỗi tháng. Gửi tin nhóm đang ở giai đoạn Beta. Hãy kiểm tra tin thử khi không có ai nhắc Bot.</p>
      </fieldset>
      {!draft && (message || err) && <p role={err?'alert':'status'}>{err || message}</p>}
      <fieldset disabled={busy}>{draft && <small>Hãy lưu hoặc bỏ thay đổi để quay lại kết nối và nhật ký.</small>}
        <Switch label="Gửi thông báo tự động" on={form.enabled} disabled={!data.tested || !data.connected}
          change={enabled=>edit({enabled})}/>
        <div className="sb-columns"><div><h3>Nghiệp vụ</h3>{toggles(events)}</div>
          <div><h3>Nội dung</h3>{toggles(fields)}</div></div>
        <h3>Báo cáo cuối ngày</h3>
        <Switch label="Gửi tổng kết hằng ngày" on={opts.daily}
          change={daily=>{edit({options:{...opts,daily,dailyTime:opts.dailyTime || '21:00'}});setKind(daily?'Daily':'Sale')}}/>
        {opts.daily && <>
          <div className="sb-line">
            <label>Giờ gửi (Việt Nam)
              <input type="time" required value={opts.dailyTime} onChange={e=>{
                edit({options:{...opts,dailyTime:e.target.value}});setKind('Daily')
              }}/>
            </label>
            <button type="button" onClick={()=>setKind('Daily')}>Xem mẫu báo cáo</button>
          </div>
          {!opts.dailyTime && <p role="alert">Chọn giờ gửi báo cáo.</p>}
          {!form.enabled && <p role="alert">Bật “Gửi thông báo tự động” để lịch có hiệu lực.</p>}
          <small>Mỗi ngày một tin vào nhóm {data.groupName || 'đã kết nối'}. Số liệu từ 00:00 đến giờ gửi. Công nợ gồm cả nợ cũ của các phiếu đã giao. Nếu đã qua giờ gửi, lịch mới bắt đầu từ ngày mai.</small>
          {!opts.money && <p>Đang ẩn số tiền. Bật “Số tiền” để gửi thêm doanh thu, thực thu và công nợ.</p>}
        </>}
        <h3>Xem trước với dữ liệu mẫu</h3>
        <select aria-label="Mẫu thông báo" value={kind} onChange={e=>setKind(e.target.value)}>
          {Object.entries(templates).map(([k,l])=><option key={k} value={k}>{l}</option>)}</select>
        <pre>{preview.error ? failure(preview.error) : preview.data?.text ?? 'Đang tải…'}</pre>
        {draft && <div className="sb-save">
          {err && <p role="alert">{err}</p>}
          <div className="sb-line"><button onClick={()=>{setDraft(undefined);dirty(false);setErr('')}}>Bỏ thay đổi</button>
          <button className="sb-primary" disabled={opts.daily && !opts.dailyTime} onClick={()=>act('save')}>Lưu cấu hình</button></div></div>}
      </fieldset>
    </>}
  </section>
}

function BotLog({company,refresh}:{company:string;refresh:()=>void}) {
  const [filters,setFilters]=useState({search:'',kind:'',status:'',from:'',to:''})
  const [page,setPage]=useState(1)
  const [id,select]=useState<number>()
  const [busy,setBusy]=useState(false)
  const [err,setErr]=useState('')
  const list=useQuery({queryKey:['bot-log',company,filters,page],gcTime:0,refetchInterval:15000,
    queryFn:()=>api.get<{count:number;items:Entry[]}>(root+'/log?'+new URLSearchParams({...filters,page:String(page)}))})
  const detail=useQuery({queryKey:['bot-log-entry',company,id],enabled:!!id,gcTime:0,
    queryFn:()=>api.get<{text:string;canRetry:boolean}>(root+'/log/'+id)})
  function filter(key:string,value:string) {setPage(1);select(undefined);setFilters({...filters,[key]:value})}
  async function action(op:string) {
    if (!confirm(op==='retry'?'Đã kiểm tra nhóm chưa? Gửi lại có thể gây trùng tin.':'Hủy thông báo này?')) return
    setBusy(true);setErr('')
    try {await api.post(root+'/log/'+id+'/'+op,{});select(undefined);await list.refetch();refresh()}
    catch(e) {setErr(failure(e))} finally {setBusy(false)}
  }
  return <fieldset>
    <h3>Nhật ký gửi tin</h3>
    <label>Tìm kiếm<input type="search" placeholder="Mã phiếu, nhân viên, nhóm, mã lỗi" value={filters.search} onChange={e=>filter('search',e.target.value)}/></label>
    <div className="sb-columns">
      <label>Từ ngày<input type="date" onChange={e=>filter('from',e.target.value)}/></label>
      <label>Đến ngày<input type="date" onChange={e=>filter('to',e.target.value)}/></label>
      <label>Nghiệp vụ<select onChange={e=>filter('kind',e.target.value)}><option value="">Tất cả</option>
        {Object.entries(kinds).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select></label>
      <label>Trạng thái<select onChange={e=>filter('status',e.target.value)}><option value="">Tất cả</option>
        {Object.entries(states).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select></label>
    </div>
    {list.error && <p role="alert">{failure(list.error)}</p>}
    {list.data?.count===0 && <p>Không có thông báo phù hợp.</p>}
    {list.data?.items.map(m=><article key={m.id}>
      <strong>{kinds[m.kind]} {m.number} · {states[m.status]}</strong>
      <p>{stamp(m.created)} · {m.actor} → {m.groupName}</p>
      <small>{m.attempts} lần gửi · Thành công {stamp(m.sent)} {m.messageId}</small>
      {m.detail && <p>{m.error} {m.apiCode} {m.detail}</p>}
      {m.status==='RetryScheduled' && <p>Thử lại lúc {stamp(m.due)}</p>}
      <div className="sb-line"><button onClick={()=>{select(id===m.id?undefined:m.id);setErr('')}}>{id===m.id?'Thu gọn':'Chi tiết'}</button></div>
      {id===m.id && <><pre>{detail.error?failure(detail.error):detail.data?.text}</pre>
        {err && <p role="alert">{err}</p>}
        {detail.data?.canRetry && <button disabled={busy} onClick={()=>action('retry')}>Gửi lại</button>}
        {['Failed','Unverified','Pending','RetryScheduled'].includes(m.status) && <button disabled={busy} onClick={()=>action('cancel')}>Hủy tin</button>}</>}
    </article>)}
    <div className="sb-line"><button disabled={page<=1} onClick={()=>setPage(page-1)}>Trước</button>
      Trang {page} · {list.data?.count??0} tin
      <button disabled={page*25>=(list.data?.count??0)} onClick={()=>setPage(page+1)}>Sau</button></div>
  </fieldset>
}
