import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import type { UseQueryResult } from '@tanstack/react-query'
import { ArrowLeft, CalendarDays, Check, ChevronDown, ChevronRight, ClipboardCheck, Laptop, PackagePlus, Percent, Plus, Printer, Trash2, X } from 'lucide-react'
import { api, apiFetch, ApiError } from '../lib/api'
import { currency } from '../lib/displayFormat'
import type { Customer, CustomerLookup, SalesInvoiceDetails, ServiceType } from '../types'
import type { RepairDeviceDraft } from '../components/SalesInvoiceDialog'
import type { useRepairHistory } from '../components/useRepairHistory'
import { RepairModelHistory } from '../components/RepairModelHistory'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { IntakeCustomer, Initials, type Client, type Selected } from './IntakeCustomer'
import { IntakePhotos } from './IntakePhotos'
import { accessoryText, requestText, machineError, tokens, toggleToken, uploadsFor, type Photos, type Upload } from './intakeDraft'
import './repairIntake.css'

type Device = RepairDeviceDraft
type Props = {
  customer: Client
  selectCustomer: (value: Selected) => void
  devices: Device[]
  setDevices: (devices: Device[]) => void
  newDevice: () => Device
  change: (key: string, patch: Partial<Device>) => void
  history?: {id: string; source: ReturnType<typeof useRepairHistory>}
  services: UseQueryResult<ServiceType[]>
  toggleService: (key: string, id: string) => void
  prices: (d: Device) => ReactNode
  invoiceDate: string; due: string; issuer: string; dates: ReactNode
  notes: string; printNotes: string; notesFields: ReactNode
  payment: ReactNode; paymentMode: string; products: ReactNode; promotions: ReactNode
  lines: { key: string; name: string; quantity: number; unitPrice: number; discountAmount: number }[]
  discounts: {key: string; name: string; amount: number; voucherCode?: string}[]
  subtotal: number; total: number; paid: number; outstanding: number
  voucherBusy: boolean; pendingLine: boolean; pendingOffer: boolean; recheckOffers: () => Promise<void>
  validate: () => string; request: () => object
  create: (body: object, key: string) => Promise<SalesInvoiceDetails>
  onClose: () => void; onFinish: (id: string) => void
}

const titles = ['Khách hàng', 'Thông tin máy', 'Dịch vụ dự kiến', 'Sản phẩm & ưu đãi', 'Ảnh khi nhận máy']
const date = (value: string) => value.split('T')[0]!.split('-').reverse().join('/')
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
    {p.history && <RepairModelHistory key={p.history.id} customerId={p.history.id} history={p.history.source} model={d.deviceModel}
      onSelect={deviceModel => p.change(d.key, { deviceModel })}/>}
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

function Totals({p}: {p: Props}) {
  if (!p.subtotal && !p.lines.length) return <strong className="ri-quote">Chưa báo giá</strong>
  return <div className="ri-totals">
    {p.discounts.length > 0 && <div>Tạm tính<b>{money(p.subtotal)}</b></div>}
    <div>Khách cần trả<b>{money(p.total)}</b></div>
    {p.paid > 0 && <><div>{p.paymentMode === 'Deposit' ? 'Nhận cọc' : 'Thu lần này'}<b>{money(p.paid)}</b></div><div>Còn phải thu<b>{money(p.outstanding)}</b></div></>}
  </div>
}

