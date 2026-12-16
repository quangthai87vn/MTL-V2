import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { ImagePlus, ScanBarcode, X } from 'lucide-react'
import { api } from '../lib/api'
import { matchSaleProduct, scanSearch } from '../lib/saleScan'
import type { Product } from '../types'
import './saleScanner.css'

export function SaleScanner({ onAdd }: { onAdd: (product: Product) => void }) {
  const [open, setOpen] = useState(false)
  const [notice, setNotice] = useState('')
  useEffect(() => {
    if (!notice) return
    const timeout = window.setTimeout(() => setNotice(''), 4500)
    return () => window.clearTimeout(timeout)
  }, [notice])

  return <>
    <button type="button" className="primary-button scan-product" onClick={() => { setNotice(''); setOpen(true) }}>
      <ScanBarcode size={20}/> Quét mã
    </button>
    {notice && <p className="scan-added" role="status">Đã thêm 1 × {notice}</p>}
    {open && <ScanDialog onClose={() => setOpen(false)} onMatch={product => {
      setOpen(false)
      onAdd(product)
      setNotice(product.name)
    }}/>}
  </>
}

type ScanTarget = { onMatch: (p: Product) => void; onCode?: never }
  | { onCode: (code: string) => void; onMatch?: never }

export function ScanDialog({ onClose, onMatch, onCode, sale = false, title = 'Quét mã sản phẩm' }: ScanTarget & { onClose: () => void; sale?: boolean; title?: string }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const video = useRef<HTMLVideoElement>(null)
  const photo = useRef<HTMLInputElement>(null)
  const [attempt, setAttempt] = useState(0)
  const [manual, setManual] = useState('')
  const [file, setFile] = useState<File>()
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [looking, setLooking] = useState(false)
  const [candidate, setCandidate] = useState<Product>()
  const [choosing, setChoosing] = useState(false)
  const match = useEffectEvent((product: Product) => onMatch?.(product))
  const lookupInCatalog = useEffectEvent((code: string) => {
    if (!onCode) return false
    onCode(code)
    return true
  })
  const close = useEffectEvent(onClose)

  useEffect(() => {
    const modal = dialog.current!
    modal.showModal()
    return () => modal.close()
  }, [])

  useEffect(() => {
    if (choosing) return
    const player = video.current!
    const canvas = document.createElement('canvas')
    const controller = new AbortController()
    const signal = controller.signal
    let stream: MediaStream | undefined
    let timer: number | undefined
    function stop() {
      window.clearTimeout(timer)
      stream?.getTracks().forEach(track => track.stop())
      player.srcObject = null
    }
    function fail(reason: string) {
      if (signal.aborted) return
      stop()
      setLooking(false)
      setError(reason)
    }
    async function lookup(code: string) {
      stop()
      if (lookupInCatalog(code)) return
      setLooking(true)
      setMessage('Đang tìm sản phẩm…')
      try {
        const params = scanSearch(code)
        if (sale) params.set('sort','repair')
        const { items } = await api.get<{ items: Product[] }>('/api/products?' + params, signal)
        if (signal.aborted) return
        const product = matchSaleProduct(items, code)
        // A photo can contain several labels. Live scans use the centre guide.
        if (file) {
          setCandidate(product)
          setMessage(product.name)
        } else match(product)
      } catch (e) {
        fail(e instanceof Error ? e.message : 'Không tra cứu được sản phẩm.')
      }
    }
    async function start() {
      if (manual) return lookup(manual)
      const decoder = await import('../lib/readProductCode').catch(() => null)
      if (signal.aborted) return
      if (!decoder) return fail('Không tải được bộ đọc mã. Kiểm tra kết nối và mở lại ứng dụng.')
      const { readProductCode } = decoder
      if (file) {
        const image = new Image()
        image.src = URL.createObjectURL(file)
        try {
          await image.decode()
          if (signal.aborted) return
          const code = readProductCode(canvas, image)
          if (code) return lookup(code)
          return fail('Không đọc được mã. Chọn ảnh rõ, chỉ có một tem nằm ngang.')
        } finally { URL.revokeObjectURL(image.src) }
      }
      if (!navigator.mediaDevices?.getUserMedia) return fail('Camera chưa khả dụng. Hãy mở ứng dụng qua HTTPS hoặc chọn ảnh tem.')
      const camera = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1080 } }, audio: false,
      })
      if (signal.aborted) { camera.getTracks().forEach(track => track.stop()); return }
      stream = camera
      player.srcObject = stream
      await player.play()
      if (signal.aborted) return
      setMessage('Căn một mã vạch nằm ngang giữa khung.')
      function scan() {
        if (signal.aborted) return
        if (!camera.active) return fail('Camera đã ngắt. Hãy mở lại camera.')
        try {
          const code = player.readyState >= 2 && readProductCode(canvas, player)
          if (code) { void lookup(code); return }
          timer = window.setTimeout(scan, 140)
        } catch { fail('Không đọc được hình từ camera. Hãy thử lại hoặc chọn ảnh tem.') }
      }
      scan()
    }
    function hide() { if (document.hidden && !file) close() }
    document.addEventListener('visibilitychange', hide)
    void start().catch(e => fail(file ? 'Không mở được ảnh tem.' : e?.name === 'NotAllowedError'
      ? 'Hãy cho phép ứng dụng dùng camera trong cài đặt của thiết bị hoặc chọn ảnh tem.'
      : 'Không mở được camera. Hãy thử lại hoặc chọn ảnh tem.'))
    return () => {
      controller.abort()
      stop()
      document.removeEventListener('visibilitychange', hide)
    }
  }, [attempt, file, choosing, sale, manual])

  function restart(image?: File) {
    setLooking(false)
    setChoosing(false)
    setCandidate(undefined)
    setError('')
    setMessage('')
    setManual('')
    setFile(image)
    setAttempt(value => value + 1)
  }
  return <dialog className="sale-scanner" ref={dialog} aria-label={title} onCancel={onClose}>
    <header><strong>{title}</strong>
      <button type="button" className="icon-button" aria-label="Đóng máy quét" onClick={onClose}><X size={20}/></button>
    </header>
    <div className="scan-window" hidden={!!error || !!file || looking || choosing}>
      <video ref={video} muted playsInline autoPlay/>
    </div>
    {error ? <p role="alert">{error}</p> : <p role="status">{message || (file ? 'Đang đọc ảnh…' : 'Đang mở camera…')}</p>}
    {sale && error && <form className="sw-manual" onSubmit={event=>{
      event.preventDefault()
      const code=String(new FormData(event.currentTarget).get('sku')??'').trim()
      if(code){restart();setManual(code)}
    }}>
      <input name="sku" aria-label="Nhập SKU" placeholder="Nhập SKU" autoComplete="off" required/>
      <button className="primary-button" type="submit">Tìm mã</button>
    </form>}
    <footer>
      {(error || candidate || choosing) && <button type="button" className="secondary-button" onClick={() => restart()}>Quét lại</button>}
      {candidate && onMatch && <button type="button" className="primary-button" onClick={() => onMatch(candidate)}>Thêm vào phiếu</button>}
      {!candidate && <button type="button" className="secondary-button" disabled={looking} onClick={() => {
        setChoosing(true)
        setError('')
        setMessage('Chọn ảnh có một tem nằm ngang.')
        photo.current?.click()
      }}>
        <ImagePlus size={18}/> Chọn ảnh tem
      </button>}
      <input ref={photo} hidden type="file" accept="image/*" onChange={e => {
        const image = e.target.files?.[0]
        e.target.value = ''
        if (image) restart(image)
      }}/>
    </footer>
  </dialog>
}
