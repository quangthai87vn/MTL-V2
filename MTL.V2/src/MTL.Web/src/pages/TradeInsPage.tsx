import { TradeInWizard } from '../mobile/TradeInWizard'
import { MobileLayout, useMobileLaunch, usePhoneLayout } from '../mobile/layout'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { PhoneSummary } from '../components/PhoneSummary'
import { useResultMotion } from '../lib/useResultMotion'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { currency, formatDateTime, dateFormat } from '../lib/displayFormat'
import { CheckCircle2, CircleDollarSign, Clock3, Ellipsis, PackageOpen, Pencil, Plus, Printer, Search, Trash2 } from 'lucide-react'
import { StoreTradeIn } from '../components/StorePrint'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useContext, useState } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { FilterSheet, PageHeader } from '../components/PageHeader'
import { StatusBadge } from '../components/StatusBadge'
import { TradeInDialog } from '../components/TradeInDialog'
import { api } from '../lib/api'
import type { PagedResult, TradeInReceipt, TradeInStatus, TradeInSummary } from '../types'


export function TradeInsPage() {
  const mobile = useContext(MobileLayout)!=='web'
  const phone = usePhoneLayout()
  const [filterOpen, setFilterOpen] = useState(false)
  const [search, setSearch] = useState('')
  const deferredSearch = useDebouncedSearch(search.trim())
  const [status, setStatus] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [page, setPage] = useState(1)
  const launch = useMobileLaunch()
  const { hasPermission } = useAuth()
  const canManage = hasPermission('tradeins.manage')
  const [showCreate, setShowCreate] = useState(!!launch && 'create' in launch && launch.create === 'trade' && canManage)
  const [more, setMore] = useState<string>()
  const detailParam = new URLSearchParams(location.search).get('detail')
  const linkedId = detailParam && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(detailParam) && hasPermission('tradeins.read') ? detailParam : null
  const [editId, setEditId] = useState<string | null>(linkedId)
  const [printing, setPrinting] = useState<TradeInReceipt | null>(null)
  const queryClient = useQueryClient()
  const summaryQuery = useQuery({ queryKey: ['trade-ins-summary'], queryFn: () => api.get<TradeInSummary>('/api/trade-ins/summary') })
  const listQuery = useQuery({
    queryKey: ['trade-ins', deferredSearch, status, from, to, page],
    enabled: search.trim() === deferredSearch,
    queryFn: ({ signal }) => {
      const params = new URLSearchParams({ page: String(page), pageSize: '50' })
      if (deferredSearch) {
        if (/^\d{12}$/.test(deferredSearch.replace(/[ .-]/g,''))) throw Error('Tìm bằng số điện thoại hoặc mã phiếu, không nhập số căn cước.')
        params.set('search', deferredSearch)
      }
      if (status) params.set('status', status)
      if (from) params.set('from', from)
      if (to) params.set('to', to)
      return api.get<PagedResult<TradeInReceipt>>(`/api/trade-ins?${params}`, signal)
    },
  })
  const resultsRef = useResultMotion(listQuery.dataUpdatedAt)
  const deleteMutation = useMutation({ mutationFn: (id: string) => api.delete(`/api/trade-ins/${id}`), onSuccess: () => refresh() })

  function refresh() {
    void queryClient.invalidateQueries({ queryKey: ['trade-ins'] })
    void queryClient.invalidateQueries({ queryKey: ['trade-ins-summary'] })
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
  }
  function savedMobile() {
    refresh()
    void queryClient.invalidateQueries({predicate:q=>/trade-in|finance|ledger|cash|report|dashboard|payment|debt/.test(String(q.queryKey[0]))})
  }
  const [notice,announce]=useState("")
  function saved(text:string) { announce(text); setShowCreate(false); setEditId(null); refresh() }
  function remove(receipt: TradeInReceipt) {
    if (!window.confirm(`Xóa phiếu thu ${receipt.number}?`)) return
    deleteMutation.mutate(receipt.id)
  }
  function changeFilter(action: () => void) { action(); setPage(1) }

  const tradeFields = <>
    <select aria-label="Trạng thái phiếu thu" value={status} onChange={(e) => changeFilter(() => setStatus(e.target.value))}><option value="">Tất cả trạng thái</option><option value="InProgress">Đang xử lý</option><option value="Completed">Đã hoàn tất</option><option value="Cancelled">Đã hủy</option></select>
    <label className="tradein-date-filter"><span>Từ ngày</span><input type="date" value={from} onChange={(e) => changeFilter(() => setFrom(e.target.value))} /></label>
    <label className="tradein-date-filter"><span>Đến ngày</span><input type="date" value={to} onChange={(e) => changeFilter(() => setTo(e.target.value))} /></label>
  </>
  const summary = summaryQuery.data
  const totalPages = Math.max(1, Math.ceil((listQuery.data?.total ?? 0) / 50))
  const error = summaryQuery.error ?? listQuery.error ?? deleteMutation.error

  return <>
    <PageHeader phoneTools={{
      filterLabel: 'Bộ lọc thu hàng', count: [status, from, to].filter(Boolean).length, openFilters: () => setFilterOpen(true),
      search, placeholder: 'Mã phiếu, tên, SĐT, sản phẩm…', onSearch: text => changeFilter(() => setSearch(text)),
      loading: search.trim() !== deferredSearch || listQuery.isFetching,
    }} eyebrow="THU MUA THIẾT BỊ" title="THU HÀNG" description="Lập phiếu thu laptop, PC và thiết bị từ khách hàng; lưu hồ sơ CCCD và giá thu từng sản phẩm." actions={!phone && hasPermission('tradeins.manage') ? <button className="primary-button" onClick={() => setShowCreate(true)}><Plus size={18} /> Tạo phiếu thu</button> : undefined} />
    {notice&&<p role="status" className="inline-note">{notice} <button type="button" onClick={()=>announce('')}>Đóng</button></p>}
    {error && <div className="form-alert" >{error.message}</div>}

    <PhoneSummary label="Giá trị thu hôm nay" value={summary ? currency.format(summary.todayValue) : '…'}>
    <section className="tradein-metrics">
      <article><span className="tradein-metric-icon red"><CircleDollarSign size={22} /></span><div><small>Tổng giá trị đã thu</small><strong>{currency.format(summary?.completedValue ?? 0)}</strong><p>Chỉ tính các phiếu đã hoàn tất</p></div></article>
      <article><span className="tradein-metric-icon green"><PackageOpen size={22} /></span><div><small>Giá trị thu hôm nay</small><strong>{currency.format(summary?.todayValue ?? 0)}</strong><p>Theo ngày thu trên phiếu</p></div></article>
      <article><span className="tradein-metric-icon amber"><Clock3 size={22} /></span><div><small>Phiếu đang xử lý</small><strong>{summary?.inProgressCount ?? 0}</strong><p>Đang kiểm tra hoặc thương lượng</p></div></article>
      <article><span className="tradein-metric-icon blue"><CheckCircle2 size={22} /></span><div><small>Phiếu đã hoàn tất</small><strong>{summary?.completedCount ?? 0}</strong><p>Đã xác nhận thu hàng</p></div></article>
    </section>
    </PhoneSummary>

    <section className="panel tradein-browser">
      {phone ? filterOpen && <FilterSheet title="Bộ lọc thu hàng" close={() => setFilterOpen(false)}
        reset={() => changeFilter(() => {setStatus(''); setFrom(''); setTo('')})}>
        <div className="tradein-toolbar">{tradeFields}</div>
      </FilterSheet> : <div className="tradein-toolbar">
        <label className="search-box">{search.trim() !== deferredSearch || listQuery.isFetching ? <span className="search-spinner" aria-hidden="true" /> : <Search size={18} />}<input aria-label="Tìm phiếu thu hàng" value={search} onChange={(e) => changeFilter(() => setSearch(e.target.value))} placeholder="Mã phiếu, khách hàng, số điện thoại, CCCD hoặc sản phẩm…" /></label>
        {tradeFields}
        <span><strong>{listQuery.data?.total ?? 0}</strong> phiếu thu</span>
      </div>}
      <div className="data-table-wrap">
        {phone ? <table className="phone-trades" aria-label="Phiếu thu hàng">
          <tbody ref={resultsRef}>
            {listQuery.isLoading && <tr><td>Đang tải phiếu thu…</td></tr>}
            {listQuery.data?.items.map(receipt => <tr key={receipt.id} onClick={e=>{if(!(e.target as Element).closest('button,a')) setEditId(receipt.id)}}><td>
              <div className="trade-contact">
                <button type="button" className="trade-open" onClick={()=>setEditId(receipt.id)}>{receipt.customerName}</button>
                <CustomerPhone number={receipt.customerPhone} icon={false}>{receipt.customerPhone || 'Chưa có SĐT'}</CustomerPhone>
              </div>
              <p>{receipt.productNames.join(', ') || 'Chưa có sản phẩm'}</p>
              <footer>
                <time dateTime={receipt.receivedAtUtc}>{dateFormat.format(new Date(receipt.receivedAtUtc))}</time>
                <strong>{currency.format(receipt.totalAmount)}</strong>
                {canManage && <button type="button" className="icon-button" aria-label="Thao tác phiếu thu"
                  aria-expanded={more === receipt.id} onClick={()=>setMore(more === receipt.id ? undefined : receipt.id)}><Ellipsis size={20}/></button>}
              </footer>
              {canManage && more === receipt.id && <div className="trade-actions">
                <button className="secondary-button" onClick={()=>setPrinting(receipt)}><Printer size={16}/> In phiếu</button>
                <button className="secondary-button danger" onClick={()=>remove(receipt)}><Trash2 size={16}/> Xóa phiếu</button>
              </div>}
            </td></tr>)}
            {listQuery.data?.items.length === 0 && <tr><td>Chưa có phiếu thu phù hợp.</td></tr>}
          </tbody>
        </table> : <table className="data-table record-table tradein-table">
          <thead><tr><th>Ngày thu</th><th>Phiếu thu</th><th>Khách hàng</th><th>Hàng hóa thu</th><th>Trạng thái</th><th className="money-head">Tổng tiền thu</th><th>Người lập</th><th>Cập nhật</th><th>Thao tác</th></tr></thead>
          <tbody ref={resultsRef}>
            {listQuery.isLoading && <tr><td colSpan={9} className="empty-cell">Đang tải phiếu thu…</td></tr>}
            {listQuery.data?.items.map((receipt) => <tr key={receipt.id} className={`tradein-row is-${receipt.status.toLowerCase()}`} onClick={() => setEditId(receipt.id)}>
              <td data-label="Ngày thu">{dateFormat.format(new Date(receipt.receivedAtUtc))}</td>
              <td data-label="Phiếu thu"><strong>{receipt.number}</strong><small>{receipt.notes || 'Không có ghi chú'}</small></td>
              <td data-label="Khách hàng"><strong>{receipt.customerName}</strong><small>
                <CustomerPhone number={receipt.customerPhone}>{receipt.customerPhone || 'Chưa có SĐT'}</CustomerPhone>
                {receipt.citizenId ? ` · CCCD ${receipt.citizenId}` : ''}
              </small></td>
              <td data-label="Hàng hóa thu"><strong>{receipt.productNames.join(', ') || 'Chưa có sản phẩm'}</strong><small>{receipt.lineCount} dòng · {receipt.totalQuantity} sản phẩm</small></td>
              <td data-label="Trạng thái"><StatusBadge tone={statusTone(receipt.status)}>{statusLabel(receipt.status)}</StatusBadge></td>
              <td data-label="Tổng tiền thu" className="money">{currency.format(receipt.totalAmount)}</td>
              <td data-label="Người lập"><strong>{receipt.createdByName}</strong></td>
              <td data-label="Cập nhật">{formatDateTime(receipt.updatedAtUtc)}</td>
              <td data-label="Thao tác"><div className="invoice-row-actions" onClick={e => e.stopPropagation()}>
                {canManage ? <>
                  <button className="icon-button" type="button" onClick={() => setEditId(receipt.id)} title="Sửa phiếu"><Pencil size={16} /></button>
                  <button className="icon-button" type="button" onClick={() => setPrinting(receipt)} title="In phiếu thu hàng" aria-label="In phiếu thu hàng"><Printer size={17} /></button>
                  <button className="icon-button danger" type="button" onClick={() => remove(receipt)} title="Xóa phiếu"><Trash2 size={16} /></button>
                </> : <button className="secondary-button" type="button" onClick={() => setEditId(receipt.id)}>Xem phiếu</button>}
              </div></td>
            </tr>)}
            {!listQuery.isLoading && listQuery.data?.items.length === 0 && <tr><td colSpan={9} className="empty-cell">Chưa có phiếu thu phù hợp.</td></tr>}
          </tbody>
        </table>}
      </div>
      <div className="tradein-pagination"><span>Trang {page} / {totalPages}</span><div><button className="secondary-button" disabled={page <= 1} onClick={() => setPage((x) => Math.max(1, x - 1))}>Trước</button><button className="secondary-button" disabled={page >= totalPages} onClick={() => setPage((x) => Math.min(totalPages, x + 1))}>Sau</button></div></div>
    </section>
    {mobile && (showCreate || editId) && <TradeInWizard key={editId??'new'} receiptId={editId??undefined} canManage={canManage}
      onSaved={savedMobile} onClose={()=>{setEditId(null);setShowCreate(false)}}/>}
    {!mobile && showCreate && <TradeInDialog onClose={() => setShowCreate(false)} onSaved={saved} />}
    {!mobile && editId && <TradeInDialog receiptId={editId} readOnly={!canManage} onClose={() => setEditId(null)} onSaved={saved} />}
    {printing && canManage && <StoreTradeIn receipt={printing} onClose={() => setPrinting(null)}/>}
  </>
}

function statusLabel(status: TradeInStatus) { return ({ InProgress: 'Đang xử lý', Completed: 'Đã hoàn tất', Cancelled: 'Đã hủy' })[status] }
function statusTone(status: TradeInStatus): 'success' | 'warning' | 'danger' { return status === 'Completed' ? 'success' : status === 'Cancelled' ? 'danger' : 'warning' }
