import { AttachPhone, LaterChoice } from '../components/BillContact'
import { lookupCustomer, type Candidate } from '../lib/customerSearch'
import { usePhoneLayout } from './layout'
import { useWizardBack } from './useWizardBack'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal, flushSync } from 'react-dom'
import type { UseQueryResult } from '@tanstack/react-query'
import { ArrowLeft, CalendarDays, Check, ChevronDown, ChevronRight, ClipboardCheck, Laptop, PackagePlus, Percent, Plus, Printer, Trash2, X } from 'lucide-react'
import { processingLabel } from '../lib/invoiceStatus'
import { IntakePicker, type Pick } from './IntakePicker'
import { api, apiFetch, ApiError } from '../lib/api'
import { currency } from '../lib/displayFormat'
import type { CustomerLookup, SalesInvoiceDetails, ServiceType } from '../types'
import type { RepairDeviceDraft } from '../components/SalesInvoiceDialog'
import type { useRepairHistory } from '../components/useRepairHistory'
import { RepairModelHistory } from '../components/RepairModelHistory'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { CustomerCard } from '../components/CustomerEditorDialog'
import { IntakeCustomer, type Client, type Selected } from './IntakeCustomer'
import { IntakePhotos } from './IntakePhotos'
import { accessoryText, requestText, machineError, tokens, toggleToken, uploadsFor, type Photos, type Upload } from './intakeDraft'
import { VoicePanel } from '../components/VoicePanel'
import './repairIntake.css'

type Device = RepairDeviceDraft
type Props = {
  cardProps:React.ComponentProps<typeof CustomerCard>
  voiceAllowed:boolean; startVoice?:string; setDue:(value:string)=>void
  original?: SalesInvoiceDetails; initialPhotos: Photos
  quoteLocked: boolean; lockedMachines:string[]; canAddMachine:boolean
  canChangeCustomer:boolean; canSearch:boolean; readOnly:boolean; notesOnly:boolean
  extra:(changed:boolean)=>ReactNode; restore:()=>void; addPicks:(picks:Pick[])=>void
  update:()=>Promise<SalesInvoiceDetails>
  repairSubtotal:number; saleSubtotal:number; reduction:number
  customer: Client
  later:React.ComponentProps<typeof LaterChoice>
  selectCustomer: (value: Selected) => void
  devices: Device[]
  setDevices: (devices: Device[]) => void
  newDevice: () => Device
  change: (key: string, patch: Partial<Device>) => void
  history?: {id: string; source: ReturnType<typeof useRepairHistory>}
  services: UseQueryResult<ServiceType[]>
  toggleService: (key: string, id: string) => void
  prices: (d: Device, remove:(id:string,name:string)=>void) => ReactNode
  invoiceDate: string; due: string; issuer: string; dates: ReactNode
  notes: string; internalNote: string; printNotes: string; notesFields: ReactNode
  payment: ReactNode; paymentMode: string; products: ReactNode; promotions: ReactNode
  paymentSummary?: ReactNode; paymentError?: string
  savedPayment?: (canPost: boolean) => ReactNode
  adminRevision?: () => void
  lines: { key: string; productId?:string; name: string; quantity: number; unitPrice: number; discountAmount: number }[]
  discounts: {key: string; name: string; amount: number; voucherCode?: string}[]
  subtotal: number; total: number; paid: number; outstanding: number
  voucherBusy: boolean; pendingLine: boolean; pendingOffer: boolean; recheckOffers: () => Promise<void>
  validate: () => string; request: () => object
  create: (body: object, key: string) => Promise<SalesInvoiceDetails>
  onClose: () => void; onFinish: (invoice: SalesInvoiceDetails, action:'view' | 'close') => void
}

const titles = ['Khách hàng', 'Thông tin máy', 'Dịch vụ dự kiến', 'Sản phẩm & ưu đãi', 'Ảnh khi nhận máy', 'Khách hàng thanh toán']
const paymentStep = titles.length
const date = (value: string) => value.split('T')[0]!.split('-').reverse().join('/')
function ServiceChooser({p,device}:{p:Props;device:Device}) {
  const [expanded, expand] = useState(false)
  const [term, filter] = useState('')
  const fold = (s:string)=>s.normalize('NFD').replace(/\p{M}/gu,'').toLowerCase().replace(/đ/g,'d')
  const active = (p.services.data??[]).filter(s=>s.isActive)
  const isCategory = (s:ServiceType)=>['LAPTOP','PC'].includes(s.code.toUpperCase())
  const quick = [...active.filter(s=>!isCategory(s)),...active.filter(isCategory)].slice(0,6)
  const visible = expanded ? active.filter(s=>fold(s.name+' '+s.code).includes(fold(term.trim()))) : quick
  function choose(id:string, chosen:boolean) {
    flushSync(()=>{
      if (!chosen) p.toggleService(device.key,id)
      expand(false); filter('')
    })
    const field = document.getElementById('ri-amount-'+device.key+'-'+id)
    field?.focus({preventScroll:true})
    field?.scrollIntoView({block:'nearest'})
  }
  return <>
    {p.services.isLoading && <p>Đang tải dịch vụ…</p>}
    {p.services.isError && <button onClick={()=>void p.services.refetch()}>Chưa tải được dịch vụ · Thử lại</button>}
    {expanded && <input type="search" aria-label="Tìm dịch vụ" placeholder="Tên hoặc mã dịch vụ" autoFocus
      value={term} onChange={e=>filter(e.target.value)}/>}
    <div className="ri-catalog">{visible.map(s=>{
      const chosen = device.services.some(item=>item.serviceTypeId===s.id)
      return <button key={s.id} aria-pressed={chosen} onClick={()=>choose(s.id,chosen)}>
        {chosen ? <Check size={15}/> : <Plus size={15}/>}{s.name}</button>
    })}</div>
    {expanded && !visible.length && <small>Không tìm thấy dịch vụ.</small>}
    <button className="ri-outline" aria-expanded={expanded} onClick={()=>{expand(!expanded);filter('')}}>
      {expanded ? 'Thu gọn danh mục' : <><Plus size={17}/>Thêm dịch vụ</>}</button>
  </>
}

