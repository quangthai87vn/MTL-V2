import { createPortal } from 'react-dom'
import { CustomerPicker } from '../components/CustomerPicker'
import { useWizardBack } from '../mobile/useWizardBack'
import { usePhoneLayout } from '../mobile/layout'
import { localPhone } from '../lib/customerProfile'
import { useLayoutEffect, useState, useRef, useDeferredValue } from 'react'
import { useLocation, useNavigate, Link } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import {
  ArrowLeft,
  Search,
  X,
  Plus,
  CheckCircle,
  FileText,
  Send,
  ReceiptText,
  Printer,
  Download,
  Share2,
} from 'lucide-react'
import { api } from '../lib/api'
import { useQuoteOptions, type QuoteOptions } from '../lib/quoteOptions'
import { useAuth } from '../auth/AuthProvider'
import { CustomerEditorDialog, CustomerCard } from '../components/CustomerEditorDialog'
import { QuoteWizard as Editor } from './QuoteWizard'
import { QuotePdf } from '../components/QuotePdf'
import type { CustomerDetails, PaymentAccount } from '../types'
import './quotes.css'

import type { Form } from './QuoteWizard'
type Row = {
  id: string
  number: string
  version: number
  customer: string
  phone: string
  items: string
  until: string
  status: string
  total: number
  issued: string
  agent: string
}
type Listing = {
  items: Row[]
  counts: { status: string; count: number }[]
  agents: { owner: string; agent: string }[]
}
type Price = { subtotal: number; offers: { name: string; amount: number }[]; total: number }
export type Detail = {
  id: string
  originId?: string
  number: string
  current: string
  revisionId: string
  version: number
  token: string
  status: string
  data: Price & { form: Form }
  invoiceId?: string
  official: boolean
  versions: { id: string; version: number; total: number }[]
  history: { action: string; at: string; reason?: string; agent: string; revisionId: string }[]
}
type Review = {
  needsBuyer: boolean
  profile?: { fullName: string; code: string }
  priceReview?: string
  serial: boolean
  error?: string
  changed: boolean
  lines: {
    name: string
    price: number
    available?: number
    current?: number
    error?: string
    serial: boolean
  }[]
}
const labels: Record<string, string> = {
  Draft: 'Nháp',
  Issued: 'Phát hành',
  Sent: 'Đã gửi',
  Accepted: 'Đã chốt',
  Converted: 'Đã chuyển',
  Expired: 'Hết hạn',
  Rejected: 'Từ chối',
  Cancelled: 'Đã hủy',
  Print: 'Yêu cầu in',
  Share: 'Chia sẻ',
  Download: 'Tải PDF',
  Price: 'Duyệt giá',
}
const root = '/sales/quotes'
const url = '/api/quotes'
const money = (n: number) => n.toLocaleString('vi-VN') + ' đ'
const date = (s: string) => s.split('-').reverse().join('/')
const ver = (v: number) => 'Bản ' + String(v).padStart(2, '0')
const err = (e: unknown) => (e instanceof Error ? e.message : 'Không kết nối được. Vui lòng thử lại.')
const step = (d: Detail) => ({ revisionId: d.revisionId, token: d.token })
const pill = (s: string) => <span className={'q-status ' + s}>{labels[s]}</span>

function useScope() {
  const { user } = useAuth()
  return [user?.companyId, user?.id]
}

function Amount({ value, change }: { value: number; change: (n: number) => void }) {
  return (
    <input
      inputMode="numeric"
      value={value.toLocaleString('vi-VN')}
      onFocus={(e) => e.target.select()}
      onChange={(e) => change(Number(e.target.value.replace(/\D/g, '').slice(0, 12)))}
    />
  )
}
function NewQuote({ o, customer }: { o: QuoteOptions; customer: string | null }) {
  const location = useLocation()
  const { hasPermission } = useAuth()
  const scope = useScope()
  const allowed = !!customer && hasPermission('customers.read')
  const initial = useQuery({
    queryKey: ['quote-customer', ...scope, customer],
    queryFn: ({ signal }) =>
      api.get<CustomerDetails>('/api/customers/' + encodeURIComponent(customer!), signal),
    enabled: allowed,
    retry: false,
    gcTime: 0,
    refetchOnWindowFocus: false,
  })
  if (allowed && !initial.data)
    return initial.error ? (
      <p role="alert">
        {err(initial.error)} <button onClick={() => void initial.refetch()}>Thử lại</button>{' '}
        <Link to={root}>Báo giá</Link>
      </p>
    ) : (
      <p>Đang mở hồ sơ…</p>
    )
  return <Editor o={o} products={location.state?.products} initialCustomer={initial.data} />
}

