import { useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { KeyRound, Mic } from 'lucide-react'
import { api, apiFetch } from '../lib/api'
import { ZaloKeyboardGuide } from './ZaloKeyboardGuide'
import './voice.css'

type Options={phoneOcr?:boolean;pwa:boolean;zaloText:boolean;zaloVoice:boolean;directPrint:boolean;hints:boolean;speech:string;extract:string;
  maxSeconds:number;budget:number;perMinute:number;perMillionIn:number;perMillionOut:number}
type Config={options:Options;awaiting:number;group?:string|null;hasKey:boolean;hasSavedKey:boolean;hasServerKey:boolean;hasCdn:boolean;spent:number;warning:boolean;
  tests:{state:string;model:string;elapsedMs:number}[]
  links:{id:string;version:string;tag:string;fullName:string;state:string}[]
  usage:{day:string;channel:string;model:string;calls:number;cost:number;seconds:number;input:number;output:number;held:number}[]}
type Test={totalMs:number;speechMs:number;cost:number;devices:{model:string;issue:string}[]}
export function VoiceSettings({dirty}:{dirty:(value:boolean)=>void}){
  const q=useQuery({queryKey:['voice-settings'],queryFn:()=>api.get<Config>('/api/voice/settings'),retry:false,gcTime:0,
    refetchInterval:q=>q.state.data?.awaiting&&!q.state.error?5000:false})
  const client=useQueryClient()
  const key=useRef<HTMLInputElement>(null)
  const [entered,setEntered]=useState(false)
  const [keyBusy,setKeyBusy]=useState(false)
  const [keyMessage,setKeyMessage]=useState('')
  const [keyError,setKeyError]=useState('')
  const [form,change]=useState<Options>()
  const [file,pick]=useState<File>()
  const [busy,wait]=useState(false)
  const [message,tell]=useState('')
  const [error,warn]=useState('')
  const data=q.data
  if(!data)return <p>{q.error?.message??'Đang tải cấu hình AI…'}</p>
  const o=form??data.options
  function update(p:Partial<Options>){change({...o,...p});dirty(true);tell('')}
  async function run(fn:()=>Promise<string>){
    wait(true);tell('');warn('')
    try{tell(await fn())}catch(e){warn(e instanceof Error?e.message:'Không thể kiểm tra.')}
    finally{await q.refetch();wait(false)}
  }
  async function updateKey(remove=false){
    if(!data||!key.current||keyBusy)return
    const apiKey=key.current.value.trim()
    if(!remove&&!apiKey)return
    if(remove&&!window.confirm(data.hasServerKey
      ?'Gỡ khóa của công ty và chuyển về khóa máy chủ?'
      :'Gỡ khóa của công ty? Các kênh AI sẽ không xử lý được yêu cầu cho đến khi có khóa mới.'))return
    if(!remove&&data.hasKey&&!window.confirm('Dùng khóa mới cho Web, PWA và Zalo của công ty này?'))return
    key.current.value=''
    dirty(!!form);setEntered(false);setKeyBusy(true);setKeyMessage('');setKeyError('');tell('');warn('')
    try{
      if(remove)await api.delete('/api/voice/key')
      else await api.put('/api/voice/key',{apiKey})
      setKeyMessage(remove?'Đã gỡ khóa khỏi MTL. Để thu hồi khóa, hãy vào OpenAI.':
        'Đã xác thực và lưu khóa. Nhấn Kiểm tra kết nối để kiểm tra hai model.')
      await Promise.all([q.refetch(),client.invalidateQueries({queryKey:['voice-features']})])
    }catch(e){setKeyError(e instanceof Error?e.message:'Không cập nhật được khóa.')}
    finally{setKeyBusy(false)}
  }
  return <section className="voice-box voice-settings">
    <h2><Mic size={22}/> Nhận máy bằng giọng nói</h2>
    <fieldset disabled={busy||keyBusy}>
      <article className="voice-key">
        <div className="voice-row">
          <strong><KeyRound size={18}/> OpenAI API Key</strong>
          <small>{data.hasSavedKey?'Đang dùng khóa công ty':data.hasServerKey?'Đang dùng khóa máy chủ':'Chưa có khóa'}</small>
        </div>
        <label>{data.hasKey?'Thay khóa API':'Nhập khóa API'}
          <input ref={key} type="password" autoComplete="new-password" spellCheck={false} autoCapitalize="none"
            maxLength={512} placeholder="sk-…" onChange={e=>{dirty(!!form||!!e.target.value.trim());setEntered(!!e.target.value.trim());setKeyError('');setKeyMessage('')}}/>
        </label>
        <p>Khóa được mã hóa trên máy chủ và dùng chung cho nhận máy trên Web, PWA và Zalo. MTL không hiển thị lại khóa.</p>
        <div className="voice-row">
          <button type="button" className="accent" disabled={!entered} onClick={()=>void updateKey()}>Kiểm tra và lưu khóa</button>
          {data.hasSavedKey&&<button type="button" onClick={()=>void updateKey(true)}>Gỡ khóa</button>}
          <a target="_blank" rel="noreferrer" href="https://platform.openai.com/api-keys">Tạo khóa tại OpenAI ↗</a>
        </div>
        {keyBusy&&<p role="status">Đang cập nhật khóa…</p>}
        {keyMessage&&<p role="status">{keyMessage}</p>}
        {keyError&&<p role="alert">{keyError}</p>}
      </article>
    </fieldset>
    <fieldset disabled={busy||keyBusy||entered}>
      <strong>Kênh tiếp nhận</strong>
      <div className="voice-grid">
        {(['pwa','zaloText','zaloVoice','directPrint','hints'] as const).map((k,i)=><label key={k} className="voice-row">
          <input type="checkbox" checked={o[k]} onChange={e=>update({[k]:e.target.checked})}/>
          {['Ghi âm và nhập chữ trên PWA/Web','Nhận chữ Zalo','Nhận thoại Zalo','Cho phép in trực tiếp sau xác nhận','Gợi ý tiếng Việt và thuật ngữ'][i]}</label>)}
      </div>
      <label className="voice-row"><input type="checkbox" checked={!!o.phoneOcr}
        onChange={e=>update({phoneOcr:e.target.checked})}/>Đọc SĐT viết tay bằng OpenAI</label>
      <p>Chỉ gửi vùng ảnh nhân viên đã chọn và đồng ý gửi. Dùng model phân tích có hỗ trợ ảnh và ngân sách AI chung.</p>
      <article className="zalo-keyboard">
        <strong>Micro bàn phím Zalo</strong>
        <p>{data.group?'Nhóm nhận tin · '+data.group:'Kiểm tra kết nối nhóm và bật thông báo trong Cấu hình → Zalo Bot.'}</p>
        <p>Nhân viên đọc vào bàn phím và gửi chữ. OpenAI chỉ phân tích phiếu, không tính phí chép lời.</p>
        {o.zaloText&&!o.zaloVoice
          ?<b>{form?'Đã chọn nhận chữ, không nhận tệp thoại':'Đang nhận chữ, không nhận tệp thoại'}</b>
          :<button type="button" onClick={()=>update({zaloText:true,zaloVoice:false})}>{o.zaloVoice?'Tắt nhận thoại, chỉ nhận chữ':'Bật nhận chữ trên Zalo'}</button>}
        {form&&<small>Nhấn Lưu cấu hình để áp dụng. Quyền in trực tiếp được chọn riêng.</small>}
        {o.zaloVoice&&!data.hasCdn&&<p role="alert">Muốn nhận tệp thoại, cần cấu hình VOICE_CDN_HOSTS trên máy chủ.</p>}
        <ZaloKeyboardGuide directPrint={o.directPrint}/>
      </article>
      <div className="voice-grid">
        {(['speech','extract'] as const).map((k,i)=>{
          const test=data.tests.find(t=>t.model===o[k])
          return <label key={k}>{i?'Phân tích phiếu':'Chép lời'}
            <select value={o[k]} onChange={e=>update({[k]:e.target.value})}>
              {(i?['gpt-6-luna','gpt-4.1-mini','gpt-4.1-nano','gpt-5-mini']:['gpt-transcribe','gpt-4o-mini-transcribe','gpt-4o-transcribe']).map(m=><option key={m}>{m}</option>)}
            </select>
            <small>{test?(test.state==='OK'?'Đã thử thành công':'Cần kiểm tra')+' · '+test.elapsedMs+' ms':'Chưa thử tháng này'}</small>
          </label>
        })}
        {(['maxSeconds','budget','perMinute','perMillionIn','perMillionOut'] as const).map((k,i)=><label key={k}>
          {['Thời lượng tối đa (5–60 giây)','Ngân sách tháng (USD)','USD / phút chép lời','USD / triệu token đầu vào','USD / triệu token đầu ra'][i]}
          <input type="number" min={0} step={i?'any':1} value={o[k]} onChange={e=>update({[k]:Number(e.target.value)})}/>
        </label>)}
      </div>
      <p>Kiểm tra đơn giá theo model trước khi bật. Mức 0 USD khóa yêu cầu có phí. Tắt in trực tiếp để xem trước bill.</p>
      <div className="voice-row">
        <button className="accent" disabled={!form} onClick={()=>void run(async()=>{
          await api.put('/api/voice/settings',o);change(undefined);dirty(false)
          await client.invalidateQueries({queryKey:['voice-features']})
          return 'Đã lưu cấu hình. Nhận thoại Zalo '+(o.zaloVoice?'đang bật.':'đang tắt.')
        })}>Lưu cấu hình</button>
        <button disabled={!!form||!data.hasKey} onClick={()=>void run(async()=>{
          const r=await api.post<{speech:string;extract:string}>('/api/voice/check',{})
          return 'Quyền truy cập model chép lời · '+r.speech+' / Phân tích · '+r.extract+'. Chưa thử chép âm thanh.'
        })}>Kiểm tra kết nối</button>
      </div>
      <article><strong>Thử nhận dạng có tính phí</strong>
        <p>Chọn đoạn ghi âm giả, tối đa 8 MiB. Không tạo phiếu, gửi Zalo hay in.</p>
        <input type="file" accept="audio/*,video/mp4,video/webm" aria-label="Đoạn ghi âm giả" onChange={e=>pick(e.target.files?.[0])}/>
        <button disabled={!file||!!form||!data.hasKey} onClick={()=>{
          if(!file||!window.confirm('Gửi tệp giả đến OpenAI và trừ chi phí API thật?'))return
          void run(async()=>{
            const body=new FormData()
            body.append('requestId',crypto.randomUUID());body.append('file',file);body.append('confirmed','true')
            const r=await apiFetch<Test>('/api/voice/test',{method:'POST',body})
            return 'Chép lời '+r.speechMs+' ms · Tổng '+r.totalMs+' ms · $'+r.cost.toFixed(6)+' · '+r.devices.map(m=>m.model+' '+m.issue).join(' / ')
          })
        }}>Thử nhận dạng</button>
      </article>
      {busy&&<p role="status">Đang xử lý…</p>}{message&&<p className="voice-note" role="status">{message}</p>}{error&&<p role="alert">{error}</p>}
      <article><strong>Nhân viên Zalo</strong>
        <p>Nhân viên lấy mã ở màn hình nhận máy. Trong nhóm, gõ @, chọn đúng Bot để tên hiện màu xanh rồi nhập LIÊN KẾT kèm mã. Đối chiếu người gửi trước khi duyệt.</p>
        {data.awaiting>0?<p role="status">Có {data.awaiting} mã đang chờ Bot nhận lệnh. Mã hết hạn sau 5 phút.</p>
          :!data.links.length&&<p>Chưa có yêu cầu liên kết. Nếu mã đã hết hạn, hãy lấy mã mới và gửi lại.</p>}
        {data.links.map(l=><div key={l.id} className="voice-row"><span>{l.fullName} · {l.tag} · {l.state==='Pending'?'Chờ duyệt':'Đã duyệt'}</span>
          {['approve','revoke'].map((action,i)=>!i&&l.state!=='Pending'?null:<button key={action} onClick={()=>{
            if(window.confirm((i?'Thu hồi ':'Xác nhận đã đối chiếu và duyệt ')+l.fullName+'?'))void run(async()=>{
              await api.post('/api/voice/links/'+l.id+'/'+action,l.version)
              return 'Đã cập nhật liên kết.'
            })
          }}>{i?'Thu hồi':'Duyệt'}</button>)}</div>)}
        <button onClick={()=>void q.refetch()}>Làm mới</button>
      </article>
    </fieldset>
    <article><strong>Chi phí tháng này · {data.spent.toFixed(6)} / {data.options.budget} USD</strong>
      <progress value={data.spent} max={data.options.budget||1}/>
      <p>Ước tính nội bộ gồm cả khoản giữ chỗ, theo giờ Việt Nam. Số dư thực tế nằm trong OpenAI Billing.</p>
      {data.warning&&<p role="alert">Đã đạt ít nhất 80% ngân sách.</p>}
      {data.usage.map(r=><div key={r.day+r.channel+r.model}><strong>{r.day} · {r.channel} · {r.model}</strong>
        <p>{r.calls} lượt · {r.seconds?r.seconds+' giây':r.input+' vào / '+r.output+' ra'} · {r.cost.toFixed(6)} USD · {r.held} giữ chỗ</p></div>)}
    </article>
  </section>
}
