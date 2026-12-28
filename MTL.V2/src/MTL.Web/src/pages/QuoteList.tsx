import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import {
  ArrowLeft,
  ArrowDown,
  ArrowUp,
  CheckCircle,
  Columns3,
  Copy,
  Ellipsis,
  Eye,
  FileText,
  Pencil,
  Plus,
  Printer,
  ReceiptText,
  RotateCcw,
  Search,
  Send,
  Settings2,
  Trash2,
  X,
} from 'lucide-react'
import { QuoteTrashDialog } from './QuoteTrashDialog'
import { useAuth } from '../auth/AuthProvider'
import { ExcelButton } from '../components/Excel'
import { ListPagination } from '../components/ListPagination'
import { PageHeader, FilterSheet } from '../components/PageHeader'
import { PhoneSummary } from '../components/PhoneSummary'
import { api } from '../lib/api'
import { formatDateTime } from '../lib/displayFormat'
import { quoteLabels, type QuoteOptions } from '../lib/quoteOptions'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { usePhoneLayout } from '../mobile/layout'

type Row = {
  id: string
  token: string
  revision: string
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
  updated: string
  invoiceId?: string
  invoice?: string
}
type Listing = {
  items: Row[]
  counts: { status: string; count: number; amount: number }[]
  agents: { owner: string; agent: string }[]
  deletedCount?: number
  total: number
  page: number
  valid: number
  accepted: number
  converted: number
}
const columns = {
  customer: 'Khách hàng',
  items: 'Sản phẩm và dịch vụ',
  status: 'Trạng thái',
  until: 'Hiệu lực đến',
  total: 'Tổng tiền',
  invoice: 'Hóa đơn liên kết',
  agent: 'Người lập',
  updated: 'Cập nhật',
}
type Column = keyof typeof columns
const keys = Object.keys(columns) as Column[]
const fields = {
  from: 'Từ ngày lập',
  to: 'Đến ngày lập',
  until: 'Hết hiệu lực đến',
  owner: 'Nhân viên phụ trách',
  status: 'Trạng thái',
  min: 'Giá trị từ (đ)',
  max: 'Giá trị đến (đ)',
  converted: 'Chuyển hóa đơn',
}
const empty = { from: '', to: '', until: '', owner: '', status: '', min: '', max: '', converted: '' }
const money = (value: number) => value.toLocaleString('vi-VN') + ' ₫'
const date = (s: string) => s.split('-').reverse().join('/')
const root = '/sales/quotes'
const advanced = { '': 'Tất cả', true: 'Đã chuyển', false: 'Chưa chuyển' }
const metrics = [
  ['', 'Tổng báo giá', FileText],
  ['Sent', 'Đã gửi', Send],
  ['Accepted', 'Đã chốt', CheckCircle],
  ['Converted', 'Đã chuyển thành hóa đơn', ReceiptText],
] as const