export function QuotesPage() {
  const scope = useScope()
  const options = useQuoteOptions()
  const location = useLocation()
  const p = new URLSearchParams(location.search)
  const id = p.get('id'),
    revision = p.get('revision')
  const result = useQuery({
    queryKey: ['quote', id, revision, ...scope],
    enabled: !!options.data?.enabled && !!id,
    queryFn: () => api.get<Detail>(url + '/' + id + (revision ? '?revision=' + revision : '')),
    staleTime: 0,
    refetchOnWindowFocus: false,
  })
  return (
    <div className="quotes">
      {!options.data?.enabled ? (
        <p>
          {options.isLoading ? 'Đang mở…' : 'Báo giá chưa bật hoặc bạn chưa được cấp quyền.'}{' '}
          <Link to="/sales">Hóa đơn</Link>
        </p>
      ) : id ? (
        result.data ? (
          <Viewer key={location.key + result.data.token} d={result.data} o={options.data} />
        ) : (
          <p>
            {result.isError ? err(result.error) : 'Đang mở…'} <Link to={root}>Báo giá</Link>
          </p>
        )
      ) : p.has('new') && options.data.manage ? (
        <NewQuote key={location.key} o={options.data} customer={p.get('customer')} />
      ) : (
        <List o={options.data} customer={p.get('customer') || ''} />
      )}
    </div>
  )
}

