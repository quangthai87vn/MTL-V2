import { backupError, downloadBackup } from './backupDownload'
import { useQuery } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import { formatDateTime } from '../lib/displayFormat'

type Schedule={enabled:boolean;hour:string;frequency:string;zone:string;keep:number}
type RecordRow={id?:string;source:string;actor:string;stage:string;status:string;started:number;ended?:number;bytes?:number;sha?:string;driveVerified?:number;drivePending?:boolean}
type History={config:Schedule;store:string;free:number;ready:boolean;upcoming?:number;latest?:number;items:RecordRow[]}
const time=(n?:number)=>n?formatDateTime(new Date(n*1000).toISOString()):'—'
const size=(n?:number)=>n==null?'—':(n/1048576).toLocaleString('vi-VN',{maximumFractionDigits:2})+' MB'
const stages:Record<string,string>={QUEUE:'Chờ xử lý',RESTART:'Chạy lại',KEY:'Kiểm tra khóa',SNAPSHOT:'Kết nối PostgreSQL',SPACE:'Kiểm tra dung lượng',DUMP:'Sao lưu PostgreSQL',PACKAGE:'Đóng gói',PHOTOS:'Đối chiếu ảnh',ENCRYPT:'Mã hóa',VERIFY:'Kiểm tra gói',VERIFIED:'Đã kiểm tra tệp',DB_ONLY:'Bản trước cập nhật',TIMEOUT:'Quá thời gian',CHECKSUM:'Tệp thiếu hoặc hỏng'}
const status:Record<string,string>={ready:'Thành công',pruned:'Đã dọn',external:'Lưu riêng',running:'Đang chạy',failed:'Thất bại',queued:'Chờ chạy'}
const sources:Record<string,string>={Manual:'Thủ công',Auto:'Tự động',PreUpdate:'Trước cập nhật'}

