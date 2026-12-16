import { parseCitizenQr, type Identity, type Photo, type Reading } from './tradeInDraft'
type Detector = new(options:{formats:string[]})=>{detect(source:HTMLCanvasElement):Promise<{rawValue:string}[]>}

async function readQr(ctx:CanvasRenderingContext2D) {
  const Detector=(window as unknown as {BarcodeDetector?:Detector}).BarcodeDetector
  if(Detector) try{
    const hits=await Promise.race([new Detector({formats:['qr_code']}).detect(ctx.canvas),
      new Promise<[]>(resolve=>setTimeout(()=>resolve([]),1800))])
    const valid=hits.map(x=>parseCitizenQr(x.rawValue)).filter((x):x is Identity=>!!x)
    if(valid.length)return valid
  }catch{ /* Fall through to the local decoder. */ }
  return (await import('./tradeQr')).fallback(ctx)
}
async function prepare(file:Blob) {
  if(file.size>20000000)throw Error()
  const bitmap=await createImageBitmap(file,{imageOrientation:'from-image'})
  try{
    const scale=Math.min(1,2000/Math.max(bitmap.width,bitmap.height))
    const canvas=document.createElement('canvas')
    canvas.width=Math.round(bitmap.width*scale)
    canvas.height=Math.round(bitmap.height*scale)
    const ctx=canvas.getContext('2d',{willReadFrequently:true})!
    ctx.drawImage(bitmap,0,0,canvas.width,canvas.height)
    return ctx
  }finally{bitmap.close()}
}
export async function desktopQr(file:File) {
  const results=await readQr(await prepare(file))
  return new Set(results.map(r=>r.citizenId)).size===1?results[0]:null
}
export async function scanPhoto(file:Blob,signal:AbortSignal,update:(p:Partial<Photo>)=>void,conflicts:(id:string)=>boolean) {
  try{
    const ctx=await prepare(file)
    signal.throwIfAborted()
    const {canvas}=ctx
    let url=canvas.toDataURL('image/jpeg',.85)
    if(url.length>3200000)url=canvas.toDataURL('image/jpeg',.62)
    if(url.length>3200000 || url==='data:,')throw Error()
    const pixels=ctx.getImageData(0,0,canvas.width,canvas.height).data
    let edges=0
    for(let i=4;i<pixels.length;i+=32) if(Math.abs(pixels[i]!-pixels[i-4]!)>40) edges++
    const warning=canvas.width<650 || edges*4000<pixels.length?'Ảnh có thể mờ. Kiểm tra lại chữ trên thẻ.':''
    update({url,warning,action:'Replace',busy:true,readings:[]})
    const qr=await readQr(ctx).catch(()=>[])
    signal.throwIfAborted()
    let readings:Reading[]=qr.map(r=>({...r,source:'QR'}))
    update({readings})
    const complete=qr.length && qr.every(r=>r.fullName && r.address && r.citizenId && !conflicts(r.citizenId) && r.citizenId===qr[0]?.citizenId)
    if(!complete) {
      try{
        const data=await (await import('./tradeOcr')).recognize(canvas,signal)
        if(Object.values(data).some(Boolean)) readings=[...readings,{...data,source:'Đọc từ ảnh'}]
      }catch{
        update({error:'OCR chưa khả dụng. Đọc lại hoặc nhập tay.'})
      }
    }
    update({readings,busy:false})
  }catch{
    if(!signal.aborted)update({error:'Không xử lý được ảnh. Chọn ảnh rõ, dưới 20 MB.',busy:false})
  }
}