function List({ o, customer }: { o: QuoteOptions; customer: string }) {
  const scope = useScope()
  const [search, set] = useState(''),
    [status, filter] = useState(''),
    [owner, agent] = useState(''),
    [until, due] = useState(''),
    [page, go] = useState(1)
  const term = useDeferredValue(search)
  const params = new URLSearchParams({ search: term, status, page: String(page) })
  if (owner) params.set('owner', owner)
  if (customer) params.set('customer', customer)
  if (until) params.set('until', until)
  const { data, error, isLoading } = useQuery({
    queryKey: ['quotes', params.toString(), ...scope],
    queryFn: ({ signal }) => api.get<Listing>(url + '?' + params, signal),
  })
  const count = (s: string) =>
    data?.counts.filter((c) => !s || c.status === s).reduce((n, c) => n + c.count, 0) ?? 0
  const navigate = useNavigate()
  return (
    <>
      <div className="q-head">
        <Link to="/sales" aria-label="Hóa đơn">
          <ArrowLeft />
        </Link>
        <h2>{customer ? 'Báo giá của khách' : 'Báo giá'}</h2>
        {o.manage && (
          <Link
            className="q-primary"
            to={root + '?new=1' + (customer ? '&customer=' + encodeURIComponent(customer) : '')}
          >
            <Plus />
            Tạo báo giá
          </Link>
        )}
      </div>
      <div className="q-stats">
        {[FileText, Send, CheckCircle, ReceiptText].map((Icon, i) => {
          const s = ['', 'Sent', 'Accepted', 'Converted'][i] ?? ''
          return (
            <button
              key={s}
              onClick={() => {
                filter(s)
                go(1)
              }}
            >
              <Icon />
              <span>
                {labels[s] || 'Tổng báo giá'}
                <b>{count(s)}</b>
              </span>
            </button>
          )
        })}
      </div>
      <section className="q-card q-list">
        <div className="q-tabs">
          {['', ...Object.keys(labels).slice(0, 8)].map((s) => (
            <button
              key={s}
              aria-pressed={s === status}
              onClick={() => {
                filter(s)
                go(1)
              }}
            >
              {labels[s] || 'Tất cả'} · {count(s)}
            </button>
          ))}
        </div>
        <div className="q-filters">
          <label>
            <Search />
            Tìm kiếm
            <input
              placeholder="Mã BG, tên, SĐT, sản phẩm…"
              value={search}
              onChange={(e) => {
                set(e.target.value)
                go(1)
              }}
            />
          </label>
          <label>
            Phụ trách
            <select
              value={owner}
              onChange={(e) => {
                agent(e.target.value)
                go(1)
              }}
            >
              <option value="">Tất cả nhân viên</option>
              {data?.agents.map((a) => (
                <option key={a.owner} value={a.owner}>
                  {a.agent}
                </option>
              ))}
            </select>
          </label>
          <label>
            Hết hạn đến
            <input
              type="date"
              value={until}
              onChange={(e) => {
                due(e.target.value)
                go(1)
              }}
            />
          </label>
        </div>
        <div className="q-grid q-col">
          {['Mã báo giá', 'Khách hàng', 'Sản phẩm', 'Tổng tiền', 'Hiệu lực', 'Trạng thái', ''].map((t) => (
            <span key={t}>{t}</span>
          ))}
        </div>
        {data?.items.map((r) => (
          <button className="q-grid" key={r.id} onClick={() => navigate(root + '?id=' + r.id)}>
            <span>
              {r.number}
              <small>
                {ver(r.version)} · {date(r.issued)}
              </small>
            </span>
            <span>
              {r.customer}
              <small>{r.phone}</small>
            </span>
            <span className="q-items">{r.items}</span>
            <b>{money(r.total)}</b>
            <span>{date(r.until)}</span>
            {pill(r.status)}
            <span>{r.status === 'Converted' ? 'Xem HĐ' : r.status === 'Accepted' ? 'Lập HĐ' : 'Mở'} ›</span>
          </button>
        ))}
        {error ? (
          <p role="alert">{err(error)}</p>
        ) : isLoading ? (
          <p>Đang tải…</p>
        ) : (
          !data?.items.length && <p>Chưa có báo giá phù hợp.</p>
        )}
        {count(status) > 30 && (
          <div className="q-row">
            <button disabled={page === 1} onClick={() => go(page - 1)}>
              Trước
            </button>
            Trang {page}
            <button disabled={page * 30 >= count(status)} onClick={() => go(page + 1)}>
              Sau
            </button>
          </div>
        )}
      </section>
    </>
  )
}

