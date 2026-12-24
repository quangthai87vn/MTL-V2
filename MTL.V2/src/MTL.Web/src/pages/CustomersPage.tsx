import {customerSearch} from '../lib/customerSearch'
import { Link } from 'react-router-dom'
import { useQuoteOptions } from '../lib/quoteOptions'
import { useMobileLaunch, usePhoneLayout } from '../mobile/layout'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { useResultMotion } from '../lib/useResultMotion'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { ActivityButtons, CustomerActivityDialog, type Activity } from '../components/CustomerActivity'
import { CustomerContactsDialog } from '../components/CustomerContactsDialog'
import { formatDateTime, dateFormat } from '../lib/displayFormat'
import { CheckCircle2, ChevronDown, ChevronLeft, ChevronRight, CloudUpload, ContactRound, Ellipsis, Pencil, Plus, RotateCcw, Search, Settings2, Trash2, Users } from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { CustomerEditorDialog } from '../components/CustomerEditorDialog'
import { FilterSheet, PageHeader } from '../components/PageHeader'
import { SalesInvoiceDetailsDialog } from '../components/SalesInvoiceDetailsDialog'
import { InvoicePreview } from '../mobile/Orders'
import { SalesInvoiceDialog } from '../components/SalesInvoiceDialog'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { api } from '../lib/api'
import type { Customer, CustomerFilterOptions, PagedResult } from '../types'


