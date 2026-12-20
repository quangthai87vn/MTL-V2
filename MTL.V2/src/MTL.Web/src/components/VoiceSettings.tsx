import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Mic } from 'lucide-react'
import { api, apiFetch } from '../lib/api'
import './voice.css'

type Options={pwa:boolean;zaloText:boolean;zaloVoice:boolean;directPrint:boolean;hints:boolean;speech:string;extract:string;
  maxSeconds:number;budget:number;perMinute:number;perMillionIn:number;perMillionOut:number}
type Config={options:Options;hasKey:boolean;hasCdn:boolean;spent:number;warning:boolean;
  tests:{state:string;model:string;elapsedMs:number}[]
  links:{id:string;version:string;tag:string;fullName:string;state:string}[]
  usage:{day:string;channel:string;model:string;calls:number;cost:number;seconds:number;input:number;output:number;held:number}[]}
type Test={totalMs:number;speechMs:number;cost:number;devices:{model:string;issue:string}[]}
export function VoiceSettings({dirty}:{dirty:(value:boolean)=>void}){
  const q=useQuery({queryKey:['voice-settings'],queryFn:()=>api.get<Config>('/api/voice/settings'),retry:false,gcTime:0})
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
  return <section className="voice-box voice-settings">
    <h2><Mic size={22}/> Nhận máy bằng giọng nói</h2>
    <p>OpenAI · {data.hasKey?'Đã cấu hình khóa trên máy chủ':'Chưa có OPENAI_API_KEY trên máy chủ'}. {data.hasCdn?'Đã cấu hình nguồn thoại Zalo.':'Cần VOICE_CDN_HOSTS để nhận tệp Zalo.'}</p>
    <fieldset disabled={busy}>
      <div className="voice-grid">
        {(['pwa','zaloText','zaloVoice','directPrint','hints'] as const).map((k,i)=><label key={k} className="voice-row">
          <input type="checkbox" checked={o[k]} onChange={e=>update({[k]:e.target.checked})}/>
          {['Ghi âm và nhập chữ trên PWA/Web','Nhận chữ Zalo','Nhận thoại Zalo','Cho phép in trực tiếp sau xác nhận','Gợi ý tiếng Việt và thuật ngữ'][i]}</label>)}
      </div>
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
          await api.put('/api/voice/settings',o);change(undefined);dirty(false);return 'Đã lưu cấu hình.'
        })}>Lưu cấu hình</button>
        <button disabled={!!form||!data.hasKey} onClick={()=>void run(async()=>{
          const r=await api.post<{speech:string;extract:string}>('/api/voice/check',{})
          return 'Chép lời · '+r.speech+' / Phân tích · '+r.extract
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
        <p>Nhân viên lấy mã trong màn hình nhận máy rồi gửi @Bot LIÊN KẾT kèm mã trong nhóm. Đối chiếu người vừa gửi trước khi duyệt.</p>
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