export function BackupPanel(){
  const {user}=useAuth()
  const query=useQuery({queryKey:['backup-history'],queryFn:()=>api.get<History>('/api/backups'),refetchInterval:q=>q.state.data?.items.some(x=>['queued','running'].includes(x.status))?2500:30000})
  const [edit,set]=useState<Schedule>()
  const [action,choose]=useState('')
  const dialog=useRef<HTMLDialogElement>(null)
  const input=useRef<HTMLInputElement>(null)
  const h=query.data
  const cfg=edit??h?.config
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  const [notice,setNotice]=useState('')
  const pending=useRef(false)
  const file=h?.items.find(x=>x.id===action)
  async function submit(){
    if(pending.current || !input.current)return
    pending.current=true
    const password=input.current.value
    input.current.value=''
    setBusy(true)
    setError('')
    try{
      if(action==='run'||action==='schedule'){
        await api.post('/api/backups/'+action,{password,schedule:cfg})
        if(action==='schedule')set(undefined)
        await query.refetch()
        setNotice(action==='schedule'?'Đã lưu lịch sao lưu.':'Đã gửi yêu cầu sao lưu.')
      }else{
        await downloadBackup(action,password)
        setNotice('Đã bắt đầu tải tệp. Theo dõi tiến độ trong mục Tải xuống của trình duyệt.')
      }
      dialog.current?.close()
    }catch(e){
      setError(backupError(e))
    }finally{
      pending.current=false
      setBusy(false)
    }
  }
  function ask(name:string){
    setError('');setNotice('');choose(name)
    input.current!.value=''
    dialog.current!.showModal()
    input.current!.focus()
  }
  if(!cfg||!h)return <section className="panel backup-panel">{query.error?backupError(query.error):'Đang tải lịch sao lưu…'}<button className="secondary-button" onClick={()=>void query.refetch()}>Thử lại</button></section>
  return <section className="panel backup-panel">
    <h2>Sao lưu dữ liệu</h2>
    {!h.ready && <p role="alert">BACKUP_CONFIG · Kiểm tra nơi lưu, thư mục ảnh và khóa mã hóa.</p>}
    {query.error && <p role="alert">{backupError(query.error)}</p>}
    {h.items.find(x=>x.source!=='PreUpdate')?.status==='failed' && <p role="alert">Lần sao lưu gần nhất thất bại. Kiểm tra mã lỗi trong lịch sử rồi chạy lại.</p>}
    <div className="backup-grid">
      <div>{h.store}<strong>Còn {size(h.free)}</strong></div>
      <div>Thành công gần nhất<strong>{time(h.latest)}</strong></div>
      <div>Lần kế tiếp<strong>{h.config.enabled?time(h.upcoming):'Đang tắt'}</strong></div>
    </div>
    <label><input type="checkbox" checked={cfg.enabled} disabled={!h.ready&&!cfg.enabled} onChange={e=>set({...cfg,enabled:e.target.checked})}/> Tự động sao lưu trên máy chủ</label>
    <div className="backup-grid">
      <label>Lịch<select value={cfg.frequency} onChange={e=>set({...cfg,frequency:e.target.value})}><option value="daily">Hằng ngày</option><option value="weekly">Thứ hai hằng tuần</option></select></label>
      <label>Giờ<input type="time" value={cfg.hour} onChange={e=>set({...cfg,hour:e.target.value})}/></label>
      <label>Múi giờ<select value={cfg.zone} onChange={e=>set({...cfg,zone:e.target.value})}><option value="Asia/Ho_Chi_Minh">Việt Nam (UTC+7)</option><option>UTC</option></select></label>
      <label>Số bản tự động giữ lại<input type="number" min={1} max={365} value={cfg.keep||''} onChange={e=>set({...cfg,keep:Number(e.target.value)})}/></label>
    </div>
    <div className="trade-presets">
      <button className="primary-button" disabled={!edit||!cfg.hour||cfg.keep<1||cfg.keep>365||!Number.isInteger(cfg.keep)} onClick={()=>ask('schedule')}>Lưu lịch</button>
      <button className="secondary-button" disabled={!h.ready||h.items.some(x=>['queued','running'].includes(x.status))} onClick={()=>ask('run')}>Sao lưu ngay</button>
    </div>
    {notice&&<p role="status">{notice}</p>}
    <h3>Lịch sử sao lưu</h3>
    <small>Tệp mã hóa chứa dữ liệu toàn hệ thống. Khóa được giữ riêng. Kiểm tra tệp chưa bao gồm phục hồi thử.</small>
    {!h.items.length && <p>Chưa có bản sao lưu.</p>}
    {h.items.map((x,i)=><article key={x.id??i}>
      <div><strong>{sources[x.source]} · {time(x.started)}</strong><small>{x.source==='PreUpdate'?'Chỉ cơ sở dữ liệu':'Cơ sở dữ liệu và ảnh tiếp nhận'} · {size(x.bytes)} · {x.actor}</small></div>
      <div>{status[x.status]} · {stages[x.stage]} {time(x.ended)}</div>
      {x.driveVerified && <small>Google Drive · Đã đối chiếu SHA-256 lúc {time(x.driveVerified)}</small>}
      {x.drivePending && <small>Google Drive · Chờ tải lên và kiểm tra</small>}
      {x.status==='failed'&&<p role="alert">BACKUP_{x.stage} · Kiểm tra {stages[x.stage]?.toLowerCase()} và nhật ký máy chủ trước khi thử lại.</p>}
      {x.status==='ready'&&x.id&&<><button className="secondary-button" onClick={()=>ask(x.id!)}>Tải về máy</button><small>SHA-256 · {x.sha}</small></>}
    </article>)}
    <dialog ref={dialog} className="excel-dialog" aria-labelledby="backup-title" onCancel={e=>{if(busy)e.preventDefault()}} onClose={()=>{if(input.current)input.current.value=''}}>
      <form aria-busy={busy} onSubmit={e=>{e.preventDefault();void submit()}}>
        <h3 id="backup-title">{action==='run'?'Sao lưu ngay':action==='schedule'?'Lưu lịch':'Tải bản sao lưu'}</h3>
        {file&&<div style={{overflowWrap:'anywhere'}}>
          <strong>MTL_{file.id?.replaceAll('-','')}.mtlb</strong>
          <small>{sources[file.source]} · {time(file.started)} · {size(file.bytes)}</small>
          <small>Cơ sở dữ liệu và ảnh tiếp nhận</small>
        </div>}
        <label>Mật khẩu tài khoản quản trị<input ref={input} required type="password" autoComplete="current-password" disabled={busy}/></label>
        <small>Dùng mật khẩu đăng nhập MTL của <strong>{user?.email}</strong>. Khóa giải mã chỉ dùng khi phục hồi.</small>
        {error&&<p role="alert">{error}</p>}
        <button className="primary-button" disabled={busy}>{busy?'Đang xử lý…':action==='run'?'Sao lưu ngay':action==='schedule'?'Lưu lịch':'Xác nhận tải xuống'}</button>
        <button type="button" disabled={busy} className="secondary-button" onClick={()=>dialog.current?.close()}>Hủy</button>
      </form>
    </dialog>
  </section>
}
