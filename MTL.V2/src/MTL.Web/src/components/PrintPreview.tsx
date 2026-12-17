import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Printer, X, ZoomIn, ZoomOut } from 'lucide-react'
import './printPreview.css'

type Props = {
  format: 'a4' | 'bill' | 'label'
  reference: string
  destination: string
  onClose: () => void
  onPrint: () => void
  children: ReactNode
  warning?: boolean
  disabled?: boolean
}

// Keep physical page widths intact. Fit only the on-screen copy, never the print node.
export function PrintPreview({ format, reference, destination, onClose, onPrint, children, warning, disabled }: Props) {
  const dialog = useRef<HTMLDialogElement>(null)
  const scroll = useRef<HTMLDivElement>(null)
  const paper = useRef<HTMLDivElement>(null)
  const box = useRef<HTMLDivElement>(null)
  const fired = useRef(false)
  const [zoom, setZoom] = useState(false)
  const title = format === 'a4' ? 'A4' : format === 'bill' ? 'Bill 80 mm' : 'Tem 50 × 30 mm'
  useLayoutEffect(() => {
    const modal = dialog.current!
    modal.showModal()
    return () => modal.close()
  }, [])
  useLayoutEffect(() => {
    const view = scroll.current!, page = paper.current!, frame = box.current!
    const fit = () => {
      const width = page.offsetWidth
      if (!width) return
      const scale = zoom ? 1.5 : Math.min(format === 'label' ? 1.35 : 1, Math.max(1, view.clientWidth - 24) / width)
      page.style.transform = 'scale(' + scale + ')'
      frame.style.width = Math.ceil(width * scale) + 'px'
      frame.style.height = Math.ceil(page.scrollHeight * scale) + 'px'
    }
    const observer = new ResizeObserver(fit)
    observer.observe(view)
    observer.observe(page)
    fit()
    return () => observer.disconnect()
  }, [zoom, format])
  return createPortal(<dialog ref={dialog} className="mtl-pv" data-kind={format} aria-label="Xem trước khi in"
    onCancel={e => { e.preventDefault(); onClose() }} onClick={e=>e.stopPropagation()} onMouseDown={e=>e.stopPropagation()}>
    <header><div><strong>Xem trước · {title}</strong><small>{reference} · {destination}</small></div>
      <button type="button" aria-label={zoom?'Vừa chiều rộng':'Phóng to'} onClick={()=>setZoom(!zoom)}>
        {zoom?<ZoomOut size={22}/>:<ZoomIn size={22}/>}</button>
      <button type="button" aria-label="Đóng xem trước" onClick={onClose}><X size={22}/></button>
    </header>
    <div className="mtl-pv-scroll" ref={scroll}><div ref={box} className="mtl-pv-box">
      <div ref={paper} className="mtl-pv-paper">{children}</div>
    </div></div>
    {warning && <div className="mtl-pv-alert" role="alert">Số tiền cần đối soát. Hãy kiểm tra hóa đơn và giao dịch trước khi in.</div>}
    <footer>
      <button type="button" onClick={onClose}>Đóng</button>
      <button type="button" data-confirm-print disabled={disabled} onClick={()=>{
        if (fired.current || disabled) return
        fired.current = true
        dialog.current?.close()
        onPrint()
      }}><Printer size={19}/>In</button>
    </footer>
  </dialog>, document.body)
}

// The original browser print portal remains directly under body, with its print CSS.
export function PrintedCopy({ node, a4 }: { node: HTMLElement; a4?: boolean }) {
  const host = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const target = host.current!
    const copy = node.cloneNode(true) as HTMLElement
    copy.removeAttribute('aria-hidden')
    if (a4) copy.className = 'mtl-pv-pages'
    target.replaceChildren(copy)
    return () => target.replaceChildren()
  }, [node, a4])
  return <div ref={host} className={a4 ? 'sale-a4' : 'mtl-pv-article'}/>
}
