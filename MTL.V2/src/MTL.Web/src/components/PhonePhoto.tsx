import { Camera, RotateCw, X } from 'lucide-react'
import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { apiFetch } from '../lib/api'
import { localPhone } from '../lib/customerProfile'
import './billContact.css'

export function PhonePhoto({ use, disabled }: { use:(phone:string)=>void; disabled?:boolean }) {
  const [open, show] = useState(false)
  return <>
    <button className="bill-ocr-trigger" type="button" disabled={disabled} onClick={()=>show(true)}>
      <Camera size={18}/>Quét SĐT từ ảnh
    </button>
    {open && createPortal(<PhotoDialog close={()=>show(false)} accept={value=>{show(false);use(value)}}/>, document.body)}
  </>
}

function PhotoDialog({close,accept}:{close:()=>void;accept:(s:string)=>void}) {
  const dialog=useRef<HTMLDialogElement>(null)
  const video=useRef<HTMLVideoElement>(null)
  const canvas=useRef<HTMLCanvasElement>(null)
  const generation=useRef(0)
  const request=useRef<AbortController | null>(null)
  const [live,camera]=useState(false)
  const [image,setImage]=useState<ImageBitmap>()
  const [error,fail]=useState('')
  const [busy,wait]=useState(false)
  const [numbers,found]=useState<string[]>([])
  const [candidate,edit]=useState('')
  const [angle,rotate]=useState(0)
  const [zoom,scale]=useState(1)
  const [offset,pan]=useState({x:0,y:0})
  const drag=useRef<{x:number;y:number} | null>(null)
  const phone=localPhone(candidate)
  const valid=/^0[35789][0-9]{8}$/.test(phone) && /^\+?[0-9 .()-]+$/.test(candidate)
  function resetResult(){ request.current?.abort(); wait(false); fail(''); edit(''); found([]) }
  function reset(){ generation.current++; resetResult(); setImage(undefined); camera(false); rotate(0);scale(1);pan({x:0,y:0}) }
  async function load(source:File|HTMLVideoElement){
    const id=++generation.current
    resetResult()
    try {
      if(source instanceof File && (source.size>12*1024*1024 || !/^image\/(jpeg|webp|png)$/i.test(source.type)))
        throw new Error('Chọn ảnh JPG, PNG hoặc WebP tối đa 12 MiB.')
      const bitmap=await createImageBitmap(source)
      if(id!==generation.current || !dialog.current?.open){bitmap.close();return}
      if(bitmap.width*bitmap.height>24000000){bitmap.close();throw new Error('Ảnh quá lớn, hãy chọn vùng nhỏ hơn.')}
      camera(false); setImage(bitmap); rotate(0); scale(1);pan({x:0,y:0})
    }catch(e){ if(id===generation.current && dialog.current?.open)fail(e instanceof Error && !(e instanceof DOMException)?e.message:'Không đọc được ảnh. Thử chụp lại hoặc nhập tay.') }
  }
  const pasteImage=useEffectEvent((file:File)=>{void load(file)})
  const cancelPending=useEffectEvent(()=>{generation.current++;request.current?.abort()})
  useEffect(()=>{
    const node=dialog.current!
    node.showModal()
    function paste(e:ClipboardEvent){
      const file=e.clipboardData?.files[0]
      if(file && node.open){e.preventDefault();pasteImage(file)}
    }
    document.addEventListener('paste',paste)
    return ()=>{cancelPending();document.removeEventListener('paste',paste);node.close()}
  },[])
  useEffect(()=>()=>image?.close(),[image])
  useEffect(()=>{
    if(!live)return
    let stopped=false
    let stream:MediaStream|undefined
    const player=video.current!
    const stop=()=>{stopped=true;stream?.getTracks().forEach(track=>track.stop());player.srcObject=null}
    async function start(){
      try {
        stream=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:'environment'},width:{ideal:1920}},audio:false})
        if(stopped){stop();return}
        player.srcObject=stream
        await player.play()
      }catch{if(!stopped){stop();camera(false);fail('Không mở được camera. Hãy cho phép camera trên HTTPS, chọn ảnh hoặc nhập tay.')}}
    }
    const hide=()=>{if(document.hidden){stop();camera(false)}}
    document.addEventListener('visibilitychange',hide)
    void start()
    return ()=>{stop();document.removeEventListener('visibilitychange',hide)}
  },[live])
  useEffect(()=>{
    if(!image)return
    const ctx=canvas.current!.getContext('2d')!
    ctx.save()
    ctx.fillStyle='#fff';ctx.fillRect(0,0,1200,400)
    ctx.translate(600+offset.x,200+offset.y)
    ctx.rotate(angle*Math.PI/180)
    const factor=1200/(image.width*.9)*zoom
    ctx.scale(factor,factor)
    ctx.drawImage(image,-image.width/2,-image.height/2)
    ctx.restore()
  },[image,angle,zoom,offset])
  async function recognize(){
    if(busy || !image)return
    resetResult()
    const ctrl=new AbortController()
    request.current=ctrl
    wait(true)
    try {
      const body=await new Promise<Blob|null>(resolve=>canvas.current!.toBlob(resolve,'image/jpeg',0.93))
      if(!body || body.size>1048576)throw new Error('Hãy cắt sát số hơn rồi thử lại.')
      if(ctrl.signal.aborted)return
      const result=await apiFetch<{candidates:string[]}>('/api/sales/phone-ocr',{method:'POST',body,
        signal:ctrl.signal,cache:'no-store',headers:{'Content-Type':'image/jpeg','X-MTL-OCR-Consent':'crop-only'}})
      if(ctrl.signal.aborted)return
      found(result.candidates)
      if(!result.candidates.length)fail('Không đọc rõ số. Chụp lại hoặc nhập tay.')
      if(result.candidates.length===1)edit(result.candidates[0]!)
    }catch(e){if(!ctrl.signal.aborted)fail(e instanceof Error?e.message:'Không đọc được. Hãy nhập tay.')}
    finally{if(!ctrl.signal.aborted)wait(false)}
  }
  return <dialog className="bill-dialog" ref={dialog} aria-label="Đọc giấy dán máy" onCancel={close}>
    <header><strong>Đọc giấy dán máy</strong><button type="button" aria-label="Đóng" onClick={close}><X size={20}/></button></header>
    {live && <div className="bill-viewfinder"><video muted autoPlay playsInline ref={video}/></div>}
    {image && <>
      <p>Kéo ảnh, phóng và xoay để khung chỉ còn số điện thoại.</p>
      <canvas width="1200" height="400" ref={canvas}
        onPointerDown={e=>{if(!busy){drag.current={x:e.clientX,y:e.clientY}; e.currentTarget.setPointerCapture(e.pointerId)}}}
        onLostPointerCapture={()=>{drag.current=null}}
        onPointerMove={e=>{if(!drag.current || busy)return
          const f=1200/e.currentTarget.clientWidth
          const x=(e.clientX-drag.current.x)*f,y=(e.clientY-drag.current.y)*f
          resetResult();pan(p=>({x:p.x+x,y:p.y+y}));drag.current={x:e.clientX,y:e.clientY}
        }}/>
      <label>Thu phóng<input disabled={busy} type="range" min=".2" max="6" step=".05" value={zoom} onChange={e=>{resetResult();scale(+e.target.value)}}/></label>
      <label>Xoay ảnh<input disabled={busy} type="range" min="-180" max="180" value={angle} onChange={e=>{resetResult();rotate(+e.target.value)}}/></label>
      <button type="button" disabled={busy} onClick={()=>{resetResult();rotate(angle>=90?angle-270:angle+90)}}><RotateCw size={16}/> Xoay 90°</button>
    </>}
    <div className="bill-actions">
      {live ? <button type="button" onClick={()=>void load(video.current!)}>Chụp ảnh</button> :
        <button type="button" disabled={busy} onClick={()=>{reset();camera(true)}}>{image?'Chụp lại':'Mở camera'}</button>}
      <label>Chọn ảnh<input hidden disabled={busy} type="file" accept="image/jpeg,image/png,image/webp" onChange={e=>{
        const file=e.currentTarget.files?.[0];e.currentTarget.value='';if(file)void load(file)
      }}/></label>
    </div>
    {image ? <>
      <small>Chỉ tiếp tục khi được phép gửi vùng ảnh trong khung tới OpenAI. Hãy che thông tin khác trước khi gửi.</small>
      <button className="primary-button" type="button" disabled={busy} onClick={()=>void recognize()}>{busy?'Đang nhận diện…':'Gửi vùng ảnh cho OpenAI và đọc số'}</button>
    </> : <p>Có thể dán ảnh từ bộ nhớ tạm hoặc nhập tay.</p>}
    {error && <p role="alert">{error}</p>}
    {numbers.length>1 && <div>Chọn số đúng{numbers.map(n=><button type="button" key={n} onClick={()=>edit(n)}>{n}</button>)}</div>}
    <label>Kiểm tra số trên giấy<input type="tel" value={candidate} maxLength={25} disabled={busy} onChange={e=>edit(e.target.value)}/></label>
    <button type="button" disabled={busy||!valid} className="primary-button" onClick={()=>accept(phone)}>Dùng số này</button>
  </dialog>
}
