import { useEffect, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Mic, Printer, Square, X, Laptop, ChevronRight } from 'lucide-react'
import { api, apiFetch } from '../lib/api'
import type { SalesInvoiceDetails } from '../types'
import { StoreInvoice } from './StorePrint'
import { ZaloKeyboardGuide } from './ZaloKeyboardGuide'
import './voice.css'

import { useVoice } from './useVoice'
type Quote={serviceTypeId:string;name:string;amount:number|null}
const formatPrice=(n:number)=>n.toLocaleString('vi-VN')+' ₫'
type Machine={services?:Quote[];id:string;model:string;issue:string;accessories:string;condition:string;suggestion?:string;serial?:string}
export type IntakeDraft={printCode?:string;newCustomer?:boolean;id:string;version:string;name:string;phone:string;customerId?:string;state:string;questions:string[]
  appointment?:string;defaultDate:boolean;text:string;devices:Machine[]}
type Receipt={invoiceId:string;number:string;printId?:string;status:string}
type Props={saved:(invoice:SalesInvoiceDetails)=>void;phone:string;open:boolean;toggle:(open:boolean)=>void;apply:(d:IntakeDraft)=>Promise<void>;finish:(id:string)=>Promise<void>}
const status:Record<string,string>={Saved:'Chưa in',PrintPending:'Đang chờ trạm in',Printing:'Đang gửi lệnh in',queued:'Đã xếp hàng in',
  claimed:'Trạm đã nhận',spooled:'Đã chuyển vào hàng đợi Windows',expired:'Lệnh đã hết hạn',failed:'Chưa in · Kiểm tra trạm và quyền in',
  unknown:'Chưa rõ kết quả · Kiểm tra máy trước khi in lại'}
