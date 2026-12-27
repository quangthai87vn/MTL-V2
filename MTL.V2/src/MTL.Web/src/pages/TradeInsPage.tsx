import { ExcelButton } from '../components/Excel'
import { Settings2, CircleHelp } from 'lucide-react'
import { TradeInWizard } from '../mobile/TradeInWizard'
import { useMobileLaunch, usePhoneLayout } from '../mobile/layout'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { PhoneSummary } from '../components/PhoneSummary'
import { useResultMotion } from '../lib/useResultMotion'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { currency, formatDateTime, dateFormat } from '../lib/displayFormat'
import { CheckCircle2, CircleDollarSign, Clock3, Ellipsis, PackageOpen, Pencil, Plus, Printer, Search, Trash2 } from 'lucide-react'
import { StoreTradeIn } from '../components/StorePrint'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState, useLayoutEffect, useRef } from 'react'
import { useLocation } from 'react-router-dom'
import { useAuth } from '../auth/AuthProvider'
import { FilterSheet, PageHeader } from '../components/PageHeader'
import { StatusBadge } from '../components/StatusBadge'
import { api } from '../lib/api'
import type { PagedResult, TradeInReceipt, TradeInStatus, TradeInSummary } from '../types'


export function TradeInsPage() {
  const phone = usePhoneLayout()
  const queryClient = useQueryClient()
  const {key} = useLocation()
  const [position]=useState(()=>queryClient.getQueryData<{
    search:string;status:string;from:string;to:string;page:number;top:number;table:number;tabs:number
  }>(['trade-position',key]))
  const restored=useRef(false)
  const [filterOpen, setFilterOpen] = useState(false)
  const [search, setSearch] = useState(position?.search??'')
  const deferredSearch = useDebouncedSearch(search.trim())
  const [status, setStatus] = useState(position?.status??'')
  const [from, setFrom] = useState(position?.from??'')
  const [to, setTo] = useState(position?.to??'')
  const [page, setPage] = useState(position?.page??1)
  const launch = useMobileLaunch()
  const { hasPermission } = useAuth()
  const canManage = hasPermission('tradeins.manage')
  const [showCreate, setShowCreate] = useState(!!launch && 'create' in launch && launch.create === 'trade' && canManage)
  const [more, setMore] = useState<string>()
  const detailParam = new URLSearchParams(location.search).get('detail')
  const linkedId = detailParam && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(detailParam) && hasPermission('tradeins.read') ? detailParam : null
  const [editId, setEditId] = useState<string | null>(linkedId)
  const [printing, setPrinting] = useState<TradeInReceipt | null>(null)
  const summaryQuery = useQuery({ queryKey: ['trade-ins-summary'], queryFn: () => api.get<TradeInSummary>('/api/trade-ins/summary') })
  const params = new URLSearchParams({page:String(page),pageSize:'50'})
  const invalid = /^\d{12}$/.test(deferredSearch.replace(/[ .-]/g,''))
  if(deferredSearch && !invalid) params.set('search',deferredSearch)
  if(status) params.set('status',status)
  if(from) params.set('from',from)
  if(to) params.set('to',to)
  const counts=useQuery({
    queryKey:['trade-ins','counts',deferredSearch,from,to],
    enabled:!invalid && search.trim()===deferredSearch,
    queryFn:({signal})=>{
      const filter=new URLSearchParams(params)
      for(const key of ['status','page','pageSize'])filter.delete(key)
      return api.get<{status:TradeInStatus;count:number;value:number}[]>('/api/trade-ins/counts?'+filter,signal)
    }
  })
  const listQuery = useQuery({
    queryKey: ['trade-ins', deferredSearch, status, from, to, page],
    enabled: search.trim() === deferredSearch,
    queryFn: ({ signal }) => {
      if(invalid) throw Error('Tìm bằng số điện thoại hoặc mã phiếu, không nhập số căn cước.')
      return api.get<PagedResult<TradeInReceipt>>(`/api/trade-ins?${params}`, signal)
    },
  })
  const latest = useRef({search,status,from,to,page})
  useLayoutEffect(()=>{latest.current={search,status,from,to,page}},[search,status,from,to,page])
  useLayoutEffect(()=>{
    const table=document.querySelector('.trade-v2 .data-table-wrap')
    const tabs=document.querySelector('.trade-tabs')
    return ()=>{queryClient.setQueryData(['trade-position',key],{...latest.current,top:window.scrollY,
      table:table?.scrollTop??0,tabs:tabs?.scrollLeft??0})}
  },[queryClient,key])
  useLayoutEffect(()=>{
    if(!listQuery.data || !position || restored.current)return
    restored.current=true
    window.scrollTo(0,position.top)
    document.querySelector('.trade-v2 .data-table-wrap')?.scrollTo(0,position.table)
    document.querySelector('.trade-tabs')?.scrollTo(position.tabs,0)
  },[listQuery.data,position])
  const resultsRef = useResultMotion(listQuery.dataUpdatedAt)
  const deleteMutation = useMutation({ mutationFn: (id: string) => api.delete(`/api/trade-ins/${id}`), onSuccess: () => refresh() })

  function refresh() {
    void queryClient.invalidateQueries({ queryKey: ['trade-ins'] })
    void queryClient.invalidateQueries({ queryKey: ['trade-ins-summary'] })
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
  }
  function saved() {
    refresh()
    void queryClient.invalidateQueries({predicate:q=>/trade-in|finance|ledger|cash|report|dashboard|payment|debt/.test(String(q.queryKey[0]))})
  }
  function remove(receipt: TradeInReceipt) {
    if (!window.confirm(`Xóa phiếu thu ${receipt.number}?`)) return
    deleteMutation.mutate(receipt.id)
  }
  function changeFilter(action: () => void) { action(); setPage(1) }

  const tradeFields = <>
    <label className="tradein-date-filter"><span>Từ ngày</span><span className="trade-calendar" data-date={from?from.split('-').reverse().join('/'):'dd/MM/yyyy'}><input type="date" value={from} onChange={(e) => changeFilter(() => setFrom(e.target.value))} /></span></label>
    <label className="tradein-date-filter"><span>Đến ngày</span><span className="trade-calendar" data-date={to?to.split('-').reverse().join('/'):'dd/MM/yyyy'}><input type="date" value={to} onChange={(e) => changeFilter(() => setTo(e.target.value))} /></span></label>
  </>
  const summary = summaryQuery.data
  const totalPages = Math.max(1, Math.ceil((listQuery.data?.total ?? 0) / 50))
  const error = counts.error ?? summaryQuery.error ?? listQuery.error ?? deleteMutation.error

  return <>
    <PageHeader phoneTools={{
      filterLabel: 'Bộ lọc thu hàng', count: [from, to].filter(Boolean).length, openFilters: () => setFilterOpen(true),
      search, placeholder: 'Mã phiếu, tên, SĐT, sản phẩm…', onSearch: text => changeFilter(() => setSearch(text)),
      loading: search.trim() !== deferredSearch || listQuery.isFetching,
    }} eyebrow="" title="THU HÀNG" description="" actions={<>
      {!phone && <button className="icon-button" title="Hướng dẫn" aria-label="Hướng dẫn" onClick={()=>window.alert('Thu mua thiết bị từ người bán. Thống kê trên cùng tính toàn cửa hàng theo ngày thu. Giá trị thu mua có thể khác số tiền thực chi.')}><CircleHelp size={19}/></button>}
      <ExcelButton params={params} kind="trade" disabled={invalid||search.trim()!==deferredSearch}/>
      {canManage && <button className="primary-button" aria-label="Tạo phiếu thu" onClick={()=>setShowCreate(true)}><Plus size={18} />{!phone && ' Tạo phiếu thu'}</button>}
    </>} />
    {error && <div className="form-alert" >{error.message}</div>}

    <PhoneSummary label="Thu mua hôm nay" value={summary ? currency.format(summary.todayValue) : '…'}>
    <section className="tradein-metrics">
      <article><span className="tradein-metric-icon red"><CircleDollarSign size={22} /></span><div><small>Giá trị thu mua hoàn tất</small><strong>{summary?currency.format(summary.completedValue):'…'}</strong><p>Toàn thời gian · Giá trên phiếu</p></div></article>
      <article><span className="tradein-metric-icon green"><PackageOpen size={22} /></span><div><small>Giá trị thu mua hôm nay</small><strong>{summary?currency.format(summary.todayValue):'…'}</strong><p>Hoàn tất · Theo ngày thu</p></div></article>
      <article><span className="tradein-metric-icon amber"><Clock3 size={22} /></span><div><small>Đang xử lý</small><strong>{summary?.inProgressCount ?? '…'}</strong><p>Toàn thời gian · Đang xử lý</p></div></article>
      <article><span className="tradein-metric-icon blue"><CheckCircle2 size={22} /></span><div><small>Đã hoàn tất</small><strong>{summary?.completedCount ?? '…'}</strong><p>Toàn thời gian · Hoàn tất</p></div></article>
    </section>
    </PhoneSummary>

    <section className="panel tradein-browser trade-v2">
      <nav className="trade-tabs" aria-label="Trạng thái phiếu thu">
        {(['','InProgress','Completed','Cancelled'] as const).map(k=>
          <button key={k} aria-pressed={k===status} onClick={()=>changeFilter(()=>setStatus(k))}>
            {k?statusLabel(k):'Tất cả'} <b>{counts.data?.filter(x=>!k||x.status===k).reduce((v,x)=>v+x.count,0)??'…'}</b>
          </button>)}
      </nav>
      {phone ? filterOpen && <FilterSheet title="Bộ lọc thu hàng" close={() => setFilterOpen(false)}
        reset={() => changeFilter(() => {setStatus(''); setFrom(''); setTo('')})}>
        <div className="tradein-toolbar">{tradeFields}</div>
      </FilterSheet> : <div className="tradein-toolbar">
        <label className="search-box">{search.trim() !== deferredSearch || listQuery.isFetching ? <span className="search-spinner" aria-hidden="true" /> : <Search size={18} />}<input aria-label="Tìm phiếu thu hàng" value={search} onChange={(e) => changeFilter(() => setSearch(e.target.value))} placeholder="Mã phiếu, tên, SĐT, sản phẩm…" /></label>
        {tradeFields}
        <button className="secondary-button" onClick={()=>setFilterOpen(!filterOpen)} aria-expanded={filterOpen}><Settings2 size={16}/> Bộ lọc</button>
        <span><strong>{listQuery.data?.total ?? 0}</strong> phiếu thu</span>
      </div>}
      {!phone && filterOpen && <div className="trade-presets">
        {[1,7,30].map(n=><button key={n} className="secondary-button" onClick={()=>changeFilter(()=>{
          const day=(offset:number)=>new Date(Date.now()+7*3600000-offset*86400000).toISOString().slice(0,10)
          setFrom(day(n-1));setTo(day(0))
        })}>{n===1?'Hôm nay':n+' ngày qua'}</button>)}
        <button className="secondary-button" onClick={()=>changeFilter(()=>{setSearch('');setStatus('');setFrom('');setTo('')})}>Xóa điều kiện</button>
      </div>}
      <div className="data-table-wrap">
        {phone ? <table className="phone-trades" aria-label="Phiếu thu hàng">
          <tbody ref={resultsRef}>
            {listQuery.isLoading && <tr><td>Đang tải phiếu thu…</td></tr>}
            {listQuery.data?.items.map(receipt => <tr key={receipt.id} onClick={e=>{if(!(e.target as Element).closest('button,a')) setEditId(receipt.id)}}><td>
              <div className="trade-contact">
                <button type="button" className="trade-open" onClick={()=>setEditId(receipt.id)}>{receipt.customerName}</button>
                <CustomerPhone desktop number={receipt.customerPhone} icon={false}>{receipt.customerPhone || 'Chưa có SĐT'}</CustomerPhone>
              </div>
              <time>{receipt.number} · {dateFormat.format(new Date(receipt.receivedAtUtc))}</time>
              <p>{receipt.productNames.join(', ') || 'Chưa có sản phẩm'}</p>
              <footer>
                <StatusBadge tone={statusTone(receipt.status)}>{statusLabel(receipt.status)}</StatusBadge>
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
          <thead><tr><th>Thao tác</th><th>Mã phiếu</th><th>Người bán</th><th>Hàng hóa</th><th>Trạng thái</th><th className="money-head">Giá thu mua</th><th>Người lập</th><th>Cập nhật</th></tr></thead>
          <tbody ref={resultsRef}>
            {listQuery.isLoading && <tr><td colSpan={8}>Đang tải…</td></tr>}
            {listQuery.data?.items.map(receipt=><tr key={receipt.id} onClick={e=>{if(!(e.target as Element).closest('a,button'))setEditId(receipt.id)}}>
              <td><div className="invoice-row-actions">
                <button className="icon-button" onClick={()=>setEditId(receipt.id)} title={canManage?'Sửa phiếu':'Xem phiếu'}>{canManage?<Pencil size={16}/>:'Xem'}</button>
                {canManage && <>
                  <button className="icon-button" onClick={()=>setPrinting(receipt)} aria-label="In phiếu thu hàng"><Printer size={16}/></button>
                  <button className="icon-button" aria-label="Thao tác phiếu thu" aria-expanded={more===receipt.id} onClick={()=>setMore(more===receipt.id?undefined:receipt.id)}><Ellipsis size={18}/></button>
                </>}
              </div>{more===receipt.id && canManage && <button className="secondary-button danger" onClick={()=>{setMore(undefined);remove(receipt)}}><Trash2 size={16}/> Xóa phiếu</button>}</td>
              <td><strong>{receipt.number}</strong><small>{dateFormat.format(new Date(receipt.receivedAtUtc))}</small></td>
              <td><strong>{receipt.customerName}</strong><small><CustomerPhone desktop number={receipt.customerPhone}>{receipt.customerPhone||'—'}</CustomerPhone></small>
                {receipt.citizenId && <small>CCCD {receipt.citizenId}</small>}</td>
              <td><strong className="trade-goods" title={receipt.productNames.join(', ')}>{receipt.productNames.join(', ')||'Chưa có sản phẩm'}</strong><small>{receipt.totalQuantity} sản phẩm</small></td>
              <td><StatusBadge tone={statusTone(receipt.status)}>{statusLabel(receipt.status)}</StatusBadge></td>
              <td className="money">{currency.format(receipt.totalAmount)}</td>
              <td className="trade-author">{receipt.createdByName}</td>
              <td className="trade-updated">{formatDateTime(receipt.updatedAtUtc)}</td>
            </tr>)}
            {!listQuery.isLoading && listQuery.data?.items.length === 0 && <tr><td colSpan={8} className="empty-cell">Chưa có phiếu thu phù hợp.</td></tr>}
          </tbody>
        </table>}
      </div>
      <footer className="trade-total">Giá trị hoàn tất trong kết quả lọc <strong>{counts.data?currency.format(counts.data.filter(x=>x.status==='Completed'&&(!status||status===x.status)).reduce((v,x)=>v+x.value,0)):'…'}</strong></footer>
      <div className="pagination-bar">
        <div className="pagination-summary">{listQuery.data?.total??0} phiếu · Trang {page} / {totalPages}</div>
        <nav className="pagination"><button disabled={page<=1} onClick={()=>setPage(page-1)}>Trước</button><button disabled={page>=totalPages} onClick={()=>setPage(page+1)}>Sau</button></nav>
      </div>
    </section>
    {(showCreate || editId) && <TradeInWizard key={editId??'new'} receiptId={editId??undefined} canManage={canManage}
      onSaved={saved} onClose={()=>{setEditId(null);setShowCreate(false)}}/>}
    {printing && canManage && <StoreTradeIn receipt={printing} onClose={() => setPrinting(null)}/>}
  </>
}

function statusLabel(status: TradeInStatus) { return ({ InProgress: 'Đang xử lý', Completed: 'Đã hoàn tất', Cancelled: 'Đã hủy' })[status] }
function statusTone(status: TradeInStatus): 'success' | 'warning' | 'danger' { return status === 'Completed' ? 'success' : status === 'Cancelled' ? 'danger' : 'warning' }