const money = (v: number) => currency.format(v)
const message = (e: unknown) => e instanceof Error ? e.message : 'Không thể kết nối. Vui lòng thử lại.'

function MachineFields({ d, p }: { d: Device; p: Props }) {
  const [other, setOther] = useState(false)
  const accessories = ['Sạc','Túi','Chuột','Không']
  const extra = !!d.accessories
  function chips(items: string[], field: 'accessoryChoices' | 'issues') {
    return items.map(item => <button key={item} aria-pressed={tokens(d[field] ?? '').includes(item)}
      onClick={() => {
        if (item === 'Không') setOther(false)
        p.change(d.key, {
          [field]: toggleToken(d[field] ?? '', item, field === 'accessoryChoices' ? 'Không' : undefined),
          ...(item === 'Không' && { accessories:'' }),
        })
      }}>{item}</button>)
  }
  return <>
    <span className="ri-input"><Laptop size={20}/><input id="ri-model" value={d.deviceModel} maxLength={300}
      placeholder="Nhập tên laptop, PC…" onChange={e => p.change(d.key, {deviceModel:e.target.value})}/></span>
    {p.history && <details className="ri-history"><summary>Lịch sử máy theo model<ChevronDown size={17}/></summary>
      <p>Đối chiếu serial trước khi xác định cùng thiết bị.</p>
      <RepairModelHistory key={p.history.id} customerId={p.history.id} history={p.history.source} model={d.deviceModel}
        onSelect={deviceModel => p.change(d.key, { deviceModel })}/>
    </details>}
    <div className="ri-group">
      <label htmlFor="ri-request">Khách báo / Yêu cầu sửa chữa</label>
      <div className="ri-chips">{chips(['Mất nguồn','Máy chậm','Nóng máy'], 'issues')}</div>
      <textarea id="ri-request" rows={2} placeholder="Bổ sung yêu cầu của khách" value={d.customerRequest}
        onChange={e => p.change(d.key, {customerRequest:e.target.value})}/>
    </div>
    <div className="ri-group">
      <strong>Phụ kiện nhận kèm</strong>
      <div className="ri-chips">{chips(accessories, 'accessoryChoices')}
        <button aria-expanded={other || extra} onClick={() => {
          if (d.accessoryChoices === 'Không') p.change(d.key, {accessoryChoices:''})
          setOther(!other)
        }}>Khác</button>
      </div>
      {(other || extra) && <input aria-label="Phụ kiện khác" placeholder="Nhập thêm phụ kiện…" value={d.accessories}
        onChange={e => p.change(d.key, {accessories:e.target.value})}/>}
    </div>
    <label>Tình trạng lúc nhận<input value={d.deviceCondition} placeholder="Xước nắp, móp góc trái…" onChange={e => p.change(d.key, {deviceCondition:e.target.value})}/></label>
    <details open={!!d.serialNumber || undefined}><summary>Serial / Service Tag<ChevronDown size={17}/></summary>
      <input aria-label="Serial / Service Tag" maxLength={200} placeholder="Nhập số serial" value={d.serialNumber} onChange={e => p.change(d.key, {serialNumber:e.target.value})}/>
    </details>
  </>
}

function Totals({p, showBalance = true}: {p: Props; showBalance?: boolean}) {
  const old = p.original
  if (!old && !p.subtotal && !p.lines.length && !p.devices.some(d => d.services.length))
    return <strong className="ri-quote">Chưa báo giá</strong>
  return <div className="ri-totals">
    {p.repairSubtotal > 0 && <div>Tiền sửa<b>{money(p.repairSubtotal)}</b></div>}
    {p.saleSubtotal > 0 && <div>Hàng và dịch vụ thêm<b>{money(p.saleSubtotal)}</b></div>}
    {p.reduction > 0 && <><div>Tạm tính<b>{money(p.subtotal)}</b></div><div>Giảm giá<b>−{money(p.reduction)}</b></div></>}
    {!!old?.taxAmount && <div>Thuế<b>{money(old.taxAmount)}</b></div>}
    <div>Khách cần trả<b>{money(p.total)}</b></div>
    {old && old.totalAmount !== p.total && <div>So với phiếu đã lưu<b>{p.total > old.totalAmount ? '+' : ''}{money(p.total - old.totalAmount)}</b></div>}
    {showBalance && <>
    <div>{old ? 'Đã thu' : p.paymentMode === 'Deposit' ? 'Nhận cọc' : 'Thu lần này'}<b>{money(p.paid)}</b></div>
    {p.paid > p.total
      ? <div className="ri-warning">Thu dư · Chưa hoàn<b>{money(p.paid - p.total)}</b></div>
      : <div>Còn phải thu<b>{money(p.outstanding)}</b></div>}
    </>}
  </div>
}

function groups(p: Props, photos: Photos) {
  return [
    p.customer,
    [p.devices.map(d => ({ ...d, services: undefined })), p.invoiceDate,p.due,p.notes,p.printNotes],
    p.devices.map(d => [d.key,d.services]),
    [p.lines,p.discounts],
    Object.entries(photos).filter(([,list]) => list.length).map(([id,list]) => [id,list.map(photo => photo.id)]),
  ].map(value => JSON.stringify(value))
}

