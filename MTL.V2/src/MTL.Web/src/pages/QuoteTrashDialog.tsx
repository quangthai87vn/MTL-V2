import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQueryClient } from '@tanstack/react-query'
import { RotateCcw, Trash2 } from 'lucide-react'
import { api, ApiError } from '../lib/api'

type Quote = {
  id: string
  revision: string
  token: string
  number: string
  customer: string
  total: number
  status: string
}

export function QuoteTrashDialog({ quote, close, done }: {
  quote: Quote
  close: () => void
  done: (message: string) => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [stale, setStale] = useState(false)
  const client = useQueryClient()
  const restore = quote.status === 'Deleted'
  const title = restore ? 'Khôi phục báo giá' : 'Xóa báo giá'
  useEffect(() => {
    const el = dialog.current!
    el.showModal()
    return () => el.close()
  }, [])

  async function submit() {
    if (busy || stale) return
    setBusy(true)
    setError('')
    try {
      await api.post('/api/quotes/' + quote.id + '/status/' + (restore ? 'Restored' : 'Deleted'), {
        revisionId: quote.revision, token: quote.token,
      })
    } catch (e) {
      setBusy(false)
      if (e instanceof ApiError && [404, 409].includes(e.status)) {
        setStale(true)
        setError('Báo giá đã thay đổi hoặc đã chuyển thành hóa đơn. Hãy tải lại danh sách.')
      } else setError(e instanceof Error ? e.message : 'Không thể cập nhật báo giá.')
      return
    }
    client.removeQueries({ queryKey: ['quote', quote.id] })
    client.removeQueries({ queryKey: ['quote-pdf', quote.id] })
    client.removeQueries({ queryKey: ['q-review', quote.id] })
    void client.invalidateQueries({ queryKey: ['quotes'] })
    done(restore ? 'Đã khôi phục báo giá ' + quote.number + '.' : 'Đã chuyển ' + quote.number + ' vào thùng rác.')
  }

  return createPortal(
    <dialog ref={dialog} className="excel-dialog quote-trash" aria-label={title}
      onCancel={(event) => { event.preventDefault(); if (!busy) close() }}>
      <header>{title}</header>
      <section>
        <strong>{quote.number} · {quote.customer}</strong>
        <b>{quote.total.toLocaleString('vi-VN')} ₫</b>
      </section>
      <p>{restore
        ? 'Báo giá sẽ trở lại danh sách với mã, phiên bản và thời hạn ban đầu.'
        : 'Mọi phiên bản sẽ chuyển vào Thùng rác. Bạn có thể khôi phục cả báo giá và các bản PDF đã phát hành.'}</p>
      {error && <p role="alert">{error}</p>}
      <footer>
        <button className="secondary-button" disabled={busy} onClick={close}>Quay lại</button>
        <button className="primary-button" disabled={busy || stale} onClick={submit}>
          {restore ? <RotateCcw size={17} /> : <Trash2 size={17} />}
          {busy ? 'Đang xử lý…' : restore ? 'Khôi phục' : 'Xóa báo giá'}
        </button>
      </footer>
    </dialog>,
    document.body,
  )
}