function Viewer({ o, d }: { o: QuoteOptions; d: Detail }) {
  const { hasPermission } = useAuth()
  const scope = useScope()
  const [mode, set] = useState(''),
    [busy, wait] = useState(false),
    [error, fail] = useState('')
  const navigate = useNavigate()
  const client = useQueryClient()
  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    document.querySelector('.pwa-workspace')?.scrollTo(0, 0)
  }, [mode])
  const current = d.current === d.revisionId
  const active = current && ['Draft', 'Issued', 'Sent', 'Accepted'].includes(d.status)
  const endpoint = url + '/' + d.id
  const pdf = useQuery({
    queryKey: ['quote-pdf', d.id, d.revisionId, d.token, ...scope],
    gcTime: 0,
    queryFn: async () => {
      const result = await fetch('/api/print/quotes/' + d.id + '/revisions/' + d.revisionId + '/a4.pdf', {
        cache: 'no-store',
      })
      if (!result.ok || !result.headers.get('Content-Type')?.includes('application/pdf'))
        throw Error('Không tải được PDF.')
      return result.blob()
    },
  })
  if (['edit', 'revise', 'copy'].includes(mode))
    return <Editor o={o} d={d} mode={mode} cancel={() => set('')} />
  async function change(target: string) {
    const reason =
      target === 'Issued'
        ? null
        : window.prompt(
            labels[target] +
              (target === 'Accepted' ? ' · ' + ver(d.version) + ' · ' + money(d.data.total) : '') +
              ' — ' +
              (['Sent', 'Accepted'].includes(target) ? 'Kênh xác nhận' : 'Lý do'),
          )
    if (target !== 'Issued' && !reason?.trim()) return
    if (target === 'Issued' && !window.confirm('Phát hành và khóa ' + ver(d.version) + '?')) return
    wait(true)
    fail('')
    try {
      await api.post(endpoint + '/status/' + target, { ...step(d), reason })
      await client.invalidateQueries({ queryKey: ['quote', d.id] })
      await client.invalidateQueries({ queryKey: ['quotes'] })
    } catch (e) {
      fail(err(e))
    } finally {
      wait(false)
    }
  }
  async function output(kind: string) {
    if (!pdf.data) return
    const file = new File([pdf.data], d.number + '-' + d.version + (d.official ? '' : '-nhap') + '.pdf', {
      type: 'application/pdf',
    })
    const path = URL.createObjectURL(file)
    try {
      if (kind === 'Print') {
        const win = window.open(path, '_blank')
        if (!win) throw Error('Cho phép mở cửa sổ PDF để in.')
        win.addEventListener('load', () => win.print(), { once: true })
      } else if (kind === 'Share') await navigator.share({ files: [file] })
      else {
        const a = document.createElement('a')
        a.href = path
        a.download = file.name
        a.click()
      }
      await api.post(endpoint + '/pdf-event/' + kind, step(d))
      await client.invalidateQueries({ queryKey: ['quote', d.id] })
    } catch (e) {
      fail(err(e))
    } finally {
      setTimeout(() => URL.revokeObjectURL(path), 120000)
    }
  }
  return (
    <>
      <div className="q-head">
        <Link to={root} aria-label="Danh sách">
          <ArrowLeft />
        </Link>
        <h2>Xem trước A4</h2>
        {pill(current ? d.status : d.official ? 'Issued' : 'Draft')}
      </div>
      <div className="q-split">
        <div>
          {pdf.data ? (
            <QuotePdf blob={pdf.data} />
          ) : pdf.error ? (
            <p role="alert">{err(pdf.error)}</p>
          ) : (
            <p>Đang tải A4…</p>
          )}
        </div>
        <aside className="q-card">
          <h3>{d.number}</h3>
          <strong>{d.data.form.customer}</strong>
          <small>
            {d.data.form.phone} · Hạn {date(d.data.form.until)}
          </small>
          <select
            aria-label="Phiên bản"
            value={d.revisionId}
            onChange={(e) => navigate(root + '?id=' + d.id + '&revision=' + e.target.value)}
          >
            {d.versions.map((v) => (
              <option key={v.id} value={v.id}>
                {ver(v.version)} · {money(v.total)}
              </option>
            ))}
          </select>
          {!current && <small>Đang mở bản cũ, chỉ để đối chiếu.</small>}
          {d.originId && <Link to={root + '?id=' + d.originId}>Xem báo giá gốc</Link>}
          <div className="q-row">
            <button disabled={!pdf.data} onClick={() => output('Download')}>
              <Download />
              PDF
            </button>
            <button disabled={!pdf.data} onClick={() => output('Print')}>
              <Printer />
              In
            </button>
            {navigator.canShare?.({ files: [new File([], 'bao-gia.pdf', { type: 'application/pdf' })] }) && (
              <button disabled={!pdf.data} onClick={() => output('Share')}>
                <Share2 />
                Chia sẻ
              </button>
            )}
          </div>
          {o.manage && (
            <fieldset disabled={busy}>
              {active && d.status === 'Draft' && (
                <>
                  <button onClick={() => set('edit')}>Sửa nháp</button>
                  <button disabled={!pdf.data} onClick={() => change('Issued')}>
                    Phát hành
                  </button>
                </>
              )}
              {active && d.status === 'Issued' && (
                <button onClick={() => change('Sent')}>Đánh dấu đã gửi</button>
              )}
              {active && d.status !== 'Accepted' && (
                <button onClick={() => change('Accepted')}>Khách đồng ý</button>
              )}
              <details>
                <summary>Thêm</summary>
                {current && d.status !== 'Converted' && (
                  <button onClick={() => set('revise')}>Tạo phiên bản mới</button>
                )}
                <button onClick={() => set('copy')}>Nhân bản báo giá</button>
                {active && ['Sent', 'Issued'].includes(d.status) && (
                  <button onClick={() => change('Rejected')}>Khách từ chối</button>
                )}
                {active && <button onClick={() => change('Cancelled')}>Hủy báo giá</button>}
              </details>
            </fieldset>
          )}
          <details>
            <summary>Lịch sử ({d.history.length})</summary>
            {d.history.map((h, i) => (
              <p key={i}>
                {labels[h.action]} · {ver(d.versions.find((v) => v.id === h.revisionId)?.version || 1)}
                <small>
                  {new Date(h.at).toLocaleString('vi-VN')} · {h.agent}
                </small>
                {h.reason}
              </p>
            ))}
          </details>
          {error && <p role="alert">{error}</p>}
          <div className="q-dock">
            <strong>
              Tổng báo giá<b>{money(d.data.total)}</b>
            </strong>
            {current && d.invoiceId && hasPermission('sales.read') ? (
              <Link className="q-primary" to={'/sales?detail=' + d.invoiceId}>
                Xem hóa đơn
              </Link>
            ) : (
              active &&
              o.convert &&
              (d.status === 'Accepted' || o.manage) && (
                <button
                  disabled={busy || !pdf.data}
                  className="q-primary"
                  onClick={() => set('confirm-conversion')}
                >
                  {d.status === 'Accepted' ? 'Lập hóa đơn' : 'Chốt & lập hóa đơn'}
                </button>
              )
            )}
          </div>
        </aside>
      </div>
      {mode === 'confirm-conversion' && (
        <div className="q-back">
          <section
            className="q-card q-modal"
            role="dialog"
            aria-modal="true"
            aria-label="Chuyển thành hóa đơn"
          >
            <h3>Chuyển thành hóa đơn</h3>
            <strong>
              {d.number} · {d.data.form.customer} · {money(d.data.total)}
            </strong>
            <p>Kiểm tra đơn hàng trước khi lưu. Mở nháp chưa thu tiền và chưa xuất kho.</p>
            {d.data.form.isWalkIn && <p>Cần chọn người mua trên hóa đơn nháp.</p>}
            <div className="q-row">
              <button onClick={() => set('')}>Hủy</button>
              <button className="q-primary" onClick={() => set('convert')}>
                Mở hóa đơn nháp
              </button>
            </div>
          </section>
        </div>
      )}
      {mode === 'convert' && <Conversion o={o} d={d} close={() => set('')} />}
    </>
  )
}