function localTime(value?:string){return value?new Date(Date.parse(value)+7*3600000).toISOString().slice(0,16):''}
function printActive(s:string){return ['PrintPending','Printing','queued','claimed'].includes(s)}
export function VoicePanel({phone,open,toggle,apply,finish,saved:onSaved}:Props) {
  const [pair,code]=useState<{code:string;expires:string}>()
  const {data:f,refetch:refreshLink}=useVoice(true,open&&!!pair)
  useEffect(()=>{
    if(!pair)return
    const id=window.setTimeout(()=>code(undefined),Math.max(0,Date.parse(pair.expires)-Date.now()))
    return ()=>window.clearTimeout(id)
  },[pair])
  const [reference,ref]=useState(phone)
  const [lookup,find]=useState('')
  const [text,write]=useState('')
  const [busy,wait]=useState('')
  const [command,setCommand]=useState('')
  const [error,warn]=useState('')
  const [seconds,tick]=useState<number>()
  const [audio,play]=useState('')
  const [draft,set]=useState<IntakeDraft>()
  const [saved,save]=useState<Receipt>()
  const [editing,edit]=useState(false)
  useEffect(()=>{
    if(!saved)return
    void api.get<SalesInvoiceDetails>('/api/sales/'+saved.invoiceId).then(onSaved).catch(()=>{})
  },[saved,onSaved])
  const [reviewed,check]=useState(false)
  const [preview,show]=useState(false)
  const [uncertain,lock]=useState(false)
  const recorder=useRef<MediaRecorder|null>(null)
  const generation=useRef(0)
  const recording=seconds!==undefined
  const link=new URLSearchParams(location.hash.split('?')[1]).get('voice')
  const linked=link && /^[a-f\d-]{36}$/i.test(link)?link:null
  const job=useQuery({queryKey:['voice-job',saved?.printId],enabled:!!saved?.printId,
    queryFn:async()=>{
      if(!saved||!draft)return 'unknown'
      const item=await api.get<Receipt>('/api/voice/drafts/'+draft.id)
      if(['queued','claimed'].includes(item.status))return (await api.get<{status:string}>('/api/print/jobs/'+item.printId)).status
      return item.status
    },refetchInterval:q=>!q.state.error && printActive(q.state.data??'Printing')?1500:false,gcTime:0,retry:1})
  function cancel() {
    generation.current++
    const r=recorder.current
    recorder.current=null
    if(r?.state==='recording')r.stop()
    r?.stream.getTracks().forEach(t=>t.stop())
    tick(undefined)
  }
  useEffect(()=>{
    function interrupt(){if(document.hidden){generation.current++;if(recorder.current){cancel();warn('Đã ngừng micro khi rời màn hình.')}}}
    document.addEventListener('visibilitychange',interrupt)
    return ()=>{document.removeEventListener('visibilitychange',interrupt);cancel()}
  },[])
  useEffect(()=>()=>{if(audio)URL.revokeObjectURL(audio)},[audio])
  async function run(task:()=>Promise<void>,label='Đang xử lý…') {
    warn('');wait(label)
    try{await task()}catch(e){warn(e instanceof Error?e.message:'Kiểm tra kết nối và thử lại.')}
    finally{wait('')}
  }
  async function analyze(value:string,id=crypto.randomUUID()) {
    wait('Đang điền phiếu…')
    const d=await api.post<IntakeDraft>('/api/voice/analyze',{requestId:id,text:value,customer:reference})
    set(d);find('');setCommand('');check(false);edit(d.state!=='review')
  }
  async function start(printing=false){
    const key=++generation.current
    if(!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder)throw Error('Cần HTTPS và trình duyệt hỗ trợ micro. Có thể nhập chữ ở dưới.')
    let stream:MediaStream
    try{stream=await navigator.mediaDevices.getUserMedia({audio:true})}
    catch{throw Error('Không mở được micro. Hãy cấp quyền hoặc nhập chữ.')}
    const stopTracks=()=>stream.getTracks().forEach(t=>t.stop())
    if(generation.current!==key||document.hidden){stopTracks();return}
    try{
      const mimeType=['audio/mp4','audio/webm;codecs=opus','audio/webm','audio/ogg;codecs=opus'].find(t=>MediaRecorder.isTypeSupported(t))
      const r=new MediaRecorder(stream,mimeType?{mimeType}:undefined)
      const chunks:Blob[]=[]
      recorder.current=r
      const at=Date.now()
      r.ondataavailable=e=>{if(e.data.size)chunks.push(e.data)}
      r.onerror=()=>{cancel();warn('Ghi âm bị gián đoạn. Nhập tay hoặc thử lại.')}
      const timer=window.setInterval(()=>{
        if(recorder.current!==r){window.clearInterval(timer);return}
        const elapsed=Math.floor((Date.now()-at)/1000)
        tick(elapsed)
        if(elapsed>=(printing?Math.min(f?.maxSeconds??60,10):f?.maxSeconds??60)-1 && r.state==='recording')r.stop()
      },200)
      r.onstop=()=>{
        window.clearInterval(timer);stopTracks()
        if(recorder.current!==r||generation.current!==key)return
        recorder.current=null;tick(undefined)
        const file=new Blob(chunks,{type:r.mimeType})
        play(URL.createObjectURL(file))
        void run(async()=>{
          if(file.size>8388608||!file.size)throw Error('Tệp rỗng hoặc quá 8 MiB.')
          const body=new FormData(),id=crypto.randomUUID()
          body.append('file',file,'voice.'+(file.type.includes('mp4')?'m4a':file.type.includes('ogg')?'ogg':'webm'))
          body.append('requestId',id)
          const result=await apiFetch<{text:string}>('/api/voice/speech',{method:'POST',body})
          if(generation.current!==key)return
          if(printing){
            if(!result.text.trim())throw Error('Chưa nghe rõ lệnh in.')
            return confirm(true,result.text,true)
          }
          write(result.text)
          await analyze(result.text,id)
        },'Đang chuyển giọng nói thành chữ…')
      }
      r.start();tick(0)
    } catch{cancel();stopTracks();throw Error('Không ghi được với định dạng này. Nhập tay để tiếp tục.')}
  }
  async function take(){
    const d=await api.get<IntakeDraft|Receipt>('/api/voice/drafts/'+linked)
    if('invoiceId' in d){await finish(d.invoiceId);return}
    set(await api.post<IntakeDraft>('/api/voice/drafts/'+d.id+'/take',d.version));write(d.text);edit(d.state!=='review');check(false)
  }
  async function confirm(print:boolean,printCommand?:string,spoken=false){
    if(!draft||!f)return
    lock(true)
    try{
      const result=await api.post<Receipt>('/api/voice/confirm',{...draft,reviewed,print:print&&f.directPrint,printCommand,spoken})
      save(result);show(print&&!f.directPrint)
    }catch(e){
      const result=await api.get<Receipt|IntakeDraft>('/api/voice/drafts/'+draft.id)
      if('invoiceId' in result)save(result)
      else{lock(false);throw e}
    }
  }
  async function release(transfer=false){
    if(transfer&&draft)await apply(draft)
    else if(draft)await api.post('/api/voice/drafts/'+draft.id+'/cancel',draft.version)
    set(undefined);toggle(false);warn('')
  }
  if(!f)return null
  if(!open)return f.pwa||f.zaloText||f.zaloVoice?<button type="button" className="ri-outline" onClick={()=>{ref(phone);toggle(true)}}><Mic size={18}/> Nhận máy bằng giọng nói</button>:null
  const prices=draft?.devices.flatMap(m=>m.services??[])??[]
  const missing=prices.some(p=>p.amount===null)
  const cost=missing?'Cần bổ sung giá':prices.length?'Dự kiến '+formatPrice(prices.reduce((sum,p)=>sum+(p.amount??0),0)):'Chưa báo giá'
  const canSave=!missing&&!lookup.trim()&&draft&&draft.state!=='finance_review' && draft.devices.length>0 && draft.appointment && draft.name && draft.phone &&
    (draft.state==='review'||reviewed)&&draft.devices.every(m=>m.model.trim()&&m.issue.trim())
  const state=job.isError?'unknown':job.data??saved?.status??''
  return <section className="voice-box">
    <div className="voice-row"><strong><Mic size={17}/> MTL AI · NHẬN MÁY</strong>
      {!saved&&!uncertain&&<button type="button" disabled={!!busy||recording} aria-label="Quay lại nhập tay" onClick={()=>{if(!draft||window.confirm('Hủy nháp AI và quay lại nhập tay?'))void run(()=>release())}}><X size={19}/></button>}</div>
    {saved?<><h2>Đã lưu {saved.number}</h2><p role="status">{status[state]??status.unknown}</p>
      {!printActive(state)&&state!=='spooled'&&<button disabled={!!busy} onClick={()=>show(true)}>Xem trước bill 80 mm</button>}
      <button className="accent" disabled={!!busy} onClick={()=>void run(()=>finish(saved.invoiceId))}>Xem phiếu</button>
      {preview&&<StoreInvoice invoiceId={saved.invoiceId} mode="store-bill" onClose={()=>show(false)}/>}</>
    :!draft?<>{linked&&<button className="accent" disabled={!!busy||recording} onClick={()=>void run(take)}>Tiếp tục nháp Zalo trên PWA</button>}
      {f.pwa&&f.hasKey?<><label>SĐT hoặc mã KH riêng<input value={reference} placeholder="Có thể bổ sung sau" disabled={!!busy||recording} onChange={e=>ref(e.target.value)}/></label>
        <p>Đọc từng số điện thoại, thêm tên nếu là khách mới. Nói từng máy, lỗi, phụ kiện, dịch vụ và giá, ví dụ “Dell 5490, vệ sinh 150 nghìn, thay loa 350 nghìn”. Âm thanh gửi tới OpenAI. Không đọc mật khẩu hoặc CCCD.</p>
        {recording?<div className="voice-row"><button onClick={cancel}>Hủy</button><button className="accent" onClick={()=>recorder.current?.stop()}><Square size={16}/> Dừng · {seconds}s</button></div>
        :<button className="accent record" disabled={!!busy} onClick={()=>void run(start,'Đang mở micro…')}><Mic size={22}/> Ghi âm · {f.maxSeconds} giây</button>}
        <label>Hoặc nhập mô tả<textarea rows={4} disabled={!!busy||recording} value={text} maxLength={3500} placeholder="Dell 5490 mất nguồn, có sạc, vỏ xước. Hẹn mai 16 giờ." onChange={e=>write(e.target.value)}/></label>
        <button disabled={!text.trim()||!!busy||recording} onClick={()=>void run(()=>analyze(text))}>Điền phiếu <ChevronRight size={17}/></button>
      </>:!f.hasKey?<p>Quản trị viên cần cấu hình khóa OpenAI.</p>:null}
      {(f.zaloText||f.zaloVoice)&&<article className="zalo-keyboard">
        <strong>Nhận máy qua nhóm Zalo</strong>
        <p>{f.linked==='Active'?'Đã liên kết.':
          f.linked==='Pending'?'Đang chờ quản trị viên duyệt liên kết.':'Liên kết tài khoản nhân viên bên dưới trước khi gửi.'}</p>
        {f.zaloVoice&&<p>Chọn Bot trong danh sách @ và gửi <b>NHẬN</b>. Trong 100 giây, trả lời tin của Bot bằng ghi âm tối đa {f.maxSeconds} giây. Kiểm tra nháp. {f.directPrint?'Để lưu và in, trả lời bằng thoại “Xác nhận in” kèm mã trong 100 giây hoặc gõ IN kèm mã trong 5 phút. ':''}Gõ LƯU kèm mã để chỉ lưu.</p>}
        {f.zaloText&&<ZaloKeyboardGuide directPrint={f.directPrint}/>}
      </article>}
      {(f.zaloText||f.zaloVoice)&&<details><summary>Liên kết nhân viên Zalo</summary>
        {f.linked==='Active'?'Đã liên kết':f.linked==='Pending'?'Chờ quản trị viên duyệt':pair?<div>
          <p>Gõ @ và chọn <b>{f.botName||'Bot'}</b> trong danh sách Zalo để tên hiện màu xanh. Sau đó gửi kèm lệnh sau.</p>
          <strong>LIÊN KẾT {pair.code}</strong>
          <p>Mã chỉ dùng một lần, hết hạn lúc {new Date(pair.expires).toLocaleTimeString('vi-VN')}. Đang chờ Bot nhận lệnh.</p>
        </div>:<button disabled={!!busy||recording} onClick={()=>void run(async()=>code(await api.post<{code:string;expires:string}>('/api/voice/link',{})))}>Lấy mã liên kết</button>}
        {f.linked!=='Active'&&<button type="button" onClick={()=>void refreshLink()}>Kiểm tra liên kết</button>}
      </details>}
      <button disabled={!!busy||recording} onClick={()=>toggle(false)}>Nhập tay</button>
    </>:<>
      <p className="voice-note">{draft.customerId?'Khách cũ':draft.newCustomer?'Khách mới · Tạo khi lưu':'Kiểm tra khách'} · {cost} · Chưa thu</p>
      {draft.questions.length>0&&editing&&<p>{draft.questions.join(' ')}</p>}
      {!editing?<article>
        <div className="voice-row"><strong>{draft.name}</strong><b>{draft.phone}</b></div>
        {draft.devices.map((m,i)=><article key={m.id}>
          <strong><Laptop size={18}/> {i+1} · {m.model}</strong>
          <span>{m.issue}</span>
          {m.services?.map(s=><div className="voice-row" key={s.serviceTypeId}><span>{s.name}</span><b>{s.amount===null?'Chưa có giá':formatPrice(s.amount)}</b></div>)}
          <p>{m.accessories||'Chưa ghi nhận phụ kiện'}{m.condition?' · '+m.condition:''}</p>
        </article>)}
        <div className="voice-row"><span>Hẹn trả {draft.defaultDate?'mặc định':''}</span><strong>{draft.appointment&&new Date(draft.appointment).toLocaleString('vi-VN',{timeZone:'Asia/Ho_Chi_Minh',dateStyle:'short',timeStyle:'short'})}</strong></div>
        <div className="voice-row"><details><summary>Đọc lại mô tả</summary><p>{text||draft.text}</p></details>
          <button disabled={!!busy||uncertain||recording} onClick={()=>edit(true)}>Sửa thông tin</button></div>
      </article>:<fieldset disabled={!!busy||uncertain}>
        <div className="voice-row">
          <label style={{flex:1}}>Tra hồ sơ<input value={lookup} placeholder="Mã KH / SĐT" onChange={e=>find(e.target.value)}/></label>
          <button style={{alignSelf:'end'}} disabled={!lookup.trim()} onClick={()=>void run(async()=>{
            const next=await api.post<IntakeDraft>('/api/voice/drafts/'+draft.id+'/customer',{version:draft.version,reference:lookup})
            set({...next,devices:draft.devices,appointment:draft.appointment,defaultDate:draft.defaultDate})
            find('');check(false)
          })}>Chọn khách</button>
        </div>
        <label>Tên khách<input readOnly={!!draft.customerId} value={draft.name} onChange={e=>set({...draft,name:e.target.value})}/></label>
        <label>Điện thoại<input type="tel" readOnly={!!draft.customerId} value={draft.phone} onChange={e=>set({...draft,phone:e.target.value})}/></label>
        {draft.devices.map((m,i)=><article key={m.id}>
          <strong><Laptop size={18}/> Máy {i+1}</strong>
          {(['model','issue','accessories','condition'] as const).map((k,j)=><label key={k}>{['Tên máy','Lỗi / yêu cầu','Phụ kiện','Ngoại trạng'][j]}
            <input value={m[k]} onChange={e=>set({...draft,devices:draft.devices.map(v=>v===m?{...v,[k]:e.target.value}:v)})}/>
            {k==='model'&&m.suggestion&&<small>Gợi ý cần kiểm tra · {m.suggestion}</small>}</label>)}
          {m.services?.map(s=><label key={s.serviceTypeId}>{s.name} (₫)
            <input inputMode="numeric" value={s.amount?.toString()??''} placeholder="Nhập giá dịch vụ"
              readOnly={!draft.questions.includes('Máy '+(i+1)+' · '+s.name+' bao nhiêu tiền?')}
              onChange={e=>{
                const raw=e.target.value.replace(/[., ]/g,'')
                if(!/^\d{0,9}$/.test(raw))return
                check(false)
                set({...draft,devices:draft.devices.map(v=>v===m?{...m,services:m.services?.map(l=>s===l?{...s,amount:raw===''?null:Number(raw)}:l)}:v)})
              }}/>
          </label>)}
        </article>)}
        <label>Hẹn trả · giờ Việt Nam {draft.defaultDate?'(mặc định)':''}<input type="datetime-local" value={localTime(draft.appointment)} onChange={e=>set({...draft,appointment:e.target.value?e.target.value+':00+07:00':undefined,defaultDate:false})}/></label>
        <details><summary>Đọc lại mô tả</summary><p>{text||draft.text}</p></details>
        {draft.state==='clarify'&&<label className="voice-row"><input type="checkbox" checked={reviewed} onChange={e=>check(e.target.checked)}/> Đã kiểm tra khách, máy, giá dịch vụ và ngày hẹn</label>}
        {canSave&&<button onClick={()=>edit(false)}>Xem tóm tắt</button>}
      </fieldset>}
      {recording?<div className="voice-row"><button onClick={cancel}>Hủy ghi âm</button>
        <button className="accent" onClick={()=>recorder.current?.stop()}>Dừng · {seconds}s</button></div>:uncertain&&!busy?<button onClick={()=>void run(async()=>{
          const result=await api.get<Receipt|IntakeDraft>('/api/voice/drafts/'+draft.id)
          if('invoiceId' in result)save(result);else lock(false)
        })}>Kiểm tra kết quả lưu</button>:<>
        {canSave&&!editing&&f.directPrint&&draft.printCode&&<article>
          <strong>Xác nhận in {draft.printCode}</strong>
          <p>Đọc đúng lệnh trên và từng chữ số để tạo phiếu, in bill 80 mm.</p>
          <button disabled={!!busy} onClick={()=>void run(()=>start(true),'Đang mở micro…')}><Mic size={18}/> Nói lệnh in</button>
          <div className="voice-row">
            <input aria-label="Lệnh in" style={{minWidth:0,flex:1}} value={command} placeholder={'IN '+draft.printCode} onChange={e=>setCommand(e.target.value)}/>
            <button disabled={!!busy||command.trim().toUpperCase()!=='IN '+draft.printCode} onClick={()=>void run(()=>confirm(true,command),'Đang lưu và in…')}>Gửi</button>
          </div>
        </article>}
        {draft.state!=='finance_review'&&<>
          <button className="accent" disabled={!canSave||!!busy} onClick={()=>void run(()=>confirm(true),'Đang lưu phiếu…')}><Printer size={18}/>{f.directPrint?'Lưu và in bill':'Lưu và xem trước bill'}</button>
          <button disabled={!canSave||!!busy} onClick={()=>void run(()=>confirm(false),'Đang lưu phiếu…')}>Lưu không in</button></>}
        <button disabled={!!busy||!!lookup.trim()} onClick={()=>void run(()=>release(true))}>Bổ sung ảnh · Mở phiếu 5 bước</button>
        <button disabled={!!busy} onClick={()=>void run(async()=>{await api.post('/api/voice/drafts/'+draft.id+'/cancel',draft.version);set(undefined)})}>Sửa mô tả hoặc đổi khách</button>
      </>}
    </>}
    {audio&&!saved&&<audio controls src={audio}/>}
    {busy&&<p role="status">{busy}</p>}
    {error&&<p role="alert">{error}</p>}
  </section>
}
