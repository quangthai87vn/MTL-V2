import { createWorker, OEM, PSM } from 'tesseract.js'
import workerPath from 'tesseract.js/dist/worker.min.js?url'
import corePath from 'tesseract.js-core/tesseract-core-lstm.wasm.js?url'
import model from '@tesseract.js-data/vie/4.0.0_best_int/vie.traineddata.gz?url'
import { parseCitizenText } from './tradeInDraft'

let queue = Promise.resolve()
export function recognize(canvas:HTMLCanvasElement, signal:AbortSignal) {
  const run=queue.then(async()=>{
    signal.throwIfAborted()
    const controller=new AbortController()
    const stop=()=>controller.abort()
    signal.addEventListener('abort',stop)
    const timeout=setTimeout(stop,25000)
    let worker:Awaited<ReturnType<typeof createWorker>>|undefined
    const task=async()=>{
      const langPath=new URL('.',new URL(model,location.origin)).href
      worker=await createWorker('vie',OEM.LSTM_ONLY,{langPath,workerPath,corePath,cacheMethod:'none',workerBlobURL:false,errorHandler:stop})
      if(controller.signal.aborted) {await worker.terminate();throw Error()}
      await worker.setParameters({tessedit_pageseg_mode:PSM.SINGLE_BLOCK})
      return parseCitizenText((await worker.recognize(canvas)).data.text)
    }
    try {
      return await Promise.race([task(),new Promise<never>((_,reject)=>controller.signal.addEventListener('abort',()=>reject(Error())))])
    } finally {
      clearTimeout(timeout)
      signal.removeEventListener('abort',stop)
      if(worker) await worker.terminate()
    }
  })
  queue=run.then(()=>{},()=>{})
  return run
}