function Review({p, photos, edit, changes, zoom}: {
  p: Props; photos: Photos; edit: (step:number, key?:string) => void; changes:boolean[]; zoom:(url:string)=>void
}) {
  function title(n:number, label:string, key?:string, action='Sửa') {
    const frozen = key && p.lockedMachines.includes(key)
    // Collection is a separate operation. The saved-payment panel enforces its own permissions.
    const enabled = n === paymentStep ? !p.original || !!p.savedPayment
      : !p.readOnly && (n === 1 || n === 2 && !key ? true : !frozen && !p.quoteLocked)
    return <div className="ri-row">
      <strong>{label}{p.original && changes[n-1] && <small className="ri-modified">Đã sửa</small>}</strong>
      {enabled && <button onClick={() => edit(n,key)}>{action}</button>}
    </div>
  }
  return <>
    {p.original && <div className="ri-state">{processingLabel(p.original.repairStatus)} · {p.devices.length} máy
      {p.readOnly ? ' · Chỉ xem' : p.notesOnly ? ' · Chỉ sửa ghi chú' : ''}</div>}
    <section>{title(1,'1 · Khách hàng',undefined,p.canChangeCustomer ? 'Sửa' : 'Xem')}
      {p.customer.deferred ? <strong>{p.customer.name || 'Chờ bổ sung SĐT'}</strong> :
      <CustomerCard {...p.cardProps} source="repair" change={p.canChangeCustomer?()=>edit(1):undefined}/> }
      {p.original && <AttachPhone invoice={p.original} disabled={changes.some(Boolean)} done={p.onClose}/>}
    </section>
    <section>
      {title(2, '2 · Hẹn trả · ' + (p.due ? date(p.due) : 'Chưa hẹn'), undefined, p.notesOnly ? 'Ghi chú' : 'Sửa')}
      <small>Ngày lập {date(p.invoiceDate)} · {p.issuer}</small>
      {p.internalNote && <p style={{ whiteSpace:'pre-line' }}>Nội bộ · {p.internalNote}</p>}
      {p.printNotes && <p>Ghi chú in · {p.printNotes}</p>}
      {p.devices.map((d,i) => <div key={d.key}>
        {title(2,'Máy ' + (i+1) + ' · ' + d.deviceModel,d.key)}
        {d.serialNumber && <p>Serial · {d.serialNumber}</p>}
        <p>Yêu cầu · {requestText(d) || 'Chưa ghi nhận'}</p>
        <p className={!accessoryText(d) ? 'ri-warning' : ''}>Phụ kiện · {accessoryText(d) || 'Chưa xác nhận'}</p>
        <p>Tình trạng · {d.deviceCondition || 'Chưa ghi nhận'}</p>
      </div>)}
    </section>
    <section><strong>3 · Dịch vụ dự kiến</strong>
      {p.devices.map((d,i) => <div key={d.key}>
        {title(3,'Máy ' + (i+1) + ' · ' + d.deviceModel,d.key)}
        {!d.services.length && <p>Chưa chọn dịch vụ</p>}
        {d.services.map(s => {
          const name = p.original?.repairs?.find(m => m.id === d.id)?.services?.find(t => t.id === s.serviceTypeId)?.name ??
            p.services.data?.find(t => t.id === s.serviceTypeId)?.name ?? 'Dịch vụ'
          return <p key={s.serviceTypeId}>{[name,s.notes,s.warrantyPeriod,s.pending ? "Chưa báo giá" : money(s.amount)].filter(Boolean).join(' · ')}</p>
        })}
      </div>)}
    </section>
    <section>
      {title(4,'4 · Sản phẩm & ưu đãi',undefined,p.lines.length || p.discounts.length ? 'Sửa' : 'Thêm sản phẩm')}
      {p.lines.map(l => <p key={l.key}>{l.quantity} × {l.name} · {money(l.quantity * l.unitPrice - l.discountAmount)}</p>)}
      {p.discounts.map(d => <p key={d.key}>{d.name} {d.voucherCode} · −{money(d.amount)}</p>)}
    </section>
    <section><strong>5 · Ảnh khi nhận máy</strong>
      {p.devices.map((d,i) => <div key={d.key}>
        {title(5,'Máy ' + (i+1) + ' · ' + (photos[d.key]?.length ?? 0) + ' ảnh',d.key,photos[d.key]?.length ? 'Sửa' : 'Thêm ảnh')}
        <div className="ri-mini">{photos[d.key]?.map(photo =>
          <button key={photo.id} onClick={() => zoom(photo.image)}><img src={photo.image} alt={'Ảnh ' + d.deviceModel}/></button>)}</div>
      </div>)}
    </section>
    <section className="ri-payment-review">
      {title(paymentStep, paymentStep + ' · Khách hàng thanh toán', undefined, p.original ? 'Mở' : 'Sửa')}
      {!p.original && (p.paymentSummary ?? <p>{!p.paid ? 'Thanh toán sau' : p.outstanding ? 'Trả trước một phần' : 'Thanh toán đủ'}</p>)}
      <Totals p={p}/>
    </section>
  </>
}

type Question = { text: string; detail: string; accept: string; action: () => void }