function Actions({ row, close, children }: { row: Row; close: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return createPortal(
    <dialog ref={ref} className="excel-dialog quote-actions" aria-label="Thao tác báo giá" onCancel={close}>
      <header>
        <strong>{row.number}</strong>
        <button type="button" className="icon-button" aria-label="Đóng" onClick={close}>
          <X size={20} />
        </button>
      </header>
      <div>{children}</div>
    </dialog>,
    document.body,
  )
}

export function QuoteList({ o, customer }: { o: QuoteOptions; customer: string }) {
  const { user } = useAuth()
  const navigate = useNavigate()
  const phone = usePhoneLayout()
  const [search, setSearch] = useState('')
  const term = useDebouncedSearch(search.trim())
  const [filter, setFilter] = useState(empty)
  const trash = filter.status === 'Deleted'
  const statuses = { '': 'Tất cả', ...quoteLabels, ...(o.manage ? { Deleted: 'Thùng rác' } : {}) }
  const tabs = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (phone) tabs.current?.querySelector('[aria-pressed="true"]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [phone, filter.status])
  const [target, setTarget] = useState<Row>()
  const location = useLocation()
  const [notice, notify] = useState<{ message: string; deleted: boolean; at: number } | undefined>(location.state?.quoteNotice)
  useEffect(() => {
    if (!notice) return
    const id = window.setTimeout(() => notify(undefined), Math.max(0, notice.at + 7000 - Date.now()))
    return () => window.clearTimeout(id)
  }, [notice])
  const [sort, setSort] = useState('updated')
  const [asc, setAsc] = useState(false)
  const [page, go] = useState(1)
  const [pageSize, resize] = useState(25)
  const [showFilters, filters] = useState(false)
  const [compact, density] = useState(false)
  const [showCols, cols] = useState(false)
  const [hidden, hide] = useState<Column[]>()
  const [width, setWidth] = useState(window.innerWidth)
  useEffect(() => {
    const update = () => setWidth(window.innerWidth)
    window.addEventListener('resize', update)
    return () => window.removeEventListener('resize', update)
  }, [])
  const excluded: Column[] =
    hidden ??
    (width < 980
      ? ['invoice', 'agent', 'updated', 'until']
      : width <= 1200
        ? ['invoice', 'agent', 'updated']
        : [])
  const [selected, select] = useState<string[]>([])
  const [menu, open] = useState<Row>()
  const [warning, warn] = useState('')
  const params = new URLSearchParams({ sort, asc: String(asc) })
  if (customer) params.set('customer', customer)
  if (term) params.set('search', term)
  for (const [key, value] of Object.entries(filter)) if (value) params.set(key, value)
  const invalid =
    filter.from && filter.to && filter.from > filter.to
      ? 'Ngày kết thúc phải từ ngày bắt đầu.'
      : filter.min && filter.max && Number(filter.min) > Number(filter.max)
        ? 'Giá trị tối đa phải bằng hoặc lớn hơn tối thiểu.'
        : ''
  const path = params.toString() + '&page=' + page + '&pageSize=' + pageSize
  const query = useQuery({
    queryKey: ['quotes', path, user?.id, user?.companyId],
    queryFn: ({ signal }) => api.get<Listing>('/api/quotes?' + path, signal),
    enabled: !invalid,
    retry: false,
  })
  const data = query.data
  const waiting = query.isFetching || term !== search.trim()
  const active = Object.values(filter).filter(Boolean).length + Number(!!customer)
  const all = data?.counts.reduce((n, c) => n + c.count, 0) ?? 0
  const count = (key: string) => {
    if (key === 'Deleted') return data?.deletedCount ?? 0
    return key ? (data?.counts.find((c) => c.status === key)?.count ?? 0) : all
  }
  const value = (key: string) =>
    data?.counts.reduce(
      (n, c) =>
        n +
        ((key ? c.status === key : ['Draft', 'Issued', 'Sent', 'Accepted'].includes(c.status))
          ? c.amount
          : 0),
      0,
    ) ?? 0
  const change = (key: keyof typeof empty, v: string) => {
    if (key === 'status' && (trash || v === 'Deleted')) select([])
    setFilter({ ...filter, [key]: v })
    go(1)
  }
  const reset = () => {
    setFilter(empty)
    setSearch('')
    go(1)
    if (customer) navigate(root, { replace: true })
  }
  const find = (v: string) => {
    setSearch(v)
    go(1)
  }
  const sortBy = (key: string) => {
    setSort(key)
    setAsc(key === sort ? !asc : false)
    go(1)
  }
  const toggle = (id: string) =>
    select((old) => (old.includes(id) ? old.filter((x) => x !== id) : [...old, id]))
  const visible = keys.filter((k) => !excluded.includes(k))
  const ids = data?.items.map((r) => r.id) ?? []
  const checked = !!ids.length && ids.every((id) => selected.includes(id))
  const check = (r: Row) => (
    <input
      type="checkbox"
      checked={selected.includes(r.id)}
      onChange={() => toggle(r.id)}
      aria-label={'Chọn ' + r.number}
    />
  )
  const view = (r: Row, action = '') =>
    navigate(root + '?id=' + r.id, { state: { action, revision: r.revision, versionToken: r.token } })
  function print(r: Row) {
    const win = window.open('/api/print/quotes/' + r.id + '/revisions/' + r.revision + '/a4.pdf', '_blank')
    if (!win) {
      warn('Cho phép mở cửa sổ PDF để in.')
      return
    }
    win.addEventListener('load', () => win.print(), { once: true })
    void api
      .post('/api/quotes/' + r.id + '/pdf-event/Print', { revisionId: r.revision, token: r.token })
      .catch(() => warn('Không ghi được lịch sử yêu cầu in.'))
  }
  const operation = (r: Row, full = false) => {
    function button(title: string, icon: ReactNode, onClick: () => void, danger = false) {
      return (
        <button
          type="button"
          title={title}
          aria-label={title + ' ' + r.number}
          className={(full ? 'secondary-button' : 'icon-button') + (danger ? ' quote-delete' : '')}
          onClick={() => {
            open(undefined)
            onClick()
          }}
        >
          {icon}
          {full && title}
        </button>
      )
    }
    if (r.status === 'Deleted') return o.manage && (
      <button className="secondary-button quote-restore" aria-label={'Khôi phục ' + r.number}
        onClick={() => setTarget(r)}><RotateCcw size={16} /> Khôi phục</button>
    )
    return (
      <>
        {full && button('Xem chi tiết', <Eye size={17} />, () => view(r))}
        {o.manage && r.status === 'Draft' && button('Chỉnh sửa', <Pencil size={17} />, () => view(r, 'edit'))}
        {o.convert &&
          r.status === 'Accepted' &&
          button('Chuyển thành hóa đơn', <ReceiptText size={17} />, () => view(r, 'convert'))}
        {button('In báo giá', <Printer size={17} />, () => print(r))}
        {full && o.manage && button('Nhân bản', <Copy size={17} />, () => view(r, 'copy'))}
        {full && o.manage && r.status !== 'Converted' && !r.invoiceId &&
          button('Xóa báo giá', <Trash2 size={17} />, () => setTarget(r), true)}
        {full && r.invoiceId && (
          <Link className="secondary-button" to={'/sales?detail=' + r.invoiceId}>
            Mở {r.invoice}
          </Link>
        )}
        {!full && button('Thao tác khác', <Ellipsis size={17} />, () => open(r))}
      </>
    )
  }
  const badge = (r: Row) => <span className={'q-status ' + r.status}>{r.status === 'Deleted' ? 'Đã xóa' : quoteLabels[r.status]}</span>
  const contact = (r: Row) => (
    <>
      <strong>{r.customer}</strong>
      {r.phone && (
        <a className="customer-call" href={'tel:' + r.phone}>
          {r.phone}
        </a>
      )}
    </>
  )
  const expiry = (r: Row) => {
    const days = (Date.parse(r.until) - Date.parse(o.today)) / 86400000
    return (
      <span>
        {phone && 'Hạn '}
        {date(r.until)}
        {days >= 0 && days <= 2 && ['Draft', 'Issued', 'Sent', 'Accepted'].includes(r.status) && (
          <small className="late">{days === 0 ? 'Hết hạn hôm nay' : 'Sắp hết hạn'}</small>
        )}
      </span>
    )
  }
  function cell(key: Column, r: Row) {
    switch (key) {
      case 'customer':
        return contact(r)
      case 'status':
        return badge(r)
      case 'items':
        return (
          <span className="q-items" title={r.items}>
            {r.items}
          </span>
        )
      case 'until':
        return expiry(r)
      case 'total':
        return <strong className="invoice-money">{money(r.total)}</strong>
      case 'invoice':
        return r.invoiceId ? <Link to={'/sales?detail=' + r.invoiceId}>{r.invoice}</Link> : '—'
      case 'updated':
        return formatDateTime(r.updated)
      case 'agent':
        return <span title={r.agent}>{r.agent.split('@')[0]}</span>
    }
  }
  const sortHeading = (key: string, label: string) => (
    <button className="ic-link" onClick={() => sortBy(key)}>
      {label} {sort === key && (asc ? <ArrowUp size={13} /> : <ArrowDown size={13} />)}
    </button>
  )
  const placeholder = 'Mã báo giá, tên, SĐT, công ty, sản phẩm, SKU…'
  const excel = !trash && (
    <ExcelButton
      kind="quotes"
      params={params}
      selected={selected}
      disabled={waiting || !!invalid || !!query.error}
    />
  )
  const error = invalid || query.error?.message || warning
  const message = query.isLoading ? (
    <div role="status">
      <span className="search-spinner" /> Đang tải báo giá…
    </div>
  ) : data && !data.items.length ? (
    <div className="bill-empty">
      {trash && !search && active === 1 ? 'Thùng rác trống.' : 'Chưa có báo giá phù hợp.'}
      {(search || active > 0) && (
        <button className="secondary-button" onClick={reset}>
          Xóa bộ lọc
        </button>
      )}
    </div>
  ) : null
  return (
    <>
      <PageHeader
        eyebrow=""
        title="BÁO GIÁ"
        description=""
        phoneTools={{
          scanner: excel,
          filterLabel: 'Bộ lọc báo giá',
          count: active,
          openFilters: () => filters(true),
          search,
          placeholder,
          onSearch: find,
          loading: waiting,
        }}
        actions={
          <>
            {(phone || customer) && (
              <Link
                className="secondary-button"
                aria-label="Quay lại"
                to={customer ? '/customers' : '/sales'}
              >
                <ArrowLeft size={18} />
              </Link>
            )}
            {!phone && excel}
            {o.manage && (
              <Link
                aria-label="Tạo báo giá"
                className="primary-button"
                to={root + '?new=1' + (customer ? '&customer=' + encodeURIComponent(customer) : '')}
              >
                <Plus size={18} />
                {!phone && 'Tạo báo giá'}
              </Link>
            )}
          </>
        }
      />
      {notice && <div role="status" className="quote-notice">
        <span>{notice.message}</span>
        {o.manage && notice.deleted && !trash && <button type="button" onClick={() => {
          change('status', 'Deleted')
          notify(undefined)
        }}>Mở thùng rác</button>}
      </div>}
      {error && (
        <div className="form-alert" role="alert">
          {error} {query.error && <button onClick={() => void query.refetch()}>Thử lại</button>}
        </div>
      )}
      <PhoneSummary label="Tổng báo giá" value={data ? String(all) : '…'}>
        <section className="invoice-metrics quote-metrics">
          {metrics.map(([key, title, Icon]) => (
            <button key={key} aria-pressed={filter.status === key} onClick={() => change('status', key)}>
              <Icon size={21} />
              <span>
                {title} · {data ? count(key) : '…'}
                <strong className="invoice-money">{data ? money(value(key)) : '…'}</strong>
                {!key && <small>Giá trị còn hiệu lực</small>}
              </span>
            </button>
          ))}
        </section>
      </PhoneSummary>
      <section
        className={
          'quote-browser ' +
          (phone ? 'bill-browser' : 'panel sales-browser invoice-index') +
          (compact ? ' compact' : '')
        }
      >
        <div className="invoice-tabs-quick">
          <div ref={tabs} role="group" aria-label="Trạng thái báo giá">
            {Object.entries(statuses).map(([key, title]) => (
              <button key={key} aria-pressed={filter.status === key} onClick={() => change('status', key)}>
                {key === 'Deleted' && <Trash2 size={15} aria-hidden="true" />}{title} <small>{data ? count(key) : '…'}</small>
              </button>
            ))}
          </div>
        </div>
        {!phone && (
          <div className="sales-toolbar">
            <label className="search-box sales-search">
              {waiting ? <span className="search-spinner" /> : <Search size={20} />}
              <input
                type="search"
                value={search}
                maxLength={500}
                aria-label="Tìm báo giá"
                placeholder={placeholder}
                onChange={(e) => find(e.target.value)}
              />
            </label>
            <button className="secondary-button" aria-pressed={compact} onClick={() => density(!compact)}>
              Gọn
            </button>
            <button className="secondary-button" onClick={() => sortBy('issued')}>
              Ngày lập {sort === 'issued' && asc ? '↑' : '↓'}
            </button>
            <button className="secondary-button" aria-expanded={showCols} onClick={() => cols(!showCols)}>
              <Columns3 size={16} /> Cột
            </button>
            <button
              className="secondary-button sales-filter-toggle"
              aria-expanded={showFilters}
              onClick={() => filters(!showFilters)}
            >
              <Settings2 size={16} /> Bộ lọc {active > 0 && <b>{active}</b>}
            </button>
            {(active > 0 || search) && (
              <button className="secondary-button sales-clear-filters" onClick={reset}>
                <RotateCcw size={15} /> Xóa điều kiện
              </button>
            )}
            <span className="sales-total" role="status">
              <strong>{data?.total ?? '…'}</strong> báo giá
            </span>
          </div>
        )}
        {!trash && selected.length > 0 && (
          <div className="applied-filters">
            <button onClick={() => select([])}>
              Đã chọn {selected.length} · Bỏ chọn <X size={14} />
            </button>
          </div>
        )}
        {!phone && showCols && (
          <div className="invoice-columns">
            {keys.map((k) => (
              <label key={k}>
                <input
                  type="checkbox"
                  checked={!excluded.includes(k)}
                  onChange={() =>
                    hide(excluded.includes(k) ? excluded.filter((x) => x !== k) : [...excluded, k])
                  }
                />{' '}
                {columns[k]}
              </label>
            ))}
            <button onClick={() => hide(undefined)}>Mặc định</button>
          </div>
        )}
        {showFilters && (
          <FilterSheet title="Bộ lọc báo giá" close={() => filters(false)} reset={reset}>
            <div className="sales-filter-panel">
              <div className="sales-filter-grid quote-filters">
                {(Object.keys(fields) as (keyof typeof fields)[]).map((key) => {
                  const options: Record<string, string> | null =
                    key === 'owner'
                      ? Object.fromEntries([
                          ['', 'Tất cả'],
                          ...(data?.agents ?? []).map((a) => [a.owner, a.agent]),
                        ])
                      : key === 'status'
                        ? statuses
                        : key === 'converted'
                          ? advanced
                          : null
                  return (
                    <label className="sales-filter-field" key={key}>
                      <span>{fields[key]}</span>
                      {options ? (
                        <select value={filter[key]} onChange={(e) => change(key, e.target.value)}>
                          {Object.entries(options).map(([k, v]) => (
                            <option key={k} value={k}>
                              {v}
                            </option>
                          ))}
                        </select>
                      ) : ['min', 'max'].includes(key) ? (
                        <input
                          inputMode="numeric"
                          value={filter[key]}
                          onChange={(e) => change(key, e.target.value.replace(/\D/g, '').slice(0, 16))}
                        />
                      ) : (
                        <span
                          className="trade-calendar"
                          data-date={filter[key] ? date(filter[key]) : 'dd/MM/yyyy'}
                        >
                          <input
                            type="date"
                            value={filter[key]}
                            onChange={(e) => change(key, e.target.value)}
                          />
                        </span>
                      )}
                    </label>
                  )
                })}
              </div>
              {invalid && <p role="alert">{invalid}</p>}
            </div>
          </FilterSheet>
        )}
        {phone ? (
          <div className="bill-list">
            <div className="bill-count">
              <strong>{data?.total ?? '…'} báo giá</strong>
              <select
                aria-label="Sắp xếp báo giá"
                value={sort + (asc ? '-asc' : '')}
                onChange={(e) => {
                  setSort(e.target.value.split('-')[0] ?? 'updated')
                  setAsc(e.target.value.endsWith('-asc'))
                  go(1)
                }}
              >
                <option value="updated">Mới cập nhật</option>
                <option value="issued">Ngày lập mới nhất</option>
                <option value="until-asc">Hạn gần nhất</option>
                <option value="total">Giá trị cao nhất</option>
                <option value="total-asc">Giá trị thấp nhất</option>
              </select>
            </div>
            {message}
            {data?.items.map((r) => (
              <article className="bill-card quote-list-row" data-status={r.status} key={r.id}>
                <div className="bill-contact">{contact(r)}</div>
                <div className="bill-meta">
                  <FileText size={15} />
                  {r.number}
                  <time>{date(r.issued)}</time>
                </div>
                <p>{r.items}</p>
                <footer>
                  {badge(r)}
                  <b>{money(r.total)}</b>
                </footer>
                <div className="bill-actions">
                  {trash ? operation(r) : check(r)}
                  {r.invoiceId ? cell('invoice', r) : expiry(r)}
                  {!trash && <button aria-label={'Thao tác khác ' + r.number} onClick={() => open(r)}>
                    <Ellipsis size={20} />
                  </button>}
                </div>
                {!trash && <button className="bill-open" aria-label={'Xem ' + r.number} onClick={() => view(r)} />}
              </article>
            ))}
          </div>
        ) : (
          <div
            className="data-table-wrap sales-table-wrap"
            role="region"
            aria-label="Danh sách báo giá"
            aria-busy={waiting}
            tabIndex={0}
          >
            <table className="data-table sales-table">
              <thead>
                <tr>
                  <th className="sales-actions-column">
                    {!trash && <input
                      type="checkbox"
                      aria-label="Chọn trang"
                      checked={checked}
                      disabled={!ids.length}
                      onChange={() =>
                        select(
                          checked
                            ? selected.filter((id) => !ids.includes(id))
                            : [...new Set([...selected, ...ids])],
                        )
                      }
                    />}{' '}
                    Thao tác
                  </th>
                  <th className="ic-number">{sortHeading('number', 'Mã báo giá')}</th>
                  {visible.map((k) => (
                    <th key={k} className={'quote-' + k}>
                      {['customer', 'until', 'total', 'updated'].includes(k)
                        ? sortHeading(k, columns[k])
                        : columns[k]}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {message && (
                  <tr>
                    <td colSpan={visible.length + 2} className="empty-cell">
                      {message}
                    </td>
                  </tr>
                )}
                {data?.items.map((r) => (
                  <tr
                    key={r.id}
                    className="sales-invoice-row quote-list-row"
                    data-status={r.status}
                    onClick={(e) => {
                      if (!trash && !(e.target as Element).closest('button,a,input,label')) view(r)
                    }}
                  >
                    <td className="sales-actions-column">
                      <div className="quote-tools">
                        {!trash && check(r)}
                        {operation(r)}
                      </div>
                    </td>
                    <td className="ic-number">
                      {trash ? <strong>{r.number}</strong> : <button className="ic-link" onClick={() => view(r)}>
                        <FileText size={15} />
                        {r.number}
                      </button>}
                      <small>
                        {date(r.issued)} · V{r.version}
                      </small>
                    </td>
                    {visible.map((k) => (
                      <td key={k} className={'quote-' + k}>
                        {cell(k, r)}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {data && !trash && (
          <div className="invoice-sums" aria-label="Tổng toàn bộ kết quả lọc" role="group">
            <span>
              Kết quả <b>{data.total} báo giá</b>
            </span>
            <span title="Nháp, phát hành, đã gửi và đã chốt còn hạn">
              Còn hiệu lực <b className="invoice-money">{money(data.valid)}</b>
            </span>
            <span>
              Đã chốt <b className="invoice-money">{money(data.accepted)}</b>
            </span>
            <span>
              Đã chuyển <b className="invoice-money">{money(data.converted)}</b>
            </span>
          </div>
        )}
        <ListPagination
          page={data?.page ?? page}
          total={data?.total ?? 0}
          pageSize={pageSize}
          visible={!!data}
          setPageSize={resize}
          label="Phân trang báo giá"
          setPage={(n) => {
            go(n)
            document.querySelector('.quote-browser .sales-table-wrap')?.scrollTo(0, 0)
            if (phone) document.querySelector('.pwa-workspace')?.scrollTo(0, 0)
          }}
        />
        {menu && (
          <Actions row={menu} close={() => open(undefined)}>
            {operation(menu, true)}
          </Actions>
        )}
      </section>
      {target && <QuoteTrashDialog quote={target} close={() => {
        setTarget(undefined)
        void query.refetch()
      }} done={(message) => {
        select((old) => old.filter((id) => id !== target.id))
        setTarget(undefined)
        warn('')
        notify({ message, at: Date.now(), deleted: target.status !== 'Deleted' })
      }} />}
    </>
  )
}
