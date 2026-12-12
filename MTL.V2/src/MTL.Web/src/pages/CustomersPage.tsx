import { currency, formatDateTime, dateFormat } from '../lib/displayFormat'
import { CheckCircle2, ChevronDown, ChevronLeft, ChevronRight, Clock3, Eye, FileText, Pencil, Plus, RotateCcw, Search, Settings2, Trash2, Users, X } from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useDeferredValue, useState } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { CustomerEditorDialog } from '../components/CustomerEditorDialog'
import { PageHeader } from '../components/PageHeader'
import { SalesInvoiceDetailsDialog } from '../components/SalesInvoiceDetailsDialog'
import { api } from '../lib/api'
import type { Customer, CustomerFilterOptions, CustomerLookup, PagedResult } from '../types'


export function CustomersPage() {
  const [search, setSearch] = useState('')
  const deferredSearch = useDeferredValue(search.trim())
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
  const [showCreate, setShowCreate] = useState(false)
  const [editCustomerId, setEditCustomerId] = useState<string | null>(null)
  const [historyCustomerId, setHistoryCustomerId] = useState<string | null>(null)
  const [selectedInvoiceId, setSelectedInvoiceId] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const { hasPermission } = useAuth()
  const queryClient = useQueryClient()
  const canManage = hasPermission('customers.manage')
  const filterOptionsQuery = useQuery({ queryKey: ['customer-filter-options'], queryFn: () => api.get<CustomerFilterOptions>('/api/customers/filter-options') })
  const query = useQuery({
    queryKey: ['customers', deferredSearch, page, pageSize, sort, purchaseStatus, contactStatus, minRevenue, maxRevenue, lastPurchaseFrom, lastPurchaseTo, updatedByUserId],
    queryFn: () => {
      const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize), sort })
      if (deferredSearch) params.set('search', deferredSearch)
      if (purchaseStatus) params.set('purchaseStatus', purchaseStatus)
      if (contactStatus) params.set('contactStatus', contactStatus)
      if (minRevenue) params.set('minRevenue', minRevenue)
      if (maxRevenue) params.set('maxRevenue', maxRevenue)
      if (lastPurchaseFrom) params.set('lastPurchaseFrom', lastPurchaseFrom)
      if (lastPurchaseTo) params.set('lastPurchaseTo', lastPurchaseTo)
      if (updatedByUserId) params.set('updatedByUserId', updatedByUserId)
      return api.get<PagedResult<Customer>>(`/api/customers?${params}`)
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
    <PageHeader eyebrow="CRM" title="Khách hàng" description="Thông tin liên hệ, lịch sử mua và giá trị khách hàng." actions={canManage && <button className="primary-button" onClick={() => { setNotice(null); setShowCreate(true) }}><Plus size={18} /> Thêm khách hàng</button>} />
    {notice && <div className="form-success customer-save-notice"><CheckCircle2 size={18} /> {notice}</div>}
    {deleteMutation.isError && <div className="form-alert customer-save-notice">{deleteMutation.error.message}</div>}
    <section className="panel table-panel customer-table-panel">
      <div className="sales-toolbar customer-filter-toolbar">
        <label className="search-box sales-search"><Search size={18} /><input value={search} onChange={(event) => { setSearch(event.target.value); setPage(1) }} placeholder="Tên, số điện thoại, CCCD, email hoặc địa chỉ…" aria-label="Tìm kiếm khách hàng" /></label>
        <button type="button" className={`secondary-button sales-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-controls="customer-filter-panel"><Settings2 size={16} /><span>Bộ lọc CRM</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}<ChevronDown className="sales-filter-toggle-chevron" size={15} /></button>
        {hasFilters && <button type="button" className="secondary-button sales-clear-filters" onClick={clearFilters}><RotateCcw size={15} /> Xóa điều kiện</button>}
        <span className="sales-total" role="status"><strong>{total.toLocaleString('vi-VN')}</strong> khách hàng</span>
      </div>
      {showFilters && <div className="sales-filter-panel" id="customer-filter-panel">
        <div className="sales-filter-panel-head"><div><strong>Phân nhóm và tìm khách hàng</strong><span>Mặc định hiển thị hồ sơ mới tạo gần nhất. Có thể kết hợp nhiều điều kiện.</span></div>{activeFilterCount > 0 && <button type="button" className="sales-filter-reset" onClick={clearFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}</div>
        <div className="sales-filter-grid customer-filter-grid">
          <label className="sales-filter-field"><span>Sắp xếp</span><div className="sales-filter"><select value={sort} onChange={(event) => { setSort(event.target.value); setPage(1) }}><option value="newest">Khách hàng mới nhất</option><option value="revenue-desc">Doanh thu cao nhất</option><option value="last-purchase-desc">Mua hàng gần nhất</option><option value="updated-desc">Cập nhật gần nhất</option><option value="name-asc">Tên A → Z</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Phát sinh giao dịch</span><div className="sales-filter"><select value={purchaseStatus} onChange={(event) => { setPurchaseStatus(event.target.value); setPage(1) }}><option value="">Tất cả khách hàng</option><option value="purchased">Đã mua hàng</option><option value="not-purchased">Chưa mua hàng</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Thông tin liên hệ</span><div className="sales-filter"><select value={contactStatus} onChange={(event) => { setContactStatus(event.target.value); setPage(1) }}><option value="">Tất cả hồ sơ</option><option value="with-phone">Có số điện thoại</option><option value="without-phone">Thiếu số điện thoại</option><option value="with-address">Có địa chỉ</option><option value="without-address">Thiếu địa chỉ</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Nhân viên cập nhật</span><div className="sales-filter"><select value={updatedByUserId} onChange={(event) => { setUpdatedByUserId(event.target.value); setPage(1) }}><option value="">Tất cả nhân viên</option>{filterOptionsQuery.data?.updaters.map((employee) => <option key={employee.id} value={employee.id}>{employee.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Doanh thu từ</span><input className="customer-filter-input" type="number" min="0" step="100000" value={minRevenue} onChange={(event) => { setMinRevenue(event.target.value); setPage(1) }} placeholder="0 đ" /></label>
          <label className="sales-filter-field"><span>Doanh thu đến</span><input className="customer-filter-input" type="number" min="0" step="100000" value={maxRevenue} onChange={(event) => { setMaxRevenue(event.target.value); setPage(1) }} placeholder="Không giới hạn" /></label>
          <label className="sales-filter-field"><span>Lần mua từ ngày</span><input className="customer-filter-input" type="date" value={lastPurchaseFrom} onChange={(event) => { setLastPurchaseFrom(event.target.value); setPage(1) }} /></label>
          <label className="sales-filter-field"><span>Lần mua đến ngày</span><input className="customer-filter-input" type="date" value={lastPurchaseTo} onChange={(event) => { setLastPurchaseTo(event.target.value); setPage(1) }} /></label>
        </div>
      </div>}
      <div className="data-table-wrap customer-table-wrap"><table className="data-table record-table customer-table"><thead><tr><th>Khách hàng</th><th>Liên hệ</th><th>Địa chỉ</th><th>CCCD</th><th>Hóa đơn mua</th><th className="money-head">Tổng mua</th><th>Lần mua gần nhất</th><th>Nhân viên cập nhật</th><th>Thời gian cập nhật</th><th>Thao tác</th></tr></thead><tbody>
        {query.isLoading && <tr><td colSpan={10} className="empty-cell">Đang tải danh sách khách hàng…</td></tr>}
        {query.isError && <tr><td colSpan={10} className="empty-cell">{query.error.message}</td></tr>}
        {query.data?.items.map((customer) => <tr key={customer.id} className={canManage ? 'customer-row-clickable' : undefined} onClick={() => openEditor(customer.id)} onKeyDown={(event) => { if (canManage && (event.key === 'Enter' || event.key === ' ')) { event.preventDefault(); openEditor(customer.id) } }} tabIndex={canManage ? 0 : undefined}>
          <td data-label="Khách hàng"><div className="person-cell"><span className="avatar light">{customer.fullName.slice(0, 1)}</span><span><strong>{customer.fullName}</strong><small>{customer.code}</small></span></div></td>
          <td data-label="Liên hệ"><strong>{customer.phone || '—'}</strong>{customer.email && <small className="table-subline">{customer.email}</small>}</td>
          <td data-label="Địa chỉ"><span className="customer-address-cell">{customer.address || '—'}</span></td>
          <td data-label="CCCD">{customer.citizenId || '—'}</td>
          <td data-label="Hóa đơn mua">{(customer.invoiceCount ?? 0) > 0 ? <button type="button" className="customer-invoice-link" onClick={(event) => { event.stopPropagation(); setHistoryCustomerId(customer.id) }}><FileText size={15} /> {customer.invoiceCount} hóa đơn <Eye size={14} /></button> : <span className="customer-no-invoices">Chưa mua hàng</span>}</td>
          <td data-label="Tổng mua" className="money">{currency.format(customer.totalSpent)}</td>
          <td data-label="Lần mua gần nhất">{customer.lastPurchaseAtUtc ? dateFormat.format(new Date(customer.lastPurchaseAtUtc)) : '—'}</td>
          <td data-label="Nhân viên cập nhật"><span className="customer-updater">{customer.updatedByName || 'Dữ liệu cũ'}</span></td>
          <td data-label="Thời gian cập nhật"><span className="date-cell">{customer.updatedAtUtc ? formatDateTime(customer.updatedAtUtc) : '—'}</span></td>
          <td data-label="Thao tác"><div className="row-actions">{(customer.invoiceCount ?? 0) > 0 && <button type="button" className="icon-button customer-history-button" onClick={(event) => { event.stopPropagation(); setHistoryCustomerId(customer.id) }} aria-label={`Xem hóa đơn của ${customer.fullName}`}><Eye size={17} /></button>}{canManage && <button type="button" className="icon-button" onClick={(event) => { event.stopPropagation(); setEditCustomerId(customer.id) }} aria-label={`Sửa ${customer.fullName}`}><Pencil size={17} /></button>}{canManage && <button type="button" className="icon-button danger" disabled={deleteMutation.isPending} onClick={(event) => { event.stopPropagation(); confirmDelete(customer) }} aria-label={`Xóa ${customer.fullName}`}><Trash2 size={17} /></button>}</div></td>
        </tr>)}
        {!query.isLoading && !query.isError && query.data?.items.length === 0 && <tr><td colSpan={10} className="empty-cell"><Users /> Chưa có khách hàng phù hợp.</td></tr>}
      </tbody></table></div>
      <div className="pagination-bar">
        <div className="pagination-summary"><span>Hiển thị <strong>{firstItem}–{lastItem}</strong> trên <strong>{total.toLocaleString('vi-VN')}</strong></span><label><span>Mỗi trang</span><select value={pageSize} onChange={(event) => { setPageSize(Number(event.target.value)); setPage(1) }}><option value={25}>25</option><option value={50}>50</option><option value={100}>100</option></select></label></div>
        <nav className="pagination" aria-label="Phân trang khách hàng"><button onClick={() => setPage((value) => Math.max(1, value - 1))} disabled={page <= 1} aria-label="Trang trước"><ChevronLeft size={18} /></button>{paginationItems(page, pageCount).map((item, index) => item === '…' ? <span key={`ellipsis-${index}`}>…</span> : <button key={item} className={item === page ? 'is-active' : ''} onClick={() => setPage(item)} aria-current={item === page ? 'page' : undefined}>{item}</button>)}<button onClick={() => setPage((value) => Math.min(pageCount, value + 1))} disabled={page >= pageCount} aria-label="Trang sau"><ChevronRight size={18} /></button></nav>
      </div>
    </section>
    {showCreate && <CustomerEditorDialog onClose={() => setShowCreate(false)} onSaved={(customer) => customerSaved(customer, true)} />}
    {editCustomerId && <CustomerEditorDialog customerId={editCustomerId} onClose={() => setEditCustomerId(null)} onSaved={(customer) => customerSaved(customer, false)} />}
    {historyCustomerId && <CustomerHistoryDialog customerId={historyCustomerId} onInvoiceOpen={setSelectedInvoiceId} onClose={() => setHistoryCustomerId(null)} />}
    {selectedInvoiceId && <SalesInvoiceDetailsDialog invoiceId={selectedInvoiceId} onClose={() => setSelectedInvoiceId(null)} onChanged={() => { void queryClient.invalidateQueries({ queryKey: ['customers'] }); void queryClient.invalidateQueries({ queryKey: ['customer-history'] }) }} />}
  </>
}

function CustomerHistoryDialog({ customerId, onInvoiceOpen, onClose }: { customerId: string; onInvoiceOpen: (invoiceId: string) => void; onClose: () => void }) {
  const query = useQuery({ queryKey: ['customer-history', customerId], queryFn: () => api.get<CustomerLookup>(`/api/customers/${customerId}/history`) })
  const customer = query.data
  return <div className="modal-backdrop" onMouseDown={onClose}><section className="modal-card customer-history-dialog" onMouseDown={(event) => event.stopPropagation()}>
    <div className="modal-head"><div><span className="eyebrow accent">LỊCH SỬ KHÁCH HÀNG</span><h2>{customer?.fullName ?? 'Đang tải…'}</h2>{customer && <p>{[customer.code, customer.phone, customer.address].filter(Boolean).join(' · ')}</p>}</div><button type="button" className="icon-button" onClick={onClose} aria-label="Đóng"><X size={20} /></button></div>
    {query.isError && <div className="form-alert">{query.error.message}</div>}
    {customer && <>
      <div className="customer-history-summary"><article><small>Tổng giá trị giao dịch</small><strong>{currency.format(customer.totalSpent)}</strong></article><article><small>Số hóa đơn</small><strong>{customer.invoices.length}</strong></article><article><small>Lần mua gần nhất</small><strong>{customer.lastPurchaseAtUtc ? dateFormat.format(new Date(customer.lastPurchaseAtUtc)) : 'Chưa có'}</strong></article></div>
      <div className="customer-history-list"><h3><FileText size={18} /> Hóa đơn đã mua / sửa chữa</h3>{customer.invoices.map((invoice) => <button type="button" key={invoice.id} className="customer-history-invoice" onClick={() => onInvoiceOpen(invoice.id)}><span className="history-invoice-icon">{invoice.type === 'Sale' ? <FileText size={17} /> : <Clock3 size={17} />}</span><span><strong>{invoice.number}</strong><small>{invoice.type === 'Sale' ? 'Bán hàng' : 'Sửa chữa'} · {new Date(invoice.invoiceDateUtc).toLocaleString('vi-VN')}</small></span><span><strong>{currency.format(invoice.totalAmount)}</strong><small>{invoice.outstandingAmount > 0 ? `Còn nợ ${currency.format(invoice.outstandingAmount)}` : 'Đã thanh toán'} · Xem chi tiết hàng hóa</small></span><Eye size={16} /></button>)}{customer.invoices.length === 0 && <p className="management-empty">Khách hàng chưa có hóa đơn.</p>}</div>
    </>}
  </section></div>
}

function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  if (current <= 4) return [1, 2, 3, 4, 5, '…', total]
  if (current >= total - 3) return [1, '…', total - 4, total - 3, total - 2, total - 1, total]
  return [1, '…', current - 1, current, current + 1, '…', total]
}

