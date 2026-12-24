import {customerSearch} from '../lib/customerSearch'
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
import { CustomerEditorDialog } from '../components/CustomerEditorDialog'
import { QuoteWizard as Editor } from './QuoteWizard'
import { QuotePdf } from '../components/QuotePdf'
import type { Customer, PaymentAccount } from '../types'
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
function Customers({ pick, initial = '' }: { pick: (c: Customer) => void; initial?: string }) {
  const scope = useScope()
  const [text, set] = useState(initial)
  const search = useDeferredValue(text)
  const results = useQuery({
    queryKey: ['qcustomer', search, ...scope],
    enabled: search.trim().length >= 2,
    queryFn: ({ signal }) =>
      customerSearch(search,signal),
  })
  return (
    <div>
      <input placeholder="Tìm khách theo tên, SĐT" value={text} onChange={(e) => set(e.target.value)} />
      {results.isError && <p role="alert">{err(results.error)}</p>}
      {text===search&&!results.isFetching&&results.data?.items.map((c) => (
        <button
          className="q-match"
          key={c.id}
          onClick={() => {
            pick(c)
            set('')
          }}
        >
          {c.fullName} · {c.code} · {c.phone}
        </button>
      ))}
      {results.data?.items.length === 0 && <small>Không tìm thấy hồ sơ.</small>}
    </div>
  )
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
        <Editor key={location.key} o={options.data} products={location.state?.products} />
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
          <Link className="q-primary" to={root + '?new=1'}>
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
            {current && d.invoiceId ? (
              <Link className="q-primary" to={'/sales?detail=' + d.invoiceId}>
                Xem hóa đơn
              </Link>
            ) : (
              active &&
              o.convert &&
              (d.status === 'Accepted' || o.manage) && (
                <button disabled={busy || !pdf.data} className="q-primary" onClick={() => set('convert')}>
                  {d.status === 'Accepted' ? 'Lập hóa đơn' : 'Chốt & lập hóa đơn'}
                </button>
              )
            )}
          </div>
        </aside>
      </div>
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
  const [selected, choose] = useState<Customer>()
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
  const blocked =
    !r ||
    !!r.error ||
    r.lines.some((l) => l.error) ||
    !customerId ||
    (r.needsBuyer && (!selected?.fullName.trim() || (selected.phone || '').replace(/\D/g,'').length < 8)) ||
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
      buyer: r?.needsBuyer && selected ? { fullName: selected.fullName, phone: selected.phone, updatedAtUtc: selected.updatedAtUtc } : undefined,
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
  return (
    <div className="q-back">
      <section role="dialog" aria-modal="true" className="q-card q-modal">
        <div className="q-row">
          <h3>Chuyển thành hóa đơn</h3>
          <button aria-label="Đóng" disabled={busy} onClick={close}>
            <X />
          </button>
        </div>
        <div className="q-row q-info">
          <strong>
            {f.customer}
            <small>
              {d.number} · {ver(d.version)}
            </small>
          </strong>
          <b>{money(d.data.total)}</b>
        </div>
        {review.isLoading && <p>Đang kiểm tra…</p>}
        {review.error && <p role="alert">{err(review.error)}</p>}
        {r && (
          <fieldset disabled={busy}>
            <strong>{r.needsBuyer ? 'Chọn người mua để lập hóa đơn' : 'Khách hàng · ' + f.phone}</strong>
            {f.customerId ? (
              <small>
                {r.profile?.fullName} · {r.profile?.code}
              </small>
            ) : (
              <>
                {!selected && <Customers initial={f.phone} pick={choose} />}
                {selected && (
                  <p>
                    Đã chọn {selected.fullName} · {selected.code} · {selected.phone}
                    <button onClick={()=>{choose(undefined); agree(false)}}>Đổi khách</button>
                    {(selected.phone || '').replace(/\D/g,'').length < 8 && <small>Chọn khách có số điện thoại hợp lệ.</small>}
                  </p>
                )}
                {!selected && hasPermission('customers.manage') && (
                  <button onClick={() => newCustomer(true)}>Thêm khách hàng</button>
                )}
              </>
            )}
            {r.lines.map((l, i) => (
              <div className="q-check" key={i}>
                {l.name}
                <small>
                  {money(l.price)} {l.price !== l.current && l.current != null ? '→ ' + money(l.current) : ''} ·
                  Khả dụng {l.available ?? '—'} {l.serial ? '· Serial' : ''}
                </small>
                {l.error && <p role="alert">{l.error}</p>}
              </div>
            ))}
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
                  <input type="checkbox" checked={received} onChange={(e) => confirm(e.target.checked)} />
                  Đã thực nhận {money(paid)}
                </label>
              </>
            )}
            {debt &&
              (o.debt ? (
                <>
                  <label>
                    Hạn thanh toán
                    <input type="date" min={o.today} value={due} onChange={(e) => dateDue(e.target.value)} />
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
          </fieldset>
        )}
        {error && <p role="alert">{error}</p>}
        <div className="q-row">
          <button disabled={busy} onClick={close}>
            Hủy
          </button>
          <button className="q-primary" disabled={busy || blocked} onClick={commit}>
            {busy ? 'Đang lập…' : 'Xác nhận lập hóa đơn'}
          </button>
        </div>
      </section>
      {create && (
        <CustomerEditorDialog
          initialValues={{ fullName: f.isWalkIn ? '' : f.customer, phone: f.phone, address: f.address || '', taxCode: f.taxCode || '' }}
          onClose={() => newCustomer(false)}
          onSaved={(c) => {
            choose(c)
            newCustomer(false)
          }}
        />
      )}
    </div>
  )
}
