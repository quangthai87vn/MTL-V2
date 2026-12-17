import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import { PrintPreview } from './PrintPreview'
import './billPreview.css'

type Bill = {
  reference: string
  lines: { text: string; amount?: string }[]
  billPng: string[]
}

export function BrowserBill({invoiceId, onClose}: {invoiceId:string; onClose:()=>void}) {
  const query = useQuery({
    queryKey:['browser-bill', invoiceId], gcTime:0, staleTime:Infinity, retry:false, networkMode:'always',
    queryFn:()=>api.get<Bill>('/api/print/sales/'+encodeURIComponent(invoiceId)+'/bill')
  })
  if (query.data?.billPng?.length) return <BillPreview bill={query.data} onClose={onClose} />
  return createPortal(<div className="modal-backdrop save-print-backdrop no-print" role="dialog" aria-modal="true">
    <section className="modal-card save-print-dialog">
      {query.isPending ? <p role="status">Đang chuẩn bị bill 80 mm…</p> :
        <p role="alert">{query.error?.message ?? 'Không tải được bản in bill từ máy chủ.'}</p>}
      <button type="button" onClick={onClose}>Đóng</button>
    </section>
  </div>, document.body)
}

export function BillPreview({bill, onClose, station}: {
  bill: Bill; onClose:()=>void; station?: {printer:string; confirm:()=>void}
}) {
  const {billPng, lines, reference} = bill
  const [decoded, setDecoded] = useState<{pages:string[]; ok:boolean}>()
  useEffect(()=>{
    let active = true
    const done = (ok:boolean)=>{ if (active) setDecoded({pages:billPng,ok}) }
    Promise.all(billPng.map(page=>{
      const image = new Image()
      image.src = 'data:image/png;base64,'+page
      return image.decode()
    })).then(()=>done(true),()=>done(false))
    return ()=>{ active=false }
  },[billPng])
  const ready = decoded?.pages===billPng ? decoded.ok : undefined
  const pages = billPng.map((page,i)=><img key={i} src={'data:image/png;base64,'+page} alt="" />)
  return <>
    {!station && createPortal(<article className="invoice-print-template print-bill server-bill" aria-hidden="true">
      {pages}
    </article>, document.body)}
    <PrintPreview format="bill" reference={reference} destination={station?.printer ?? 'Trình duyệt / AirPrint'}
      disabled={!ready || !billPng.length || (!!station && !station.printer)} warning={lines.some(l=>l.text==='CẦN ĐỐI SOÁT')}
      onClose={onClose} onPrint={station?.confirm ?? (()=>{window.print();onClose()})}>
      {ready===false || !billPng.length ? <p role="alert">Không đọc được ảnh bill. Đóng và mở lại bản xem trước.</p> :
        <div className="server-bill">
          {pages}
          <span className="bill-transcript">{lines.map(l=>[l.text,l.amount].join(' ')).join('\n')}</span>
        </div>}
    </PrintPreview>
  </>
}
