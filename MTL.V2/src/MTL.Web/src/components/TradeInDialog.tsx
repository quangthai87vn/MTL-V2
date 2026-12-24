import {useCustomerDiff} from './CustomerDiff'
import type {Choices} from '../lib/customerProfile'
import { compressImage } from '../lib/compressImage'
import { Camera, FileScan, PackageOpen, Plus, Save, Search, ShieldCheck, Trash2, X } from 'lucide-react'
import { useMutation } from '@tanstack/react-query'
import { useEffect, useMemo, useRef, useState, type ChangeEvent, type FormEvent } from 'react'
import { api } from '../lib/api'
import type { TradeInCustomer, TradeInDetails, TradeInStatus } from '../types'

const money = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })
type DraftLine = { key: string; category: string; productName: string; quantity: number; unitName: string; unitPrice: number; notes: string }
type IdentitySide = 'front' | 'back'
import { useAuth } from '../auth/AuthProvider'
import { desktopQr } from '../mobile/tradePhoto'

export function TradeInDialog({ receiptId, readOnly = false, onClose, onSaved }: { receiptId?: string; readOnly?: boolean; onClose: () => void; onSaved: (notice:string) => void }) {
  const {hasPermission}=useAuth()
  const eligible=hasPermission('tradeins.manage')&&hasPermission('customers.manage')
  const identity=!readOnly && eligible
  const [manual,mark]=useState<Choices>({})
  const [qr,confirmQr]=useState(false)
  const [customerId, setCustomerId] = useState<string | undefined>()
  const [phone, setPhone] = useState('')
  const [fullName, setFullName] = useState('')
  const [citizenId, setCitizenId] = useState('')
  const [address, setAddress] = useState('')
  const [receivedDate, setReceivedDate] = useState(todayLocal())
  const [status, setStatus] = useState<TradeInStatus>('InProgress')
  const [notes, setNotes] = useState('')
  const [frontImage, setFrontImage] = useState('')
  const [backImage, setBackImage] = useState('')
  const [lines, setLines] = useState<DraftLine[]>([emptyLine()])
  const [qrNotice, setQrNotice] = useState('')
  const [pendingImages, setPendingImages] = useState(0)
  const [customerNotice, setCustomerNotice] = useState('')
  const frontInput = useRef<HTMLInputElement>(null)
  const backInput = useRef<HTMLInputElement>(null)

  const [detailsQuery,setDetails]=useState<{data?:TradeInDetails;error?:Error}>({})
  useEffect(()=>{
    if(!receiptId)return
    const ac=new AbortController()
    async function load(){
    const path='/api/trade-ins/'+receiptId
    const row=await api.get<TradeInDetails>(path)
    if(identity){
      const secret=await api.get<{front?:string;back?:string;citizenId?:string;revision:string}>(path+'/identity')
      if(secret.revision!==row.revision)throw Error('Vui lòng mở lại phiếu.')
      row.citizenIdFrontImageDataUrl=secret.front
      row.citizenIdBackImageDataUrl=secret.back
      row.customer.citizenId=secret.citizenId
    }
    if(!ac.signal.aborted)setDetails({data:row})
    }
    void load().catch(error=>{if(!ac.signal.aborted)setDetails({error})})
    return ()=>ac.abort()
  },[receiptId,identity])
  useEffect(() => {
    const data = detailsQuery.data
    if (!data) return
    // Populate the local edit draft once the requested receipt has loaded.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setCustomerId(data.customer.id); setPhone(data.customer.phone ?? ''); setFullName(data.customer.fullName)
    setCitizenId(data.customer.citizenId ?? ''); setAddress(data.customer.address ?? '')
    setReceivedDate(toLocalDate(data.receivedAtUtc)); setStatus(data.status); setNotes(data.notes ?? '')
    setFrontImage(data.citizenIdFrontImageDataUrl ?? ''); setBackImage(data.citizenIdBackImageDataUrl ?? '')
    setLines(data.lines.map((line) => ({ key: crypto.randomUUID(), category: line.category, productName: line.productName, quantity: line.quantity, unitName: line.unitName, unitPrice: line.unitPrice, notes: line.notes ?? '' })))
  }, [detailsQuery.data])

  const lookupMutation = useMutation({
    gcTime:0, networkMode:'always',
    mutationFn: async () => {
      const found=await api.post<TradeInCustomer[]>('/api/trade-ins/customers/matches',{phone})
      if(!found.length)throw Error('Chưa có hồ sơ.')
      if(found.length>1){
        const choice=window.prompt('Chọn số thứ tự người bán\n'+found.map((c,i)=>(i+1)+'. '+c.fullName+' · '+c.code).join('\n'))
        const selected=found[Number(choice)-1]
        if(!selected)throw Error('Chưa chọn người bán.')
        return api.post<TradeInCustomer>('/api/trade-ins/customers/'+selected.id,{phone})
      }
      return api.post<TradeInCustomer>('/api/trade-ins/customers/'+found[0]!.id,{phone})
    },
    onSuccess: (customer) => {
      mark({});confirmQr(false);diff.refresh();setFrontImage('');setBackImage('');setCustomerId(customer.id); setFullName(customer.fullName); setPhone(customer.phone ?? phone)
      setCitizenId(customer.citizenId ?? ''); setAddress(customer.address ?? '')
      setCustomerNotice('Đã tìm thấy hồ sơ khách hàng trong hệ thống.')
    },
    onError: (lookupError) => setCustomerNotice(lookupError instanceof Error
      ? lookupError.message
      : 'Chưa tìm thấy khách hàng. Bạn có thể nhập thông tin để tạo hồ sơ mới.'),
  })
  const lastSave=useRef<{key:string;body:string}|undefined>(undefined)
  const saveMutation = useMutation({
    gcTime:0, networkMode:'always',
    mutationFn: (body: unknown) => {
      const serialized=JSON.stringify(body)
      if(!lastSave.current || lastSave.current.body!==serialized)lastSave.current={key:crypto.randomUUID(),body:serialized}
      const options={idempotencyKey:lastSave.current.key}
      return receiptId ? api.put<TradeInDetails>('/api/trade-ins/'+receiptId, body,options) : api.post<TradeInDetails>('/api/trade-ins', body,options)
    },
    onSuccess: record=>{diff.done();onSaved("Đã lưu "+record.number+". "+diff.result)},
  })

  const total = useMemo(() => lines.reduce((sum, line) => sum + line.quantity * line.unitPrice, 0), [lines])
  const totalQuantity = useMemo(() => lines.reduce((sum, line) => sum + line.quantity, 0), [lines])
  const error = detailsQuery.error ?? saveMutation.error
  const locked = readOnly || saveMutation.isPending || Boolean(receiptId && !detailsQuery.data)
  const row=detailsQuery.data
  const snapshot=!!row&&(row.status!=='InProgress'||row.position.hasHistory)
  const diff=useCustomerDiff({id:customerId,row,allowed:eligible,seller:snapshot&&row?row.customer:{fullName,address,phone,citizenId},
    confirmed:!qr,manual,syncOnly:snapshot||readOnly,busy:saveMutation.isPending})
  const cannotSave = locked || diff.loading || snapshot || pendingImages > 0 || lookupMutation.isPending

  function patchLine(key: string, patch: Partial<DraftLine>) { setLines((items) => items.map((line) => line.key === key ? { ...line, ...patch } : line)) }
  function addLine() { setLines((items) => [...items, emptyLine()]) }
  function submit(event: FormEvent) {
    event.preventDefault()
    if (cannotSave) return
    const row=detailsQuery.data
    const image=(next:string,previous?:string)=>next===(previous??'')?'Keep':next?'Replace':'Delete'
    const frontAction=image(frontImage,row?.citizenIdFrontImageDataUrl),backAction=image(backImage,row?.citizenIdBackImageDataUrl)
    if(diff.count&&!window.confirm('Lưu phiếu và cập nhật '+diff.count+' trường trong hồ sơ khách hàng?'))return
    saveMutation.mutate({
      ...diff.payload,
      intent:'Desktop', revision:row?.revision,frontAction,backAction,
      customer: { id: customerId, fullName, phone, address, citizenId:diff.payload.customerUpdate.citizenIdSource==='storedReceipt'||citizenId.includes("•")?undefined:citizenId },
      receivedAtUtc: fromLocalDate(receivedDate), status, notes,
      citizenIdFrontImageDataUrl: frontAction==='Replace'?frontImage:undefined,
      citizenIdBackImageDataUrl: backAction==='Replace'?backImage:undefined,
      lines: lines.map(({ category, productName, quantity, unitName, unitPrice, notes: lineNotes }) => ({ category, productName, quantity, unitName, unitPrice, notes: lineNotes })),
    })
  }
  async function selectIdentityImage(side: IdentitySide, event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0]
    event.target.value = ''
    if (!file) return
    setPendingImages(count => count + 1)
    try {
      setQrNotice('Đang tối ưu ảnh và đọc mã QR trên CCCD…')
      const [dataUrl, qr] = await Promise.all([compressImage(file), desktopQr(file)])
      if (side === 'front') setFrontImage(dataUrl); else setBackImage(dataUrl)
      if (qr) {
        const parsed = qr
        mark({});diff.refresh()
        if (parsed.citizenId){setCitizenId(parsed.citizenId);confirmQr(true)}
        if (parsed.fullName) setFullName(parsed.fullName)
        if (parsed.address) setAddress(parsed.address)
        setQrNotice(parsed.citizenId || parsed.fullName ? 'Đã đọc thông tin từ QR. Vui lòng kiểm tra lại trước khi lưu.' : 'Đã nhận mã QR nhưng chưa nhận diện được cấu trúc; bạn có thể nhập tay.')
      } else {
        setQrNotice('Không tìm thấy QR hoặc trình duyệt chưa hỗ trợ đọc QR. Ảnh vẫn được lưu và các trường có thể nhập tay.')
      }
    } catch (imageError) {
      setQrNotice(imageError instanceof Error ? imageError.message : 'Không thể xử lý ảnh CCCD.')
    } finally {
      setPendingImages(count => count - 1)
    }
  }

  return <div className="tradein-editor-backdrop" role="dialog" aria-modal="true" aria-label={readOnly ? 'Xem phiếu thu hàng' : receiptId ? 'Sửa phiếu thu hàng' : 'Tạo phiếu thu hàng'}>
    <form className="tradein-editor" onSubmit={submit}>
      <header className="tradein-editor-head">
        <div><span>PHIẾU THU HÀNG</span><h2>{receiptId ? `${readOnly ? 'Xem' : 'Sửa'} ${detailsQuery.data?.number ?? 'phiếu thu'}` : 'Tạo phiếu thu mới'}</h2></div>
        <div>{!readOnly && !snapshot && <button className="primary-button" disabled={cannotSave}><Save size={18} /> {saveMutation.isPending ? 'Đang lưu…' : pendingImages ? 'Đang xử lý ảnh…' : diff.label}</button>}<button type="button" className="secondary-button" onClick={onClose}><X size={17} /> Đóng</button></div>
      </header>
      {error && <div role="alert" className="form-alert tradein-alert">{error.message}</div>}
      <div className="tradein-editor-layout">
        {(readOnly||snapshot)&&diff.panel}
        <fieldset className="kh-fields" disabled={locked||snapshot||lookupMutation.isPending}>
        <main>
          <section className="tradein-form-card">
            <div className="tradein-card-title"><span className="tradein-card-icon"><ShieldCheck size={20} /></span><div><h3>THÔNG TIN KHÁCH HÀNG</h3><p>Tra cứu khách cũ theo số điện thoại hoặc nhập mới. Thông tin người bán được lưu trên phiếu.</p></div></div>
            <div className="tradein-customer-grid">
              <label className="phone"><span>Số điện thoại *</span><div className="tradein-phone-control"><input value={phone} disabled={lookupMutation.isPending||!!customerId&&!eligible} onChange={e=>{setPhone(e.target.value);mark({...manual,phone:true});setCustomerNotice('');lookupMutation.reset()}} inputMode="tel" required /><button type="button" className="secondary-button" disabled={!!customerId||!phone.trim() || lookupMutation.isPending} onClick={() => lookupMutation.mutate()}><Search size={17} /> {lookupMutation.isPending ? 'Đang tìm…' : 'Tra cứu'}</button></div></label>
              <label><span>Tên khách hàng *</span><input value={fullName} onChange={e=>{mark({...manual,fullName:true});setFullName(e.target.value)}} required /></label>
              <label><span>Số CCCD</span><input value={citizenId} onChange={e=>{mark({...manual,citizenId:true});confirmQr(false);setCitizenId(e.target.value.replace(/\D/g, ''))}} inputMode="numeric" maxLength={12} /></label>
              <label className="full"><span>Địa chỉ</span><input value={address} onChange={e=>{mark({...manual,address:true});setAddress(e.target.value)}} /></label>
            </div>
            {customerId && <div className="tradein-customer-found"><CheckCircle/> {fullName}
             <button type="button" className="secondary-button" onClick={()=>document.querySelector('.tradein-editor .kh-diff')?.scrollIntoView({block:'center'})}>Đối chiếu</button>
            <button type="button" className="secondary-button" onClick={()=>{if(!confirm('Đổi người bán sẽ bỏ ảnh và thông tin cũ. Tiếp tục?'))return
             setFrontImage('');setBackImage('');setCitizenId('');setAddress('');setFullName('');setPhone('');setCustomerId(undefined);setCustomerNotice('');mark({});confirmQr(false);diff.refresh()
            }}>Đổi khách</button></div>}
            {qr&&<button type="button" onClick={()=>confirmQr(false)}>Xác nhận CCCD đã đối chiếu</button>}
            {!snapshot&&!readOnly&&diff.panel}
            {!customerId && customerNotice && <div className="tradein-qr-notice"><Search size={16} /> {customerNotice}</div>}
          </section>

          <section className="tradein-form-card">
            <div className="tradein-card-title"><span className="tradein-card-icon"><FileScan size={20} /></span><div><h3>ẢNH CĂN CƯỚC CÔNG DÂN</h3><p>Chụp đủ hai mặt. Trình duyệt sẽ thử đọc QR để điền nhanh số CCCD, họ tên và địa chỉ.</p></div></div>
            <div className="identity-capture-grid">
              <IdentityCapture label="Mặt trước" image={frontImage} onCapture={() => frontInput.current?.click()} onRemove={() => setFrontImage('')} />
              <IdentityCapture label="Mặt sau" image={backImage} onCapture={() => backInput.current?.click()} onRemove={() => setBackImage('')} />
            </div>
            <input ref={frontInput} className="sr-only" type="file" accept="image/*" capture="environment" onChange={(event) => void selectIdentityImage('front', event)} />
            <input ref={backInput} className="sr-only" type="file" accept="image/*" capture="environment" onChange={(event) => void selectIdentityImage('back', event)} />
            {qrNotice && <div className="tradein-qr-notice"><FileScan size={16} /> {qrNotice}</div>}
            <p className="identity-privacy-note">Ảnh CCCD là dữ liệu nhạy cảm, chỉ dùng cho nghiệp vụ thu hàng và chỉ người có quyền Thu hàng mới xem được.</p>
          </section>

          <section className="tradein-form-card">
            <div className="tradein-card-title with-action"><span className="tradein-card-icon"><PackageOpen size={20} /></span><div><h3>HÀNG HÓA THU VÀO</h3><p>Có thể nhập nhiều laptop, PC hoặc linh kiện trên cùng một phiếu.</p></div><button type="button" className="secondary-button" onClick={addLine}><Plus size={17} /> Thêm sản phẩm</button></div>
            <div className="tradein-lines">
              {lines.map((line, index) => <article key={line.key} className="tradein-line-card">
                <header><strong>SẢN PHẨM {index + 1}</strong>{lines.length > 1 && <button type="button" className="icon-button danger" onClick={() => setLines((items) => items.filter((x) => x.key !== line.key))} aria-label="Xóa sản phẩm"><Trash2 size={17} /></button>}</header>
                <div className="tradein-line-grid">
                  <label><span>Loại hàng *</span><select value={line.category} onChange={(e) => patchLine(line.key, { category: e.target.value })}><option>Laptop</option><option>PC</option><option>Màn hình</option><option>Linh kiện</option><option>Khác</option></select></label>
                  <label className="name"><span>Tên sản phẩm thu *</span><input value={line.productName} onChange={(e) => patchLine(line.key, { productName: e.target.value })} placeholder="Ví dụ: Dell Latitude 5420 i5 / 8GB / 256GB" required /></label>
                  <label><span>Số lượng *</span><NumberInput value={line.quantity} onChange={(value) => patchLine(line.key, { quantity: value })} /></label>
                  <label><span>Đơn vị</span><select value={line.unitName} onChange={(e) => patchLine(line.key, { unitName: e.target.value })}><option>Cái</option><option>Bộ</option><option>Chiếc</option></select></label>
                  <label><span>Giá thu / sản phẩm *</span><MoneyInput value={line.unitPrice} onChange={(value) => patchLine(line.key, { unitPrice: value })} /></label>
                  <label className="total"><span>Thành tiền</span><output>{formatCurrency(line.quantity * line.unitPrice)}</output></label>
                  <label className="notes"><span>Tình trạng / ghi chú</span><input value={line.notes} onChange={(e) => patchLine(line.key, { notes: e.target.value })} placeholder="Ngoại hình, cấu hình, phụ kiện kèm theo…" /></label>
                </div>
              </article>)}
            </div>
          </section>

          <section className="tradein-form-card tradein-notes-card"><label><span>Ghi chú chung</span><textarea rows={3} value={notes} onChange={(e) => setNotes(e.target.value)} placeholder="Thông tin thỏa thuận, tình trạng kiểm tra hoặc lưu ý khi thanh toán…" /></label></section>
        </main>

        <aside className="tradein-summary-card">
          <span>TỔNG KẾT PHIẾU THU</span>
          {detailsQuery.data?.number && <div className="tradein-summary-code"><small>Mã phiếu</small><strong>{detailsQuery.data.number}</strong></div>}
          <label><span>Ngày thu *</span><input type="date" value={receivedDate} onChange={(e) => setReceivedDate(e.target.value)} required /></label>
          <label><span>Trạng thái *</span><select value={status} onChange={(e) => setStatus(e.target.value as TradeInStatus)}><option value="InProgress">Đang xử lý</option><option value="Completed">Đã hoàn tất</option><option value="Cancelled">Đã hủy</option></select></label>
          <div className="tradein-summary-line"><span>Số dòng sản phẩm</span><strong>{lines.length}</strong></div>
          <div className="tradein-summary-line"><span>Tổng số lượng</span><strong>{totalQuantity}</strong></div>
          <div className="tradein-summary-total"><span>TỔNG TIỀN THU</span><strong>{formatCurrency(total)}</strong></div>
          <p>Giá trị này là số tiền cửa hàng chi để thu hàng; chưa tự động cộng vào tồn kho.</p>
        </aside>
      </fieldset></div>
    </form>
  </div>
}