export function RepairIntake(p: Props) {
  const updating = !!p.original
  const [voiceInvoice,voiceSaved]=useState<SalesInvoiceDetails>()
  const [voice,toggleVoice]=useState(!updating && !!p.startVoice)
  const [step, setStep] = useState(updating ? paymentStep : 1)
  const [review, setReview] = useState(updating)
  const [initial] = useState(() => groups(p,p.initialPhotos))
  const restoreGroup = useRef<(() => void) | null>(null)
  const [picker, openPicker] = useState(false)
  const [changing, changeCustomer] = useState(false)
  const [editing, setEditing] = useState(false)
  const [active, setActive] = useState(p.devices[0]!.key)
  const [expanded, expand] = useState(false)
  const [offers, showOffers] = useState(false)
  const [photos, setPhotos] = useState<Photos>(p.initialPhotos)
  const [zoom, setZoom] = useState('')
  const [phone, setPhone] = useState(p.customer.phone)
  const [name, setName] = useState(p.customer.id ? '' : p.customer.name)
  const [question, ask] = useState<Question>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState<SalesInvoiceDetails>()
  const [printing, print] = useState(false)
  const [failed, setFailed] = useState<Upload[]>([])
  const [unknown, setUnknown] = useState(false)
  const [dirty, mark] = useState(false)
  const pending = useRef<{ key: string; body: object; print: boolean } | null>(null)
  const lock = useRef(false)
  const [customerFooter, setCustomerFooter] = useState<HTMLDivElement | null>(null)
  const scroll = useRef<HTMLDivElement>(null)
  const root = useRef<HTMLDivElement>(null)
  const current = p.devices.find(d => d.key === active) ?? p.devices[0]!
  const waiting = busy || p.voucherBusy
  const frozen = p.quoteLocked || p.lockedMachines.includes(current.key)
  const changes = groups(p,photos).map((value,i) => value !== initial[i])
  const paymentIssue = updating ? '' : p.paymentError ?? ''
  const validation = paymentIssue || p.validate()
  const invalid = validation || (p.pendingLine || p.pendingOffer ? 'Hãy hoàn tất dòng đang nhập ở bước 4.' : '')
  const files = uploadsFor(p.devices, photos)
  const hasItems = !!(p.lines.length || p.discounts.length)
  const hasOffers = p.discounts.length > 0
  const voucherNotice = !updating && p.discounts.some(d => d.voucherCode)
    ? 'Khi đổi số tiền hoặc giỏ hàng, cần nhập lại voucher ở bước 4.' : ''
  const voiceAvailable=!p.customer.deferred && !updating && p.voiceAllowed && step===1 && p.paymentMode==='PayLater' && !hasItems && !files.length && p.devices.length===1 &&
    !current.deviceModel && !current.serialNumber && !current.customerRequest && !current.deviceCondition &&
    !accessoryText(current) && !requestText(current) && !current.services.length && !p.notes && !p.printNotes && !p.paid && !p.pendingLine && !p.pendingOffer
  const changed = updating ? changes.some(Boolean) || p.pendingLine || p.pendingOffer : p.customer.deferred || dirty || !!phone || !!name || p.devices.length > 1 || !!files.length || hasItems

  const wide = !usePhoneLayout() && !editing && !saved && !review && !(voiceAvailable && voice)
  const show = (n:number) => step === n || wide
  const contactReady = Boolean(p.customer.deferred || p.customer.phone && p.customer.name && phone === p.customer.phone && !changing)
  const direct = wide && step !== 1 && contactReady

  function visit(value: number, key?: string) {
    setStep(value)
    if (key) setActive(key)
    setError('')
    setReview(false)
    if (value === 1) changeCustomer(false)
    if (value === 4) showOffers(hasOffers || p.pendingOffer)
    scroll.current?.scrollTo(0,0)
  }

  function finish(action:'view' | 'close') {
    if (!saved || waiting) return
    if (failed.length) ask({text:'Bỏ ảnh chưa tải?', detail:'Phiếu đã lưu. Các ảnh chưa gửi sẽ bị bỏ.', accept:'Bỏ ảnh', action:() => p.onFinish(saved,action)})
    else p.onFinish(saved,action)
  }
  function close() {
    if (waiting) return
    if (voiceInvoice) return p.onFinish(voiceInvoice,'close')
    if (saved) return finish('close')
    if (changed || unknown || voiceAvailable && voice) ask({
      text:updating ? 'Bỏ thay đổi?' : 'Bỏ phiếu đang nhập?', detail: unknown ? 'Chưa rõ kết quả lưu. Kiểm tra danh sách hóa đơn trước khi lập phiếu khác.' : 'Dữ liệu và ảnh chưa lưu sẽ bị bỏ.',
      accept:updating ? 'Bỏ thay đổi' : 'Bỏ phiếu', action:p.onClose,
    })
    else p.onClose()
  }
  function summary(cancel = false) {
    if (cancel) restoreGroup.current?.()
    restoreGroup.current = null
    setError(''); setEditing(false); setReview(true)
    if (!updating) setStep(paymentStep)
  }
  function editGroup(n:number, key?:string) {
    restoreGroup.current = updating && n === paymentStep ? null : () => {
      p.restore(); setPhotos(photos); setPhone(p.customer.phone); setName(p.customer.id ? '' : p.customer.name)
    }
    setEditing(true); expand(n === 2 && !key); visit(n,key)
  }
  function back() {
    const dialog = document.querySelector<HTMLDialogElement>('dialog[open]')
    if (dialog) {
      if (dialog.dispatchEvent(new Event('cancel',{cancelable:true}))) dialog.close()
      return
    }
    const printDialog = document.querySelector<HTMLElement>('.save-print-backdrop')
    if (!printing && printDialog) {
      printDialog.dispatchEvent(new MouseEvent('mousedown', {bubbles:true}))
      return
    }
    if (picker) return openPicker(false)
    if (printing) return print(false)
    if (question) return ask(undefined)
    if (zoom) return setZoom('')
    if (waiting) return
    if (saved || unknown) return close()
    if (review) {
      if (updating) return close()
      setReview(false); setEditing(false); setError(''); return
    }
    if (editing) return summary(true)
    if (step === 1 && updating) return summary()
    if (step === 1) close()
    else visit(step - 1)
  }

  // A single same-route history entry consumes Back without remounting the sales page.
  useWizardBack(root, back, saved ? !!failed.length : changed || unknown || waiting)
  useEffect(() => {
    const dialog = root.current?.querySelector<HTMLElement>('.ri-overlay:last-child [role=dialog]')
    ;(dialog ?? root.current)?.focus({preventScroll:true})
  }, [step, review, question, zoom, saved])

  async function select(row?: Candidate) {
    if (waiting) return
    setBusy(true)
    setError('')
    try {
      const value: Selected = row ? await lookupCustomer(row)
        : {phone:phone.replace(/\D/g,''), fullName:name.trim()}
      if (!value.phone || value.phone.replace(/\D/g,'').length < 8 || !value.fullName.trim()) {
        setError('Khách hàng cần có họ tên và số điện thoại hợp lệ.'); return
      }
      const different = !!p.customer.phone && (p.customer.id !== value.id || p.customer.phone !== value.phone)
      async function apply() {
        setBusy(true)
        try {
          if (different && hasOffers) await p.recheckOffers()
          p.selectCustomer(value)
          changeCustomer(false); setPhone(value.phone!)
          setName(value.id ? '' : value.fullName)
          if (different) mark(true)
          if (editing) summary()
          else { setEditing(false); visit(2) }
        } catch (e) { setError('Chưa đổi khách. Hãy kiểm tra lại ưu đãi. ' + message(e)) }
        finally { setBusy(false) }
      }
      if (different && (p.devices.some(d => d.deviceModel || requestText(d) || accessoryText(d) || d.serialNumber || d.services.length || d.deviceCondition) || files.length || hasItems || dirty))
        ask({text:'Đổi khách hàng?',detail:'Chuyển dữ liệu đã nhập, ' + p.devices.length + ' máy và ' + files.length + ' ảnh sang ' + value.fullName + '? Hãy kiểm tra đúng chủ máy.',accept:'Đổi khách',action:() => void apply()})
      else await apply()
    } catch (e) { setError('Chưa chọn được khách. ' + message(e)) }
    finally { setBusy(false) }
  }

  function next() {
    if (waiting) return
    if (direct && updating) return summary()
    if (step === paymentStep && updating) return summary()
    if (direct || step === 2 || editing || step === paymentStep) {
      const problem = machineError(p.devices, p.invoiceDate, p.due || (updating && !p.original?.expectedReturnAtUtc ? p.invoiceDate : ''))
      if (problem) {
        visit(2,problem.key)
        if (!problem.key) expand(true)
        setError(problem.message)
        return
      }
    }
    if (direct || step === 4 || editing || step === paymentStep) {
      if (p.pendingLine || p.pendingOffer || p.lines.some(l => !Number.isInteger(l.quantity) || l.quantity < 1)) {
        visit(4)
        setError('Kiểm tra số lượng, thêm dòng đang nhập hoặc xóa nội dung chưa áp dụng.')
        return
      }
    }
    if (!direct && !editing && step < paymentStep) { visit(step + 1); return }
    if (paymentIssue) { visit(paymentStep); return }
    if (!updating && validation) { visit(2); expand(true); setError(validation); return }
    summary()
  }

  async function sendPhotos(invoice: SalesInvoiceDetails, items: Upload[]) {
    const missing: Upload[] = []
    for (const file of items) {
      try {
        if (!(invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []).some(r => r.id === file.machineId)) throw new Error('Không khớp mã máy.')
        await api.put('/api/sales/' + invoice.id + '/intake-photos/' + file.machineId + '/' + file.slot, {image:file.image})
      } catch { missing.push(file) }
    }
    setFailed(missing)
    return !missing.length
  }
  async function submit(withPrint: boolean) {
    if (lock.current || waiting || saved) return
    const issue = paymentIssue || p.validate()
    if (!pending.current && issue) return setError(issue)
    lock.current = true
    setBusy(true)
    setError('')
    try {
      if (updating) {
        try {
          const invoice = await p.update()
          setSaved(invoice)
          setReview(false)
          if (await sendPhotos(invoice,files)) p.onFinish(invoice,'view')
        } catch (e) {
          setError(message(e))
        }
        return
      }
      pending.current ??= {key:'intake-' + crypto.randomUUID(), body:p.request(), print:withPrint}
      const attempt = pending.current
      let invoice: SalesInvoiceDetails | undefined
      if (unknown) {
        try {
          invoice = await apiFetch<SalesInvoiceDetails>('/api/sales/intake-result', {
            cache:'no-store', headers:{'Idempotency-Key':attempt.key},
          })
        } catch (e) {
          if (!(e instanceof ApiError && e.status === 404)) {
            setError('Chưa đối soát được phiếu. ' + message(e)); return
          }
        }
      }
      invoice ??= await p.create(attempt.body, attempt.key)
      setSaved(invoice)
      setReview(false)
      setUnknown(false)
      if (await sendPhotos(invoice, files)) print(attempt.print)
    } catch (e) {
      if (e instanceof ApiError && e.status >= 400 && e.status < 500 && e.status !== 408 && (!unknown || e.status === 400 || e.status === 422)) {
        setUnknown(false)
        pending.current = null
        setError(e.message)
      } else {
        setUnknown(true)
        setError('Chưa xác nhận được kết quả lưu. Kiểm tra lại bằng cùng mã yêu cầu để tránh tạo trùng phiếu.')
      }
    } finally { setBusy(false); lock.current = false }
  }
  async function retryImages() {
    if (!saved || lock.current) return
    lock.current = true
    setBusy(true)
    try {
      if (await sendPhotos(saved, failed)) {
        if (updating) p.onFinish(saved,'view')
        else print(!!pending.current?.print)
      }
    } finally { setBusy(false); lock.current = false }
  }

  const chooser = (service:boolean) => <section className="ri-card ri-switch">
    {p.devices.map((d,i) => <button aria-pressed={current.key === d.key} key={d.key} onClick={() => { setActive(d.key); setError('') }}>
      <Laptop size={19}/><strong>{p.devices.length > 1 && (i+1) + ' · '}{d.deviceModel}</strong>
      <span>{service ? d.services.length + ' mục' : (photos[d.key]?.length ?? 0) + ' ảnh'}</span>
    </button>)}
  </section>
  const overlay = !!question || !!zoom || review || printing || picker
  const savedPaymentStep = step === paymentStep && updating
  const action = savedPaymentStep ? 'Về phiếu' : editing ? 'Xong' : step === paymentStep ? 'Xem phiếu' : 'Tiếp tục'
  return createPortal(<>
    <div ref={root} tabIndex={-1} data-wide={wide || undefined} className="ri-root ri-adaptive no-print"  role="dialog" aria-modal="true" aria-label="Phiếu tiếp nhận" onChangeCapture={() => mark(true)}>
      <div className="ri-frame" inert={overlay}>
        <header className="ri-head">
          {!saved && <button aria-label="Quay lại" disabled={waiting} onClick={back}><ArrowLeft/></button>}
          <h1>{saved ? 'Phiếu tiếp nhận' : voiceAvailable && voice ? 'Tiếp nhận nhanh' : wide ? (p.original?.number ?? 'Tiếp nhận sửa chữa') : titles[step-1]}</h1>
          {!saved && <span>Bước {step}/{titles.length}</span>}
          <button aria-label="Đóng phiếu" disabled={waiting} onClick={close}><X/></button>
          {!saved && <progress max={titles.length} value={step} aria-label="Tiến trình tiếp nhận"/>}
        </header>
        <div className="ri-scroll" ref={scroll} inert={waiting}>
          <div className="ri-content" key={saved?.id}>
          {saved ? <section className="ri-card ri-done">
            <ClipboardCheck size={40}/>
            <h2>Đã lưu phiếu {saved.number}</h2>
            <p>{saved.customerName} · {p.devices.length} máy</p>
            <p>Đã thu {money(saved.paidAmount)} · Còn phải thu {money(saved.outstandingAmount)}</p>
            {busy ? <p role="status">Đang gửi ảnh…</p> : failed.length > 0 ? <>
              <p role="alert">Chưa gửi được {failed.length} ảnh. Phiếu đã lưu, không cần lập lại.</p>
              {failed.map(f => <div className="ri-row" key={f.id}>
                <span>{f.model} · Ảnh {f.slot+1}</span>
                <button onClick={() => ask({text:'Bỏ ảnh chưa gửi?',detail:f.model,accept:'Bỏ ảnh',action:() => {
                  setFailed(failed.filter(item => item !== f))
                  if (failed.length === 1 && pending.current?.print) print(true)
                }})}>Bỏ ảnh</button>
              </div>)}
              <button className="ri-primary" onClick={retryImages}>Thử gửi lại ảnh</button>
            </> : files.length > 0 && <p>Đã hoàn tất xử lý ảnh tiếp nhận.</p>}
            <button className="ri-outline" disabled={busy} onClick={() => print(true)}><Printer size={18}/> In lại</button>
            <button className="ri-primary" disabled={busy} onClick={() => finish('view')}>Xem phiếu</button>
          </section> : <>
          <div className="ri-left">
          <div className="ri-stage"><h2>Khách hàng</h2>
          {step===1 && !updating && !(voiceAvailable && voice) && <LaterChoice {...p.later} repair disabled={waiting} change={next=>{
            p.later.change(next);setPhone('');setName('');changeCustomer(false);setError('')
          }}/>}
          {p.customer.deferred && (step>1 || updating) && <p className="bill-later">{p.customer.name || 'Chờ bổ sung SĐT'} · Chưa có SĐT</p>}
          {!p.customer.deferred && (step>1 || (step===1&&!changing&&p.customer.id)) && <CustomerCard {...p.cardProps} source="repair"
            save={(row,old)=>{p.cardProps.save(row,old);setPhone(row.phone??'')}}
            change={p.canChangeCustomer?()=>{visit(1);changeCustomer(true);setPhone('');setName('')}:undefined}/>}
          {step === 1 && updating && !changing && <section className="ri-card">
            <button className="ri-primary" onClick={() => editing ? summary() : visit(2)}>{editing ? 'Xong' : 'Tiếp tục'}</button>
          </section>}
          {step === 1 && (!updating || changing) && p.customer.phone && phone !== p.customer.phone && <button className="ri-outline" onClick={() => {
            changeCustomer(false); setPhone(p.customer.phone); setName(p.customer.id ? '' : p.customer.name); if (editing) summary(true); else visit(2)
          }}>Giữ khách hiện tại · {p.customer.name}</button>}
          {voiceAvailable && <VoicePanel link={p.startVoice} phone={phone} open={voice} toggle={toggleVoice}
            saved={voiceSaved} finish={async id=>p.onFinish(await api.get<SalesInvoiceDetails>('/api/sales/'+id),'view')}
            apply={async d=>{
              const value:Selected=d.customerId?await api.post<CustomerLookup>('/api/customers/lookup',{phone:d.phone,customerId:d.customerId}):{phone:d.phone,fullName:d.name}
              const devices=d.devices.map(m=>({...p.newDevice(),key:m.id,deviceModel:m.model,customerRequest:m.issue,
                accessories:m.accessories,deviceCondition:m.condition,serialNumber:m.serial??'',
                services:(m.services??[]).map(s=>({serviceTypeId:s.serviceTypeId,notes:'',warrantyPeriod:'3 tháng',amount:s.amount??0}))}))
              await api.post('/api/voice/drafts/'+d.id+'/cancel',d.version)
              setPhone(d.phone);setName(value.id?'':d.name);mark(true)
              if(d.appointment)p.setDue(d.appointment)
              if(devices.length)p.setDevices(devices)
              if(value.fullName&&value.phone){p.selectCustomer(value);visit(2,devices[0]?.key)}
            }}/>}
          {!p.customer.deferred && step === 1 && (!voiceAvailable||!voice) && (!updating || changing) && <IntakeCustomer key={changing?'change':'search'} footer={customerFooter} phone={phone} name={name} setName={setName} busy={busy} select={select}
            setPhone={s => { setPhone(s); setError(''); if (p.customer.id) setName('') }}/>}
          </div>
          {show(2) && <div className="ri-stage"><h2>Thông tin máy</h2>
            {p.devices.map((d,i) => d.key !== current.key
              ? <button key={d.key} className="ri-card ri-collapsed" onClick={() => setActive(d.key)}>
                <Laptop size={20}/><strong>Máy {i+1} · {d.deviceModel || 'Chưa nhập model'}</strong><ChevronRight size={18}/>
              </button>
              : <section className="ri-card ri-device" key={d.key}>
                <div className="ri-row">
                  <label htmlFor="ri-model">{p.devices.length > 1 && 'Máy ' + (i+1) + ' · '}Model máy *</label>
                  {p.canAddMachine && <button onClick={() => {
                    const fresh = p.newDevice()
                    p.setDevices([...p.devices, fresh]); setActive(fresh.key); setError('')
                    requestAnimationFrame(() => document.getElementById('ri-model')?.scrollIntoView({block:'center'}))
                  }}><Plus size={17}/>Thêm máy</button>}
                </div>
                {frozen ? <p>{d.deviceModel} · Đã khóa thông tin máy</p> : <MachineFields p={p} d={d}/>}
                {!d.id && !frozen && p.devices.length > 1 && <button className="ri-text" onClick={() => ask({
                  text:'Xóa máy ' + (i+1) + '?', detail:'Bỏ thông tin, dịch vụ và ảnh của ' + (d.deviceModel || 'máy này') + '.' + (d.services.some(s => s.amount) && voucherNotice ? ' ' + voucherNotice : ''),accept:'Xóa máy',
                  action:() => {
                    const rest = p.devices.filter(item => item.key !== d.key)
                    p.setDevices(rest); setActive(rest[0]!.key)
                    const kept = {...photos}; delete kept[d.key]; setPhotos(kept); setError('')
                  },
                })}><Trash2 size={17}/> Xóa máy</button>}
              </section>)}
            <section className="ri-card ri-options">
              <button aria-expanded={expanded} onClick={() => expand(!expanded)}><CalendarDays size={19}/> Hẹn trả & ghi chú<ChevronDown size={18}/></button>
              {expanded && <>
                <small>{p.original?.number ?? 'Mã tự sinh khi lưu'} · {p.issuer}</small>
                {!p.notesOnly && p.dates}{p.notesFields}
              </>}
            </section>
          </div>}
          </div>
          <div className="ri-center">
          {show(3) && <div className="ri-stage"><h2>Dịch vụ dự kiến</h2>{chooser(true)}
            {frozen ? <p>Máy đã khóa dịch vụ.</p> : <section className="ri-card">
              <ServiceChooser key={current.key} device={current} p={p}/>
              {voucherNotice && <p className="ri-warning">{voucherNotice}</p>}
              {current.services.length ? <div className="ri-row ri-machine-amount">
                <span>{current.services.length} dịch vụ · Máy này</span>
                <strong>{current.services.every(s=>s.pending)?'Chưa báo giá':money(current.services.reduce((n,s)=>n+s.amount,0))}</strong>
              </div> : <small>Có thể để trống khi chờ chẩn đoán.</small>}
              {p.prices(current,(id,name)=>ask({text:'Xóa dịch vụ?',detail:'Xóa '+name+' trên '+current.deviceModel+' cùng báo giá, bảo hành và mô tả?',
                accept:'Xóa dịch vụ',action:()=>p.toggleService(current.key,id)}))}
            </section>}
            {p.internalNote && <section className="ri-card"><strong>Ghi chú nội bộ</strong>
              <p style={{ whiteSpace:'pre-line' }}>{p.internalNote}</p></section>}
          </div>}
          {show(4) && <div className="ri-stage"><h2>Sản phẩm & ưu đãi</h2>
            {p.quoteLocked ? <p>Phiếu đã khóa báo giá.</p> : <section className="ri-card ri-addons">
              {p.canSearch && <button className="ri-outline" onClick={() => openPicker(true)}><PackagePlus size={19}/>Thêm sản phẩm</button>}
              {voucherNotice && <p>{voucherNotice}</p>}
              {p.products}
              <button className="ri-outline" aria-expanded={offers} onClick={() => showOffers(!offers)}><Percent size={19}/>Khuyến mãi / voucher<ChevronDown size={17}/></button>
              {offers && p.promotions}
              {!offers && p.discounts.map(d => <p key={d.key}>{d.name} {d.voucherCode} · −{money(d.amount)}</p>)}
            </section>}
            {(hasItems || p.subtotal > 0) && <section className="ri-card"><Totals p={p}/></section>}
          </div>}
          {show(5) && <div className="ri-stage"><h2>Ảnh khi nhận máy</h2>{chooser(false)}{frozen ? <p>Máy đã khóa ảnh.</p> : <IntakePhotos key={current.key} photos={photos[current.key] ?? []} busy={setBusy}
            zoom={setZoom} error={setError} change={list => setPhotos({...photos,[current.key]:list})}/>}</div>}
          </div>
          {show(paymentStep) && !review && <div className="ri-right ri-stage"><h2>Khách hàng thanh toán</h2>
            <section className="ri-card ri-balance" aria-live="polite">
              <Totals p={p} showBalance={!updating || !p.savedPayment || changed}/>
              {updating && changed && <p className="ri-warning">Về phiếu và lưu thay đổi trước khi ghi nhận tiền.</p>}
            </section>
            {updating ? p.savedPayment?.(!changed && !waiting && !unknown)
              : <section className="ri-card ri-checkout">
                  {p.total <= 0 && <p>Chưa có số tiền cần thu. Có thể lưu phiếu và thu tiền sau khi báo giá.</p>}
                  {(p.total > 0 || p.paymentMode !== 'PayLater') && p.payment}
                  <small>Khoản thu chỉ được ghi nhận khi lưu phiếu.</small>
                </section>}
          </div>}
          </>}
          </div>
        </div>
        {!saved && <footer className="ri-foot">
          {step === 1 && <div ref={setCustomerFooter}>
            {p.customer.deferred && !updating && <button className="ri-primary" disabled={waiting} onClick={()=>editing?summary():visit(2)}>{editing?'Xong':'Tiếp tục'}</button>}
            {wide && !updating && !contactReady && <small>Chọn khách hoặc nhập số điện thoại và tên để tiếp tục.</small>}
          </div>}
          {error && <p role="alert">{error}</p>}
          {show(paymentStep) && paymentIssue && <p role="alert">{paymentIssue}</p>}
          {busy && <p role="status">Đang xử lý…</p>}
          {step === 1 && editing && <button onClick={() => summary(true)} disabled={waiting}>Hủy</button>}
          {step > 1 && <div>
            {!editing && <span className="ri-running">Tổng tiền<strong>{p.total || hasItems || p.devices.some(d=>d.services.some(s=>!s.pending)) ? money(p.total) : 'Chưa báo giá'}</strong></span>}
            {editing && !savedPaymentStep && <button disabled={waiting} onClick={() => summary(true)}>Hủy</button>}
            <button className="ri-primary" disabled={waiting || (show(paymentStep) && !!paymentIssue)} onClick={next}>{direct ? (updating ? 'Về phiếu' : 'Kiểm tra phiếu') : action}<ChevronRight size={18}/></button>
          </div>}
        </footer>}
      </div>
      {picker && <IntakePicker lines={p.lines} cancel={() => openPicker(false)} done={picks => {
        p.addPicks(picks); openPicker(false)
      }}/>}
      {review && <div className={'ri-overlay' + (updating ? ' ri-edit' : '')}>
        <div className="ri-sheet" tabIndex={-1} role="dialog" aria-modal="true" aria-label={updating ? 'Sửa phiếu' : 'Xác nhận tiếp nhận'}>
          <div className="ri-row"><h2>{p.original ? (p.readOnly ? 'Xem phiếu ' : 'Sửa phiếu ') + p.original.number : 'Xác nhận tiếp nhận'}</h2>
            <button disabled={waiting} aria-label={updating ? 'Đóng bản sửa' : 'Quay lại thanh toán'} onClick={back}><X/></button></div>
          <div className="ri-review" inert={waiting || unknown}>
            {updating && p.adminRevision && <>
              <button type="button" className="ri-outline" disabled={changed} onClick={p.adminRevision}>Điều chỉnh quản trị</button>
              {changed && <small>Lưu thay đổi trước khi điều chỉnh quản trị.</small>}
            </>}
            {updating && <details className="ri-extra"><summary>Thông tin khách & thao tác khác<ChevronDown size={17}/></summary>{p.extra(changed)}</details>}
            <Review p={p} photos={photos} changes={changes} zoom={setZoom} edit={editGroup}/>
          </div>
          <footer className="ri-foot">
            {error && <p role="alert">{error}</p>}
            {waiting && <p role="status">Đang lưu phiếu…</p>}
            {!unknown && (!updating || changed) && invalid && <p role="alert">{invalid}</p>}
            {updating ? <div>
              {!p.readOnly && !p.notesOnly && <button disabled={waiting} onClick={() => {setEditing(false); visit(1)}}>Duyệt {titles.length} bước</button>}
              {!p.readOnly && <button className="ri-primary" disabled={waiting || !changed || !!invalid} onClick={() => void submit(false)}>Lưu thay đổi</button>}
            </div> : <><div>{unknown ? <button className="ri-primary" disabled={waiting} onClick={() => void submit(false)}>Kiểm tra và thử lại</button> : <>
              <button disabled={waiting || !!invalid} onClick={() => void submit(false)}>Chỉ lưu</button>
              <button className="ri-primary" disabled={waiting || !!invalid} onClick={() => void submit(true)}><Printer size={18}/>Lưu & in phiếu</button>
            </>}</div></>}
          </footer>
        </div>
      </div>}
      {zoom && <div className="ri-overlay" onClick={() => setZoom('')}><div className="ri-zoom" tabIndex={-1} role="dialog" aria-label="Ảnh khi nhận">
        <img src={zoom} alt="Ảnh máy khi nhận"/><button onClick={() => setZoom('')} aria-label="Đóng ảnh"><X/></button>
      </div></div>}
      {question && <div className="ri-overlay"><div className="ri-sheet" tabIndex={-1} role="dialog" aria-modal="true" aria-label={question.text}>
        <h2>{question.text}</h2><p>{question.detail}</p>
        <footer className="ri-foot"><div>
          <button onClick={() => ask(undefined)}>{updating ? 'Tiếp tục sửa' : 'Tiếp tục nhập'}</button>
          <button className="ri-primary" onClick={() => { ask(undefined); question.action() }}>{question.accept}</button>
        </div></footer>
      </div></div>}
    </div>
    {saved && printing && <InvoicePrintDialog invoiceId={saved.id} onClose={() => print(false)}/>}
  </>,document.body)
}