function Review({p, photos, edit}: {p: Props; photos: Photos; edit: (step:number, key?:string) => void}) {
  return <>
    <div className="ri-row"><span><strong>{p.customer.name}</strong><small>{p.customer.phone}</small></span><button onClick={() => edit(1)}>Sửa</button></div>
    {p.devices.map((d,i) => <section key={d.key}>
      <div className="ri-row"><strong>Máy {i+1} · {d.deviceModel}</strong><button onClick={() => edit(2,d.key)}>Sửa</button></div>
      {d.serialNumber && <p>Serial · {d.serialNumber}</p>}
      <p>Yêu cầu · {requestText(d) || 'Chưa ghi nhận'}</p>
      <p>Phụ kiện · {accessoryText(d) || 'Chưa xác nhận'}</p>
      <p>Tình trạng · {d.deviceCondition || 'Chưa ghi nhận'}</p>
      <div className="ri-row"><span>Dịch vụ · {d.services.map(s => {
        const name = p.services.data?.find(t => t.id === s.serviceTypeId)?.name
        return [name, s.notes, s.amount > 0 && money(s.amount)].filter(Boolean).join(' · ')
      }).join(', ') || 'Chọn sau'}</span><button onClick={() => edit(3,d.key)}>Sửa</button></div>
      <div className="ri-row"><span>{photos[d.key]?.length ?? 0} ảnh khi nhận</span><button onClick={() => edit(5,d.key)}>Sửa</button></div>
    </section>)}
    <section>
      <div className="ri-row"><strong>Hẹn trả · {date(p.due)}</strong><button onClick={() => edit(2)}>Sửa</button></div>
      <small>Ngày lập {date(p.invoiceDate)} · {p.issuer} · Mã tự sinh</small>
      {p.notes && <p>Nội bộ · {p.notes}</p>}
      {p.printNotes && <p>Ghi chú in · {p.printNotes}</p>}
    </section>
    {(p.lines.length > 0 || p.discounts.length > 0) && <section>
      <div className="ri-row"><strong>Sản phẩm & ưu đãi</strong><button onClick={() => edit(4)}>Sửa</button></div>
      {p.lines.map(l => <p key={l.key}>{l.quantity} × {l.name} · {money(l.quantity * l.unitPrice - l.discountAmount)}</p>)}
      {p.discounts.map(d => <p key={d.key}>{d.name} {d.voucherCode} · −{money(d.amount)}</p>)}
    </section>}
    <Totals p={p}/>
  </>
}

type Question = { text: string; detail: string; accept: string; action: () => void }

