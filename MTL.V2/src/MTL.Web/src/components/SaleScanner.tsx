import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { ImagePlus, Keyboard, ScanBarcode, X } from 'lucide-react'
import { api } from '../lib/api'
import { matchSaleProduct, scanSearch } from '../lib/saleScan'
import { stockError } from '../mobile/saleDraft'
import type { CartLine } from './SalesInvoiceDialog'
import { currency } from '../lib/displayFormat'
import type { Product } from '../types'
import './saleScanner.css'

export function SaleScanner({ onAdd, cart }: { onAdd: (product: Product) => void; cart: CartLine[] }) {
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
    {open && <ScanDialog sale cart={cart} onClose={() => setOpen(false)} onMatch={product => {
      setOpen(false)
      onAdd(product)
      setNotice(product.name)
    }}/>}
  </>
}

type ScanTarget = { onMatch: (p: Product) => void; onCode?: never }
  | { onCode: (code: string) => void; onMatch?: never }

export function ScanDialog({ onClose, onMatch, onCode, sale = false, quote = false, bill = false, cart, title = 'Quét mã sản phẩm' }: ScanTarget & { onClose: () => void; sale?: boolean; quote?: boolean; cart?: CartLine[]; title?: string; bill?: boolean }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const video = useRef<HTMLVideoElement>(null)
  const photo = useRef<HTMLInputElement>(null)
  const skuInput = useRef<HTMLInputElement>(null)
  const [attempt, setAttempt] = useState(0)
  // null uses camera/photo, an empty string waits for the keyboard or USB scanner.
  const [manual, setManual] = useState<string | null>(bill?'':null)
  const [file, setFile] = useState<File>()
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [looking, setLooking] = useState(false)
  const [candidate, setCandidate] = useState<Product>()
  const [choosing, setChoosing] = useState(false)
  const match = useEffectEvent((product: Product) => onMatch?.(product))
  const checkStock = useEffectEvent((product: Product) => stockError(product, cart ?? [], 1))
  const lookupInCatalog = useEffectEvent((code: string) => {
    if (!onCode) return false
    onCode(code)
    return true
  })
  const close = useEffectEvent(onClose)

  useEffect(() => {
    const modal = dialog.current!
    modal.showModal()
    if(bill)skuInput.current?.focus()
    return () => modal.close()
  }, [bill])

  useEffect(() => {
    if (choosing || manual === '') return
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
      if (bill) {
        setLooking(true)
        setMessage('Đang tìm phiếu…')
      }
      if (lookupInCatalog(code)) return
      setLooking(true)
      setMessage('Đang tìm sản phẩm…')
      try {
        const params = scanSearch(code)
        if (sale || quote) params.set('sort','repair')
        if (quote) params.set('stock', 'all')
        const { items } = await api.get<{ items: Product[] }>('/api/products?' + params, signal)
        if (signal.aborted) return
        const product = quote ? items.find(p => p.sku === code && p.status === 'Active') : matchSaleProduct(items, code)
        if (!product || (quote && items.length !== 1)) return fail('Không xác định được một sản phẩm đang kinh doanh. Hãy thử tìm theo tên.')
        const issue = quote ? undefined : checkStock(product)
        if (issue) return fail(issue)
        // A photo can contain several labels. Live scans use the centre guide.
        if (file) {
          setCandidate(product)
          setMessage([product.name, product.sku, currency.format(product.salePrice)].join(' · '))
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
          return fail('Không đọc được mã. Hãy chọn ảnh rõ, chỉ có một mã vạch.')
        } finally { URL.revokeObjectURL(image.src) }
      }
      if (!navigator.mediaDevices?.getUserMedia) return fail('Camera chưa khả dụng. Hãy mở ứng dụng qua HTTPS hoặc chọn ảnh.')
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
        } catch { fail('Không đọc được hình từ camera. Hãy thử lại hoặc chọn ảnh.') }
      }
      scan()
    }
    function hide() { if (document.hidden && !file) close() }
    document.addEventListener('visibilitychange', hide)
    void start().catch(e => fail(file ? 'Không mở được ảnh.' : e?.name === 'NotAllowedError'
      ? 'Hãy cho phép ứng dụng dùng camera trong cài đặt của thiết bị hoặc chọn ảnh.'
      : 'Không mở được camera. Hãy thử lại hoặc chọn ảnh.'))
    return () => {
      controller.abort()
      stop()
      document.removeEventListener('visibilitychange', hide)
    }
  }, [attempt, file, choosing, sale, quote, manual, bill])

  function restart(image?: File, sku: string | null = null) {
    setLooking(false)
    setChoosing(false)
    setCandidate(undefined)
    setError('')
    setMessage('')
    setManual(sku)
    setFile(image)
    setAttempt(value => value + 1)
  }
  function submitSku() {
    const code = skuInput.current?.value
    if (code && !looking) restart(undefined, code)
    else skuInput.current?.focus()
  }
  const entering = manual !== null && !choosing
  return <dialog className="sale-scanner" ref={dialog} aria-label={title} onCancel={onClose}>
    <header><strong>{title}</strong>
      <button type="button" className="icon-button" aria-label="Đóng máy quét" onClick={onClose}><X size={20}/></button>
    </header>
    <div className="scan-window" hidden={!!error || !!file || looking || choosing || entering}>
      <video ref={video} muted playsInline autoPlay/>
    </div>
    {error ? <p role="alert">{error}</p> : <p role="status">{message || (entering
      ? bill ? 'Quét bill bằng USB/Bluetooth hoặc nhập mã phiếu và nhấn Enter.' : 'Quét bằng đầu đọc USB/Bluetooth hoặc nhập SKU rồi nhấn Enter.'
      : file ? 'Đang đọc ảnh…' : 'Đang mở camera…')}</p>}
    {/* The desktop invoice already has a form. Never let a scanner's Enter submit it. */}
    {(onMatch || bill) && (manual === '' || error) && !choosing && <div className="sw-manual">
      <input ref={skuInput} form="" aria-label={bill?'Mã phiếu':'Nhập SKU'} placeholder={bill?'SC… / HD… / R:…':'Nhập SKU'} autoFocus={entering}
        autoComplete="off" autoCapitalize="none" spellCheck={false} enterKeyHint="go"
        onKeyDown={event => {
          if (event.key !== 'Enter' || event.nativeEvent.isComposing) return
          event.preventDefault()
          event.stopPropagation()
          if (!event.repeat) submitSku()
        }}/>
      <button className="primary-button" type="button" onClick={submitSku}>Tìm mã</button>
    </div>}
    <footer>
      {(error || candidate || choosing || entering) && !looking && <button type="button" className="secondary-button" onClick={() => restart()}>{bill?'Dùng camera':'Quét lại'}</button>}
      {(onMatch || bill) && !entering && !error && !candidate && !looking &&
        <button type="button" className="secondary-button" onClick={() => restart(undefined, '')}>
          <Keyboard size={18}/> {bill?'Nhập mã phiếu':'Nhập SKU'}
        </button>}
      {candidate && onMatch && <button type="button" className="primary-button" onClick={() => onMatch(candidate)}>Thêm vào phiếu</button>}
      {!candidate && <button type="button" className="secondary-button" disabled={looking} onClick={() => {
        setChoosing(true)
        setError('')
        setMessage('Chọn ảnh rõ, chỉ có một tem ở giữa ảnh.')
        photo.current?.click()
      }}>
        <ImagePlus size={18}/> {bill?'Chọn ảnh bill':'Chọn ảnh tem'}
      </button>}
      <input ref={photo} hidden type="file" accept="image/*" onChange={e => {
        const image = e.target.files?.[0]
        e.target.value = ''
        if (image) restart(image)
      }}/>
    </footer>
  </dialog>
}
