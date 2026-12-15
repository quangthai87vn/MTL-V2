import { useEffect, useRef, useState } from 'react'
import { useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { ChevronLeft, ChevronRight, CircleAlert, RefreshCw, Search, SearchX, ShoppingBag, Wrench, X } from 'lucide-react'
import { useMobileLaunch } from './layout'
import { CustomerPhone } from './CustomerPhone'
import { apiFetch, ApiError } from '../lib/api'
import { currency, formatDateTime } from '../lib/displayFormat'
import { processingLabel, salesOrderLabel } from '../lib/invoiceStatus'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { invoiceSearch } from '../lib/invoiceSearch'
import type { PagedResult, SalesInvoice, SalesInvoiceDetails, SalesInvoiceType, UserSession } from '../types'
import { ordersPath, searchTerm } from './search'

const filters = [['', 'Tất cả'], ['Sale', 'Bán hàng'], ['Repair', 'Sửa chữa']] as const

function Failure({ error, retry }: { error: Error; retry: () => void }) {
  const message = error instanceof ApiError && error.status === 403 ? 'Tài khoản chưa có quyền xem phiếu.'
    : error instanceof ApiError && error.status === 404 ? 'Phiếu này không còn tồn tại.'
    : 'Chưa tải được dữ liệu. Kiểm tra kết nối và thử lại.'
  return <div role="alert" className="notice"><CircleAlert/>{message}<button onClick={retry}>Thử lại</button></div>
}

function Status({ order }: {order: SalesInvoice}) {
  const repair = order.type === 'Repair'
  const status = repair ? order.repairStatus : order.salesOrderStatus
  const tone = status === 'Cancelled' || status === 'Stopped' ? 'red'
    : status === 'Delivered' || (repair && status === 'Returned') ? 'green'
    : status === 'AwaitingPickup' || status === 'ReadyForReturn' ? 'purple' : 'blue'
  return <span className={'badge ' + tone}>{repair ? processingLabel(order.repairStatus) : salesOrderLabel(order.salesOrderStatus)}</span>
}

function OrderCard({ order, open }: {order: SalesInvoice; open: () => void}) {
  const repair = order.type === 'Repair'
  const summary = order.repairDeviceModel || order.notes
  return <div className="panel order-card">
    <span className="row">
      <strong className={'reference ' + (repair ? 'repair' : '')}>
        {repair ? <Wrench size={16} aria-label="Sửa chữa"/> : <ShoppingBag size={16} aria-label="Bán hàng"/>}
        {order.number}
      </strong>
      <time>{formatDateTime(order.invoiceDateUtc)}</time>
    </span>
    <span className="row order-contact">
      <strong className="customer">{order.customerName}</strong>
      {order.customerPhone && <CustomerPhone number={order.customerPhone} className="phone" icon={false}>
        <span className="phone">{order.customerPhone}</span>
      </CustomerPhone>}
      <button type="button" className="order-open muted" aria-label={`Xem phiếu ${order.number} của ${order.customerName}`} onClick={open}>
        <ChevronRight size={19}/>
      </button>
    </span>
    {summary && <span className="summary">{summary}</span>}
    <span className="row card-bottom"><Status order={order}/><strong>{currency.format(order.totalAmount)}</strong></span>
  </div>
}

function Invoice({ order }: {order: SalesInvoiceDetails}) {
  const repair = order.type === 'Repair'
  const devices = order.repairs?.length ? order.repairs : order.repair ? [order.repair] : []
  return <>
    <section className="panel">
      <div className="row"><b>{repair ? 'Sửa chữa' : 'Bán hàng'}</b><Status order={order}/></div>
      <div className="row order-contact">
        <h2 className="customer">{order.customerName}</h2>
        <CustomerPhone number={order.customerPhone} className="phone"/>
      </div>
      <div className="row separator"><span>Ngày lập</span>{formatDateTime(order.invoiceDateUtc)}</div>
      {order.deliveredAtUtc && <div className="row"><span>{repair ? 'Đã trả máy' : 'Đã giao hàng'}</span>{formatDateTime(order.deliveredAtUtc)}</div>}
      {!devices.length && !order.deliveredAtUtc && order.expectedReturnAtUtc &&
        <div className="row"><span>Hẹn trả máy</span>{formatDateTime(order.expectedReturnAtUtc)}</div>}
    </section>
    {devices.length > 0 && <section className="panel"><h3>Máy sửa chữa</h3>
      {devices.map(device => <div key={device.id} className="separator">
        <strong>{device.deviceModel}</strong>
        {device.serialNumber && <p>S/N · {device.serialNumber}</p>}
        <p>{processingLabel(device.status)}</p>
        {device.customerRequest && <p>{device.customerRequest}</p>}
        {device.deliveredAtUtc ? <p>Đã trả · {formatDateTime(device.deliveredAtUtc)}</p>
          : device.expectedReturnAtUtc && <p>Hẹn trả · {formatDateTime(device.expectedReturnAtUtc)}</p>}
      </div>)}
    </section>}
    {!!order.lines.length && <section className="panel">
      <h3>Sản phẩm và dịch vụ</h3>
      {order.lines.map(line => <div className="separator" key={line.id}>
        <strong>{line.productName}</strong>
        <div className="row"><span>{line.quantity} {line.unitName}</span><span className="money">{currency.format(line.lineTotal)}</span></div>
        {line.warrantyPeriod && <p>Bảo hành · {line.warrantyPeriod}</p>}
      </div>)}
    </section>}
    <section className="panel"><h3>Thanh toán</h3>
      <div className="row separator"><span>Tổng cộng</span><strong className="money">{currency.format(order.totalAmount)}</strong></div>
      <div className="row"><span>Đã ghi nhận</span><span className="money">{currency.format(order.paidAmount)}</span></div>
      <div className="row"><span>Còn lại</span><strong className="money">{currency.format(order.outstandingAmount)}</strong></div>
    </section>
    {order.notes && order.notes !== order.lines[0]?.productName && <section className="panel"><h3>Ghi chú</h3><p>{order.notes}</p></section>}
  </>
}

function Details({ id, user, close }: {id: string; user: UserSession; close: () => void}) {
  const ref = useRef<HTMLDialogElement>(null)
  const { data, isPending, error, refetch } = useQuery({
    queryKey: ['sales', user.companyId, user.id, id],
    queryFn: ({ signal }) => apiFetch<SalesInvoiceDetails>('/api/sales/' + encodeURIComponent(id), { signal, cache: 'no-store' }),
  })
  useEffect(() => {
    const node = ref.current!
    node.showModal()
    return () => node.close()
  }, [])
  return <dialog className="detail" ref={ref} aria-label="Chi tiết đơn hàng" onCancel={event => { event.preventDefault(); close() }}>
    <header>
      <button aria-label="Quay lại đơn hàng" onClick={close}><ChevronLeft/> Đơn hàng</button>
      <strong>{data?.number || 'Chi tiết'}</strong>
    </header>
    <article>
      {isPending ? <div className="notice" role="status"><i className="spinner"/>Đang tải phiếu…</div>
        : error ? <Failure error={error} retry={refetch}/> : <Invoice order={data}/>}
    </article>
  </dialog>
}

export function Orders({ user }: {user: UserSession}) {
  const [search, setSearch] = useState('')
  const [type, setType] = useState<SalesInvoiceType | ''>('')
  const launch = useMobileLaunch()
  const [selected, select] = useState<string | undefined>(launch && 'invoice' in launch ? launch.invoice : undefined)
  const input = useRef<HTMLInputElement>(null)
  const normalized = search.trim()
  const deferred = useDebouncedSearch(normalized)
  const waiting = normalized !== deferred
  const lookup = invoiceSearch(normalized)
  const term = searchTerm(lookup.term)
  const list = useInfiniteQuery({
    queryKey: ['sales', user.companyId, user.id, 'list', type, normalized, lookup.from, lookup.to],
    enabled: !waiting && !lookup.error,
    initialPageParam: 1,
    queryFn: ({ signal, pageParam }) => apiFetch<PagedResult<SalesInvoice>>(ordersPath(term, type, pageParam, lookup), { signal, cache: 'no-store' }),
    getNextPageParam: page => page.page * page.pageSize < page.total ? page.page + 1 : undefined,
  })
  const pages = list.data?.pages || []
  const rows = new Map(pages.flatMap(page => page.items.map(item => [item.id, item] as const)))
  const loading = list.isPending || waiting

  useEffect(() => {
    function back() { select(undefined) }
    window.addEventListener('popstate', back)
    return () => window.removeEventListener('popstate', back)
  }, [])

  function open(id: string) {
    if (history.state?.mobileOrder !== true) history.pushState({mobileOrder: true}, '')
    select(id)
  }

  return <>
    <div className="row heading"><h1>Đơn hàng</h1>
      <button aria-label="Tải lại danh sách" disabled={list.isFetching || waiting || !!lookup.error} onClick={() => list.refetch()}>
        <RefreshCw size={20} className={list.isFetching ? 'spin' : ''}/>
      </button>
    </div>
    <div className="filters">
      <div className="input search">
        <Search/>
        <input ref={input} type="search" autoCapitalize="none" autoComplete="off" spellCheck={false} enterKeyHint="search"
          aria-label="Tìm đơn hàng" placeholder="Mã phiếu, SĐT, tên, ngày lập…" value={search}
          onChange={event => setSearch(event.target.value)} onKeyDown={event => { if (event.key === 'Enter') input.current?.blur() }}/>
        {search && <button aria-label="Xóa tìm kiếm" onClick={() => { setSearch(''); input.current?.focus() }}><X size={17}/></button>}
      </div>
      <div className="segments" role="group" aria-label="Loại đơn">
        {filters.map(([key, label]) => <button key={key} aria-pressed={type === key} onClick={() => setType(key)}>{label}</button>)}
      </div>
    </div>
    {!waiting && lookup.label && <button onClick={() => setSearch(lookup.term)} aria-label={'Bỏ lọc ' + lookup.label}>{lookup.label}<X size={16}/></button>}
    {!waiting && lookup.error ? <div role="alert" className="notice"><CircleAlert/>{lookup.error}</div>
      : loading ? <div className="notice" role="status"><i className="spinner"/>Đang tìm đơn hàng…</div>
      : list.error && !list.isFetchNextPageError ? <Failure error={list.error} retry={list.refetch}/>
      : rows.size === 0 ? <div className="notice" role="status"><SearchX/><b>Không tìm thấy đơn hàng</b>
        <button onClick={() => { setSearch(''); setType('') }}>Xóa bộ lọc</button></div>
      : <>
        <div className="row count" role="status"><b>{pages[0]?.total.toLocaleString('vi-VN')} đơn hàng</b>Mới nhất trước</div>
        {Array.from(rows.values(), order => <OrderCard key={order.id} order={order} open={() => open(order.id)}/>)}
        {list.hasNextPage && <button className="more" disabled={list.isFetching} onClick={() => list.fetchNextPage()}>
          {list.isFetchingNextPage ? 'Đang tải…' : list.isFetchNextPageError ? 'Tải thêm chưa thành công · Thử lại' : 'Xem thêm đơn hàng'}
        </button>}
      </>}
    {selected && <Details user={user} id={selected} close={() => { if (history.state?.mobileOrder) history.back(); else select(undefined) }}/>}
  </>
}