export function RepairIntake(p: Props) {
  const [step, setStep] = useState(1)
  const [review, setReview] = useState(false)
  const [editing, setEditing] = useState(false)
  const [active, setActive] = useState(p.devices[0]!.key)
  const [expanded, expand] = useState(false)
  const [goods, showGoods] = useState(false)
  const [offers, showOffers] = useState(false)
  const [photos, setPhotos] = useState<Photos>({})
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
  const files = uploadsFor(p.devices, photos)
  const hasItems = !!(p.lines.length || p.discounts.length)
  const hasOffers = p.discounts.length > 0
  const voucherNotice = p.discounts.some(d => d.voucherCode)
    ? 'Khi đổi số tiền hoặc giỏ hàng, cần nhập lại voucher ở bước 4.' : ''
  const changed = dirty || !!phone || !!name || p.devices.length > 1 || !!files.length || hasItems

  function visit(value: number, key?: string) {
    setStep(value)
    if (key) setActive(key)
    setError('')
    setReview(false)
    if (value === 4) {
      showGoods(!!p.lines.length || p.pendingLine)
      showOffers(hasOffers || p.pendingOffer)
    }
    scroll.current?.scrollTo(0,0)
  }

  function close() {
    if (waiting) return
    if (saved) {
      if (failed.length) ask({text:'Bỏ ảnh chưa tải?', detail:'Phiếu đã lưu. Các ảnh chưa gửi sẽ bị bỏ.', accept:'Bỏ ảnh', action:() => p.onFinish(saved.id)})
      else p.onFinish(saved.id)
    } else if (changed || unknown) ask({
      text:'Bỏ phiếu đang nhập?', detail: unknown ? 'Chưa rõ kết quả lưu. Kiểm tra danh sách hóa đơn trước khi lập phiếu khác.' : 'Dữ liệu và ảnh chưa lưu sẽ bị bỏ.',
      accept:'Bỏ phiếu', action:p.onClose,
    })
    else p.onClose()
  }
  function back() {
    if (printing) return print(false)
    if (question) return ask(undefined)
    if (zoom) return setZoom('')
    if (waiting) return
    if (saved || unknown) return close()
    if (review) { setReview(false); setEditing(false); setError(''); return }
    if (step === 1) close()
    else visit(step - 1)
  }

  // A single same-route history entry consumes Back without remounting the sales page.
  const handleBack = useRef(back)
  useEffect(() => { handleBack.current = back })
  useEffect(() => {
    const guard = () => history.pushState({...history.state, intakeGuard: true}, '', location.href)
    if (!history.state?.intakeGuard) guard()
    function pop(e: PopStateEvent) {
      e.stopImmediatePropagation()
      guard()
      handleBack.current()
    }
    function key(e: KeyboardEvent) {
      if (e.key === 'Escape' && !document.querySelector('dialog[open]')) {
        e.preventDefault(); e.stopImmediatePropagation(); handleBack.current()
      }
    }
    const old = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    window.addEventListener('popstate', pop, true)
    window.addEventListener('keydown', key, true)
    return () => {
      document.body.style.overflow = old
      window.removeEventListener('popstate', pop, true)
      window.removeEventListener('keydown', key, true)
      queueMicrotask(() => {
        if (!document.querySelector('.ri-root') && history.state?.intakeGuard) history.back()
      })
    }
  }, [])
  useEffect(() => {
    const viewport = window.visualViewport
    function reveal() {
      requestAnimationFrame(() => {
        const field = document.activeElement
        if (field instanceof HTMLElement && root.current?.contains(field) && field.matches('input,textarea,select'))
          field.scrollIntoView({block:'nearest'})
      })
    }
    viewport?.addEventListener('resize', reveal)
    return () => viewport?.removeEventListener('resize', reveal)
  }, [])
  useEffect(() => {
    const dialog = root.current?.querySelector<HTMLElement>('.ri-overlay:last-child [role=dialog]')
    ;(dialog ?? root.current)?.focus({preventScroll:true})
  }, [step, review, question, zoom, saved])

  async function select(row?: Customer) {
    if (waiting) return
    setBusy(true)
    setError('')
    try {
      const value: Selected = row ? await api.get<CustomerLookup>('/api/customers/lookup?phone=' +
        encodeURIComponent(row.phone!) + '&customerId=' + encodeURIComponent(row.id))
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
          setPhone(value.phone!)
          setName(value.id ? '' : value.fullName)
          if (different) mark(true)
          if (editing && !different) { visit(5); setReview(true) }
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
    if (step === 2 || editing || step === 5) {
      const problem = machineError(p.devices, p.invoiceDate, p.due)
      if (problem) {
        visit(2,problem.key)
        if (!problem.key) expand(true)
        setError(problem.message)
        return
      }
    }
    if (step === 4 || editing || step === 5) {
      if (p.pendingLine || p.pendingOffer || p.lines.some(l => !Number.isInteger(l.quantity) || l.quantity < 1)) {
        visit(4)
        setError('Kiểm tra số lượng, thêm dòng đang nhập hoặc xóa nội dung chưa áp dụng.')
        return
      }
    }
    if (!editing && step < 5) { visit(step + 1); return }
    const issue = p.validate()
    if (issue) { visit(2); expand(true); setError(issue); return }
    visit(5)
    setReview(true)
  }

  async function sendPhotos(invoice: SalesInvoiceDetails, items: Upload[]) {
    const missing: Upload[] = []
    for (const file of items) {
      try {
        if (!invoice.repairs?.some(r => r.id === file.machineId)) throw new Error('Không khớp mã máy.')
        await api.put('/api/sales/' + invoice.id + '/intake-photos/' + file.machineId + '/' + file.slot, {image:file.image})
      } catch { missing.push(file) }
    }
    setFailed(missing)
    return !missing.length
  }
  async function submit(withPrint: boolean) {
    if (lock.current || waiting || saved) return
    const issue = p.validate()
    if (!pending.current && issue) return setError(issue)
    lock.current = true
    setBusy(true)
    setError('')
    try {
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
      if (await sendPhotos(saved, failed)) print(!!pending.current?.print)
    } finally { setBusy(false); lock.current = false }
  }

  const chooser = <section className="ri-card ri-switch">
    {p.devices.map((d,i) => <button aria-pressed={current.key === d.key} key={d.key} onClick={() => { setActive(d.key); setError('') }}>
      <Laptop size={19}/><strong>{p.devices.length > 1 && (i+1) + ' · '}{d.deviceModel}</strong>
      <span>{step === 3 ? d.services.length + ' mục' : (photos[d.key]?.length ?? 0) + ' ảnh'}</span>
    </button>)}
  </section>
  const overlay = !!question || !!zoom || review || printing
  const action = editing || step === 5 ? 'Xem phiếu' : 'Tiếp tục'
  return createPortal(<>
    <div ref={root} tabIndex={-1} className="ri-root no-print" role="dialog" aria-modal="true" aria-label="Phiếu tiếp nhận" onChangeCapture={() => mark(true)}>
      <div className="ri-frame" inert={overlay}>
        <header className="ri-head">
          {!saved && <button aria-label="Quay lại" disabled={waiting} onClick={back}><ArrowLeft/></button>}
          <h1>{saved ? 'Phiếu tiếp nhận' : titles[step-1]}</h1>
          {!saved && <span>Bước {step}/5</span>}
          <button aria-label="Đóng phiếu" disabled={waiting} onClick={close}><X/></button>
          {!saved && <progress max={5} value={step} aria-label="Tiến trình tiếp nhận"/>}
        </header>
        <div className="ri-scroll" ref={scroll} inert={waiting}>
          <div className="ri-content" key={saved?.id ?? step}>
          {saved ? <section className="ri-card ri-done">
            <ClipboardCheck size={40}/>
            <h2>Đã lưu phiếu {saved.number}</h2>
            <p>{saved.customerName} · {p.devices.length} máy</p>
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
            <button className="ri-primary" disabled={busy} onClick={close}>Mở phiếu đã lưu</button>
          </section> : <>
          {step > 1 && <section className="ri-card ri-contact">
            <Initials name={p.customer.name}/><div><strong>{p.customer.name}</strong><small>{p.customer.phone}</small></div>
            <button onClick={() => visit(1)}>Đổi</button>
          </section>}
          {step === 1 && p.customer.phone && phone !== p.customer.phone && <button className="ri-outline" onClick={() => {
            setPhone(p.customer.phone); setName(p.customer.id ? '' : p.customer.name); visit(2)
          }}>Giữ khách hiện tại · {p.customer.name}</button>}
          {step === 1 && <IntakeCustomer footer={customerFooter} phone={phone} name={name} setName={setName} busy={busy} select={select}
            setPhone={s => { setPhone(s); setError(''); if (p.customer.id) setName('') }}/>}
          {step === 2 && <>
            {p.devices.map((d,i) => d.key !== current.key
              ? <button key={d.key} className="ri-card ri-collapsed" onClick={() => setActive(d.key)}>
                <Laptop size={20}/><strong>Máy {i+1} · {d.deviceModel || 'Chưa nhập model'}</strong><ChevronRight size={18}/>
              </button>
              : <section className="ri-card ri-device" key={d.key}>
                <div className="ri-row">
                  <label htmlFor="ri-model">{p.devices.length > 1 && 'Máy ' + (i+1) + ' · '}Model máy *</label>
                  <button onClick={() => {
                    const fresh = p.newDevice()
                    p.setDevices([...p.devices, fresh]); setActive(fresh.key); setError('')
                    requestAnimationFrame(() => document.getElementById('ri-model')?.scrollIntoView({block:'center'}))
                  }}><Plus size={17}/>Thêm máy</button>
                </div>
                <MachineFields p={p} d={d}/>
                {p.devices.length > 1 && <button className="ri-text" onClick={() => ask({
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
                <small>Mã tự sinh khi lưu · {p.issuer}</small>
                {p.dates}{p.notesFields}
                <details open={p.paymentMode !== 'PayLater' || undefined}>
                  <summary>Đặt cọc & thanh toán<ChevronDown size={17}/></summary>
                  {p.payment}
                </details>
              </>}
            </section>
          </>}
          {step === 3 && <>{chooser}
            <section className="ri-card">
              <strong>Loại dịch vụ dự kiến</strong>
              {p.services.isLoading && <p>Đang tải dịch vụ…</p>}
              {p.services.isError && <button onClick={() => void p.services.refetch()}>Chưa tải được dịch vụ · Thử lại</button>}
              <div className="ri-catalog">{p.services.data?.filter(s => s.isActive).map(s => {
                const chosen = current.services.some(item => item.serviceTypeId === s.id)
                return <button key={s.id} aria-pressed={chosen} onClick={() => {
                  const old = current.services.find(item => item.serviceTypeId === s.id)
                  const toggle = () => p.toggleService(current.key, s.id)
                  if (old && (old.amount || old.notes)) ask({text:'Bỏ dịch vụ?',detail:'Xóa ghi chú và giá của ' + s.name + '?',accept:'Bỏ dịch vụ',action:toggle})
                  else toggle()
                }}>{chosen && <Check size={15}/>}{s.name}</button>
              })}</div>
              <p>Chọn nhiều mục hoặc để kỹ thuật viên chẩn đoán sau.</p>
              {!!current.services.length && <details key={current.key}><summary>Ghi chú, bảo hành & báo giá<ChevronDown size={17}/></summary>{voucherNotice && <p>{voucherNotice}</p>}{p.prices(current)}</details>}
            </section>
          </>}
          {step === 4 && <>
            <section className="ri-card ri-addons">
              <strong>Khách có mua thêm sản phẩm hoặc dùng ưu đãi không?</strong>
              <button className="ri-outline" aria-expanded={goods} onClick={() => showGoods(!goods)}><PackagePlus size={19}/>Thêm sản phẩm / dịch vụ<ChevronDown size={17}/></button>
              {goods && voucherNotice && <p>{voucherNotice}</p>}
              {goods && p.products}
              <button className="ri-outline" aria-expanded={offers} onClick={() => showOffers(!offers)}><Percent size={19}/>Áp dụng khuyến mãi / voucher<ChevronDown size={17}/></button>
              {offers && p.promotions}
            </section>
            {(hasItems || p.subtotal > 0) && <section className="ri-card"><Totals p={p}/></section>}
          </>}
          {step === 5 && <>{chooser}<IntakePhotos key={current.key} photos={photos[current.key] ?? []} busy={setBusy}
            zoom={setZoom} error={setError} change={list => setPhotos({...photos,[current.key]:list})}/></>}
          </>}
          </div>
        </div>
        {!saved && <footer className="ri-foot">
          {step === 1 && <div ref={setCustomerFooter}/>}
          {error && <p role="alert">{error}</p>}
          {busy && <p role="status">Đang xử lý…</p>}
          {step > 1 && <div>
            {!editing && step === 3 && !current.services.length && <button disabled={waiting} onClick={next}>Chọn sau</button>}
            {!editing && step === 4 && !hasItems && <button disabled={waiting} onClick={next}>Bỏ qua</button>}
            {step === 5 && !files.length && <button disabled={waiting} onClick={next}>Bỏ qua ảnh</button>}
            <button className="ri-primary" disabled={waiting} onClick={next}>{action}<ChevronRight size={18}/></button>
          </div>}
        </footer>}
      </div>
      {review && <div className="ri-overlay">
        <div className="ri-sheet" tabIndex={-1} role="dialog" aria-modal="true" aria-label="Xác nhận tiếp nhận">
          <div className="ri-row"><h2>Xác nhận tiếp nhận</h2><button disabled={waiting} aria-label="Quay lại ảnh" onClick={back}><X/></button></div>
          <div className="ri-review" inert={waiting || unknown}>
            <Review p={p} photos={photos} edit={(n,key) => { setEditing(true); expand(n === 2 && !key); visit(n,key) }}/>
          </div>
          <footer className="ri-foot">
            {error && <p role="alert">{error}</p>}
            {waiting && <p role="status">Đang lưu phiếu…</p>}
            <div>{unknown ? <button className="ri-primary" disabled={waiting} onClick={() => void submit(false)}>Kiểm tra và thử lại</button> : <>
              <button disabled={waiting} onClick={() => void submit(false)}>Chỉ lưu</button>
              <button className="ri-primary" disabled={waiting} onClick={() => void submit(true)}><Printer size={18}/>Lưu & in phiếu</button>
            </>}</div>
          </footer>
        </div>
      </div>}
      {zoom && <div className="ri-overlay" onClick={() => setZoom('')}><div className="ri-zoom" tabIndex={-1} role="dialog" aria-label="Ảnh khi nhận">
        <img src={zoom} alt="Ảnh máy khi nhận"/><button onClick={() => setZoom('')} aria-label="Đóng ảnh"><X/></button>
      </div></div>}
      {question && <div className="ri-overlay"><div className="ri-sheet" tabIndex={-1} role="dialog" aria-modal="true" aria-label={question.text}>
        <h2>{question.text}</h2><p>{question.detail}</p>
        <footer className="ri-foot"><div>
          <button onClick={() => ask(undefined)}>Tiếp tục nhập</button>
          <button className="ri-primary" onClick={() => { ask(undefined); question.action() }}>{question.accept}</button>
        </div></footer>
      </div></div>}
    </div>
    {saved && printing && <InvoicePrintDialog invoiceId={saved.id} onClose={() => print(false)}/>}
  </>,document.body)
}
