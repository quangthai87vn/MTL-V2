import {
  Banknote,
  CalendarClock,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  CircleDollarSign,
  Clock3,
  CreditCard,
  Eye,
  FileText,

  MoreHorizontal, Pencil, Printer,
  Plus,
  RotateCcw,
  Search,
  Settings2,
  Wrench,
} from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useDeferredValue, useState, useEffect } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { PageHeader } from '../components/PageHeader'
import { RepairPickupDialog, awaitsPickup } from '../components/RepairPickupDialog'
import { SalesInvoiceDetailsDialog } from '../components/SalesInvoiceDetailsDialog'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { SalesInvoiceDialog } from '../components/SalesInvoiceDialog'
import { SalesManagementDialog } from '../components/SalesManagementDialog'
import { StatusBadge } from '../components/StatusBadge'
import { api } from '../lib/api'
import type { PagedResult, RepairStatus, SalesFilterOptions, SalesInvoice, SalesOrderStatus, SalesPaymentSource, SalesSummary, ServiceType } from '../types'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })

const tabs = { all:'Tất cả', sale:'Bán hàng', repair:'Sửa chữa', received:'Tiếp nhận', working:'Đang sửa', pickup:'Chờ nhận', debt:'Còn nợ', closed:'Hủy / Trả hàng', archived:'Lưu trữ' }
const columns = {customer:'Khách hàng', purpose:'Nội dung', status:'Trạng thái', total:'Tổng tiền', paid:'Đã ghi nhận', debt:'Còn nợ', method:'Thanh toán', creator:'Người lập', updated:'Cập nhật'}
const vnDate = (date = new Date()) => new Intl.DateTimeFormat('sv-SE',{timeZone:'Asia/Ho_Chi_Minh'}).format(date)
function period(range:string, from:string, to:string) {
  const today = vnDate()
  const ago = (n:number) => vnDate(new Date(Date.now()-n*86400000))
  switch(range) {
    case 'today': return [today,today]
    case 'yesterday': return [ago(1),ago(1)]
    case 'week': return [ago(6),today]
    case 'month': return [today.slice(0,8)+'01',today]
    case 'custom': return [from,to]
    default: return []
  }
}

function actionName(invoice:SalesInvoice, archived:boolean) {
  const repair = invoice.type==='Repair'
  const closed = repair ? invoice.repairStatus==='Cancelled' : ['Cancelled','Returned'].includes(invoice.salesOrderStatus ?? '')
  const locked = repair && ['Delivered','Returned','Stopped'].includes(invoice.repairStatus ?? '')
  if(archived || locked) return ''
  return closed ? 'Lưu trữ phiếu' : repair ? 'Ngừng sửa hoặc hủy phiếu' : invoice.salesOrderStatus === 'Delivered' ? 'Trả hàng và hoàn tiền' : 'Hủy hoặc xóa đơn'
}