function IdentityCapture({ label, image, onCapture, onRemove }: { label: string; image: string; onCapture: () => void; onRemove: () => void }) {
  return <article className={`identity-capture ${image ? 'has-image' : ''}`}>
    {image ? <img src={image} alt={`CCCD ${label.toLowerCase()}`} /> : <div><Camera size={28} /><strong>{label}</strong><span>Chưa có ảnh</span></div>}
    <footer><button type="button" className="secondary-button" onClick={onCapture}><Camera size={16} /> {image ? 'Chụp lại' : 'Chụp ảnh'}</button>{image && <button type="button" className="icon-button danger" onClick={onRemove} aria-label={`Xóa ảnh ${label.toLowerCase()}`}><Trash2 size={16} /></button>}</footer>
  </article>
}

function CheckCircle() { return <span aria-hidden="true">✓</span> }
function MoneyInput({ value, onChange }: { value: number; onChange: (value: number) => void }) { return <input className="tradein-money-input" type="text" inputMode="numeric" value={money.format(Math.max(0, Math.round(value || 0)))} onChange={(e) => onChange(Number(e.target.value.replace(/\D/g, '')) || 0)} onFocus={(e) => e.currentTarget.select()} /> }
function NumberInput({ value, onChange }: { value: number; onChange: (value: number) => void }) { return <input type="number" min="0.001" step="0.001" value={value} onChange={(e) => onChange(Number(e.target.value) || 0)} /> }
function emptyLine(): DraftLine { return { key: crypto.randomUUID(), category: 'Laptop', productName: '', quantity: 1, unitName: 'Cái', unitPrice: 0, notes: '' } }
function formatCurrency(value: number) { return `${money.format(Math.max(0, Math.round(value || 0)))} đ` }
function todayLocal() { const now = new Date(); return new Date(now.getTime() - now.getTimezoneOffset() * 60_000).toISOString().slice(0, 10) }
function toLocalDate(value: string) { const date = new Date(value); return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 10) }
function fromLocalDate(value: string) { return new Date(`${value}T12:00:00`).toISOString() }
