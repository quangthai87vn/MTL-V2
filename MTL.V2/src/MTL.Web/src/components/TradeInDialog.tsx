import { Camera, FileScan, PackageOpen, Plus, Save, Search, ShieldCheck, Trash2, X } from 'lucide-react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useMemo, useRef, useState, type ChangeEvent, type FormEvent } from 'react'
import { api } from '../lib/api'
import type { TradeInCustomer, TradeInDetails, TradeInStatus } from '../types'

const money = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 })
type DraftLine = { key: string; category: string; productName: string; quantity: number; unitName: string; unitPrice: number; notes: string }
type IdentitySide = 'front' | 'back'
type BarcodeResult = { rawValue?: string }
type BarcodeDetectorConstructor = new (options?: { formats?: string[] }) => { detect(source: ImageBitmapSource): Promise<BarcodeResult[]> }

export function TradeInDialog({ receiptId, readOnly = false, onClose, onSaved }: { receiptId?: string; readOnly?: boolean; onClose: () => void; onSaved: () => void }) {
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

  const detailsQuery = useQuery({ queryKey: ['trade-in', receiptId], queryFn: () => api.get<TradeInDetails>(`/api/trade-ins/${receiptId}`), enabled: Boolean(receiptId), gcTime: 0, refetchOnWindowFocus: false })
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
    mutationFn: () => api.get<TradeInCustomer>(`/api/trade-ins/customers/lookup?phone=${encodeURIComponent(phone)}`),
    onSuccess: (customer) => {
      setCustomerId(customer.id); setFullName(customer.fullName); setPhone(customer.phone ?? phone)
      setCitizenId(customer.citizenId ?? ''); setAddress(customer.address ?? '')
      setCustomerNotice('Đã tìm thấy hồ sơ khách hàng trong hệ thống.')
    },
    onError: (lookupError) => setCustomerNotice(lookupError instanceof Error
      ? lookupError.message
      : 'Chưa tìm thấy khách hàng. Bạn có thể nhập thông tin để tạo hồ sơ mới.'),
  })
  const saveMutation = useMutation({
    mutationFn: (body: unknown) => receiptId ? api.put<TradeInDetails>(`/api/trade-ins/${receiptId}`, body) : api.post<TradeInDetails>('/api/trade-ins', body),
    onSuccess: onSaved,
  })

  const total = useMemo(() => lines.reduce((sum, line) => sum + line.quantity * line.unitPrice, 0), [lines])
  const totalQuantity = useMemo(() => lines.reduce((sum, line) => sum + line.quantity, 0), [lines])
  const error = detailsQuery.error ?? saveMutation.error
  const locked = readOnly || saveMutation.isPending || Boolean(receiptId && !detailsQuery.data)
  const cannotSave = locked || pendingImages > 0 || lookupMutation.isPending

  function patchLine(key: string, patch: Partial<DraftLine>) { setLines((items) => items.map((line) => line.key === key ? { ...line, ...patch } : line)) }
  function addLine() { setLines((items) => [...items, emptyLine()]) }
  function submit(event: FormEvent) {
    event.preventDefault()
    if (cannotSave) return
    saveMutation.mutate({
      customer: { id: customerId, fullName, phone, address, citizenId },
      receivedAtUtc: fromLocalDate(receivedDate), status, notes,
      citizenIdFrontImageDataUrl: frontImage || undefined,
      citizenIdBackImageDataUrl: backImage || undefined,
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
      const [dataUrl, qr] = await Promise.all([compressImage(file), readQr(file)])
      if (side === 'front') setFrontImage(dataUrl); else setBackImage(dataUrl)
      if (qr) {
        const parsed = parseCitizenQr(qr)
        if (parsed.citizenId) setCitizenId(parsed.citizenId)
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
        <div>{!readOnly && <button className="primary-button" disabled={cannotSave}><Save size={18} /> {saveMutation.isPending ? 'Đang lưu…' : pendingImages ? 'Đang xử lý ảnh…' : receiptId ? 'Cập nhật phiếu thu' : 'Lưu phiếu thu'}</button>}<button type="button" className="secondary-button" onClick={onClose}><X size={17} /> Đóng</button></div>
      </header>
      {error && <div role="alert" className="form-alert tradein-alert">{error.message}</div>}
      <fieldset className="tradein-editor-layout" disabled={locked}>
        <main>
          <section className="tradein-form-card">
            <div className="tradein-card-title"><span className="tradein-card-icon"><ShieldCheck size={20} /></span><div><h3>THÔNG TIN KHÁCH HÀNG</h3><p>Tra cứu khách cũ theo số điện thoại hoặc nhập mới. Dữ liệu sẽ được lưu vào hồ sơ khách hàng.</p></div></div>
            <div className="tradein-customer-grid">
              <label className="phone"><span>Số điện thoại *</span><div className="tradein-phone-control"><input value={phone} onChange={(e) => { setPhone(e.target.value); setCustomerId(undefined); setCustomerNotice(''); lookupMutation.reset() }} inputMode="tel" required /><button type="button" className="secondary-button" disabled={!phone.trim() || lookupMutation.isPending} onClick={() => lookupMutation.mutate()}><Search size={17} /> {lookupMutation.isPending ? 'Đang tìm…' : 'Tra cứu'}</button></div></label>
              <label><span>Tên khách hàng *</span><input value={fullName} onChange={(e) => setFullName(e.target.value)} required /></label>
              <label><span>Số CCCD</span><input value={citizenId} onChange={(e) => setCitizenId(e.target.value.replace(/\D/g, ''))} inputMode="numeric" maxLength={12} /></label>
              <label className="full"><span>Địa chỉ</span><input value={address} onChange={(e) => setAddress(e.target.value)} /></label>
            </div>
            {customerId && <div className="tradein-customer-found"><CheckCircle /> Hồ sơ khách hàng đã có trong hệ thống; thông tin mới sẽ được cập nhật khi lưu phiếu.</div>}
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
      </fieldset>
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

async function compressImage(file: File): Promise<string> {
  if (!file.type.startsWith('image/')) throw new Error('Vui lòng chọn đúng tệp ảnh.')
  const bitmap = await createImageBitmap(file)
  const maxSide = 1600
  const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height))
  const canvas = document.createElement('canvas')
  canvas.width = Math.max(1, Math.round(bitmap.width * scale)); canvas.height = Math.max(1, Math.round(bitmap.height * scale))
  const context = canvas.getContext('2d')
  if (!context) throw new Error('Trình duyệt không thể xử lý ảnh.')
  context.drawImage(bitmap, 0, 0, canvas.width, canvas.height)
  bitmap.close()
  return canvas.toDataURL('image/jpeg', 0.82)
}

async function readQr(file: File): Promise<string | null> {
  const Detector = (window as unknown as { BarcodeDetector?: BarcodeDetectorConstructor }).BarcodeDetector
  if (!Detector) return null
  const bitmap = await createImageBitmap(file)
  try {
    const detector = new Detector({ formats: ['qr_code'] })
    const results = await detector.detect(bitmap)
    return results.find((result) => result.rawValue)?.rawValue ?? null
  } catch { return null } finally { bitmap.close() }
}

function parseCitizenQr(raw: string) {
  const parts = raw.split('|').map((value) => value.trim())
  const citizenId = parts.find((value) => /^\d{9,12}$/.test(value)) ?? ''
  const name = parts.at(2) ?? ''
  return {
    citizenId,
    fullName: /[A-Za-zÀ-ỹ]/.test(name) ? titleCaseName(name) : '',
    address: parts.at(5) ?? '',
  }
}
function titleCaseName(value: string) { return value.toLocaleLowerCase('vi-VN').replace(/(^|\s)\S/g, (letter) => letter.toLocaleUpperCase('vi-VN')) }