export function CustomersPage() {
  const phone = usePhoneLayout()
  const { user, hasPermission } = useAuth()
  const quotes = useQuoteOptions().data
  const columnCount = phone ? 3 : 5
  const [search, setSearch] = useState('')
  const deferredSearch = useDebouncedSearch(search.trim())
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)
  const [sort, setSort] = useState('newest')
  const [purchaseStatus, setPurchaseStatus] = useState('')
  const [contactStatus, setContactStatus] = useState('')
  const [minRevenue, setMinRevenue] = useState('')
  const [maxRevenue, setMaxRevenue] = useState('')
  const [lastPurchaseFrom, setLastPurchaseFrom] = useState('')
  const [lastPurchaseTo, setLastPurchaseTo] = useState('')
  const [updatedByUserId, setUpdatedByUserId] = useState('')
  const [showFilters, setShowFilters] = useState(false)
  const launch = useMobileLaunch()
  const [more, setMore] = useState<string>()
  const [showCreate, setShowCreate] = useState(!!launch && 'create' in launch && launch.create === 'customer' && hasPermission('customers.manage'))
  const [editCustomerId, setEditCustomerId] = useState<string | null>(null)
  const [activity, setActivity] = useState<Activity | null>(null)
  const [contacts, setContacts] = useState<Customer | string | null>(null)
  const [selectedInvoiceId, setSelectedInvoiceId] = useState<string | null>(null)
  const [repair, setRepair] = useState<{id:string; mode:'view'|'edit'|'print'}>()
  const [notice, setNotice] = useState<string | null>(null)
  const queryClient = useQueryClient()
  const canManage = hasPermission('customers.manage')
  const filterOptionsQuery = useQuery({ queryKey: ['customer-filter-options'], staleTime: 0, queryFn: () => api.get<CustomerFilterOptions>('/api/customers/filter-options') })
  const canReadTrades = hasPermission('tradeins.read')
  const filters = new URLSearchParams()
  if (deferredSearch) filters.set('search', deferredSearch)
  if (purchaseStatus) filters.set('purchaseStatus', purchaseStatus)
  if (contactStatus) filters.set('contactStatus', contactStatus)
  if (minRevenue) filters.set('minRevenue', minRevenue)
  if (maxRevenue) filters.set('maxRevenue', maxRevenue)
  if (lastPurchaseFrom) filters.set('lastPurchaseFrom', lastPurchaseFrom)
  if (lastPurchaseTo) filters.set('lastPurchaseTo', lastPurchaseTo)
  if (updatedByUserId) filters.set('updatedByUserId', updatedByUserId)
  const query = useQuery<PagedResult<Customer>>({
    queryKey: ['customers', filters.toString(), page, pageSize, sort, user?.companyId, user?.id, canReadTrades],
    placeholderData: (previous) => previous,
    enabled: search.trim() === deferredSearch,
    queryFn: ({ signal }) => {
      const params = new URLSearchParams(filters)
      params.set('page', String(page))
      params.set('pageSize', String(pageSize))
      params.set('sort', sort)
      return customerSearch(deferredSearch,signal,params)
    },
  })
  const deleteMutation = useMutation({
    mutationFn: (customer: Customer) => api.delete<void>(`/api/customers/${customer.id}`),
    onSuccess: (_, customer) => {
      setNotice(`Đã xóa khách hàng ${customer.fullName}.`)
      if ((query.data?.items.length ?? 0) === 1 && page > 1) setPage((value) => value - 1)
      void queryClient.invalidateQueries({ queryKey: ['customers'] })
    },
  })

  const resultsRef = useResultMotion(query.dataUpdatedAt)
  const searching = search.trim() !== deferredSearch || query.isFetching
  const total = query.data?.total ?? 0
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  const firstItem = total === 0 ? 0 : (page - 1) * pageSize + 1
  const lastItem = Math.min(page * pageSize, total)
  const activeFilterCount = [sort !== 'newest' ? sort : '', purchaseStatus, contactStatus, minRevenue, maxRevenue, lastPurchaseFrom, lastPurchaseTo, updatedByUserId].filter(Boolean).length
  const hasFilters = Boolean(search || activeFilterCount)

  function clearFilters() {
    setSearch('')
    setSort('newest')
    setPurchaseStatus('')
    setContactStatus('')
    setMinRevenue('')
    setMaxRevenue('')
    setLastPurchaseFrom('')
    setLastPurchaseTo('')
    setUpdatedByUserId('')
    setPage(1)
  }

  function openEditor(customerId: string) {
    if (canManage) setEditCustomerId(customerId)
  }

  function confirmDelete(customer: Customer) {
    setNotice(null)
    if (!window.confirm(`Xóa hồ sơ khách hàng “${customer.fullName}”? Chỉ hồ sơ chưa phát sinh hóa đơn hoặc phiếu thu hàng mới có thể xóa.`)) return
    deleteMutation.mutate(customer)
  }

  function customerSaved(customer: Customer, created: boolean) {
    setShowCreate(false)
    setEditCustomerId(null)
    setNotice(created ? `Đã thêm khách hàng ${customer.fullName}.` : `Đã cập nhật khách hàng ${customer.fullName}.`)
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
  }

  return <>
    <PageHeader phoneTools={{
      filterLabel: 'Bộ lọc khách hàng', count: activeFilterCount, openFilters: () => setShowFilters(true),
      search, placeholder: 'Tên, SĐT, email…', onSearch: text => { setSearch(text); setPage(1) }, loading: searching,
    }} eyebrow="CRM" title="Khách hàng" description="Chọn từng loại giao dịch để xem phiếu. Giá trị đã giao và phiếu đang mở được tính riêng." actions={canManage && <>
      <button className="secondary-button" aria-label="Đồng bộ danh bạ" disabled={!total || query.isFetching || search.trim() !== deferredSearch} onClick={() => setContacts(filters.toString())}><CloudUpload size={17} /> {!phone && 'Đồng bộ danh bạ'}</button>
      {!phone && <button className="primary-button" onClick={() => { setNotice(null); setShowCreate(true) }}><Plus size={18} /> Thêm khách hàng</button>}</>} />
    {phone && <div className="crm-mobile-tools">
      <span role="status">{searching ? 'Đang tìm…' : total.toLocaleString('vi-VN') + ' khách hàng'}</span>
      {canManage && <button type="button" onClick={() => { setNotice(null); setShowCreate(true) }}>
        <Plus size={17}/> Thêm khách hàng
      </button>}
    </div>}
    {notice && <div className="form-success customer-save-notice"><CheckCircle2 size={18} /> {notice}</div>}
    {deleteMutation.isError && <div className="form-alert customer-save-notice">{deleteMutation.error.message}</div>}
    <section className="panel table-panel customer-table-panel">
      {!phone && <div className="sales-toolbar customer-filter-toolbar">
        <label className="search-box sales-search">{searching ? <span className="search-spinner" aria-hidden="true" /> : <Search size={18} />}<input value={search} onChange={(event) => { setSearch(event.target.value); setPage(1) }} placeholder="Tên, số điện thoại, email hoặc địa chỉ…" aria-label="Tìm kiếm khách hàng" /></label>
        <button type="button" className={`secondary-button sales-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-controls="customer-filter-panel"><Settings2 size={16} /><span>Bộ lọc CRM</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}<ChevronDown className="sales-filter-toggle-chevron" size={15} /></button>
        {hasFilters && <button type="button" className="secondary-button sales-clear-filters" onClick={clearFilters}><RotateCcw size={15} /> Xóa điều kiện</button>}
        <span className="sales-total" role="status">{searching ? 'Đang tìm khách hàng…' : <><strong>{total.toLocaleString('vi-VN')}</strong> khách hàng</>}</span>
      </div>}
      {showFilters && <FilterSheet title="Bộ lọc khách hàng" close={() => setShowFilters(false)} reset={clearFilters}>
      <div className="sales-filter-panel" id="customer-filter-panel">
        <div className="sales-filter-panel-head"><div><strong>Phân nhóm và tìm khách hàng</strong><span>Mặc định hiển thị hồ sơ mới tạo gần nhất. Có thể kết hợp nhiều điều kiện.</span></div>{activeFilterCount > 0 && <button type="button" className="sales-filter-reset" onClick={clearFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}</div>
        <div className="sales-filter-grid customer-filter-grid">
          <label className="sales-filter-field"><span>Sắp xếp</span><div className="sales-filter"><select value={sort} onChange={(event) => { setSort(event.target.value); setPage(1) }}><option value="newest">Khách hàng mới nhất</option><option value="revenue-desc">Mua + sửa đã giao cao nhất</option><option value="last-purchase-desc">Giao hàng, trả máy gần nhất</option><option value="updated-desc">Cập nhật gần nhất</option><option value="name-asc">Tên A → Z</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Phát sinh giao dịch</span><div className="sales-filter"><select value={purchaseStatus} onChange={(event) => { setPurchaseStatus(event.target.value); setPage(1) }}><option value="">Tất cả khách hàng</option><option value="purchased">Khách mua</option><option value="repair">Sửa chữa</option>
            {canReadTrades && <><option value="trade-in">Bán cho MTL</option><option value="both">Vừa mua vừa bán cho MTL</option><option value="none">Chưa có giao dịch</option></>}
            <option value="not-purchased">Chưa mua hàng</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Thông tin liên hệ</span><div className="sales-filter"><select value={contactStatus} onChange={(event) => { setContactStatus(event.target.value); setPage(1) }}><option value="">Tất cả hồ sơ</option><option value="with-phone">Có số điện thoại</option><option value="without-phone">Thiếu số điện thoại</option><option value="with-address">Có địa chỉ</option><option value="without-address">Thiếu địa chỉ</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Nhân viên cập nhật</span><div className="sales-filter"><select value={updatedByUserId} onChange={(event) => { setUpdatedByUserId(event.target.value); setPage(1) }}><option value="">Tất cả nhân viên</option>{filterOptionsQuery.data?.updaters.map((employee) => <option key={employee.id} value={employee.id}>{employee.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Mua + sửa đã giao từ</span><input className="customer-filter-input" type="number" min="0" step="100000" value={minRevenue} onChange={(event) => { setMinRevenue(event.target.value); setPage(1) }} placeholder="0 đ" /></label>
          <label className="sales-filter-field"><span>Mua + sửa đã giao đến</span><input className="customer-filter-input" type="number" min="0" step="100000" value={maxRevenue} onChange={(event) => { setMaxRevenue(event.target.value); setPage(1) }} placeholder="Không giới hạn" /></label>
          <label className="sales-filter-field"><span>Lần giao từ ngày</span><input className="customer-filter-input" type="date" value={lastPurchaseFrom} onChange={(event) => { setLastPurchaseFrom(event.target.value); setPage(1) }} /></label>
          <label className="sales-filter-field"><span>Lần giao đến ngày</span><input className="customer-filter-input" type="date" value={lastPurchaseTo} onChange={(event) => { setLastPurchaseTo(event.target.value); setPage(1) }} /></label>
        </div>
      </div>
      </FilterSheet>}
      <div className="data-table-wrap customer-table-wrap" aria-busy={searching} inert={search.trim() !== deferredSearch || query.isPlaceholderData}><table className="data-table record-table customer-table"><thead><tr>
        <th>Khách hàng</th><th>Giao dịch</th>
        {!phone && <><th>Địa chỉ / Email</th><th>Cập nhật gần nhất</th></>}
        <th>Thao tác</th>
      </tr></thead><tbody ref={resultsRef}>
        {query.isLoading && <tr><td colSpan={columnCount} className="empty-cell">Đang tải danh sách khách hàng…</td></tr>}
        {query.isError && <tr><td colSpan={columnCount} className="empty-cell">{query.error.message}</td></tr>}
        {query.data?.items.map((customer) => <tr key={customer.id} className={canManage ? 'customer-row-clickable' : undefined} onClick={() => openEditor(customer.id)} onKeyDown={(event) => { if (canManage && event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) { event.preventDefault(); openEditor(customer.id) } }} tabIndex={canManage ? 0 : undefined}>
          <td data-label="Khách hàng">
            <div className="person-cell">
              <span className="avatar light">{customer.fullName.slice(0, 1)}</span>
              <span>
                <strong>{customer.fullName}</strong><small>{customer.code}</small>{phone&&customer.address&&<small>{customer.address}</small>}
                {!phone && customer.phone && <CustomerPhone number={customer.phone}><strong>{customer.phone}</strong></CustomerPhone>}
                {!phone && customer.lastPurchaseAtUtc && <small>Giao gần nhất {dateFormat.format(new Date(customer.lastPurchaseAtUtc))}</small>}
              </span>
              {phone && customer.phone && <CustomerPhone number={customer.phone} className="customer-phone" icon={false}>
                <strong className="customer-phone">{customer.phone}</strong>
              </CustomerPhone>}
            </div>
            {phone && customer.email && <small className="table-subline">{customer.email}</small>}
          </td>
          <td data-label="Giao dịch"><ActivityButtons customer={customer} onOpen={setActivity} /></td>
          {!phone && <>
            <td data-label="Địa chỉ / Email">
              <span className="customer-address-cell">{customer.address || '—'}</span>
              {customer.email && <small className="table-subline">{customer.email}</small>}
            </td>

            <td data-label="Cập nhật gần nhất">
              <span className="customer-updater">{customer.updatedByName || 'Dữ liệu cũ'}</span>
              {customer.updatedAtUtc && <small className="table-subline">{formatDateTime(customer.updatedAtUtc)}</small>}
            </td>
          </>}
          <td data-label="Thao tác">
            {phone && customer.lastPurchaseAtUtc && <small className="crm-last">
              Giao gần nhất<br/>{dateFormat.format(new Date(customer.lastPurchaseAtUtc))}
            </small>}
            <div className="row-actions">{quotes?.enabled && <Link onClick={e=>e.stopPropagation()} to={'/sales/quotes?customer='+customer.id}>Báo giá</Link>}{canManage && <button type="button" className="icon-button" onClick={e => { e.stopPropagation(); setContacts(customer) }} title="Lưu danh bạ Google hoặc tải VCF" aria-label={`Lưu danh bạ ${customer.fullName}`}><ContactRound size={18} /></button>}{canManage && <button type="button" className="icon-button" onClick={(event) => { event.stopPropagation(); setEditCustomerId(customer.id) }} aria-label={`Sửa ${customer.fullName}`}><Pencil size={17} /></button>}{canManage && phone && <button type="button" className="icon-button" aria-label={'Thao tác khác của '+customer.fullName} aria-expanded={more===customer.id}
                onClick={event => {event.stopPropagation(); setMore(more===customer.id ? undefined : customer.id)}}><Ellipsis size={19}/></button>}
              {canManage && !phone && <button type="button" className="icon-button danger" disabled={deleteMutation.isPending} onClick={(event) => { event.stopPropagation(); confirmDelete(customer) }} aria-label={`Xóa ${customer.fullName}`}><Trash2 size={17} /></button>}</div>
            {phone && canManage && more === customer.id && <button type="button" className="secondary-button danger customer-remove" disabled={deleteMutation.isPending}
              onClick={event => {event.stopPropagation(); setMore(undefined); confirmDelete(customer)}}><Trash2 size={17}/> Xóa khách hàng</button>}
          </td>
        </tr>)}
        {!query.isLoading && !query.isError && query.data?.items.length === 0 && <tr><td colSpan={columnCount} className="empty-cell"><Users /> Chưa có khách hàng phù hợp.</td></tr>}
      </tbody></table></div>
      <div className="pagination-bar">
        <div className="pagination-summary"><span>Hiển thị <strong>{firstItem}–{lastItem}</strong> trên <strong>{total.toLocaleString('vi-VN')}</strong></span><label><span>Mỗi trang</span><select value={pageSize} onChange={(event) => { setPageSize(Number(event.target.value)); setPage(1) }}><option value={25}>25</option><option value={50}>50</option><option value={100}>100</option></select></label></div>
        <nav className="pagination" aria-label="Phân trang khách hàng"><button onClick={() => setPage((value) => Math.max(1, value - 1))} disabled={page <= 1} aria-label="Trang trước"><ChevronLeft size={18} /></button>{paginationItems(page, pageCount).map((item, index) => item === '…' ? <span key={`ellipsis-${index}`}>…</span> : <button key={item} className={item === page ? 'is-active' : ''} onClick={() => setPage(item)} aria-current={item === page ? 'page' : undefined}>{item}</button>)}<button onClick={() => setPage((value) => Math.min(pageCount, value + 1))} disabled={page >= pageCount} aria-label="Trang sau"><ChevronRight size={18} /></button></nav>
      </div>
    </section>
    {showCreate && <CustomerEditorDialog onClose={() => setShowCreate(false)} onSaved={(customer) => customerSaved(customer, true)} />}
    {editCustomerId && <CustomerEditorDialog customerId={editCustomerId} onClose={() => setEditCustomerId(null)} onSaved={(customer) => customerSaved(customer, false)} />}
    {activity && <CustomerActivityDialog initial={{ ...activity,
      customer: query.data?.items.find(c => c.id === activity.customer.id) ?? activity.customer }} onInvoiceOpen={(id,type) => {
      if (phone && type === 'Repair') setRepair({id,mode:'view'})
      else setSelectedInvoiceId(id)
    }} onClose={() => setActivity(null)} />}
    {canManage && contacts !== null && <CustomerContactsDialog source={contacts} clientId={filterOptionsQuery.data?.googleContactsClientId}
      loadingSettings={filterOptionsQuery.isFetching} settingsError={filterOptionsQuery.isError} onClose={() => setContacts(null)} />}
    {repair?.mode === 'view' && <InvoicePreview id={repair.id} close={() => setRepair(undefined)} actions={row => <>
      {row.type === 'Repair' && row.repairWorkflowEnabled && hasPermission('sales.manage') &&
        (user?.roles.includes('Administrator') || !['Stopped','Cancelled'].includes(row.repairStatus ?? '')) &&
        <button onClick={() => setRepair({...repair,mode:'edit'})}>Sửa phiếu</button>}
      <button onClick={() => setRepair({...repair,mode:'print'})}>In lại</button>
    </>}/>}
    {repair?.mode === 'edit' && <SalesInvoiceDialog invoiceId={repair.id} onClose={() => setRepair(undefined)}
      onCreated={id => {
        for (const key of ['customers','customer-history','sales-invoices','sales-summary']) void queryClient.invalidateQueries({queryKey:[key]})
        setRepair({id,mode:'view'})
      }}/>}
    {repair?.mode === 'print' && <InvoicePrintDialog invoiceId={repair.id} onClose={() => setRepair({...repair,mode:'view'})}/>}
    {selectedInvoiceId && <SalesInvoiceDetailsDialog invoiceId={selectedInvoiceId} onClose={() => setSelectedInvoiceId(null)} onChanged={() => { void queryClient.invalidateQueries({ queryKey: ['customers'] }); void queryClient.invalidateQueries({ queryKey: ['customer-history'] }) }} />}
  </>
}

function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  if (current <= 4) return [1, 2, 3, 4, 5, '…', total]
  if (current >= total - 3) return [1, '…', total - 4, total - 3, total - 2, total - 1, total]
  return [1, '…', current - 1, current, current + 1, '…', total]
}