export function SalesPage() {
  const { user, hasPermission } = useAuth()
  const storageKey = 'invoice-list-v2:'+user?.companyId+':'+user?.id
  const [saved] = useState<Record<string,string>>(() => {
    try { return JSON.parse(localStorage.getItem(storageKey) || '{}') || {} } catch { return {} }
  })
  const [hidden,setHidden] = useState((saved.hidden ?? 'paid,creator,updated').split(',').filter(Boolean))
  const show = (key:string) => !hidden.includes(key)
  const [quick,setQuick] = useState(saved.quick || 'all')
  const [range,setRange] = useState(saved.range || '')
  const [from,setFrom] = useState(saved.from || '')
  const [to,setTo] = useState(saved.to || '')
  const [start,end] = period(range,from,to)
  const [panel,setPanel] = useState<{row:SalesInvoice, mode:string} | null>(null)
  const [copy,setCopy] = useState('')
  const [pickupRow,setPickupRow] = useState<SalesInvoice | null>(null)
  const canDeliver = hasPermission('sales.manage') || hasPermission('repair.orders.deliver')
  function canPickup(row:SalesInvoice) {
    return row.type==='Repair' && recordView!=='archived' && awaitsPickup(row.repairStatus) && canDeliver
  }
  function startPickup(row:SalesInvoice) {
    if (panel?.mode==='menu') setPanel(null)
    setPickupRow(row)
  }
  const [receipt,setReceipt] = useState('')
  useEffect(()=>{
    if (!receipt) return
    const timer = window.setTimeout(()=>setReceipt(''),4000)
    return ()=>window.clearTimeout(timer)
  },[receipt])
  const [historyPage,setHistoryPage] = useState(1)
  const customer = panel?.mode === 'customer' ? panel.row.customerId : undefined
  const history = useQuery({queryKey:['sales-invoices','customer',customer,historyPage],enabled:!!customer,
    queryFn:()=>api.get<PagedResult<SalesInvoice>>(`/api/sales?customerId=${customer}&pageSize=10&page=${historyPage}`)})
  const counts = useQuery({queryKey:['sales-summary','counts'],queryFn:()=>api.get<Record<string,number>>('/api/sales/quick-counts')})
  const activityId = panel?.mode==='history' ? panel.row.id : undefined
  const activity = useQuery({
    queryKey:['sales-invoices','activity',activityId],enabled:!!activityId,
    queryFn:()=>api.get<{
      changes:{changedAtUtc:string,toStatus:SalesOrderStatus,reason?:string}[],
      events:{occurredAtUtc:string,action:string,changesJson?:string}[]
    }>(`/api/sales/${activityId}/activity`)
  })
  const [due,setDue] = useState('')
  const appointment = useMutation({
    mutationFn:(row:SalesInvoice)=>api.put('/api/sales/'+row.id+'/appointment',{due:new Date(due+':00+07:00').toISOString(),updated:row.updatedAtUtc}),
    onSuccess:(_,row)=>{ void queryClient.invalidateQueries({queryKey:['sales-invoice',row.id]}); refreshList();setPanel(null) }
  })
  function inspect(row:SalesInvoice, mode='view') {
    setHistoryPage(1)
    appointment.reset()
    if(mode==='date') setDue(new Date(new Date(row.expectedReturnAtUtc || Date.now()).getTime()+7*3600000).toISOString().slice(0,16))
    setPanel({row,mode})
  }
  const [search, setSearch] = useState('')
  const deferredSearch = useDeferredValue(search.trim())
  const [type, setType] = useState(saved.type || '')
  const [serviceTypeId, setServiceTypeId] = useState(saved.serviceTypeId || '')
  const [repairProgress, setRepairProgress] = useState(saved.repairProgress || '')
  const [recordView, setRecordView] = useState(saved.recordView || 'active')
  const [businessStatus, setBusinessStatus] = useState(saved.businessStatus || '')
  const [paymentStatus, setPaymentStatus] = useState(saved.paymentStatus || '')
  const [outstandingOnly, setOutstandingOnly] = useState(saved.outstandingOnly === 'true')
  const [debtStatus, setDebtStatus] = useState(saved.debtStatus || '')
  const [saleMode, setSaleMode] = useState(saved.saleMode || '')
  const [paymentMethod, setPaymentMethod] = useState(saved.paymentMethod || '')
  const [createdByUserId, setCreatedByUserId] = useState(saved.createdByUserId || '')
  const [paymentAccountId, setPaymentAccountId] = useState(saved.paymentAccountId || '')
  const [showColumns,setShowColumns] = useState(false)
  const [showFilters, setShowFilters] = useState(false)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)
  const [createType, setCreateType] = useState<'Sale' | 'Repair' | null>(null)
  const [showManagement, setShowManagement] = useState(false)
  const [activeInvoice, setDocument] = useState<{
    id: string
    view: 'edit' | 'progress'

  } | null>(null)

  const queryClient = useQueryClient()

  useEffect(()=>{
    try { localStorage.setItem(storageKey, JSON.stringify({type, serviceTypeId, repairProgress, recordView, businessStatus, paymentStatus, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, quick, range, from, to, hidden:hidden.join(','), outstandingOnly:String(outstandingOnly)})) } catch { /* Storage unavailable */ }
  }, [storageKey,type, serviceTypeId, repairProgress, recordView, businessStatus, paymentStatus, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, quick, range, from, to,hidden,outstandingOnly])
  function choose(key:string, metric=false) {
    if(metric) clearFilters()
    else {
      setType('')
      setRepairProgress('')
      setBusinessStatus('')
      setDebtStatus('')
      setPaymentStatus('')
      setPage(1)
    }
    setQuick(key)
    setRecordView(key==='archived'?'archived':metric?'all':'active')
    setOutstandingOnly(key==='debt')
  }
  const summaryQuery = useQuery({ queryKey: ['sales-summary'], queryFn: () => api.get<SalesSummary>('/api/sales/summary') })
  const serviceTypesQuery = useQuery({ queryKey: ['sales-service-types'], queryFn: () => api.get<ServiceType[]>('/api/sales/service-types') })
  const filterOptionsQuery = useQuery({ queryKey: ['sales-filter-options'], queryFn: () => api.get<SalesFilterOptions>('/api/sales/filter-options') })
  const invoicesQuery = useQuery({
    queryKey: ['sales-invoices', quick,start,end,recordView, deferredSearch, type, serviceTypeId, repairProgress, businessStatus, paymentStatus, outstandingOnly, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, page, pageSize],
    queryFn: () => {
      const params = new URLSearchParams({ recordView, page: String(page), pageSize: String(pageSize) })
      params.set('quick',quick)
      if(start) params.set('from',start)
      if(end) params.set('to',end)
      if (deferredSearch) params.set('search', deferredSearch)
      if (type) params.set('type', type)
      if (serviceTypeId) params.set('serviceTypeId', serviceTypeId)
      if (repairProgress) params.set('repairProgress', repairProgress)
      if (businessStatus) params.set('salesOrderStatus', businessStatus)
      if (paymentStatus) params.set('paymentStatus', paymentStatus)
      if (outstandingOnly) params.set('outstandingOnly', 'true')
      if (debtStatus) params.set('debtStatus', debtStatus)
      if (saleMode) params.set('saleMode', saleMode)
      if (paymentMethod) params.set('paymentMethod', paymentMethod)
      if (createdByUserId) params.set('createdByUserId', createdByUserId)
      if (paymentAccountId) params.set('paymentAccountId', paymentAccountId)
      return api.get<PagedResult<SalesInvoice>>(`/api/sales?${params.toString()}`)
    },
    placeholderData: (previous) => previous,
  })
  const deleteMutation = useMutation({
    mutationFn: (id: string) => api.delete(`/api/sales/${id}`),
    onSuccess: () => {
      setActionId('')
      setDocument(null)
      void queryClient.invalidateQueries({ queryKey: ['sales-invoices'] })
      void queryClient.invalidateQueries({ queryKey: ['sales-summary'] })
      void queryClient.invalidateQueries({ queryKey: ['customer-history'] })
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
    },
  })

  const summary = summaryQuery.data
  const total = invoicesQuery.data?.total ?? 0
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  const firstItem = total === 0 ? 0 : (page - 1) * pageSize + 1
  const lastItem = Math.min(page * pageSize, total)
  const activeFilterCount = [recordView === 'active' ? '' : recordView, type, serviceTypeId, repairProgress, businessStatus, paymentStatus, outstandingOnly ? 'outstanding' : '', debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId].filter(Boolean).length
  const hasFilters = Boolean(range || quick!=='all' || search || activeFilterCount)

  function clearAdvancedFilters() {
    setQuick('all')
    setRange('')
    setFrom('')
    setTo('')
    setType('')
    setServiceTypeId('')
    setRepairProgress('')
    setRecordView('active')
    setBusinessStatus('')
    setPaymentStatus('')
    setOutstandingOnly(false)
    setDebtStatus('')
    setSaleMode('')
    setPaymentMethod('')
    setCreatedByUserId('')
    setPaymentAccountId('')
    setPage(1)
  }

  function clearFilters() {
    setSearch('')
    clearAdvancedFilters()
  }

  const [printing, setPrinting] = useState<{ id: string; mode?: 'bill' | 'a4' } | null>(null)

  function invoiceCreated(id: string, printMode?: 'a4' | 'bill', kind?: 'Sale' | 'Repair') {
    setActionId('')
    setCreateType(null); setCopy('')
    setPage(1)
    if (kind !== 'Repair') queryClient.removeQueries({ queryKey: ['sales-invoice', id] })
    setDocument({ id, view: kind === 'Repair' ? 'edit' : 'progress' })
    if (printMode) setPrinting({ id, mode: printMode })
    refreshList()
  }

  const [actionId, setActionId] = useState('')
  function openInvoice(id: string) {
    setActionId('')
    deleteMutation.reset()
    const row = invoicesQuery.data?.items.find(item => item.id === id)
    if (row?.type === 'Repair' && (!hasPermission('sales.manage') || ['Stopped', 'Cancelled', 'Returned', 'Delivered'].includes(row.repairStatus ?? ''))) {
      inspect(row,'details')
      return
    }
    setDocument({ id, view: hasPermission('sales.manage') ? 'edit' : 'progress' })
  }

  function refreshList() {
    void queryClient.invalidateQueries({ queryKey: ['sales-invoices'] })
    void queryClient.invalidateQueries({ queryKey: ['sales-summary'] })
    void queryClient.invalidateQueries({ queryKey: ['customer-history'] })
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
  }

  function deleteInvoice(invoice: Pick<SalesInvoice, 'id' | 'number'>) {
    if (!window.confirm(`Xác nhận xóa chứng từ ${invoice.number} nhập nhầm?`)) return
    deleteMutation.mutate(invoice.id)
  }

  return <>
    <PageHeader
      eyebrow=""
      title="HÓA ĐƠN"
      description=""
      actions={<>
        {hasPermission('sales.manage') && <button className="secondary-button" onClick={() => setShowManagement(true)}><Settings2 size={18} /> Danh mục bán hàng</button>}
        {hasPermission('sales.manage') && <>
          <button type="button" className="primary-button" onClick={() => setCreateType('Sale')}><Plus size={18} /> Bán hàng</button>
          <button type="button" className="primary-button" onClick={() => setCreateType('Repair')}><Wrench size={18} /> Sửa chữa</button>
        </>}
      </>}
    />

    {(summaryQuery.isError || invoicesQuery.isError || filterOptionsQuery.isError || deleteMutation.isError) && <div className="form-alert">{(summaryQuery.error ?? invoicesQuery.error ?? filterOptionsQuery.error ?? deleteMutation.error)?.message}</div>}

    {receipt && <div role="status" className="pickup-receipt">{receipt}</div>}
    <section className="invoice-metrics">
      {([
        ['done','Giá trị đã xử lý hôm nay',currency.format(summary?.invoiceTotalToday ?? 0),CircleDollarSign],
        ['paid','Đã thu hôm nay',currency.format(summary?.collectedToday ?? 0),Banknote],
        ['debt','Công nợ cần thu',currency.format(summary?.outstanding ?? 0),Clock3],
        ['busy','Máy đang xử lý', (summary?.activeRepairs ?? 0)+' máy',Wrench]
      ] as const).map(([key,title,value,Icon])=><button key={key} aria-pressed={quick===key} onClick={()=>choose(key,true)}>
        <Icon size={21}/><span>{title}<strong>{summary ? value : '…'}</strong></span></button>)}
    </section>

    <section className="panel sales-browser invoice-index">
      <div className="invoice-tabs-quick">{Object.entries(tabs).map(([key,title])=>
        <button key={key} aria-pressed={quick===key} onClick={()=>choose(key)}>{title} <small title="Tổng số phiếu trong nhóm">{counts.data?.[key]}</small></button>)}</div>
      <div className="sales-toolbar">
        <label className="search-box sales-search"><Search size={18} /><input value={search} onChange={(event) => { setSearch(event.target.value); setPage(1) }} placeholder="Tìm mã phiếu, tên, SĐT, sản phẩm…" aria-label="Tìm mã phiếu, tên, SĐT, sản phẩm…" /></label>
        <select aria-label="Ngày lập phiếu" value={range} onChange={e=>{setRange(e.target.value);setPage(1)}}>
          <option value="">Mọi ngày lập</option><option value="today">Hôm nay</option><option value="yesterday">Hôm qua</option><option value="week">7 ngày qua</option><option value="month">Tháng này</option><option value="custom">Tùy chọn</option>
        </select>
        {range==='custom' && <><input type="date" aria-label="Từ ngày" value={from} max={to} onChange={e=>{setFrom(e.target.value);setPage(1)}}/><input type="date" aria-label="Đến ngày" value={to} min={from} onChange={e=>{setTo(e.target.value);setPage(1)}}/></>}
        <button className="secondary-button" onClick={()=>setShowColumns(!showColumns)} aria-expanded={showColumns}><Settings2 size={16}/> Cột</button>
        <button type="button" className={`secondary-button sales-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-controls="sales-filter-panel"><Settings2 size={16} /><span>Bộ lọc</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}<ChevronDown className="sales-filter-toggle-chevron" size={15} /></button>
        {hasFilters && <button type="button" className="secondary-button sales-clear-filters" onClick={clearFilters}><RotateCcw size={15} /> Xóa điều kiện</button>}
        <span className="sales-total"><strong>{invoicesQuery.data?.total ?? 0}</strong> hóa đơn</span>
      </div>
      {range==='custom' && from && to && from>to && <div className="form-alert">Ngày kết thúc phải từ ngày bắt đầu.</div>}
      {showColumns && <div className="invoice-columns">{Object.entries(columns).map(([k,title])=><label key={k}><input type="checkbox" checked={show(k)} onChange={()=>setHidden(show(k)?[...hidden,k]:hidden.filter(v=>v!==k))}/> {title}</label>)}<button onClick={()=>setHidden(['paid','creator','updated'])}>Mặc định</button></div>}
      {showFilters && <div className="sales-filter-panel" id="sales-filter-panel">
        <div className="sales-filter-panel-head">
          <div><strong>Bộ lọc hóa đơn</strong><span>Thu hẹp danh sách theo nghiệp vụ, nguồn tiền và người lập phiếu.</span></div>
          {activeFilterCount > 0 && <button type="button" className="sales-filter-reset" onClick={clearAdvancedFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}
        </div>
        <div className="sales-filter-grid">
          <label className="sales-filter-field"><span>Danh sách phiếu</span><div className="sales-filter"><select value={recordView} onChange={e => { setQuick('all');setRecordView(e.target.value); setPage(1) }}>
            <option value="active">Chưa lưu trữ</option><option value="cancelled">Đã hủy</option><option value="returned">Đã trả hàng</option><option value="archived">Đã lưu trữ</option><option value="all">Tất cả phiếu</option>
          </select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Nghiệp vụ</span><div className="sales-filter"><select value={type} onChange={(event) => { setType(event.target.value); setPage(1) }}><option value="">Tất cả nghiệp vụ</option><option value="Sale">Bán hàng</option><option value="Repair">Sửa chữa</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Loại dịch vụ</span><div className="sales-filter"><select value={serviceTypeId} onChange={(event) => { setServiceTypeId(event.target.value); setPage(1) }}><option value="">Tất cả loại dịch vụ</option>{serviceTypesQuery.data?.filter((item) => item.isActive).map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái xử lý</span><div className="sales-filter"><select value={repairProgress} onChange={(event) => { setRepairProgress(event.target.value); setPage(1) }}><option value="">Tất cả trạng thái xử lý</option><option value="pending">Đang xử lý</option><option value="stopped">Ngừng sửa · Chờ nhận</option><option value="processed">Đã xử lý</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái giao hàng</span><div className="sales-filter"><select value={businessStatus} onChange={(event) => { setBusinessStatus(event.target.value); setPage(1) }}><option value="">Tất cả trạng thái giao hàng</option><option value="Draft">Nháp</option><option value="Confirmed">Đã xác nhận</option><option value="AwaitingDelivery">Chờ giao hàng</option><option value="Delivered">Đã giao hàng</option><option value="Cancelled">Đã hủy</option><option value="Returned">Đã trả hàng</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái thanh toán</span><div className="sales-filter"><select value={paymentStatus} onChange={(event) => { setPaymentStatus(event.target.value); setOutstandingOnly(false); setDebtStatus(''); setPage(1) }}><option value="">Tất cả trạng thái thanh toán</option><option value="Unpaid">Chưa thanh toán</option><option value="PartiallyPaid">Thanh toán một phần</option><option value="Paid">Đã thanh toán đủ</option><option value="Refunded">Đã hoàn tiền</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Tình trạng công nợ</span><div className="sales-filter"><select value={debtStatus} onChange={(event) => { const value = event.target.value; if(quick==='debt')setQuick('all');setDebtStatus(value); setOutstandingOnly(Boolean(value)); setPaymentStatus(''); setPage(1) }}><option value="">Tất cả công nợ</option><option value="overdue">Đã quá hạn</option><option value="upcoming">Sắp đến hạn</option><option value="no-due">Chưa có hạn thanh toán</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Hình thức bán</span><div className="sales-filter"><select value={saleMode} onChange={(event) => { setSaleMode(event.target.value); setPage(1) }}><option value="">Trực tiếp & trả góp</option><option value="direct">Bán trực tiếp</option><option value="installment">Trả góp</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Phương thức tiền</span><div className="sales-filter"><select value={paymentMethod} onChange={(event) => { setPaymentMethod(event.target.value); setPage(1) }}><option value="">Mọi phương thức tiền</option><option value="cash">Có tiền mặt</option><option value="bank">Có chuyển khoản</option><option value="mixed">Tiền mặt + chuyển khoản</option><option value="unallocated">Chưa phân bổ</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Người lập phiếu</span><div className="sales-filter"><select value={createdByUserId} onChange={(event) => { setCreatedByUserId(event.target.value); setPage(1) }}><option value="">Tất cả người lập</option>{filterOptionsQuery.data?.creators.map((creator) => <option key={creator.id} value={creator.id}>{creator.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field sales-filter-field-wide"><span>Tài khoản banking</span><div className="sales-filter banking-filter"><select value={paymentAccountId} onChange={(event) => { setPaymentAccountId(event.target.value); setPage(1) }}><option value="">Tất cả tài khoản banking</option>{filterOptionsQuery.data?.paymentAccounts.map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select><ChevronDown size={15} /></div></label>
        </div>
      </div>}

      <div className="data-table-wrap sales-table-wrap">
        <table className="data-table sales-table">
          <thead><tr>
            <th className="sales-actions-column">Thao tác</th>
            <th>Hóa đơn</th>
            {Object.entries(columns).map(([key,title])=>show(key)&&<th className={'ic-'+key} key={key}>{title}</th>)}
          </tr></thead>
          <tbody>
            {invoicesQuery.isLoading && <tr><td colSpan={13} className="empty-cell">Đang tải hóa đơn…</td></tr>}
            {invoicesQuery.data?.items.map((invoice) => {
              const banking = bankingSummaries(invoice.paymentSources)
              const repair = invoice.type === 'Repair'
              const archived = recordView === 'archived'
              const locked = archived || (repair && ['Delivered', 'Returned', 'Stopped'].includes(invoice.repairStatus ?? ''))
              const closed = repair ? invoice.repairStatus === 'Cancelled' : ['Cancelled', 'Returned'].includes(invoice.salesOrderStatus ?? '')
              const pickup = canPickup(invoice)
              const pending = repair && !locked && !closed
              const dueDate = invoice.expectedReturnAtUtc
              const overdue = pending && dueDate && Date.parse(dueDate)<Date.now() && !invoice.repairReadyCount
              const purpose = invoice.notes || invoice.repairDeviceModel || 'Bán sản phẩm'
              const manage = hasPermission('sales.manage')
              return <tr key={invoice.id} className={`sales-invoice-row ${invoiceRowStatusClass(invoice)}`}>
              <td className="sales-actions-column">
                <button className="icon-button" title={manage?'Chỉnh sửa':'Xem'} onClick={()=>openInvoice(invoice.id)}>{manage?<Pencil size={16}/>:<Eye size={16}/>}</button>
                <button className="icon-button" title="In phiếu" onClick={()=>setPrinting({id:invoice.id})}><Printer size={16}/></button>
                <button className="icon-button" aria-label={'Thao tác khác '+invoice.number} onClick={()=>inspect(invoice,'menu')}><MoreHorizontal size={17}/></button>
                {pickup && <button className="pickup-link" onClick={()=>startPickup(invoice)}>Trả máy</button>}
              </td>
              <td><button className="ic-link" title="Xem nhanh" onClick={()=>inspect(invoice)}>{repair?<Wrench size={14}/>:<FileText size={14}/>} {invoice.number}<small>{formatDateTime(invoice.invoiceDateUtc)}{invoice.isInstallment?' · Trả góp':''}</small></button></td>
              {show('customer')&&<td><button className="ic-link" onClick={()=>inspect(invoice,'customer')}>{invoice.customerName}<small>{invoice.customerPhone}</small></button></td>}
              {show('purpose')&&<td><div className="ic-purpose" title={purpose}>{purpose}</div></td>}
              {show('status')&&<td><button className={'ic-link ic-state '+invoice.repairStatus} title={pickup?'Trả máy và xác nhận thanh toán':'Xem tiến độ'} onClick={()=>pickup?startPickup(invoice):inspect(invoice,'status')}><StatusBadge tone={repair?processingTone(invoice.repairStatus):salesOrderTone(invoice.salesOrderStatus)}>{repair?processingLabel(invoice.repairStatus):salesOrderLabel(invoice.salesOrderStatus)}</StatusBadge></button>
              {pending&&!pickup&&<button className={'ic-date '+(overdue?'late':'')} onClick={()=>inspect(invoice,manage?'date':'view')}><CalendarClock size={13}/>{overdue?'Quá hạn ':''}{dueDate?formatDateTime(dueDate).split(' ')[0]:'Hẹn trả'}</button>}</td>}
              {show('total')&&<td className="ic-total">{currency.format(invoice.totalAmount)}{!show('paid')&&invoice.paidAmount>0&&invoice.outstandingAmount>0&&<small>Đã ghi nhận {currency.format(invoice.paidAmount)}</small>}</td>}
              {show('paid')&&<td className="ic-paid">{currency.format(invoice.paidAmount)}</td>}
              {show('debt')&&<td className="ic-debt">{invoice.outstandingAmount>0?<button className="ic-link late" onClick={()=>pickup?startPickup(invoice):inspect(invoice,'collect')}>{currency.format(invoice.outstandingAmount)}</button>:'—'}</td>}
              {show('method')&&<td><button className="ic-link" title="Chi tiết và điều chỉnh nguồn tiền" onClick={()=>inspect(invoice,'method')}><span className={'payment-method-badge '+paymentMethodTone(invoice.paymentSources)}>{paymentMethodLabel(invoice.paymentSources)}</span><small>{banking.map(x=>x.bankName).join(', ')}</small>{invoice.paymentDueDateUtc&&<small>Hạn {vnDate(new Date(invoice.paymentDueDateUtc))}</small>}</button></td>}
              {show('creator')&&<td>{invoice.createdByName}</td>}
              {show('updated')&&<td>{formatDateTime(invoice.updatedAtUtc)}</td>}
            </tr>})}
            {!invoicesQuery.isLoading && invoicesQuery.data?.items.length === 0 && <tr><td colSpan={13} className="empty-cell"><CreditCard size={22} /> Chưa có hóa đơn phù hợp.</td></tr>}
          </tbody>
        </table>
      </div>
      <div className="pagination-bar">
        <div className="pagination-summary">
          <span>Hiển thị <strong>{firstItem}–{lastItem}</strong> trên <strong>{total.toLocaleString('vi-VN')}</strong></span>
          <label><span>Mỗi trang</span><select value={pageSize} onChange={(event) => { setPageSize(Number(event.target.value)); setPage(1) }}><option value={25}>25</option><option value={50}>50</option><option value={100}>100</option></select></label>
        </div>
        <nav className="pagination" aria-label="Phân trang hóa đơn">
          <button onClick={() => setPage((value) => Math.max(1, value - 1))} disabled={page <= 1} aria-label="Trang trước"><ChevronLeft size={18} /></button>
          {paginationItems(page, pageCount).map((item, index) => item === '…' ? <span key={`ellipsis-${index}`}>…</span> : <button key={item} className={item === page ? 'is-active' : ''} onClick={() => setPage(item)} aria-current={item === page ? 'page' : undefined}>{item}</button>)}
          <button onClick={() => setPage((value) => Math.min(pageCount, value + 1))} disabled={page >= pageCount} aria-label="Trang sau"><ChevronRight size={18} /></button>
        </nav>
      </div>
    </section>

    {printing && <InvoicePrintDialog invoiceId={printing.id} autoPrintMode={printing.mode} onClose={() => setPrinting(null)} />}
    {panel && ['view','collect','status','details','partial'].includes(panel.mode) && <SalesInvoiceDetailsDialog key={panel.row.id} invoiceId={panel.row.id}
      onPickup={canDeliver && panel.mode!=='partial' ? startPickup : undefined}
      drawer={panel.mode} onChanged={refreshList} onClose={()=>setPanel(null)}
      onPrintQuick={()=>{setPrinting({id:panel.row.id});setPanel(null)}}
      onEditQuick={hasPermission('sales.manage')?()=>{openInvoice(panel.row.id);setPanel(null)}:undefined}/>}
    {pickupRow && <RepairPickupDialog invoiceId={pickupRow.id}
      onClose={()=>{setPickupRow(null);refreshList()}}
      onDetails={()=>{setDocument(null);inspect(pickupRow,'partial');setPickupRow(null)}}
      onDone={message=>{setPickupRow(null);setDocument(null);setPanel(null);setReceipt(message);refreshList()}} />}
    {panel && !['view','collect','status','details','partial'].includes(panel.mode) && <dialog className="ic-popup" ref={node=>{if(node&&!node.open)node.showModal()}} onCancel={()=>setPanel(null)}>
      <header><strong>{panel.row.number} · {panel.row.customerName}</strong><button disabled={appointment.isPending} onClick={()=>setPanel(null)}>Đóng</button></header>
      {panel.mode==='menu' && <>
        {canPickup(panel.row) && <button className="pickup-link" onClick={()=>startPickup(panel.row)}>Trả máy</button>}
        {panel.row.paidAmount>0 && hasPermission('sales.manage') && <button onClick={()=>inspect(panel.row,'method')}>Nguồn tiền thanh toán</button>}
        <button onClick={()=>inspect(panel.row,'history')}>Lịch sử thay đổi</button>
        {hasPermission('sales.manage')&&<>
          <button onClick={()=>{setCopy(panel.row.id);setCreateType(panel.row.type);setPanel(null)}}>Nhân bản thành phiếu mới</button>
          {actionName(panel.row,recordView==='archived')&&<button className="late" onClick={()=>{deleteMutation.reset();setActionId(panel.row.id);setPanel(null)}}>{actionName(panel.row,recordView==='archived')}</button>}
        </>}
      </>}
      {panel.mode==='history' && <>
        <p>Lập phiếu · {formatDateTime(panel.row.invoiceDateUtc)} · {panel.row.createdByName}</p>
        {activity.isLoading && 'Đang tải…'}
        {activity.error?.message}
        {activity.data && [
          ...activity.data.changes.map(c=>({time:c.changedAtUtc,text:[salesOrderLabel(c.toStatus),c.reason].filter(Boolean).join(' · ')})),
          ...activity.data.events.map(e=>{
            let text = 'Lưu trữ'
            if(e.action==='PaymentSource'){
              text='Điều chỉnh nguồn tiền'
              try {
                const v=JSON.parse(e.changesJson || '{}')
                text+=' · '+currency.format(v.amount)+' · '+v.from+' → '+v.to+' · '+v.reason
              } catch { /* Keep event label */ }
            }
            if(e.action==='Appointment'){
              text='Đổi hẹn trả'
              try { const v=JSON.parse(e.changesJson || '{}'); if(v.due) text+=' · '+(v.previous?formatDateTime(v.previous)+' → ':'')+formatDateTime(v.due) } catch { /* Keep event label */ }
            }
            return {time:e.occurredAtUtc,text}
          })
        ].sort((a,b)=>Date.parse(b.time)-Date.parse(a.time)).map((event,i)=><p key={i}>{formatDateTime(event.time)} · {event.text}</p>)}
        <button onClick={()=>inspect(panel.row,'details')}>Tiến độ và lịch sử thanh toán</button>
      </>}
      {panel.mode==='method' && <>
        <p>{paymentMethodLabel(panel.row.paymentSources)} · Đã ghi nhận {currency.format(panel.row.paidAmount)}</p>
        {bankingSummaries(panel.row.paymentSources).map(b=><p key={b.key}>{b.bankName} · {b.name} {maskAccountNumber(b.accountNumber || '')} · {currency.format(b.amount)}</p>)}
        {hasPermission('sales.manage') && panel.row.paidAmount>0 && <SourceChange key={panel.row.id} id={panel.row.id} done={()=>{
          void queryClient.invalidateQueries({queryKey:['sales-invoice',panel.row.id]})
          refreshList()
          setPanel(null)
          setReceipt('Đã điều chỉnh nguồn tiền · '+panel.row.number)
        }} />}
        <button onClick={()=>inspect(panel.row,'details')}>Chi tiết thanh toán</button>
      </>}
      {panel.mode==='date'&&<form onSubmit={e=>{e.preventDefault();if(confirm('Cập nhật lịch hẹn cho tất cả máy trên phiếu '+panel.row.number+'?'))appointment.mutate(panel.row)}}>
        <label>Hẹn trả máy · Giờ Việt Nam <input type="datetime-local" required value={due} onChange={e=>setDue(e.target.value)}/></label>
        {appointment.error&&<p role="alert">{appointment.error.message}</p>}
        <button className="primary-button" disabled={appointment.isPending}>Lưu ngày hẹn</button>
      </form>}
      {panel.mode==='customer'&&<>
        <p>{panel.row.customerPhone} · Tổng mua {currency.format(panel.row.customerTotalSpent)}</p>
        {!customer?'Chưa liên kết khách hàng':history.isLoading?'Đang tải…':history.error?.message}
        {customer&&history.data?.items.map(row=><button key={row.id} onClick={()=>inspect(row)}>{row.number} · {formatDateTime(row.invoiceDateUtc)} · {currency.format(row.totalAmount)}</button>)}
        {historyPage>1&&<button onClick={()=>setHistoryPage(historyPage-1)}>Trang trước</button>}
        {historyPage*10<(history.data?.total??0)&&<button onClick={()=>setHistoryPage(historyPage+1)}>Trang sau</button>}
      </>}
    </dialog>}
    {createType && <SalesInvoiceDialog copyFrom={copy} initialType={createType} onClose={() => {setCreateType(null); setCopy('')}} onCreated={invoiceCreated} />}
    {showManagement && <SalesManagementDialog onClose={() => setShowManagement(false)} />}
    {activeInvoice?.view === 'edit' && <SalesInvoiceDialog invoiceId={activeInvoice.id}
      showActions={false} deleteError={deleteMutation.error?.message}
      deleting={deleteMutation.isPending} onDelete={hasPermission('sales.manage') ? deleteInvoice : undefined} onPrint={() => setPrinting({ id: activeInvoice.id })}
      onPickup={canDeliver ? startPickup : undefined}
      onOverview={row=>{
        if(row?.type==='Repair'){ setDocument(null); inspect(row,'details') }
        else setDocument({ id: activeInvoice.id, view: 'progress' })
      }}
      onClose={() => setDocument(null)} onCreated={invoiceCreated} />}
    {actionId && <SalesInvoiceDetailsDialog compact invoiceId={actionId}
      deleting={deleteMutation.isPending}
      onClose={() => { setActionId(''); deleteMutation.reset() }} onChanged={refreshList}
      onDelete={deleteInvoice} deleteError={deleteMutation.error?.message} />}
    {activeInvoice?.view === 'progress' && <SalesInvoiceDetailsDialog invoiceId={activeInvoice.id}

      onEdit={hasPermission('sales.manage') ? () => setDocument({ id: activeInvoice.id, view: 'edit' }) : undefined}
      deleteError={deleteMutation.error?.message}
      onDelete={hasPermission('sales.manage') && !deleteMutation.isPending ? deleteInvoice : undefined}
      onClose={() => { setActionId(''); setDocument(null) }} onChanged={refreshList} />}
  </>
}

function invoiceRowStatusClass(invoice: SalesInvoice) {
  if (invoice.type === 'Sale') {
    if (invoice.salesOrderStatus === 'Delivered') return 'sale-is-delivered'
    if (invoice.salesOrderStatus === 'Cancelled' || invoice.salesOrderStatus === 'Returned') return 'repair-is-cancelled'
    return 'repair-is-pending'
  }
  if (invoice.repairStatus === 'Delivered' || invoice.repairStatus === 'Returned') return 'repair-is-returned'
  if (invoice.repairStatus === 'RepairCompleted' || invoice.repairStatus === 'AwaitingPickup' || invoice.repairStatus === 'ReadyForReturn') return 'repair-is-ready'
  if (invoice.repairStatus === 'Cancelled') return 'repair-is-cancelled'
  return 'repair-is-pending'
}

function salesOrderLabel(status?: SalesOrderStatus) {
  if (status === 'Draft') return 'Nháp'
  if (status === 'Confirmed') return 'Đã xác nhận'
  if (status === 'AwaitingDelivery') return 'Chờ giao hàng'
  if (status === 'Delivered') return 'Đã giao hàng'
  if (status === 'Cancelled') return 'Đã hủy'
  if (status === 'Returned') return 'Đã trả hàng'
  return 'Dữ liệu cũ'
}

function salesOrderTone(status?: SalesOrderStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'Delivered') return 'success'
  if (status === 'Cancelled' || status === 'Returned') return 'danger'
  if (status === 'Confirmed' || status === 'AwaitingDelivery') return 'warning'
  return 'neutral'
}

function processingLabel(status: RepairStatus | undefined) {
  if (status === 'Stopped') return 'Ngừng sửa · Chờ nhận'
  if (status === 'Received') return 'Đã tiếp nhận'
  if (status === 'Diagnosing') return 'Đang chẩn đoán'
  if (status === 'Quoted' || status === 'AwaitingCustomerApproval') return 'Chờ duyệt báo giá'
  if (status === 'Repairing' || status === 'InProgress') return 'Đang sửa chữa'
  if (status === 'AwaitingParts') return 'Chờ linh kiện'
  if (status === 'RepairCompleted') return 'Chờ xác nhận hoàn tất'
  if (status === 'AwaitingPickup' || status === 'ReadyForReturn') return 'Sửa xong · Chờ nhận'
  if (status === 'Delivered' || status === 'Returned') return 'Đã trả máy'
  if (status === 'Cancelled') return 'Đã hủy'
  return 'Chưa xác định'
}

function processingTone(status?: RepairStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'Delivered' || status === 'Returned' || status === 'AwaitingPickup' || status === 'ReadyForReturn' || status === 'RepairCompleted') return 'success'
  if (status === 'Cancelled') return 'danger'
  if (status) return 'warning'
  return 'neutral'
}

function paymentMethodLabel(sources: SalesPaymentSource[]) {
  const hasCash = sources.some((source) => source.method === 'Cash')
  const hasBank = sources.some((source) => source.method === 'BankTransfer')
  if (hasCash && hasBank) return 'Tiền mặt + chuyển khoản'
  if (hasCash) return 'Tiền mặt'
  if (hasBank) return 'Chuyển khoản'
  return 'Chưa phân bổ'
}

function paymentMethodTone(sources: SalesPaymentSource[]) {
  const hasCash = sources.some((source) => source.method === 'Cash')
  const hasBank = sources.some((source) => source.method === 'BankTransfer')
  if (hasCash && hasBank) return 'mixed'
  if (hasCash) return 'cash'
  if (hasBank) return 'bank'
  return 'empty'
}

function bankingSummaries(sources: SalesPaymentSource[]) {
  const summaries = new Map<string, { key: string; name: string; bankName: string; accountNumber?: string; amount: number }>()
  for (const source of sources.filter((item) => item.method === 'BankTransfer')) {
    const key = source.paymentAccountId || `${source.bankName || 'bank'}:${source.accountNumber || source.paymentAccountName || 'unknown'}`
    const current = summaries.get(key)
    if (current) {
      current.amount += source.amount
      continue
    }
    summaries.set(key, {
      key,
      name: source.paymentAccountName || 'Chưa chọn tài khoản',
      bankName: source.bankName || 'Banking',
      accountNumber: source.accountNumber,
      amount: source.amount,
    })
  }
  return [...summaries.values()]
}

function maskAccountNumber(value: string) {
  const compact = value.replace(/\s+/g, '')
  return compact.length <= 6 ? compact : `•••• ${compact.slice(-6)}`
}

function formatDateTime(value: string) {
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${pad(date.getDate())}/${pad(date.getMonth() + 1)}/${date.getFullYear()} ${pad(date.getHours())}:${pad(date.getMinutes())}`
}

