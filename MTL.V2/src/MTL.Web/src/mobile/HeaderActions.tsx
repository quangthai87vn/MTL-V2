import { useQuoteOptions } from '../lib/quoteOptions'
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import { Users, Mic, PackageOpen, Plus, ReceiptText, ScanBarcode, Wrench, X } from 'lucide-react'
import { ScanDialog } from '../components/SaleScanner'
import { api } from '../lib/api'
import { useVoice } from '../components/useVoice'
import type { Launch } from './layout'

const actions = [
  ['sales', 'Sale', 'Lập hóa đơn bán hàng', ReceiptText],
  ['sales', 'Repair', 'Tiếp nhận sửa chữa', Wrench],
  ['products', 'product', 'Thêm sản phẩm', PackageOpen],
  ['customers', 'customer', 'Thêm khách hàng', Users],
  ['tradeins', 'trade', 'Tạo phiếu thu hàng', PackageOpen],
] as const

type Match = { invoiceId?: string; product: boolean; ambiguous: boolean }
type Panel = 'create' | 'scan' | 'loading' | { message: string; sku?: string; invoice?: string }

export function HeaderActions({ permissions }: { permissions: string[] }) {
  const navigate = useNavigate()
  const quotes = useQuoteOptions().data
  const [panel, setPanel] = useState<Panel>()
  const dialog = useRef<HTMLDialogElement>(null)
  const request = useRef<AbortController | null>(null)
  const canScan = permissions.includes('sales.read') || permissions.includes('products.read')
  const voice=useVoice(['sales.manage','sales.read','customers.read'].every(p=>permissions.includes(p)))
  const options = actions.filter(([area]) => permissions.includes(area+'.read') && permissions.includes(area+'.manage'))
  useEffect(() => () => request.current?.abort(), [])
  useEffect(() => {
    if (dialog.current && !dialog.current.open) dialog.current.showModal()
  }, [panel])

  function close() {
    request.current?.abort()
    setPanel(undefined)
  }
  function go(route: string, launch: Launch) {
    close()
    if ('invoice' in launch) navigate('/sales?detail=' + encodeURIComponent(launch.invoice))
    else navigate(route, { state: { launch } })
  }
  async function lookup(code: string) {
    request.current?.abort()
    const controller = new AbortController()
    request.current = controller
    setPanel('loading')
    try {
      const result = await api.get<Match>('/api/print/lookup?code='+encodeURIComponent(code), controller.signal)
      if (controller.signal.aborted) return
      const { product, invoiceId, ambiguous } = result
      if (ambiguous) setPanel({ message:'Mã trùng nhiều phiếu. Hãy tìm theo số phiếu.', sku:product ? code : undefined })
      else if (invoiceId && product) setPanel({ message:'Mã này khớp cả hóa đơn và sản phẩm.', invoice:invoiceId, sku:code })
      else if (invoiceId) go('/sales', { invoice:invoiceId })
      else if (product) go('/products', { sku:code })
      else setPanel({ message:'Không tìm thấy phiếu hoặc sản phẩm phù hợp trong phạm vi tra cứu.' })
    } catch {
      if (!controller.signal.aborted) setPanel({ message:'Chưa tra cứu được. Kiểm tra kết nối và thử lại.' })
    }
  }

  return <>
    {canScan && <button className="header-tool" aria-label="Quét mã phiếu hoặc sản phẩm" onClick={()=>setPanel('scan')}><ScanBarcode/></button>}
    {(options.length > 0 || quotes?.manage) && <button className="header-tool" aria-label="Tạo nhanh" onClick={()=>setPanel('create')}><Plus/></button>}
    {panel === 'scan' && createPortal(<ScanDialog title="Quét mã phiếu hoặc sản phẩm" onCode={lookup} onClose={close}/>, document.body)}
    {panel && panel !== 'scan' && <dialog className="header-sheet" ref={dialog} aria-label={panel === 'create' ? 'Tạo nhanh' : 'Quét mã'}
      onCancel={close} onClick={e=>{if(e.target === dialog.current) close()}}>
      <section>
        <header><h3>{panel === 'create' ? 'Tạo nhanh' : 'Quét mã'}</h3><button aria-label="Đóng" onClick={close}><X/></button></header>
        {panel==='create' && quotes?.manage && <button onClick={()=>{close();navigate('/sales/quotes?new=1')}}><ReceiptText size={21}/>Lập báo giá</button>}
        {panel==='create' && (voice.data?.pwa||voice.data?.zaloText||voice.data?.zaloVoice) && <button onClick={()=>go('/sales?voice=new',{create:'Repair'})}><Mic size={21}/>{voice.data?.pwa?'Nhận máy bằng giọng nói':'Nhận máy qua Zalo'}</button>}
        {panel === 'create' ? options.map(([area,create,label,Icon])=>
          <button key={create} onClick={()=>go(area === 'tradeins' ? '/trade-ins' : '/'+area, {create})}><Icon size={21}/>{label}</button>)
        : panel === 'loading' ? <p role="status">Đang tra cứu…</p>
        : <>
          <p role="status">{panel.message}</p>
          {panel.invoice && <button onClick={()=>go('/sales', {invoice:panel.invoice!})}><ReceiptText/>Xem hóa đơn</button>}
          {panel.sku && <button onClick={()=>go('/products', {sku:panel.sku!})}><PackageOpen/>Xem sản phẩm</button>}
          <button onClick={()=>setPanel('scan')}><ScanBarcode/>Quét lại</button>
        </>}
      </section>
    </dialog>}
  </>
}
