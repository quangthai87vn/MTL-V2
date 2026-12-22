import { useEffect, useRef, useState } from 'react'
import { Minus, Plus } from 'lucide-react'
import worker from 'pdfjs-dist/build/pdf.worker.min.mjs?url'

export function QuotePdf({ blob }: { blob: Blob }) {
  const ref = useRef<HTMLDivElement>(null)
  const [zoom, scale] = useState(100)
  const [pages, setPages] = useState(0)
  const [error, fail] = useState(false)
  useEffect(() => {
    let dispose: (() => void) | undefined,
      closed = false
    const el = ref.current!
    async function show() {
      const pdf = await import('pdfjs-dist')
      pdf.GlobalWorkerOptions.workerSrc = worker
      const data = await blob.arrayBuffer()
      if (closed) return
      const task = pdf.getDocument({ data })
      dispose = () => {
        void task.destroy()
      }
      const doc = await task.promise
      if (closed) return
      setPages(doc.numPages)
      for (let i = 1; i <= doc.numPages && !closed; i++) {
        const page = await doc.getPage(i)
        if (closed) return
        const viewport = page.getViewport({ scale: 1.8 })
        const canvas = document.createElement('canvas')
        canvas.width = viewport.width
        canvas.height = viewport.height
        el.appendChild(canvas)
        await page.render({ canvas, viewport }).promise
      }
    }
    void show().catch(() => {
      if (!closed) fail(true)
    })
    return () => {
      closed = true
      dispose?.()
      el.replaceChildren()
    }
  }, [blob])
  return (
    <div className="q-paper">
      <div className="q-row">
        <b>A4 · {pages ? pages + ' trang' : 'PDF'}</b>
        <button aria-label="Thu nhỏ" onClick={() => scale(Math.max(50, zoom - 25))}>
          <Minus />
        </button>
        <button onClick={() => scale(100)}>Vừa trang · {zoom}%</button>
        <button aria-label="Phóng to" onClick={() => scale(Math.min(300, zoom + 25))}>
          <Plus />
        </button>
      </div>
      {error && <p>Không hiển thị được. Hãy tải file PDF.</p>}
      <div className="q-scroll">
        <div ref={ref} style={{ width: zoom + '%' }} />
      </div>
    </div>
  )
}