function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  if (current <= 4) return [1, 2, 3, 4, 5, '…', total]
  if (current >= total - 3) return [1, '…', total - 4, total - 3, total - 2, total - 1, total]
  return [1, '…', current - 1, current, current + 1, '…', total]
}


function SourceChange({id,done}:{id:string,done:()=>void}) {
  const [open,setOpen]=useState(false)
  const [payment,setPayment]=useState('')
  const [account,setAccount]=useState('')
  const [reason,setReason]=useState('')
  const path='/api/sales/'+id+'/sources'
  const {data,isLoading,isError}=useQuery({
    queryKey:['sales-invoices','sources',id],enabled:open,
    queryFn:()=>api.get<{
      receipts:{id:string,amount:number,paidAtUtc:string,financialAccountId:string,name:string}[]
      accounts:{id:string,name:string,bankName:string,accountNumber:string,cash:boolean}[]
    }>(path)
  })
  const receipts=data?.receipts ?? []
  const current=receipts.find(x=>x.id===payment) ?? (receipts.length===1 && !payment ? receipts[0] : undefined)
  const targets=data?.accounts.filter(x=>x.id!==current?.financialAccountId)
  const change=useMutation({
    mutationFn:()=>api.post(path,{paymentId:current?.id,accountId:account,reason:reason.trim(),key:crypto.randomUUID()}),
    onSuccess:done
  })
  if(!open) return <button className="pickup-link" onClick={()=>setOpen(true)}>Điều chỉnh nguồn tiền</button>
  if(isLoading) return <p>Đang tải khoản thu…</p>
  if(isError) return <p role="alert">Không tải được khoản thu.</p>
  if(!receipts.length) return <p>Không có khoản thu đủ điều kiện. Nhân viên chỉ được sửa khoản mình thu trong ngày.</p>
  return <form onSubmit={e=>{e.preventDefault();if(!change.isPending)change.mutate()}}>
    <strong>Điều chỉnh nguồn tiền</strong>
    <label>Khoản thu
      <select required disabled={change.isPending} value={current?.id ?? ''} onChange={e=>{setPayment(e.target.value);setAccount('')}}>
        <option value="">Chọn khoản thu</option>
        {receipts.map(x=><option key={x.id} value={x.id}>{formatDateTime(x.paidAtUtc)} · {x.name} · {currency.format(x.amount)}</option>)}
      </select>
    </label>
    <label>Nguồn tiền đúng
      <select required disabled={!current || change.isPending} value={account} onChange={e=>setAccount(e.target.value)}>
        <option value="">Chọn quỹ tiền mặt hoặc tài khoản nhận</option>
        {targets?.map(x=><option key={x.id} value={x.id}>{x.cash?'Tiền mặt':x.bankName+' '+maskAccountNumber(x.accountNumber || '')} · {x.name}</option>)}
      </select>
    </label>
    <label>Lý do điều chỉnh
      <input required maxLength={500} disabled={change.isPending} placeholder="Ví dụ: Khách chuyển khoản, nhập nhầm tiền mặt" value={reason} onChange={e=>setReason(e.target.value)}/>
    </label>
    {change.error && <p role="alert">{change.error.message}</p>}
    <button className="primary-button" disabled={change.isPending || !current || !targets?.some(x=>x.id===account) || !reason.trim()}>
      {change.isPending?'Đang lưu…':'Xác nhận điều chỉnh'}
    </button>
  </form>
}
