import { usePhoneLayout } from '../mobile/layout'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import {
  ArrowLeft,
  ArrowRight,
  CalendarDays,
  Check,
  ChevronDown,
  Minus,
  Pencil,
  Plus,
  ScanBarcode,
  Search,
  Trash2,
  Wrench,
  X,
  FileText,
} from 'lucide-react'
import { api } from '../lib/api'
import { useAuth } from '../auth/AuthProvider'
import type { QuoteOptions } from '../lib/quoteOptions'
import { quoteAvailability } from '../lib/quoteOptions'
import { IntakePicker, ProductThumb, type Pick as ProductPick } from '../mobile/IntakePicker'
import { CustomerPicker, Initials } from '../components/CustomerPicker'
import { useWizardBack } from '../mobile/useWizardBack'
import { ScanDialog } from '../components/SaleScanner'
import { inherited } from '../lib/customerCache'
import { CustomerEditorDialog, CustomerCard } from '../components/CustomerEditorDialog'
import type { Product, CustomerDetails, Promotion } from '../types'
import type { Detail } from './QuotesPage'
import '../mobile/repairIntake.css'
import './quotes.css'

type Line = {
  productId?: string
  name: string
  sku: string
  price: number
  unit: string
  quantity: number
  discount: number
  configuration?: string
  note?: string
  warranty: string
  service: boolean
}
export type Form = {
  isWalkIn: boolean
  customerId?: string
  customer: string
  phone: string
  address?: string
  contact?: string
  taxCode?: string
  until: string
  lines: Line[]
  terms?: string
  discount: number
  voucher?: string
  promotion?: string
  originId?: string
  reason?: string
}
const path = '/sales/quotes'
const url = '/api/quotes'
const money = (n: number) => n.toLocaleString('vi-VN') + ' đ'
const date = (s: string) => s.split('-').reverse().join('/')
const errorMessage = (e: unknown) => (e instanceof Error ? e.message : 'Mất kết nối. Vui lòng thử lại.')
const lineNet = (l: Line) => l.price * l.quantity - l.discount
const warranties = ['Không BH', 'Đổi lỗi 7 ngày', ...[1, 3, 6, 12, 18, 24, 36].map((n) => n + ' tháng')]
const clearCustomer = {
  customerId: undefined,
  customer: '',
  phone: '',
  contact: '',
  address: '',
  taxCode: '',
}

function addProducts(lines: Line[], picks: ProductPick[], warranty: string) {
  const next = [...lines]
  for (const { product: p, quantity } of picks) {
    const index = next.findIndex(
      (l) =>
        l.productId === p.id &&
        l.sku === p.sku &&
        l.name === p.name &&
        l.unit === (p.unit || 'cái') &&
        l.price === p.salePrice &&
        l.warranty === warranty &&
        !l.discount &&
        !l.configuration &&
        !l.note &&
        !l.service,
    )
    const previous = next[index]
    if (previous) next[index] = { ...previous, quantity: previous.quantity + quantity }
    else
      next.push({
        productId: p.id,
        name: p.name,
        sku: p.sku,
        unit: p.unit || 'cái',
        price: p.salePrice,
        quantity,
        discount: 0,
        service: false,
        warranty,
      })
  }
  return next
}

function Currency({
  label,
  value,
  onChange,
}: {
  label: string
  value: number
  onChange: (n: number) => void
}) {
  return (
    <label>
      {label}
      <input
        inputMode="numeric"
        value={value.toLocaleString('vi-VN')}
        onFocus={(e) => e.target.select()}
        onChange={(e) => onChange(Number(e.target.value.replace(/\D/g, '').slice(0, 12)))}
      />
    </label>
  )
}

function Warranty({ value, onChange }: { value: string; onChange: (s: string) => void }) {
  const [custom, open] = useState(!warranties.includes(value))
  return (
    <div className="qw-warranty">
      <select
        aria-label="Bảo hành"
        value={custom ? '' : value}
        onChange={(e) => {
          open(!e.target.value)
          if (e.target.value) onChange(e.target.value)
        }}
      >
        {warranties.map((w) => (
          <option key={w}>{w}</option>
        ))}
        <option value="">Nhập khác…</option>
      </select>
      {custom && (
        <input
          aria-label="Bảo hành khác"
          autoFocus
          value={value}
          maxLength={80}
          onFocus={(e) => e.target.select()}
          onChange={(e) => onChange(e.target.value)}
        />
      )}
    </div>
  )
}