function Conversion({ o, d, close }: { o: QuoteOptions; d: Detail; close: () => void }) {
  const scope = useScope()
  const f = d.data.form
  const endpoint = url + '/' + d.id
  const review = useQuery({
    queryKey: ['q-review', d.id, d.token, ...scope],
    queryFn: () => api.post<Review>(endpoint + '/conversion-preview', step(d)),
    retry: false,
    gcTime: 0,
  })
  const { hasPermission } = useAuth()
  const [selected, choose] = useState<CustomerDetails>()
  const [newPhone, setNewPhone] = useState('')
  const frame = useRef<HTMLDivElement>(null)
  const wide = !usePhoneLayout()
  const [create, newCustomer] = useState(false),
    [accepted, agree] = useState(false),
    [received, confirm] = useState(false)
  const [delivery, ship] = useState(o.later ? 'later' : ''),
    [mode, set] = useState('none'),
    [deposit, amount] = useState(0)
  const [method, pay] = useState(''),
    [due, dateDue] = useState(''),
    [reason, explain] = useState(''),
    [priceReason, approve] = useState('')
  const [error, fail] = useState(''),
    [busy, wait] = useState(false)
  const accounts = useQuery({
    queryKey: ['sales-payment-accounts', ...scope],
    enabled: mode !== 'none',
    queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts'),
  })
  const navigate = useNavigate(),
    client = useQueryClient()
  const lock = useRef(false),
    request = useRef<{ key: string; body: string } | null>(null)
  const r = review.data
  const paid = mode === 'none' ? 0 : mode === 'full' ? d.data.total : deposit
  const debt = delivery === 'now' && paid < d.data.total
  const customerId = f.customerId || selected?.id
  const wrongBuyer =
    !r?.needsBuyer && !f.customerId && !!selected && localPhone(selected.phone) !== localPhone(f.phone)
  function cancel() {
    if (lock.current) return
    if (create) return newCustomer(false)
    if (window.confirm('Bỏ hóa đơn nháp? Báo giá vẫn được giữ nguyên.')) close()
  }
  useWizardBack(frame, cancel, !busy)
  function buyer(c?: CustomerDetails) {
    choose(c)
    agree(false)
    confirm(false)
    fail('')
  }
  const blocked =
    !r ||
    !!r.error ||
    r.lines.some((l) => l.error) ||
    !customerId ||
    wrongBuyer ||
    (r.needsBuyer && (!selected?.fullName.trim() || (selected.phone || '').replace(/\D/g, '').length < 8)) ||
    !delivery ||
    (r.changed && (!o.price || !priceReason.trim())) ||
    (delivery === 'now' && (!o.deliver || r.serial)) ||
    (debt && (!o.debt || !due || !reason.trim())) ||
    (mode === 'deposit' && (paid <= 0 || paid >= d.data.total)) ||
    (mode !== 'none' && (!received || !method)) ||
    (d.status !== 'Accepted' && !accepted)
  async function commit() {
    if (blocked || lock.current) return
    lock.current = true
    wait(true)
    fail('')
    const body = {
      ...step(d),
      customerId,
      buyer:
        r?.needsBuyer && selected
          ? { fullName: selected.fullName, phone: selected.phone, updatedAtUtc: selected.updatedAtUtc }
          : undefined,
      total: d.data.total,
      accepted,
      deliver: delivery === 'now',
      paid,
      received,
      method: !paid ? null : method === 'cash' ? 'Cash' : 'BankTransfer',
      accountId: paid && method !== 'cash' ? method : null,
      due: debt ? new Date(due + 'T23:59:59+07:00').toISOString() : null,
      debtReason: debt ? reason : null,
      priceReview: r?.priceReview,
      priceReason: r?.changed ? priceReason : null,
    }
    const json = JSON.stringify(body)
    if (request.current?.body !== json) request.current = { body: json, key: crypto.randomUUID() }
    let invoice: string | undefined
    try {
      invoice = (
        await api.post<{ invoiceId: string }>(endpoint + '/convert', body, {
          idempotencyKey: request.current.key,
        })
      ).invoiceId
    } catch (e) {
      fail(err(e))
      try {
        invoice = (await api.get<Detail>(endpoint)).invoiceId
      } catch {
        fail('Chưa rõ kết quả. Mở lại báo giá khi có mạng hoặc thử lại đúng thông tin.')
      }
    }
    if (invoice) {
      void client.invalidateQueries({ queryKey: ['quote', d.id] })
      for (const key of ['quotes', 'sales-invoices', 'sales-summary', 'customers', 'products'])
        void client.invalidateQueries({ queryKey: [key] })
      navigate('/sales?detail=' + invoice, { replace: true })
    } else {
      lock.current = false
      wait(false)
    }
  }
  return createPortal(
    <div
      ref={frame}
      role="dialog"
      aria-label="Hóa đơn bán hàng nháp"
      aria-modal="true"
      className="ri-root ri-adaptive qw-root q-sale-draft"
      data-wide={wide || undefined}
    >
      <div className="ri-frame" inert={busy || create}>
        <header className="ri-head">
          <button aria-label="Quay lại" onClick={cancel}>
            <ArrowLeft />
          </button>
          <div>
            <small>
              {d.number} · {ver(d.version)}
            </small>
            <h1>Hóa đơn bán hàng nháp</h1>
          </div>
          <button aria-label="Đóng" onClick={cancel}>
            <X />
          </button>
        </header>
        <div className="ri-scroll">
          {review.isLoading && <p>Đang kiểm tra…</p>}
          {review.error && (
            <p role="alert">
              {err(review.error)} <button onClick={() => void review.refetch()}>Thử lại</button>
            </p>
          )}
          {r && (
            <main className="ri-content qw-content">
              <div className="ri-left ri-stage">
                <section className="ri-card">
                  <h2>{r.needsBuyer ? 'Chọn người mua' : 'Khách hàng'}</h2>
                  {f.customerId ? (
                    <>
                      <strong>{f.customer}</strong>
                      <small>
                        {r.profile?.code} · {f.phone}
                      </small>
                      {f.address && <small>{f.address}</small>}
                    </>
                  ) : selected ? (
                    <CustomerCard
                      source="sale"
                      id={selected.id}
                      name={selected.fullName}
                      code={selected.code}
                      phone={selected.phone}
                      address={selected.address}
                      save={buyer}
                      change={() => buyer()}
                    />
                  ) : (
                    <CustomerPicker
                      initial={f.phone}
                      resolve={buyer}
                      add={(phone) =>
                        hasPermission('customers.manage') && (
                          <button
                            onClick={() => {
                              setNewPhone(phone)
                              newCustomer(true)
                            }}
                          >
                            + Thêm khách hàng
                          </button>
                        )
                      }
                    />
                  )}
                  {wrongBuyer && (
                    <p role="alert">Số điện thoại khác báo giá. Chọn lại khách hoặc lập phiên bản mới.</p>
                  )}
                  {selected && localPhone(selected.phone).length < 8 && (
                    <p role="alert">Cần bổ sung số điện thoại.</p>
                  )}
                </section>
              </div>
              <div className="ri-center ri-stage">
                <section className="ri-card">
                  <h2>Giỏ hàng · {f.lines.length}</h2>
                  <small>Giữ nguyên nội dung đã báo. Để thay đổi, hãy sửa báo giá trước.</small>
                  {f.lines.map((line, i) => (
                    <div className="q-check" key={i}>
                      <strong>{line.name}</strong>
                      <small>
                        {line.sku || 'Dịch vụ'} · {line.quantity} {line.unit} × {money(line.price)}
                        {line.discount > 0 && ' − ' + money(line.discount)} · BH {line.warranty}
                      </small>
                      <small>{[line.configuration, line.note].filter(Boolean).join(' · ')}</small>
                    </div>
                  ))}
                  {r.lines.length > 0 && (
                    <details className="ri-group" open={r.changed || r.lines.some((l) => !!l.error)}>
                      <summary>Giá và tồn kho</summary>
                      {r.lines.map((l, i) => (
                        <div className="q-check" key={i}>
                          {l.name}
                          <small>
                            {money(l.price)}{' '}
                            {l.price !== l.current && l.current != null ? '→ ' + money(l.current) : ''} · Khả
                            dụng {l.available ?? '—'} {l.serial ? '· Serial' : ''}
                          </small>
                          {l.error && <p role="alert">{l.error}</p>}
                        </div>
                      ))}
                    </details>
                  )}
                  {r.error && <p role="alert">{r.error}</p>}
                  {r.changed &&
                    (o.price ? (
                      <label>
                        Lý do duyệt giữ giá đã báo
                        <input value={priceReason} onChange={(e) => approve(e.target.value)} />
                      </label>
                    ) : (
                      <p role="alert">Cần quyền duyệt chênh lệch giá.</p>
                    ))}
                  {f.terms && <p>{f.terms}</p>}
                  <div className="ri-row">
                    Tiền hàng <b>{money(d.data.subtotal)}</b>
                  </div>
                  {!!f.discount && (
                    <div className="ri-row">
                      Giảm giá <b>−{money(f.discount)}</b>
                    </div>
                  )}
                  {d.data.offers.map((v, i) => (
                    <div className="ri-row" key={i}>
                      {v.name}
                      <b>−{money(v.amount)}</b>
                    </div>
                  ))}
                  <div className="ri-row qw-total">
                    Thành tiền <b>{money(d.data.total)}</b>
                  </div>
                </section>
              </div>
              <aside className="ri-right ri-stage">
                <section className="ri-card">
                  <h2>Giao hàng và thu tiền</h2>
                  <label>
                    Giao hàng
                    <select value={delivery} onChange={(e) => ship(e.target.value)}>
                      {!o.later && <option value="">Chọn phương án giao</option>}
                      {o.later && <option value="later">Chờ giao</option>}
                      {o.deliver && !r.serial && <option value="now">Giao ngay</option>}
                    </select>
                  </label>
                  {r.serial && (
                    <small>
                      {o.later
                        ? 'Chọn serial lúc bàn giao.'
                        : 'Cần giao sau để chọn serial. Cấu hình hiện tại chưa hỗ trợ.'}
                    </small>
                  )}
                  {delivery === 'later' && <small>Chưa giữ hàng, chưa xuất kho.</small>}
                  <label>
                    Thanh toán
                    <select
                      value={mode}
                      onChange={(e) => {
                        set(e.target.value)
                        confirm(false)
                      }}
                    >
                      <option value="none">Chưa thu</option>
                      {o.pay && (
                        <>
                          <option value="deposit">Đặt cọc</option>
                          <option value="full">Thu đủ</option>
                        </>
                      )}
                    </select>
                  </label>
                  {mode === 'deposit' && (
                    <label>
                      Tiền cọc
                      <Amount
                        value={deposit}
                        change={(v) => {
                          amount(v)
                          confirm(false)
                        }}
                      />
                    </label>
                  )}
                  {mode !== 'none' && (
                    <>
                      <label>
                        Phương thức
                        <select
                          value={method}
                          onChange={(e) => {
                            pay(e.target.value)
                            confirm(false)
                          }}
                        >
                          <option value="">Chọn nguồn nhận</option>
                          <option value="cash">Tiền mặt</option>
                          {accounts.data
                            ?.filter((a) => a.isActive)
                            .map((a) => (
                              <option key={a.id} value={a.id}>
                                {a.bankName} · {a.accountNumber}
                              </option>
                            ))}
                        </select>
                      </label>
                      <label className="q-tick">
                        <input
                          type="checkbox"
                          checked={received}
                          onChange={(e) => confirm(e.target.checked)}
                        />
                        Đã thực nhận {money(paid)}
                      </label>
                    </>
                  )}
                  {debt &&
                    (o.debt ? (
                      <>
                        <label>
                          Hạn thanh toán
                          <input
                            type="date"
                            min={o.today}
                            value={due}
                            onChange={(e) => dateDue(e.target.value)}
                          />
                        </label>
                        <label>
                          Lý do giao nợ
                          <input value={reason} onChange={(e) => explain(e.target.value)} />
                        </label>
                      </>
                    ) : (
                      <p role="alert">Chưa có quyền giao nợ.</p>
                    ))}
                  {d.status !== 'Accepted' && (
                    <label className="q-tick">
                      <input type="checkbox" checked={accepted} onChange={(e) => agree(e.target.checked)} />
                      Khách đồng ý {ver(d.version)} · {money(d.data.total)}
                    </label>
                  )}
                </section>
              </aside>
            </main>
          )}
        </div>
        <footer className="ri-foot">
          <div>
            {error && <span role="alert">{error}</span>}
            <div>
              <small>Tổng hóa đơn</small>
              <b>{money(d.data.total)}</b>
            </div>
            <button className="ri-primary" disabled={busy || blocked} onClick={commit}>
              {busy ? 'Đang lập…' : 'Xác nhận lập hóa đơn'}
            </button>
          </div>
        </footer>
      </div>
      {create && (
        <CustomerEditorDialog
          source="sale"
          initialValues={{
            fullName: f.isWalkIn ? '' : f.customer,
            phone: newPhone,
            address: f.address || '',
            taxCode: f.taxCode || '',
          }}
          onClose={() => newCustomer(false)}
          onSaved={(c) => {
            buyer(c)
            newCustomer(false)
          }}
        />
      )}
    </div>,
    document.body,
  )
}