type Problem = { step: number; message: string; field?: string; index?: number }
function validateLine(l: Line) {
  if (!l.name.trim()) return 'Nhập tên dịch vụ.'
  if (!l.unit.trim()) return 'Nhập đơn vị tính.'
  if (!(l.quantity > 0)) return 'Số lượng phải lớn hơn 0.'
  if (l.quantity > 99999 || +l.quantity.toFixed(2) !== l.quantity)
    return 'Số lượng tối đa 99.999 và 2 chữ số thập phân.'
  if (lineNet(l) < 0) return 'Giảm dòng vượt số tiền hàng.'
  if (lineNet(l) > 999999999999) return 'Thành tiền vượt quá 999.999.999.999 đ.'
  if (Math.abs(lineNet(l) - Math.round(lineNet(l))) > 0.0001) return 'Thành tiền phải tròn đồng.'
}

type Props = {
  initialCustomer?: CustomerDetails
  o: QuoteOptions
  d?: Detail
  mode?: string
  products?: Product[]
  cancel?: () => void
}
export function QuoteWizard({ o, d, mode, products = [], cancel, initialCustomer }: Props) {
  const wide = !usePhoneLayout()
  const { user, hasPermission } = useAuth()
  const scope = [user?.companyId || '', user?.id || '']
  const inventory = hasPermission('inventory.read')
  const catalog = hasPermission('products.read')
  const navigate = useNavigate()
  const client = useQueryClient()
  const frame = useRef<HTMLDivElement>(null)
  const scroll = useRef<HTMLDivElement>(null)
  const saving = useRef(false)
  const [busy, wait] = useState(false)
  const [stage, go] = useState(mode === 'edit' ? 3 : 1)
  const [overlay, show] = useState<'' | 'picker' | 'scan' | 'customer' | 'discard'>('')
  const [dirty, mark] = useState(products.length > 0)
  const [problem, warn] = useState<Problem>()
  const [editing, edit] = useState(-1)
  const [form, setForm] = useState<Form>(() =>
    d
      ? {
          ...d.data.form,
          isWalkIn: d.data.form.isWalkIn ?? false,
          originId: mode === 'copy' ? d.id : d.originId,
          until: mode === 'edit' ? d.data.form.until : o.until,
          reason: '',
        }
      : {
          customerId: initialCustomer?.id,
          customer: initialCustomer?.fullName ?? '',
          phone: initialCustomer?.phone ?? '',
          address: initialCustomer?.address,
          taxCode: initialCustomer?.taxCode,
          isWalkIn: false,
          discount: 0,
          until: o.until,
          lines: addProducts(
            [],
            products.map((product) => ({ product, quantity: 1 })),
            o.goodsWarranty,
          ),
        },
  )
  const [images, setImages] = useState<Record<string, string | undefined>>(() =>
    Object.fromEntries(products.map((p) => [p.id, p.primaryImageUrl])),
  )
  const [stock, setStock] = useState<Record<string, Product>>(() =>
    Object.fromEntries(products.map((p) => [p.id, p])),
  )
  const [ids] = useState(() =>
    Array.from(new Set(form.lines.flatMap((l) => (l.productId ? [l.productId] : [])))),
  )
  const thumbs = useQuery({
    queryKey: ['quote-images', ...scope, ids],
    enabled: catalog && !!d && ids.length > 0,
    queryFn: () => api.post<{ id: string; primaryImageUrl?: string }[]>(url + '/product-images', ids),
  })
  const [wasWalkIn, restoreWalkIn] = useState(false)
  const [picked, setPicked] = useState(initialCustomer)
  const [newPhone, setNewPhone] = useState('')
  const profile = useQuery({
    queryKey: ['quote-profile', ...scope, form.customerId],
    enabled: !!form.customerId && !picked && hasPermission('customers.read'),
    queryFn: ({ signal }) => api.get<CustomerDetails>('/api/customers/' + form.customerId, signal),
    gcTime: 0,
    retry: false,
  })
  const editingCart = wide || stage === 2
  const promos = useQuery({
    queryKey: ['sales-promotions', ...scope],
    enabled: hasPermission('sales.read'),
    queryFn: () => api.get<Promotion[]>('/api/sales/promotions'),
  })
  const subtotal = form.lines.reduce((n, l) => n + lineNet(l), 0)
  const calculate = !!(form.promotion || form.voucher?.trim())
  const price = useQuery({
    queryKey: ['qprice', ...scope, form.lines, form.discount, form.voucher, form.promotion],
    enabled: calculate && form.lines.length > 0,
    retry: false,
    queryFn: () =>
      api.post<{ total: number; offers: { name: string; amount: number }[] }>(url + '/calculate', form),
  })
  const total = calculate ? price.data?.total : subtotal - form.discount
  const title =
    mode === 'revise'
      ? 'Phiên bản mới'
      : mode === 'edit'
        ? 'Sửa báo giá'
        : mode === 'copy'
          ? 'Nhân bản'
          : 'Lập báo giá'
  const names = ['Khách hàng', 'Sản phẩm và dịch vụ', 'Kiểm tra báo giá']
  function patch(v: Partial<Form>) {
    mark(true)
    warn(undefined)
    setForm((old) => ({ ...old, ...v }))
  }
  function select(c: CustomerDetails) {
    restoreWalkIn(false)
    patch({
      ...clearCustomer,
      customerId: c.id,
      customer: c.fullName,
      phone: c.phone ?? '',
      taxCode: c.taxCode ?? '',
      address: c.address ?? '',
    })
    setPicked(c)
    show('')
  }
  const crm = picked ?? profile.data
  const profileCard = (
    <CustomerCard
      source="quote"
      documentId={mode === 'edit' ? d?.id : undefined}
      id={form.customerId ?? undefined}
      name={crm?.fullName || form.customer}
      phone={form.phone}
      code={crm?.code}
      address={crm ? crm.address : form.address}
      save={(next, old) => {
        if (next.id !== form.customerId) return
        patch({
          customer: inherited('Tên trên báo giá', form.customer, old?.fullName, next.fullName),
          phone: next.phone ?? '',
          address: inherited('Địa chỉ', form.address, old?.address, next.address),
          taxCode: inherited('Mã số thuế', form.taxCode, old?.taxCode, next.taxCode),
        })
        setPicked(next)
      }}
      change={() => {
        patch(clearCustomer)
        setPicked(undefined)
        go(1)
      }}
    />
  )
  function change(i: number, v: Partial<Line>) {
    patch({ lines: form.lines.map((line, j) => (i === j ? { ...line, ...v } : line)) })
  }
  function add(picks: ProductPick[]) {
    show('')
    if (!picks.length) return
    setImages((prev) => ({
      ...prev,
      ...Object.fromEntries(picks.map(({ product: p }) => [p.id, p.primaryImageUrl])),
    }))
    setStock((prev) => ({ ...prev, ...Object.fromEntries(picks.map(({ product: p }) => [p.id, p])) }))
    edit(-1)
    patch({ lines: addProducts(form.lines, picks, o.goodsWarranty) })
  }
  function service() {
    const i = form.lines.length
    patch({
      lines: [
        ...form.lines,
        {
          name: '',
          sku: '',
          unit: 'lần',
          price: 0,
          quantity: 1,
          discount: 0,
          warranty: o.serviceWarranty,
          service: true,
        },
      ],
    })
    edit(i)
    requestAnimationFrame(() =>
      frame.current?.querySelector<HTMLInputElement>('[aria-label="Tên dịch vụ"]')?.focus(),
    )
  }
  function walkIn() {
    restoreWalkIn(false)
    setPicked(undefined)
    patch({ ...clearCustomer, customer: 'Khách lẻ', isWalkIn: true })
  }
  function exit() {
    if (cancel) cancel()
    else navigate(path, { replace: true })
  }
  function close() {
    if (!saving.current) {
      if (dirty) show('discard')
      else exit()
    }
  }
  function back() {
    if (saving.current) return
    if (overlay) {
      show('')
      return
    }
    if (stage === 1 && wasWalkIn && !form.customerId && !form.isWalkIn) {
      walkIn()
      return
    }
    if (wide || stage === 1) close()
    else go(stage - 1)
  }
  useWizardBack(frame, back, dirty || busy)
  useLayoutEffect(() => {
    scroll.current?.scrollTo(0, 0)
  }, [stage])
  useEffect(() => {
    if (!problem || problem.step !== stage) return
    const el = scroll.current?.querySelector<HTMLElement>('[data-problem]')
    el?.scrollIntoView({ block: 'center' })
    const group = problem.index != null ? el?.closest('article') : scroll.current
    const target = group?.querySelector<HTMLElement>(problem.field || 'input,select')
    if (target) {
      const details = target.closest('details')
      if (details) details.open = true
      target.focus({ preventScroll: true })
      target.scrollIntoView({ block: 'nearest' })
    }
  }, [problem, stage])
  function report(issue: Problem) {
    go(issue.step)
    warn(issue)
    if (issue.index != null) edit(issue.index)
  }
  function validate(to: number): Problem | undefined {
    if (!form.until || form.until < o.today)
      return { step: 1, message: 'Chọn ngày hết hiệu lực từ ngày lập trở đi.', field: '[type=date]' }
    if (!form.isWalkIn) {
      if (!form.customer.trim())
        return { step: 1, message: 'Chọn khách, nhập tên hoặc chọn KHÁCH LẺ.', field: '[name="customer"]' }
    }
    if (to < 3) return
    if (!form.lines.length || form.lines.length > 100)
      return { step: 2, message: 'Cần từ 1 đến 100 dòng sản phẩm hoặc dịch vụ.' }
    for (const [index, l] of form.lines.entries()) {
      const reason = validateLine(l)
      if (reason)
        return {
          step: 2,
          index,
          message: 'Dòng ' + (index + 1) + ' · ' + (l.name || 'Dịch vụ') + ' · ' + reason,
          field: !l.name.trim()
            ? '[aria-label="Tên dịch vụ"]'
            : !l.unit.trim()
              ? '[name="unit"]'
              : lineNet(l) < 0
                ? '[data-reduce] input'
                : '[aria-label="Số lượng"]',
        }
    }
    if (form.discount > subtotal)
      return {
        step: 2,
        message: 'Giảm giá đơn vượt tổng tiền hàng.',
        field: '.qw-totals input[inputmode="numeric"]',
      }
    if (to < 4) return
    if (mode === 'revise' && !form.reason?.trim())
      return { step: 3, message: 'Nhập lý do lập phiên bản mới.', field: '[name="reason"]' }
  }
  function next() {
    const issue = validate(stage + 1)
    if (issue) return report(issue)
    warn(undefined)
    go(stage + 1)
  }
  async function save(preview: boolean) {
    if (saving.current) return
    const issue = validate(4)
    if (issue) return report(issue)
    saving.current = true
    wait(true)
    warn(undefined)
    try {
      const body = {
        ...form,
        ...(form.isWalkIn ? { ...clearCustomer, customer: 'Khách lẻ' } : {}),
        token: mode === 'copy' ? null : d?.token,
        lines: form.lines.map((l) => ({
          ...l,
          warranty: l.warranty.trim() || (l.service ? o.serviceWarranty : o.goodsWarranty),
        })),
      }
      const result =
        mode === 'edit'
          ? await api.put<{ id: string }>(url + '/' + d?.id, body)
          : await api.post<{ id: string }>(mode === 'revise' ? url + '/' + d?.id + '/revisions' : url, body)
      // An edit keeps the same URL. Discard the previous revision token and its PDF before returning.
      await client.resetQueries({ queryKey: ['quote', result.id] })
      await client.invalidateQueries({ queryKey: ['quotes'], refetchType: 'none' })
      navigate(preview ? path + '?id=' + result.id : path, { replace: true })
    } catch (e) {
      const message = errorMessage(e)
      const row = /^Dòng (\d+)/.exec(message)
      const customerError = /hồ sơ|số điện thoại|hạn báo giá/i.test(message)
      report({
        step: customerError ? 1 : row || calculate ? 2 : 3,
        index: row ? Number(row[1]) - 1 : undefined,
        message,
      })
      wait(false)
      saving.current = false
    }
  }
  const problemAt = (step: number) =>
    problem?.step === step ? (
      <p role="alert" data-problem>
        {problem.message}
      </p>
    ) : null
  const identity = (
    <section className="ri-card qw-identity">
      <label className="qw-tick">
        <input
          type="checkbox"
          checked={form.isWalkIn}
          onChange={(e) => {
            restoreWalkIn(!e.target.checked)
            setPicked(undefined)
            patch({
              ...clearCustomer,
              isWalkIn: e.target.checked,
              customer: e.target.checked ? 'Khách lẻ' : '',
            })
          }}
        />
        <span>
          KHÁCH LẺ<small>Báo giá ngay, bổ sung khách khi lập hóa đơn</small>
        </span>
      </label>
      {wasWalkIn && !form.isWalkIn && !form.customerId && (
        <button type="button" onClick={walkIn}>
          Hủy chọn · Trở lại khách lẻ
        </button>
      )}
      {!form.isWalkIn && (
        <>
          {form.customerId
            ? profileCard
            : hasPermission('customers.read') && (
                <CustomerPicker
                  initial={form.phone}
                  resolve={select}
                  busy={busy}
                  add={(phone) =>
                    hasPermission('customers.manage') && (
                      <button
                        className="ri-text"
                        onClick={() => {
                          setNewPhone(phone)
                          show('customer')
                        }}
                      >
                        <Plus size={17} /> Thêm hồ sơ khách hàng
                      </button>
                    )
                  }
                />
              )}
          <details className="ri-group" open={(!form.customerId && !!form.customer) || undefined}>
            <summary>
              Thông tin doanh nghiệp <ChevronDown size={18} />
            </summary>
            <label>
              Tên khách hàng / Công ty
              <input
                name="customer"
                placeholder="Tên trên báo giá"
                maxLength={200}
                value={form.customer}
                onChange={(e) => patch({ customer: e.target.value })}
              />
            </label>
            {!form.customerId && (
              <label>
                Điện thoại trên báo giá
                <input
                  type="tel"
                  maxLength={30}
                  value={form.phone}
                  onChange={(e) => patch({ phone: e.target.value })}
                />
              </label>
            )}
            <small>Thông tin này chỉ áp dụng cho báo giá, không cập nhật hồ sơ khách hàng.</small>
            <label>
              Người liên hệ
              <input
                value={form.contact ?? ''}
                maxLength={100}
                onChange={(e) => patch({ contact: e.target.value })}
              />
            </label>
            <label>
              Mã số thuế
              <input
                value={form.taxCode ?? ''}
                maxLength={30}
                onChange={(e) => patch({ taxCode: e.target.value })}
              />
            </label>
            <label>
              Địa chỉ
              <input
                value={form.address ?? ''}
                maxLength={250}
                onChange={(e) => patch({ address: e.target.value })}
              />
            </label>
          </details>
        </>
      )}
      {problemAt(1)}
    </section>
  )

  const cart = (
    <section className="ri-card qw-cart">
      <div className="ri-row">
        <h2>Giỏ hàng · {form.lines.length}</h2>
        {!editingCart && (
          <button onClick={() => go(2)}>
            <Pencil size={16} /> Sửa
          </button>
        )}
      </div>
      {editingCart && (
        <>
          {catalog && (
            <div className="qw-add">
              <button className="ri-outline" onClick={() => show('picker')}>
                <Search size={19} />
                Chọn sản phẩm
              </button>
              <button aria-label="Quét mã" onClick={() => show('scan')}>
                <ScanBarcode />
              </button>
            </div>
          )}
          {problem?.index == null && !problem?.field?.startsWith('.qw-totals') && problemAt(2)}
        </>
      )}
      {form.lines.map((l, i) => {
        const id = l.productId
        const src = id ? (images[id] ?? thumbs.data?.find((t) => t.id === id)?.primaryImageUrl) : undefined
        const [model, ...details] = l.name.split(' | ')
        const expanded = editingCart && editing === i
        const product = id ? stock[id] : undefined
        return (
          <article key={i}>
            <div className="qw-summary">
              {l.service ? (
                <span className="ri-thumb">
                  <Wrench size={22} />
                </span>
              ) : (
                <ProductThumb src={src} />
              )}
              <div>
                <strong>{model || 'Dịch vụ'}</strong>
                {l.sku && <small>{l.sku}</small>}
                {!!details.length && <small>{details.join(' · ')}</small>}
                {l.configuration && <small>{l.configuration}</small>}
                {l.note && <small>{l.note}</small>}
                {product &&
                  quoteAvailability(
                    product,
                    form.lines.filter((x) => x.productId === id).reduce((n, x) => n + x.quantity, 0),
                    inventory,
                  ) === 'Cần xác nhận hàng' && <small className="qw-warning">Cần xác nhận hàng</small>}
                <small>
                  {l.quantity} {l.unit} × {money(l.price)}
                  {l.discount ? ' − ' + money(l.discount) : ''}
                </small>
              </div>
            </div>
            {editingCart ? (
              <>
                <div className="qw-controls">
                  <Warranty
                    key={l.productId ?? 'service'}
                    value={l.warranty}
                    onChange={(warranty) => change(i, { warranty })}
                  />
                  <div className="qw-qty">
                    <button
                      aria-label="Giảm số lượng"
                      disabled={l.quantity <= 1}
                      onClick={() => change(i, { quantity: l.quantity - 1 })}
                    >
                      <Minus size={16} />
                    </button>
                    <input
                      type="number"
                      aria-label="Số lượng"
                      min="0.01"
                      step="0.01"
                      inputMode="decimal"
                      value={l.quantity || ''}
                      onChange={(e) => change(i, { quantity: +e.target.value })}
                    />
                    <button
                      aria-label="Tăng số lượng"
                      onClick={() => change(i, { quantity: l.quantity + 1 })}
                    >
                      <Plus size={16} />
                    </button>
                  </div>
                </div>
                <div className="qw-actions">
                  <b>{money(lineNet(l))}</b>
                  <button aria-label={'Sửa dòng ' + (i + 1)} onClick={() => edit(expanded ? -1 : i)}>
                    {expanded ? <Check size={17} /> : <Pencil size={17} />}
                    {expanded ? 'Xong' : 'Sửa'}
                  </button>
                  <button
                    aria-label={'Xóa dòng ' + (i + 1)}
                    onClick={() => {
                      edit(-1)
                      patch({ lines: form.lines.filter((_, j) => i !== j) })
                    }}
                  >
                    <Trash2 size={18} />
                  </button>
                </div>
                {problem?.index === i && problemAt(2)}
                {expanded && (
                  <div className="qw-fields">
                    {l.service && (
                      <label>
                        Tên dịch vụ
                        <input
                          aria-label="Tên dịch vụ"
                          value={l.name}
                          maxLength={300}
                          onChange={(e) => change(i, { name: e.target.value })}
                        />
                      </label>
                    )}
                    <div className="qw-grid">
                      <Currency label="Đơn giá" value={l.price} onChange={(price) => change(i, { price })} />
                      <div data-reduce>
                        <Currency
                          label="Giảm dòng"
                          value={l.discount}
                          onChange={(discount) => change(i, { discount })}
                        />
                      </div>
                    </div>
                    <label>
                      Đơn vị tính
                      <input
                        name="unit"
                        disabled={!l.service}
                        maxLength={30}
                        value={l.unit}
                        onChange={(e) => change(i, { unit: e.target.value })}
                      />
                    </label>
                    <label>
                      Cấu hình
                      <textarea
                        maxLength={500}
                        value={l.configuration ?? ''}
                        onChange={(e) => change(i, { configuration: e.target.value })}
                      />
                    </label>
                    <label>
                      Ghi chú in
                      <input
                        maxLength={200}
                        value={l.note ?? ''}
                        onChange={(e) => change(i, { note: e.target.value })}
                      />
                    </label>
                  </div>
                )}
              </>
            ) : (
              <div className="ri-row">
                <small>BH · {l.warranty || (l.service ? o.serviceWarranty : o.goodsWarranty)}</small>
                <b>{money(lineNet(l))}</b>
              </div>
            )}
          </article>
        )
      })}
      {editingCart && (
        <button className="ri-outline" onClick={service}>
          <Plus size={17} />
          Thêm dịch vụ
        </button>
      )}
    </section>
  )
  const summary = (
    <section className="ri-card qw-totals">
      <div className="ri-row">
        <h2>Giá trị báo giá</h2>
        {!editingCart && <button onClick={() => go(2)}>Sửa ưu đãi</button>}
      </div>
      <div className="ri-row">
        Tiền hàng <strong>{money(subtotal)}</strong>
      </div>
      {editingCart ? (
        <>
          <Currency
            label="Giảm giá đơn hàng"
            value={form.discount}
            onChange={(discount) => patch({ discount })}
          />
          <label>
            Khuyến mãi
            <select
              value={form.promotion || ''}
              onChange={(e) => patch({ promotion: e.target.value || undefined })}
            >
              <option value="">Không áp dụng</option>
              {promos.data
                ?.filter((p) => p.isActive)
                .map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
            </select>
          </label>
          <label>
            Voucher
            <input
              value={form.voucher ?? ''}
              placeholder="Nhập mã ưu đãi"
              onChange={(e) => patch({ voucher: e.target.value })}
            />
          </label>
        </>
      ) : (
        !!form.discount && (
          <div className="ri-row">
            Giảm giá <strong>−{money(form.discount)}</strong>
          </div>
        )
      )}
      {editingCart && problem?.field?.startsWith('.qw-totals') && problemAt(2)}
      {calculate &&
        price.data?.offers.map((a) => (
          <div key={a.name} className="ri-row">
            {a.name}
            <strong>−{money(a.amount)}</strong>
          </div>
        ))}
      {calculate && price.error && <p role="alert">{errorMessage(price.error)}</p>}
      <div className="ri-row qw-total">
        Tổng báo giá <b>{total == null ? 'Đang kiểm tra' : money(total)}</b>
      </div>
      <small>Chưa giữ hàng, chưa thu tiền.</small>
    </section>
  )
  const check = (
    <section className="ri-card">
      <div className="ri-row">
        <h2>Khách hàng</h2>
        <button onClick={() => go(1)}>
          <Pencil size={16} /> Sửa
        </button>
      </div>
      {form.customerId ? (
        profileCard
      ) : (
        <div className="ri-contact">
          <Initials name={form.customer} />
          <div>
            <strong>{form.customer}</strong>
            <small>
              {[form.phone, form.contact, form.taxCode, form.address].filter(Boolean).join(' · ')}
            </small>
            {form.isWalkIn && <small>Chọn người mua khi lập hóa đơn</small>}
          </div>
        </div>
      )}
      {form.customerId && (
        <small>
          {[
            crm && form.customer !== crm.fullName && form.customer,
            form.contact,
            form.taxCode,
            crm && form.address !== crm.address && form.address,
          ]
            .filter(Boolean)
            .join(' · ')}
        </small>
      )}
    </section>
  )
  const validity = (
    <section className="ri-card">
      <h2>Hiệu lực báo giá</h2>
      <div className="qw-grid qw-dates">
        <label>
          Ngày lập<span>{date(o.today)}</span>
        </label>
        <label>
          Hiệu lực đến hết
          <span>
            {form.until ? date(form.until) : 'Chọn ngày'}
            <CalendarDays size={18} />
            <input
              type="date"
              aria-label="Hiệu lực đến hết"
              min={o.today}
              value={form.until}
              onChange={(e) => patch({ until: e.target.value })}
            />
          </span>
        </label>
      </div>
    </section>
  )
  const terms = (
    <section className="ri-card">
      <label>
        Điều kiện giao hàng
        <textarea
          maxLength={600}
          value={form.terms ?? ''}
          placeholder="Thời gian giao, điều kiện áp dụng…"
          onChange={(e) => patch({ terms: e.target.value })}
        />
      </label>
      {mode === 'revise' && (
        <label>
          Lý do lập phiên bản mới
          <input
            name="reason"
            maxLength={300}
            value={form.reason ?? ''}
            onChange={(e) => patch({ reason: e.target.value })}
          />
        </label>
      )}
      {problemAt(3)}
      <small>Xem trước A4 sẽ lưu bản nháp.</small>
    </section>
  )
  return createPortal(
    <div
      className="ri-root ri-adaptive qw-root"
      data-wide={wide || undefined}
      role="dialog"
      aria-modal="true"
      aria-label={title}
      ref={frame}
    >
      <div className="ri-frame" inert={!!overlay || busy}>
        <header className="ri-head">
          <button aria-label="Quay lại" onClick={back}>
            <ArrowLeft />
          </button>
          <div>
            <small>
              {title}
              {mode !== 'copy' && d ? ' · ' + d.number : ''}
            </small>
            <h1>{wide ? 'Báo giá bán hàng' : names[stage - 1]}</h1>
          </div>
          <span>Bước {stage}/3</span>
          <button aria-label="Đóng" onClick={close}>
            <X />
          </button>
          <progress value={stage} max={3} />
        </header>
        <div ref={scroll} className="ri-scroll">
          <main className="ri-content qw-content">
            <div className="ri-stage ri-left" hidden={!wide && stage !== 1}>
              <h2>Khách hàng</h2>
              {identity}
              {(wide || stage === 1) && validity}
            </div>
            <div className="ri-stage ri-center" hidden={!wide && stage === 1}>
              <h2>Sản phẩm và dịch vụ</h2>
              {!wide && stage === 3 && check}
              {cart}
            </div>
            <aside className="ri-stage ri-right" hidden={!wide && stage === 1}>
              <h2>Kiểm tra báo giá</h2>
              {summary}
              {!wide && stage === 3 && validity}
              {(wide || stage === 3) && terms}
            </aside>
          </main>
        </div>
        <footer className="ri-foot">
          <div>
            <div>
              <small>Tổng báo giá</small>
              <b>{total == null ? 'Chờ kiểm tra' : money(total)}</b>
            </div>
            {!wide && stage < 3 ? (
              <button
                className="ri-primary"
                disabled={stage === 2 && calculate && (!price.data || price.isFetching)}
                onClick={next}
              >
                Tiếp tục
                <ArrowRight size={18} />
              </button>
            ) : (
              <>
                <button onClick={() => save(false)} disabled={busy}>
                  Lưu nháp
                </button>
                <button
                  className="ri-primary"
                  disabled={busy || (calculate && !price.data)}
                  onClick={() => save(true)}
                >
                  <FileText size={18} />
                  {busy ? 'Đang lưu…' : 'Xem trước A4'}
                </button>
              </>
            )}
          </div>
        </footer>
      </div>
      {overlay === 'picker' && (
        <IntakePicker quote={{ inventory, scope }} lines={form.lines} cancel={() => show('')} done={add} />
      )}
      {overlay === 'scan' && (
        <ScanDialog quote onMatch={(product) => add([{ product, quantity: 1 }])} onClose={() => show('')} />
      )}
      {overlay === 'customer' && (
        <CustomerEditorDialog
          source="quote"
          customerId={form.customerId ?? undefined}
          initialValues={{ phone: newPhone, fullName: form.customer }}
          onSaved={select}
          onClose={() => {
            show('')
            if (wasWalkIn) walkIn()
          }}
        />
      )}
      {overlay === 'discard' && (
        <div className="ri-overlay">
          <section className="ri-card" role="alertdialog">
            <h2>Bỏ thay đổi chưa lưu?</h2>
            <p>Các thay đổi trong lần chỉnh sửa này sẽ mất.</p>
            <button className="ri-primary" onClick={() => show('')}>
              Tiếp tục chỉnh sửa
            </button>
            <button onClick={exit}>Bỏ thay đổi</button>
          </section>
        </div>
      )}
    </div>,
    document.body,
  )
}
