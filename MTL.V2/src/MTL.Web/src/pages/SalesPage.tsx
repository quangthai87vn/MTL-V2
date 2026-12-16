import { MobileLayout, useMobileLaunch, usePhoneLayout } from '../mobile/layout'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { InvoiceCards, InvoicePreview } from '../mobile/Orders'
import { invoiceListParams, searchTerm } from '../mobile/search'
import { invoiceAction, salePermissions } from '../mobile/invoiceAction'
import { PhoneSummary } from '../components/PhoneSummary'
import type { PickupDraft } from '../lib/pickupTime'
import { processingLabel, salesOrderLabel } from '../lib/invoiceStatus'
import { ZaloOrder } from '../components/ZaloOrder'
import { useResultMotion } from '../lib/useResultMotion'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { invoiceSearch, withInvoicePeriod } from '../lib/invoiceSearch'
import { currency, formatDateTime } from '../lib/displayFormat'
import { MoneyInput } from '../components/InvoiceMoneyInput'
import { PaymentHistory } from '../components/PaymentHistory'
import type { SalesInvoiceDetails } from '../types'
import type { CustomerLookup } from '../types'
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
  Settings2, Columns3, X,
  Wrench,
} from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useContext, useState, useEffect } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { FilterSheet, PageHeader } from '../components/PageHeader'
import { RepairPickupDialog, awaitsPickup } from '../components/RepairPickupDialog'
import { SalesInvoiceDetailsDialog } from '../components/SalesInvoiceDetailsDialog'
import type { PrintMode } from '../components/StorePrint'
import { InvoicePrintDialog } from '../components/InvoicePrintDialog'
import { SalesInvoiceDialog } from '../components/SalesInvoiceDialog'
import { SalesManagementDialog } from '../components/SalesManagementDialog'
import { StatusBadge } from '../components/StatusBadge'
import { api } from '../lib/api'
import type { PagedResult, RepairStatus, SalesFilterOptions, SalesInvoice, SalesOrderStatus, SalesPaymentSource, SalesSummary, ServiceType } from '../types'


const invoiceRanges: Record<string,string> = { today:'Hôm nay', yesterday:'Hôm qua', week:'7 ngày qua', month:'Tháng này', custom:'Tùy chọn' }
const tabs = { all:'Tất cả', sale:'Bán hàng', repair:'Sửa chữa', received:'Tiếp nhận', working:'Đang sửa', pickup:'Chờ nhận', completed:'Đã hoàn thành', late:'Quá hạn', debt:'Còn nợ', closed:'Hủy / Trả hàng', archived:'Lưu trữ' }
const desktopWidths:Record<string,number>={customer:203,completed:145,picked:145,status:224,total:132,paid:132,debt:128,method:156,creator:132,updated:146}
const columns = {customer:'Khách hàng', purpose:'Nội dung', status:'Trạng thái', completed:'Hoàn thành sửa', picked:'Khách nhận máy', total:'Tổng tiền', paid:'Đã ghi nhận', debt:'Còn nợ', method:'Thanh toán', creator:'Người lập', updated:'Cập nhật'}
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
  if(archived || locked || (repair && invoice.repairReturnedCount > 0)) return ''
  return closed ? 'Lưu trữ phiếu' : repair ? 'Ngừng sửa hoặc hủy phiếu' : invoice.salesOrderStatus === 'Delivered' ? 'Trả hàng và hoàn tiền' : 'Hủy hoặc xóa đơn'
}

export function SalesPage() {
  const phone = usePhoneLayout()
  const tablet = useContext(MobileLayout)==='tablet'
  const { user, hasPermission } = useAuth()
  const storageKey = (phone ? 'pwa-invoices:' : 'invoice-list-v2:') + user?.companyId+':'+user?.id
  const reportInvoice = new URLSearchParams(window.location.search).get('invoice')
  const [saved] = useState<Record<string,string>>(() => {
    if(reportInvoice) return {search:reportInvoice,recordView:'all'} as Record<string,string>
    try { return JSON.parse(localStorage.getItem(storageKey) || '{}') || {} } catch { return {} }
  })
  const [small,setSmall]=useState(()=>window.innerWidth<1680)
  const [narrow,setNarrow]=useState(()=>window.innerWidth<768)
  useEffect(()=>{
    function resize(){setSmall(window.innerWidth<1680);setNarrow(window.innerWidth<768)}
    window.addEventListener('resize',resize)
    return ()=>window.removeEventListener('resize',resize)
  },[])
  const [compact,setCompact]=useState(saved.compact!=='false')
  const widths:Record<string,number>=!small ? desktopWidths : compact
    ? {customer:122,completed:80,picked:80,status:130,total:98,paid:98,debt:98,method:88,creator:100,updated:96}
    : {customer:155,completed:123,picked:123,status:180,total:120,paid:120,debt:120,method:116,creator:112,updated:120}
  const [sort,setSort]=useState(saved.sort || (phone ? 'date' : 'updated'))
  const [asc,setAsc]=useState(saved.asc==='true')
  const [preset,setPreset]=useState<CustomerLookup>()
  const [historyFilter,setHistoryFilter]=useState('all')
  const [now,setNow]=useState(Date.now)
  useEffect(()=>{
    const tick=setInterval(()=>setNow(Date.now()),60000)
    function focus(e:KeyboardEvent){
      if(e.key!=='/' || e.altKey || e.ctrlKey || e.metaKey || document.querySelector('dialog[open],.modal-backdrop,[role=dialog]') ||
          (e.target instanceof HTMLElement && e.target.closest('input,textarea,select,[contenteditable]')))return
      e.preventDefault()
      document.querySelector<HTMLInputElement>('.invoice-index .sales-search input, .phone-page-head input')?.select()
    }
    window.addEventListener('keydown',focus)
    return ()=>{clearInterval(tick);window.removeEventListener('keydown',focus)}
  },[])
  function heading(key:string,label:string){
    return <button className="sort-invoice" onClick={()=>{setAsc(sort===key?!asc:false);setSort(key);setPage(1)}}>
      {label} <span aria-hidden>{sort===key?(asc?'↑':'↓'):'↕'}</span></button>
  }
  const [hidden,setHidden] = useState((saved.hidden ?? 'paid,creator,updated').split(',').filter(Boolean))
  const [quick,setQuick] = useState(['sale','repair','debt'].includes(saved.quick ?? '') ? 'all' : saved.quick || 'all')
  const [tableOnPhone,setTableOnPhone] = useState(saved.tableOnPhone === 'true')
  const show = (key:string) => narrow && !tableOnPhone
    ? ['customer','status','picked','total','debt','method','purpose'].includes(key)
    : !hidden.includes(key)
  const [range,setRange] = useState(saved.range || '')
  const [from,setFrom] = useState(saved.from || '')
  const [to,setTo] = useState(saved.to || '')
  const [panel,setPanel] = useState<{row:SalesInvoice, mode:string} | null>(null)
  const [copy,setCopy] = useState('')
  const [pickupRow,setPickupRow] = useState<SalesInvoice | null>(null)
  const canDeliver = hasPermission('sales.manage') || hasPermission('repair.orders.deliver')
  function canPickup(row:SalesInvoice) {
    return row.type==='Repair' && recordView!=='archived' && (row.repairReadyCount > 0 || awaitsPickup(row.repairStatus)) && canDeliver
  }
  function startPickup(row:SalesInvoice) {
    if (panel?.mode==='menu') setPanel(null)
    setPickupRow(row)
  }
  const [partialTime,setPartialTime]=useState<PickupDraft>()
  const [receipt,setReceipt] = useState('')
  useEffect(()=>{
    if (!receipt) return
    const timer = window.setTimeout(()=>setReceipt(''),4000)
    return ()=>window.clearTimeout(timer)
  },[receipt])
  const [historyPage,setHistoryPage] = useState(1)
  const customer = panel?.mode === 'customer' ? panel.row.customerId : undefined
  const history = useQuery({queryKey:['sales-invoices','customer',customer,historyPage,historyFilter],enabled:!!customer,
    queryFn:()=>api.get<PagedResult<SalesInvoice>>(`/api/sales?customerId=${customer}&recordView=all&quick=${historyFilter}&outstandingOnly=${historyFilter==="debt"}&pageSize=10&page=${historyPage}`)})
  const profile=useQuery({queryKey:['customer-history',customer],enabled:!!customer && hasPermission('sales.manage'),
    queryFn:()=>api.get<CustomerLookup>('/api/customers/lookup?customerId='+customer+'&phone='+encodeURIComponent(panel?.row.customerPhone??''))})
  const balance=useQuery({queryKey:['sales-invoices','balance',customer],enabled:!!customer,
    queryFn:()=>api.get<{count:number,debt:number}>('/api/sales/customer/'+customer+'/balance')})
  const counts = useQuery({queryKey:['sales-summary','counts'],queryFn:()=>api.get<Record<string,number>>('/api/sales/quick-counts')})
  const activityId = panel?.mode==='history' ? panel.row.id : undefined
  const activity = useQuery({
    queryKey:['sales-invoices','activity',activityId],enabled:!!activityId,
    queryFn:()=>api.get<{
      changes:{changedAtUtc:string,fromStatus?:SalesOrderStatus,toStatus:SalesOrderStatus,reason?:string,actor:string}[],
      steps:{changedAtUtc:string,fromStatus?:RepairStatus,toStatus:RepairStatus,reason?:string,actor:string,model:string}[],
      events:InvoiceEvent[]
    }>(`/api/sales/${activityId}/activity`)
  })
  const [due,setDue] = useState('')
  const appointment = useMutation({
    mutationFn:(row:SalesInvoice)=>api.put('/api/sales/'+row.id+'/appointment',{due:new Date(due+':00+07:00').toISOString(),updated:row.updatedAtUtc}),
    onSuccess:(_,row)=>{ void queryClient.invalidateQueries({queryKey:['sales-invoice',row.id]}); refreshList();setPanel(null) }
  })
  function inspect(row:SalesInvoice, mode='view') {
    setHistoryPage(1)
    setHistoryFilter("all")
    appointment.reset()
    if(mode==='date') setDue(new Date(new Date(row.expectedReturnAtUtc || now).getTime()+7*3600000).toISOString().slice(0,16))
    setPanel({row,mode})
  }
  const [search, setSearch] = useState(saved.search||'')
  const deferredSearch = useDebouncedSearch(search.trim())
  const lookup = withInvoicePeriod(invoiceSearch(deferredSearch), ...period(range, from, to))
  const { from: start, to: end } = lookup
  const [type, setType] = useState(saved.type || (saved.quick==='sale'?'Sale':saved.quick==='repair'?'Repair':''))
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
  const [pageSize, setPageSize] = useState(Number(saved.pageSize)||25)
  const launch = useMobileLaunch()
  const [preview, setPreview] = useState<{ id: string; row?: SalesInvoice } | null>(
    launch && 'invoice' in launch ? { id: launch.invoice } : null)
  const [createType, setCreateType] = useState<'Sale' | 'Repair' | null>(
    launch && 'create' in launch && (launch.create === 'Sale' || launch.create === 'Repair') && hasPermission('sales.manage')
      ? launch.create : null)
  const [showManagement, setShowManagement] = useState(false)
  const [activeInvoice, setDocument] = useState<{
    id: string
    view: 'edit' | 'progress'

  } | null>(null)

  const queryClient = useQueryClient()

  useEffect(()=>{
    if(reportInvoice)return
    try { localStorage.setItem(storageKey, JSON.stringify({tableOnPhone:String(tableOnPhone),pageSize:String(pageSize),search,compact:String(compact),sort,asc:String(asc),type, serviceTypeId, repairProgress, recordView, businessStatus, paymentStatus, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, quick, range, from, to, hidden:hidden.join(','), outstandingOnly:String(outstandingOnly)})) } catch { /* Storage unavailable */ }
  }, [reportInvoice,storageKey,tableOnPhone,pageSize,search,compact,sort,asc,type, serviceTypeId, repairProgress, recordView, businessStatus, paymentStatus, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, quick, range, from, to,hidden,outstandingOnly])
  function choose(key:string, metric=false) {
    setPage(1)
    if(metric) {
      clearFilters()
      setQuick(key==='debt'?'all':key)
      setOutstandingOnly(key==='debt')
      return
    }
    setRecordView('active')
    if(key==='debt') {
      if(['closed','archived'].includes(quick)) setQuick('all')
      setOutstandingOnly(!outstandingOnly)
      setPaymentStatus('')
      setDebtStatus('')
      return
    }
    if (key===quick || key==='all') { setQuick('all'); return }
    if (['received','working','pickup','late'].includes(key)) { if(type==='Sale') setType(''); setSaleMode('') }
    if (key==='closed'||key==='archived') {
      setOutstandingOnly(false)
      setDebtStatus('')
      setPaymentStatus('')
    }
    setRepairProgress('')
    setBusinessStatus('')
    setQuick(key)
    if(key==='archived') setRecordView('archived')
  }
  function selectType(value:string) {
    if (phone) window.scrollTo(0, 0)
    setType(value)
    if (value==='Sale' || (phone && !value)) {
      setRepairProgress('')
      setServiceTypeId('')
      if(['received','working','pickup','late','busy'].includes(quick)) setQuick('all')
    }
    if(value==='Repair' || (phone && !value)) { setBusinessStatus(''); setSaleMode('') }
    setPage(1)
  }
  const summaryQuery = useQuery({ queryKey: ['sales-summary'], queryFn: () => api.get<SalesSummary>('/api/sales/summary') })
  const serviceTypesQuery = useQuery({ queryKey: ['sales-service-types'], queryFn: () => api.get<ServiceType[]>('/api/sales/service-types') })
  const filterOptionsQuery = useQuery({ queryKey: ['sales-filter-options'], queryFn: () => api.get<SalesFilterOptions>('/api/sales/filter-options') })
  const waitingForSearch = search.trim() !== deferredSearch
  const invoicesQuery = useQuery({
    queryKey: ['sales-invoices', phone, sort,asc,quick,start,end,recordView, deferredSearch, type, serviceTypeId, repairProgress, businessStatus, paymentStatus, outstandingOnly, debtStatus, saleMode, paymentMethod, createdByUserId, paymentAccountId, page, pageSize],
    enabled: !waitingForSearch && !lookup.error,
    queryFn: ({ signal }) => {
      const params = invoiceListParams({
        recordView, page, pageSize, sort, asc, from: start, to: end, type,
        term: phone ? searchTerm(lookup.term) : lookup.term,
      })
      params.set('quick',quick)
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
      return api.get<PagedResult<SalesInvoice> & {totals?: {totalAmount:number;paidAmount:number;outstandingAmount:number}}>(`/api/sales?${params.toString()}`, signal)
    },
  })
  useEffect(()=>{
    const wrap=document.querySelector('.invoice-index .sales-table-wrap')
    if(wrap)wrap.scrollTop=0
    if(phone) window.scrollTo(0, 0)
  },[phone,page,pageSize,quick,sort,asc,range,deferredSearch])
  const deleteMutation = useMutation({
    mutationFn: ({id, key}: {id: string; key: string}) => api.delete(`/api/sales/${id}`, {idempotencyKey: key}),
    onSuccess: (_, {id}) => {
      setActionId('')
      setDocument(null)
      void queryClient.invalidateQueries({ queryKey: ['sales-invoice', id] })
      refreshList()
    },
  })

  const resultsRef = useResultMotion(invoicesQuery.dataUpdatedAt)
  const summary = summaryQuery.data
  const loadingList = waitingForSearch || invoicesQuery.isLoading
  const invoices = waitingForSearch || lookup.error ? undefined : invoicesQuery.data
  const totals = invoices?.totals
  if (small && compact && invoices?.items.some(row=>Math.max(row.totalAmount,row.paidAmount,row.outstandingAmount)>=1_000_000_000)) {
    widths.total=widths.paid=widths.debt=120
  }
  const groups = counts.data
  const machineBreakdown = groups && [
    groups.receivedMachines && groups.receivedMachines+' tiếp nhận',
    groups.workingMachines && groups.workingMachines+' đang sửa',
    groups.waitingMachines && groups.waitingMachines+' chờ nhận'
  ].filter(Boolean).join(' · ')
  const total = invoices?.total ?? 0
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  const firstItem = total === 0 ? 0 : (page - 1) * pageSize + 1
  const lastItem = Math.min(page * pageSize, total)
  const filters = [
    {value: phone ? range : '', label: range === 'custom' ? [from,to].filter(Boolean).join(' – ') || 'Tùy chọn' : invoiceRanges[range],
      clear: () => { setRange(''); setFrom(''); setTo('') }},
    {value: waitingForSearch ? '' : lookup.label ?? '', label: lookup.label, clear: () => setSearch(lookup.term)},
    {value:recordView==='active'?'':recordView, label:({all:'Mọi phiếu',archived:'Lưu trữ',cancelled:'Đã hủy',returned:'Đã trả hàng'} as Record<string,string>)[recordView], clear:()=>{setRecordView('active');setQuick('all')}},
    {value:serviceTypeId,label:serviceTypesQuery.data?.find(s=>s.id===serviceTypeId)?.name || 'Loại dịch vụ',clear:()=>setServiceTypeId('')},
    {value:repairProgress,label:({pending:'Đang xử lý',stopped:'Ngừng sửa',processed:'Đã xử lý'} as Record<string,string>)[repairProgress],clear:()=>setRepairProgress('')},
    {value:businessStatus,label:salesOrderLabel(businessStatus as SalesOrderStatus),clear:()=>setBusinessStatus('')},
    {value:paymentStatus,label:({Paid:'Đã thanh toán',Unpaid:'Chưa thanh toán',PartiallyPaid:'Thu một phần',Refunded:'Đã hoàn tiền'} as Record<string,string>)[paymentStatus],clear:()=>setPaymentStatus('')},
    {value:debtStatus,label:({overdue:'Nợ quá hạn',upcoming:'Nợ sắp đến hạn','no-due':'Nợ chưa có hạn'} as Record<string,string>)[debtStatus],clear:()=>{setDebtStatus('');setOutstandingOnly(false)}},
    {value:saleMode,label:saleMode==='direct'?'Trực tiếp':'Trả góp',clear:()=>setSaleMode('')},
    {value:paymentMethod,label:({cash:'Tiền mặt',bank:'Chuyển khoản',mixed:'Kết hợp',unallocated:'Chưa phân bổ'} as Record<string,string>)[paymentMethod],clear:()=>setPaymentMethod('')},
    {value:createdByUserId,label:filterOptionsQuery.data?.creators.find(c=>c.id===createdByUserId)?.name || 'Người lập',clear:()=>setCreatedByUserId('')},
    {value:paymentAccountId,label:filterOptionsQuery.data?.paymentAccounts.find(a=>a.id===paymentAccountId)?.name || 'Tài khoản',clear:()=>setPaymentAccountId('')},
  ].filter(filter=>filter.value)
  const activeFilterCount = filters.length
  const hasFilters = Boolean(type || outstandingOnly || range || quick!=='all' || search || activeFilterCount)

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

  const [printing, setPrinting] = useState<{ id: string; mode?: PrintMode } | null>(null)

  function invoiceCreated(id: string, printMode?: PrintMode, kind?: 'Sale' | 'Repair', intakeAction?: 'view' | 'close') {
    setActionId('')
    setCreateType(null); setCopy('')
    setPreset(undefined)
    if (kind !== 'Repair' && !intakeAction) queryClient.removeQueries({ queryKey: ['sales-invoice', id] })
    setDocument(kind === 'Repair' && !intakeAction ? {id,view:'edit'} : null)
    if (intakeAction === 'view') setPreview({id})
    if(kind==='Sale' && !intakeAction) setReceipt('Đã lưu hóa đơn bán hàng')
    if (printMode) setPrinting({ id, mode: printMode })
    refreshList()
  }

  const [actionId, setActionId] = useState('')
  const isAdministrator = user?.roles.includes('Administrator') ?? false
  const canManageInvoices = isAdministrator || hasPermission('sales.manage')
  function canEditInvoice(row: SalesInvoice) {
    if(isAdministrator)return true
    return canManageInvoices && recordView !== 'archived' && (row.type === 'Repair'
      ? !['Stopped', 'Cancelled'].includes(row.repairStatus ?? '')
      : !['Cancelled', 'Returned'].includes(row.salesOrderStatus ?? ''))
  }
  function openInvoice(row: SalesInvoice) {
    setActionId('')
    deleteMutation.reset()
    setDocument({ id: row.id, view: canEditInvoice(row) ? 'edit' : 'progress' })
  }

  function refreshList() {
    void queryClient.invalidateQueries({ queryKey: ['sales-invoices'] })
    void queryClient.invalidateQueries({ queryKey: ['sales-summary'] })
    void queryClient.invalidateQueries({ queryKey: ['customer-history'] })
    void queryClient.invalidateQueries({ queryKey: ['customers'] })
  }

  const columnOptions = showColumns && <div className="invoice-columns">
        <div role="group" aria-label="Bộ cột"><strong>Bộ cột</strong>
          <button onClick={()=>setHidden(['completed','creator','updated'])}>Bán hàng</button>
          <button onClick={()=>setHidden(['creator','updated'])}>Sửa chữa</button>
          <button onClick={()=>setHidden(['completed','creator','purpose'])}>Thu nợ</button>
          <button onClick={()=>setHidden(['paid','creator','updated'])}>Mặc định</button>
        </div>
        {Object.entries(columns).map(([k,title])=><label key={k}><input type="checkbox" checked={show(k)} onChange={()=>setHidden(show(k)?[...hidden,k]:hidden.filter(v=>v!==k))}/> {title}</label>)}
      </div>
  const catalogButton = hasPermission('sales.manage') && <button className="secondary-button sales-catalog" title="Danh mục bán hàng" aria-label="Danh mục bán hàng" onClick={() => { if (phone) setShowFilters(false); setShowManagement(true) }}><Settings2 size={18} /> <span>Danh mục bán hàng</span></button>
  const toolbarOptions = <>
    {!phone && <button className="secondary-button phone-layout" aria-pressed={tableOnPhone} onClick={()=>setTableOnPhone(!tableOnPhone)}>{tableOnPhone?'Xem thẻ':'Xem bảng'}</button>}
    {!phone && <button className="secondary-button table-density" aria-pressed={compact} onClick={()=>setCompact(!compact)}>{compact?'Gọn':'Tiêu chuẩn'}</button>}
    <select aria-label="Ngày lập phiếu"  value={range} onChange={e=>{setRange(e.target.value);setPage(1)}}>
      <option value="">Mọi ngày lập</option>
      {Object.entries(invoiceRanges).map(([key,label]) => <option key={key} value={key}>{label}</option>)}
    </select>
    {range==='custom' && <><input type="date" aria-label="Từ ngày" value={from} max={to} onChange={e=>{setFrom(e.target.value);setPage(1)}}/><input type="date" aria-label="Đến ngày" value={to} min={from} onChange={e=>{setTo(e.target.value);setPage(1)}}/></>}
    {!phone && <button className="secondary-button column-toggle" onClick={()=>setShowColumns(!showColumns)} aria-expanded={showColumns}><Columns3 size={16}/> Cột</button>}
  </>

  function deleteInvoice(invoice: SalesInvoiceDetails) {
    const question = invoice.archiveOnDelete
      ? `Hủy phiếu ${invoice.number} và chuyển vào Lưu trữ? Lịch sử doanh thu và kho sẽ được giữ nguyên.`
      : `Xác nhận xóa chứng từ ${invoice.number} nhập nhầm?`
    if (!window.confirm(question)) return
    deleteMutation.mutate({id: invoice.id, key: crypto.randomUUID()})
  }

  const metrics = (
    <PhoneSummary label="Doanh thu hôm nay" value={summary ? currency.format(summary.invoiceTotalToday) : '…'}>
    <section className="invoice-metrics">
      {([
        ['done','Doanh thu hôm nay',currency.format(summary?.invoiceTotalToday ?? 0),CircleDollarSign],
        ['paid','Thực thu hôm nay',currency.format(summary?.collectedToday ?? 0),Banknote],
        ['debt','Công nợ cần thu',currency.format(summary?.outstanding ?? 0),Clock3],
        ['busy','Máy đang xử lý', (summary?.activeRepairs ?? 0)+' máy',Wrench]
      ] as const).map(([key,title,value,Icon])=><button key={key} aria-pressed={key==='debt'?outstandingOnly:quick===key} onClick={()=>choose(key,true)}>
        <Icon size={21}/><span>{title}<strong className={summary && key !== 'busy' ? 'invoice-money' : undefined}>{summary ? value : '…'}</strong></span>
        {key==='debt' && groups && <small>{groups.debt} phiếu</small>}
        {key==='busy' && machineBreakdown && <small>{machineBreakdown}</small>}</button>)}
    </section>
    </PhoneSummary>
  )

  return <>
    <PageHeader
      phoneTools={{
        filterLabel: 'Bộ lọc hóa đơn', count: activeFilterCount + Number(outstandingOnly) + Number(quick !== 'all' && quick !== 'archived'),
        segments: <div className="bill-segments" role="group" aria-label="Loại phiếu">
          {([['','Tất cả'],['Sale','Bán hàng'],['Repair','Sửa chữa']] as const).map(([key,label]) =>
            <button type="button" key={key} aria-pressed={type === key} onClick={() => selectType(key)}>{label}</button>)}
        </div>,
        openFilters: () => setShowFilters(true), search, placeholder: 'Mã phiếu, tên, SĐT, ngày…',
        onSearch: text => { setSearch(text); setPage(1) }, loading: waitingForSearch || invoicesQuery.isFetching,
      }}
      eyebrow=""
      title="HÓA ĐƠN"
      description=""
      actions={<>
        {!phone && catalogButton}
        {hasPermission('sales.manage') && <>
          <button type="button" className="primary-button" onClick={() => setCreateType('Sale')}><Plus size={18} /> Bán hàng</button>
          <button type="button" className="primary-button" onClick={() => setCreateType('Repair')}><Wrench size={18} /> Sửa chữa</button>
        </>}
      </>}
    />

    {(summaryQuery.isError || invoicesQuery.isError || filterOptionsQuery.isError) && <div className="form-alert">{(summaryQuery.error ?? invoicesQuery.error ?? filterOptionsQuery.error)?.message}</div>}

    {receipt && <div role="status" className="pickup-receipt">{receipt}</div>}
    {!phone && metrics}
    <section className={phone ? 'bill-browser' : 'panel sales-browser invoice-index'+(compact?' compact':'')+(tableOnPhone?'':' phone-cards')}>
      {!phone && <>
      <div className="invoice-tabs-quick">
        <div role="group" aria-label="Loại phiếu">
          {(['all','sale','repair'] as const).map(key=><button key={key}
            aria-pressed={key==='all'?!type:type.toLowerCase()===key}
            onClick={()=>selectType(key==='all'?'':key==='sale'?'Sale':'Repair')}>
            {tabs[key]} <small>{counts.data?.[key]}</small></button>)}
        </div>
        <div role="group" aria-label="Lọc nhanh">
          {(['working','pickup','late','debt'] as const).map(key=><button key={key}
            aria-pressed={key==='debt'?outstandingOnly:quick===key} onClick={()=>choose(key)}>
            {tabs[key]} <small>{counts.data?.[key]}</small></button>)}
          <select aria-label="Trạng thái khác" value={['received','completed','closed','archived'].includes(quick)?quick:''}
            onChange={e=>choose(e.target.value||'all')}>
            <option value="">Trạng thái khác</option>
            {(['received','completed','closed','archived'] as const).map(key=><option key={key} value={key}>{tabs[key]} · {counts.data?.[key]??'…'}</option>)}
          </select>
        </div>
      </div>
      <div className="sales-toolbar">
        <label className="search-box sales-search">{waitingForSearch || invoicesQuery.isFetching ? <span className="search-spinner" aria-hidden="true" /> : <Search size={21} />}<input value={search} onChange={(event) => { setSearch(event.target.value); setPage(1) }} aria-keyshortcuts="/" placeholder="Tìm mã phiếu, tên, SĐT, ngày lập (14/12, 12/2026), sản phẩm…" aria-label="Tìm mã phiếu, tên, SĐT, sản phẩm hoặc ngày lập" title="Nhập ngày/tháng, ngày/tháng/năm hoặc tháng/năm. Có thể kết hợp với tên, SĐT hoặc sản phẩm." /></label>
        {toolbarOptions}
        <button type="button" className={`secondary-button sales-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-label="Bộ lọc hóa đơn" aria-controls="sales-filter-panel"><Settings2 size={16} /><span>Bộ lọc</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}<ChevronDown className="sales-filter-toggle-chevron" size={15} /></button>
        {hasFilters && <button type="button" className="secondary-button sales-clear-filters" onClick={clearFilters} aria-label="Xóa điều kiện"><RotateCcw size={15} /> Xóa điều kiện</button>}
        <span className="sales-total" role="status">{loadingList ? 'Đang tìm hóa đơn…' : invoices && <><strong>{total.toLocaleString('vi-VN')}</strong> hóa đơn</>}</span>
      </div>
      </>}
      {!waitingForSearch && lookup.error && <div role="alert" className="form-alert">{lookup.error}</div>}
      {filters.length>0 && <div className="applied-filters">{filters.map(({value,label,clear},i)=>
        <button key={value+i} onClick={()=>{clear();setPage(1)}} aria-label={'Bỏ lọc '+label}>{label} <X size={14}/></button>)}</div>}
      {range==='custom' && from && to && from>to && <div className="form-alert">Ngày kết thúc phải từ ngày bắt đầu.</div>}
      {!phone && columnOptions}
      {showFilters && <FilterSheet title="Bộ lọc hóa đơn" close={() => setShowFilters(false)} reset={clearFilters}>
      {phone && <>
        {metrics}
        <div className="phone-invoice-quick">
        <select aria-label="Lọc nhanh" value={quick} onChange={e => choose(e.target.value)}>
          <option value="all">Trạng thái</option>
          {(['received','working','pickup','late','completed','closed','archived'] as const).map(k =>
            <option key={k} value={k}>{tabs[k]} · {counts.data?.[k] ?? '…'}</option>)}
          {quick === 'done' && <option value="done">Doanh thu hôm nay</option>}
          {quick === 'paid' && <option value="paid">Thực thu hôm nay</option>}
          {quick === 'busy' && <option value="busy">Máy đang xử lý</option>}
        </select>
        <button type="button" aria-pressed={outstandingOnly} onClick={() => choose('debt')}>Còn nợ</button>
      </div>
        <div className="phone-invoice-options">{toolbarOptions}</div>
      </>}
      <div className="sales-filter-panel" id="sales-filter-panel">
        <div className="sales-filter-panel-head">
          <div><strong>Bộ lọc hóa đơn</strong><span>Thu hẹp danh sách theo nghiệp vụ, nguồn tiền và người lập phiếu.</span></div>
          {filters.length > 0 && <button type="button" className="sales-filter-reset" onClick={clearAdvancedFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}
        </div>
        <div className="sales-filter-grid">
          <label className="sales-filter-field"><span>Danh sách phiếu</span><div className="sales-filter"><select value={recordView} onChange={e => { setQuick('all');setRecordView(e.target.value); setPage(1) }}>
            <option value="active">Chưa lưu trữ</option><option value="cancelled">Đã hủy</option><option value="returned">Đã trả hàng</option><option value="archived">Đã lưu trữ</option><option value="all">Tất cả phiếu</option>
          </select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Nghiệp vụ</span><div className="sales-filter"><select value={type} onChange={(event) => { selectType(event.target.value) }}><option value="">Tất cả nghiệp vụ</option><option value="Sale">Bán hàng</option><option value="Repair">Sửa chữa</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Loại dịch vụ</span><div className="sales-filter"><select value={serviceTypeId} onChange={(event) => { setServiceTypeId(event.target.value); setPage(1) }}><option value="">Tất cả loại dịch vụ</option>{serviceTypesQuery.data?.filter((item) => item.isActive).map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái xử lý</span><div className="sales-filter"><select value={repairProgress} onChange={(event) => { setRepairProgress(event.target.value); setPage(1) }}><option value="">Tất cả trạng thái xử lý</option><option value="pending">Đang xử lý</option><option value="stopped">Ngừng sửa · Chờ nhận</option><option value="processed">Đã xử lý</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái giao hàng</span><div className="sales-filter"><select value={businessStatus} onChange={(event) => { setBusinessStatus(event.target.value); setPage(1) }}><option value="">Tất cả trạng thái giao hàng</option><option value="Draft">Nháp</option><option value="Confirmed">Đã xác nhận</option><option value="AwaitingDelivery">Chờ giao hàng</option><option value="Delivered">Đã giao hàng</option><option value="Cancelled">Đã hủy</option><option value="Returned">Đã trả hàng</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Trạng thái thanh toán</span><div className="sales-filter"><select value={paymentStatus} onChange={(event) => {  setPaymentStatus(event.target.value); setOutstandingOnly(false); setDebtStatus(''); setPage(1) }}><option value="">Tất cả trạng thái thanh toán</option><option value="Unpaid">Chưa thanh toán</option><option value="PartiallyPaid">Thanh toán một phần</option><option value="Paid">Đã thanh toán đủ</option><option value="Refunded">Đã hoàn tiền</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Tình trạng công nợ</span><div className="sales-filter"><select value={debtStatus} onChange={(event) => { const value = event.target.value; setDebtStatus(value); setOutstandingOnly(Boolean(value)); setPaymentStatus(''); setPage(1) }}><option value="">Tất cả công nợ</option><option value="overdue">Đã quá hạn</option><option value="upcoming">Sắp đến hạn</option><option value="no-due">Chưa có hạn thanh toán</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Hình thức bán</span><div className="sales-filter"><select value={saleMode} onChange={(event) => { setSaleMode(event.target.value); setPage(1) }}><option value="">Trực tiếp & trả góp</option><option value="direct">Bán trực tiếp</option><option value="installment">Trả góp</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Phương thức tiền</span><div className="sales-filter"><select value={paymentMethod} onChange={(event) => { setPaymentMethod(event.target.value); setPage(1) }}><option value="">Mọi phương thức tiền</option><option value="cash">Có tiền mặt</option><option value="bank">Có chuyển khoản</option><option value="mixed">Tiền mặt + chuyển khoản</option><option value="unallocated">Chưa phân bổ</option></select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field"><span>Người lập phiếu</span><div className="sales-filter"><select value={createdByUserId} onChange={(event) => { setCreatedByUserId(event.target.value); setPage(1) }}><option value="">Tất cả người lập</option>{filterOptionsQuery.data?.creators.map((creator) => <option key={creator.id} value={creator.id}>{creator.name}</option>)}</select><ChevronDown size={15} /></div></label>
          <label className="sales-filter-field sales-filter-field-wide"><span>Tài khoản nhận tiền</span><div className="sales-filter banking-filter"><select value={paymentAccountId} onChange={(event) => { setPaymentAccountId(event.target.value); setPage(1) }}><option value="">Tất cả tài khoản nhận tiền</option>{filterOptionsQuery.data?.paymentAccounts.map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select><ChevronDown size={15} /></div></label>
        </div>
      </div>
      {phone && catalogButton}
      </FilterSheet>}

      {phone ? <InvoiceCards rows={invoices?.items} total={total} loading={loadingList}
        refreshing={invoicesQuery.isFetching} refresh={() => void invoicesQuery.refetch()}
        open={row => setPreview({id: row.id, row})} filtered={hasFilters} reset={clearFilters}
        sort={sort === 'date' && asc ? 'oldest' : sort}
        changeSort={value => {setSort(value === 'oldest' ? 'date' : value); setAsc(value === 'oldest'); setPage(1)}}/>
      : <div className="data-table-wrap sales-table-wrap" aria-busy={loadingList} role="region" aria-label="Danh sách hóa đơn" tabIndex={0}>
        <table className="data-table sales-table" style={{minWidth:(small?266:282)+Object.keys(columns).reduce((size,k)=>size+(show(k)?widths[k]??(small?(compact?136:180):240):0),0)}}>
          <colgroup><col style={{width:112}}/><col style={{width:small?154:170}}/>{Object.keys(columns).map(k=>show(k)&&<col key={k} style={{width:widths[k]}}/>)}</colgroup>
          <thead><tr>
            <th className="sales-actions-column">Thao tác</th>
            <th className="ic-number" aria-sort={sort==='date' ? (asc ? 'ascending' : 'descending') : undefined}>{heading('date','Hóa đơn')}</th>
            {Object.entries(columns).map(([key,title])=>show(key)&&<th aria-sort={sort===key ? (asc ? 'ascending' : 'descending') : undefined} className={'ic-'+key} key={key}>{['total','debt','updated'].includes(key)?heading(key,title):title}</th>)}
          </tr></thead>
          <tbody ref={resultsRef}>
            {loadingList && <tr><td colSpan={13} className="empty-cell"><span className="search-spinner" aria-hidden="true" /> Đang tải hóa đơn…</td></tr>}
            {invoices?.items.map((invoice) => {
              const actual=invoice.paymentSources.filter(x=>!x.isScheduled)
              const sourceNames = actual.length ? paymentMethodLabel(actual) : undefined
              const repair = invoice.type === 'Repair'
              const archived = recordView === 'archived'
              const locked = archived || (repair && ['Delivered', 'Returned', 'Stopped'].includes(invoice.repairStatus ?? ''))
              const closed = repair ? invoice.repairStatus === 'Cancelled' : ['Cancelled', 'Returned'].includes(invoice.salesOrderStatus ?? '')
              const pickup = canPickup(invoice)
              const pending = repair && !locked && !closed
              const dueDate = invoice.expectedReturnAtUtc
              const working = pending && (invoice.repairPendingCount > 0 || !awaitsPickup(invoice.repairStatus))
              const days=working && dueDate
                ? (Date.parse(vnDate(new Date(now)))-Date.parse(vnDate(new Date(dueDate))))/86400000 : 0
              const overdue=days>0
              const label=invoice.paymentStatus==='Refunded'?'Đã hoàn tiền':closed?'Đã hủy':
                invoice.paidAmount>invoice.totalAmount?'Thu dư '+currency.format(invoice.paidAmount-invoice.totalAmount):invoice.totalAmount===0?(pending?'Chưa báo giá':'Miễn phí'):
                invoice.paidAmount<=0?'Chưa thanh toán':invoice.outstandingAmount>0?(pending?'Đã cọc':'Thu một phần'):
                actual.length?paymentMethodLabel(actual):'Chưa xác định'
              const models = invoice.machines?.map(machine=>machine.model).join(' · ') || invoice.repairDeviceModel
              const purpose = repair ? (invoice.notes===models ? '' : invoice.notes) : invoice.notes || 'Bán sản phẩm'
              const manage = canEditInvoice(invoice)
              const payment = show('method') && <button className="ic-link" title={isAdministrator && manage ? "Chi tiết và điều chỉnh nguồn tiền" : "Chi tiết nguồn tiền"} onClick={()=>inspect(invoice,'method')}><span className={'payment-method-badge '+(label==='Chưa thanh toán'?'unpaid':label==='Đã cọc'?'deposit':paymentMethodTone(actual))}>{sourceNames || label}</span>{sourceNames && sourceNames !== label && <small>{label}</small>}{invoice.paymentDueDateUtc&&<small>Hạn {vnDate(new Date(invoice.paymentDueDateUtc))}</small>}</button>
              return <tr key={invoice.id} onClick={event=>{
                if (!(event.target instanceof Element) || event.target.closest('button,a,input,select,textarea,label,[role="button"]')) return
                if (window.getSelection()?.isCollapsed !== false) openInvoice(invoice)
              }} className={`sales-invoice-row ${invoiceRowStatusClass(invoice)} ${overdue?"is-late":""}`}>
              <td className="sales-actions-column">
                <button className="icon-button" title={manage?'Chỉnh sửa':'Xem'} onClick={()=>openInvoice(invoice)}>{manage?<Pencil size={16}/>:<Eye size={16}/>}</button>
                <button className="icon-button" title="In phiếu" onClick={()=>setPrinting({id:invoice.id})}><Printer size={16}/></button>
                <button className="icon-button" aria-label={'Thao tác khác '+invoice.number} onClick={()=>inspect(invoice,'menu')}><MoreHorizontal size={17}/></button>
                {pickup && !show('status') && <button className="pickup-link" onClick={()=>startPickup(invoice)}>Trả máy</button>}
              </td>
              <td><button className="ic-link" title={manage?"Chỉnh sửa":"Xem"} onClick={()=>openInvoice(invoice)}>{repair?<Wrench style={{color:'#b45309'}} size={14}/>:<FileText style={{color:'#2563eb'}} size={14}/>} {invoice.number}<small>{formatDateTime(invoice.invoiceDateUtc)}{invoice.isInstallment?' · Trả góp':''}</small></button></td>
              {show('customer')&&<td className="client-cell"><button className="ic-link" onClick={()=>inspect(invoice,'customer')}>{invoice.customerName}</button>
                {invoice.customerId&&<button className="client-count" onClick={()=>inspect(invoice,'customer')}>{invoice.customerInvoiceCount} phiếu</button>}
                {invoice.customerPhone && <CustomerPhone number={invoice.customerPhone}>
                  <button className="phone-history" title="Xem hóa đơn của khách" onClick={()=>inspect(invoice,'customer')}>{invoice.customerPhone}</button>
                </CustomerPhone>}</td>}
              {show('purpose')&&<td className="ic-purpose-cell">{repair&&<div className="repair-summary"><div className="repair-models" title={models}>
                <b>{invoice.repairDeviceCount??invoice.machines?.length??0} máy</b> {models}
              </div>
                {invoice.serviceTypes?.map(service=><span className="planned-service" key={service.id}>{service.name}</span>)}
              </div>}{purpose && (purpose.length>86
                ? <details className="invoice-note" onClick={event=>event.stopPropagation()}>
                  <summary><span>{purpose.slice(0,82)}…</span><span>Thu gọn</span></summary>{purpose}
                </details>
                : <div className="ic-purpose" title={purpose}>{purpose}</div>)}</td>}
              {show('status')&&<td className="ic-status"><div className="row-state"><button className={'ic-link ic-state '+invoice.repairStatus} title={pickup&&!working?'Trả máy và xác nhận thanh toán':'Xem tiến độ'} onClick={()=>pickup&&!working?startPickup(invoice):inspect(invoice,'status')}><StatusBadge tone={repair?processingTone(invoice.repairStatus):salesOrderTone(invoice.salesOrderStatus)}>{repair?processingLabel(invoice.repairStatus):salesOrderLabel(invoice.salesOrderStatus)}</StatusBadge></button>
              {pickup && <button className="row-next take" onClick={()=>startPickup(invoice)}>Trả máy</button>}
                {manage&&working?<button className="row-next" onClick={()=>inspect(invoice,'status')}>{invoice.repairDeviceCount>1?'Tiến độ':invoice.repairStatus==='Received'?'Bắt đầu sửa':['Quoted','AwaitingCustomerApproval'].includes(invoice.repairStatus??'')?'Duyệt sửa':'Sửa xong'}</button>:
                manage&&!archived&&!closed&&invoice.outstandingAmount>0&&(invoice.salesOrderStatus==='Delivered'||invoice.repairStatus==='Delivered')?<button className="row-next" onClick={()=>inspect(invoice,'collect')}>Thu tiền</button>:null}</div>
              {repair && invoice.repairDeviceCount > 1 && !closed && <small>
                Đang xử lý {invoice.repairPendingCount} · Chờ nhận {invoice.repairReadyCount} · Đã trả {invoice.repairReturnedCount}/{invoice.repairDeviceCount}
              </small>}
              {working&&<button className={'ic-date '+(overdue?'late':'')} onClick={()=>inspect(invoice,manage?'date':'view')}><CalendarClock size={13}/>{overdue?'Quá hạn '+days+' ngày · ':''}{dueDate?formatDateTime(dueDate).split(' ')[0]:'Hẹn trả'}</button>}</td>}
              {show('completed')&&<td className="ic-completed"><MachineTime row={invoice} field="completedAtUtc" now={now}/></td>}
              {show('picked')&&<td className="ic-picked" data-label="Khách nhận máy"><MachineTime row={invoice} field="deliveredAtUtc" now={now}/></td>}
              {show('total')&&<td data-label="Tổng tiền" className="ic-total invoice-money">{currency.format(invoice.totalAmount)}
                {!show('paid')&&invoice.paidAmount>0&&invoice.outstandingAmount>0&&<small>Đã ghi nhận <span className="invoice-money">{currency.format(invoice.paidAmount)}</span></small>}
              </td>}
              {show('paid')&&<td className="ic-paid invoice-money">{currency.format(invoice.paidAmount)}</td>}
              {show('debt')&&<td data-label="Còn nợ" className="ic-debt">{invoice.outstandingAmount>0?<button className="ic-link invoice-money" onClick={()=>pickup?startPickup(invoice):inspect(invoice,'collect')}>{currency.format(invoice.outstandingAmount)}</button>:'—'}</td>}
              {payment && <td data-label="Thanh toán" className="ic-method">{payment}</td>}
              {show('creator')&&<td className="ic-creator">{invoice.createdByName}</td>}
              {show('updated')&&<td className="ic-updated" title={formatDateTime(invoice.updatedAtUtc)}>{relativeTime(invoice.updatedAtUtc,now)}{invoice.updatedByName&&<small style={{display:'block'}}>{invoice.updatedByName}</small>}</td>}
            </tr>})}
            {invoices?.items.length === 0 && <tr><td colSpan={13} className="empty-cell"><CreditCard size={22} /> Chưa có hóa đơn phù hợp.</td></tr>}
          </tbody>
        </table>
      </div>}
      {totals && <div className="invoice-sums" aria-label="Tổng toàn bộ kết quả lọc" role="group">
        <span>Tất cả kết quả <b>{total.toLocaleString('vi-VN')} phiếu</b></span>
        <span>Tổng giá trị <b className="invoice-money">{currency.format(totals.totalAmount)}</b></span>
        <span>Đã thu <b className="invoice-money">{currency.format(totals.paidAmount)}</b></span>
        <span>Còn nợ <b className="invoice-money">{currency.format(totals.outstandingAmount)}</b></span>
      </div>}
      <div className="pagination-bar" style={{ visibility: invoices ? undefined : 'hidden' }}>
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

    {preview && <InvoicePreview id={preview.id} close={() => setPreview(null)} actions={details => {
      // The detail endpoint omits list-only fields such as payment sources and update timestamps.
      const row = preview.row ? {...preview.row, ...details} : details
      const edit = canEditInvoice(row) && (row.type !== 'Repair' || row.repairWorkflowEnabled)
      const next = invoiceAction(details, {
        sale:salePermissions(user?.roles ?? [], hasPermission),
        edit, pickup: canPickup(row), archived: recordView === 'archived', waiting: awaitsPickup(row.repairStatus),
      })
      function more(mode: string) {
        setPreview(null)
        inspect(row, mode)
      }
      return <>
        {edit && <button type="button" onClick={() => { setPreview(null); openInvoice(row) }}><Pencil size={16}/> {row.type === 'Repair' ? 'Sửa phiếu' : 'Sửa'}</button>}
        <button type="button" onClick={() => { setPreview(null); setPrinting({id: row.id}) }}><Printer size={17}/> {row.type === 'Repair' ? 'In lại' : 'In phiếu'}</button>
        <button type="button" className="bill-next" onClick={() => {
          if (next.mode === 'pickup') { setPreview(null); startPickup(row) }
          else more(next.mode)
        }}>{next.label}</button>
        {(preview.row || row.type==='Sale') && <button type="button" aria-label="Thao tác khác" onClick={() => more('menu')}><MoreHorizontal size={20}/></button>}
      </>
    }}/>}
    {printing && <InvoicePrintDialog invoiceId={printing.id} autoPrintMode={printing.mode} onClose={() => setPrinting(null)} />}
    {panel && ['view','collect','status','details','partial','deliver','confirm'].includes(panel.mode) && <SalesInvoiceDetailsDialog initialPickup={panel.mode==='partial'?partialTime:undefined} key={panel.row.id+panel.mode} invoiceId={panel.row.id}
      onPickup={canDeliver && panel.mode!=='partial' ? startPickup : undefined}
      drawer={panel.mode} onChanged={refreshList} onClose={()=>setPanel(null)}
      onPrintQuick={()=>{setPrinting({id:panel.row.id});setPanel(null)}}
      onEditQuick={canEditInvoice(panel.row)?()=>{openInvoice(panel.row);setPanel(null)}:undefined}/>}
    {pickupRow && <RepairPickupDialog invoiceId={pickupRow.id}
      onClose={()=>{setPickupRow(null);refreshList()}}
      onDetails={time=>{setPartialTime(time);setDocument(null);inspect(pickupRow,'partial');setPickupRow(null)}}
      onDone={message=>{setPickupRow(null);setDocument(null);setPanel(null);setReceipt(message);refreshList()}} />}
    {panel && !['view','collect','status','details','partial','deliver','confirm'].includes(panel.mode) && <dialog aria-labelledby="invoice-action-title" className={panel.mode==='method'?'ic-popup receipt-popup':panel.mode==='customer'?'ic-popup client-history':panel.mode==='history'?'ic-popup invoice-history':'ic-popup'} ref={node=>{if(node&&!node.open)node.showModal()}} onCancel={()=>setPanel(null)}>
      <header><strong id="invoice-action-title">{panel.mode==='customer'?'Lịch sử khách hàng':panel.row.number} · {panel.row.customerName}</strong><button disabled={appointment.isPending} onClick={()=>setPanel(null)}>Đóng</button></header>
      {panel.mode==='zalo' && <ZaloOrder key={panel.row.id} id={panel.row.id} settings={hasPermission('settings.manage')} />}
      {panel.mode==='menu' && <>
        {(phone || (tablet && panel.row.type==='Sale')) && <>
          <button onClick={()=>inspect(panel.row,'details')}>Chi tiết phiếu và thanh toán</button>
          {panel.row.customerId && <button onClick={()=>inspect(panel.row,'customer')}>Lịch sử khách hàng</button>}
          {panel.row.type==='Repair' && <>
            <button onClick={()=>inspect(panel.row,'status')}>Tiến độ sửa chữa</button>
            {canEditInvoice(panel.row) && panel.row.repairPendingCount>0 &&
              <button onClick={()=>inspect(panel.row,'date')}>Đổi ngày hẹn</button>}
          </>}
        </>}
        {hasPermission('sales.manage') &&
          <button onClick={()=>inspect(panel.row,'zalo')}>Gửi thông báo qua Zalo OA</button>}
        {canPickup(panel.row) && <button className="pickup-link" onClick={()=>startPickup(panel.row)}>Trả máy</button>}
        {panel.row.paidAmount>0 && canManageInvoices && <button onClick={()=>inspect(panel.row,'method')}>Nguồn tiền thanh toán</button>}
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
        <h3>Lịch sử thay đổi</h3>
        {activity.data && <ol>{[
          ...activity.data.changes.map(c=>({time:c.changedAtUtc,actor:c.actor,subject:'Bán hàng',text:[c.fromStatus?salesOrderLabel(c.fromStatus)+' →':'',salesOrderLabel(c.toStatus),c.reason].filter(Boolean).join(' ')})),
          ...(activity.data.steps??[]).map(c=>({time:c.changedAtUtc,actor:c.actor,subject:c.model,text:[
            c.fromStatus&&c.fromStatus!==c.toStatus?processingLabel(c.fromStatus)+' →':'',processingLabel(c.toStatus),c.reason?' · '+c.reason:''].filter(Boolean).join(' ')})),
          ...activity.data.events.map(e=>({time:e.occurredAtUtc,actor:e.actor,subject:e.subject,text:eventDetails(e)}))
        ].sort((a,b)=>Date.parse(b.time)-Date.parse(a.time)).map((event,i)=><li key={i}>
          <time>{new Date(event.time).toLocaleString('vi-VN',{timeZone:'Asia/Ho_Chi_Minh'})}</time>
          <strong>{event.actor}</strong> · {event.subject}<p>{event.text}</p>
        </li>)}</ol>}
        {activity.data&&!activity.data.events.length&&!activity.data.changes.length&&!activity.data.steps?.length&&<p>Chưa có lịch sử.</p>}
        <button onClick={()=>inspect(panel.row,'details')}>Tiến độ và lịch sử thanh toán</button>
      </>}
      {panel.mode==='method' && <>
        <p>{panel.row.paymentStatus==='Refunded'?'Đã hoàn tiền':panel.row.paidAmount>0?paymentMethodLabel(panel.row.paymentSources.filter(x=>!x.isScheduled)):panel.row.totalAmount>0?'Chưa thanh toán':'Chưa thu tiền'} · Đã ghi nhận {currency.format(panel.row.paidAmount)}</p>
        <InvoiceSources id={panel.row.id}/>
        {isAdministrator && canEditInvoice(panel.row) && panel.row.paidAmount>0 && <SourceChange key={panel.row.id} id={panel.row.id} done={()=>{
          void queryClient.invalidateQueries({queryKey:['sales-invoice',panel.row.id]})
          refreshList()
          setPanel(null)
          void queryClient.invalidateQueries({queryKey:['report-panel']})
          void queryClient.invalidateQueries({queryKey:['revenue-report']})
          setReceipt('Đã điều chỉnh khoản thu · '+panel.row.number)
        }} />}

      </>}
      {panel.mode==='date'&&<form onSubmit={e=>{e.preventDefault();if(confirm('Cập nhật lịch hẹn cho tất cả máy trên phiếu '+panel.row.number+'?'))appointment.mutate(panel.row)}}>
        <label>Hẹn trả máy · Giờ Việt Nam <input type="datetime-local" required value={due} onChange={e=>setDue(e.target.value)}/></label>
        {appointment.error&&<p role="alert">{appointment.error.message}</p>}
        <button className="primary-button" disabled={appointment.isPending}>Lưu ngày hẹn</button>
      </form>}
      {panel.mode==='customer'&&<>
        <div className="client-tools">
          <strong><CustomerPhone number={panel.row.customerPhone}/></strong>
          <button onClick={async e=>{
            const b=e.currentTarget
            try{await navigator.clipboard.writeText(panel.row.customerPhone??'');b.textContent='Đã sao chép'}
            catch{b.textContent='Không sao chép được'}
          }}>Sao chép</button>
        </div>
        {customer?<><div className="client-totals">
          <span>Hóa đơn<b>{balance.data?.count??'—'}</b></span>
          <span>Tổng mua<b>{currency.format(panel.row.customerTotalSpent??0)}</b></span>
          <span>Còn nợ<b className="late">{balance.data?currency.format(balance.data.debt):'—'}</b></span>
        </div>
        {profile.data?.id===customer && <div className="client-tools">
          <details><summary>Hồ sơ khách hàng</summary>
            <p>{profile.data.code} · {profile.data.fullName}</p>
            <p>{profile.data.address} {profile.data.email}</p>
          </details>
          {(['Sale','Repair'] as const).map(kind=><button key={kind} onClick={()=>{
            setPreset(profile.data);setCopy('');setPanel(null);setCreateType(kind)
          }}>+ {kind==='Sale'?'Bán hàng':'Sửa chữa'}</button>)}
        </div>}
        <nav className="invoice-tabs-quick">{(['all','sale','repair','debt'] as const).map(k=>
          <button key={k} aria-pressed={historyFilter===k} onClick={()=>{setHistoryFilter(k);setHistoryPage(1)}}>{tabs[k]}</button>)}</nav>
        {history.isLoading?'Đang tải…':history.error?.message || (history.data?.total===0?'Chưa có hóa đơn phù hợp.':null)}
        {history.data?.items.map(row=><button className="client-entry" key={row.id} onClick={()=>inspect(row,'details')}>
          <strong>{row.number}</strong><b>{currency.format(row.totalAmount)}</b>
          <small>{formatDateTime(row.invoiceDateUtc)} · {row.type==='Repair'?processingLabel(row.repairStatus):salesOrderLabel(row.salesOrderStatus)}</small>
          <small className="late">{row.outstandingAmount>0?'Nợ '+currency.format(row.outstandingAmount):''}</small>
          <span>{row.notes||row.repairDeviceModel}</span></button>)}
        <div className="client-tools">
          {historyPage>1&&<button onClick={()=>setHistoryPage(historyPage-1)}>Trang trước</button>}
          {historyPage*10<(history.data?.total??0)&&<button onClick={()=>setHistoryPage(historyPage+1)}>Trang sau</button>}
        </div></>:'Phiếu chưa liên kết hồ sơ khách hàng.'}
      </>}
    </dialog>}
    {createType && <SalesInvoiceDialog preset={preset} copyFrom={copy} initialType={createType} onClose={() => {setCreateType(null); setPreset(undefined);setCopy('')}} onCreated={invoiceCreated} />}
    {showManagement && <SalesManagementDialog onClose={() => setShowManagement(false)} />}
    {activeInvoice?.view === 'edit' && <SalesInvoiceDialog key={activeInvoice.id} invoiceId={activeInvoice.id}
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
      onDelete={canManageInvoices ? deleteInvoice : undefined} deleteError={deleteMutation.error?.message} />}
    {activeInvoice?.view === 'progress' && <SalesInvoiceDetailsDialog invoiceId={activeInvoice.id} onPickup={canDeliver ? startPickup : undefined}

      onEdit={canManageInvoices && recordView !== 'archived' ? () => setDocument({ id: activeInvoice.id, view: 'edit' }) : undefined}
      deleteError={deleteMutation.error?.message}
      onDelete={hasPermission('sales.manage') && !deleteMutation.isPending ? deleteInvoice : undefined}
      onClose={() => { setActionId(''); setDocument(null) }} onChanged={refreshList} />}
  </>
}

function relativeTime(stamp:string,now:number){
  const minutes=Math.floor((now-Date.parse(stamp))/60000)
  if(minutes<0 || minutes>=1440)return formatDateTime(stamp)
  return minutes===0?'Vừa xong':minutes<60?minutes+' phút trước':Math.floor(minutes/60)+' giờ trước'
}
function invoiceRowStatusClass(invoice: SalesInvoice) {
  if (invoice.type === 'Sale' && invoice.salesOrderStatus === 'Returned') return 'sale-returned'
  if(invoice.repairStatus==='Stopped')return 'repair-is-ready'
  if(invoice.repairStatus==='Received')return 'received-row'
  if (invoice.type === 'Sale') {
    if (invoice.salesOrderStatus === 'Delivered') return 'sale-is-delivered'
    if (invoice.salesOrderStatus === 'Cancelled') return 'repair-is-cancelled'
    return 'repair-is-pending'
  }
  if (invoice.repairStatus === 'Delivered' || invoice.repairStatus === 'Returned') return 'repair-is-returned'
  if (invoice.repairStatus === 'RepairCompleted' || invoice.repairStatus === 'AwaitingPickup' || invoice.repairStatus === 'ReadyForReturn') return 'repair-is-ready'
  if (invoice.repairStatus === 'Cancelled') return 'repair-is-cancelled'
  return 'repair-is-pending'
}

function salesOrderTone(status?: SalesOrderStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'Delivered') return 'success'
  if (status === 'Cancelled' || status === 'Returned') return 'danger'
  if (status === 'Confirmed' || status === 'AwaitingDelivery') return 'warning'
  return 'neutral'
}

function processingTone(status?: RepairStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'Delivered' || status === 'Returned' || status === 'AwaitingPickup' || status === 'ReadyForReturn' || status === 'RepairCompleted') return 'success'
  if (status === 'Cancelled') return 'danger'
  if (status) return 'warning'
  return 'neutral'
}

function paymentMethodLabel(sources: SalesPaymentSource[]) {
  const banks = sources.filter(source => source.method === 'BankTransfer')
    .map(source => source.bankName || source.paymentAccountName || 'Chuyển khoản')
  const labels = [...new Set(banks)]
  if (sources.some(source => source.method === 'Cash')) labels.push('Tiền mặt')
  return labels.join(' + ') || 'Chưa xác định'
}

function paymentMethodTone(sources: SalesPaymentSource[]) {
  const hasCash = sources.some((source) => source.method === 'Cash')
  const hasBank = sources.some((source) => source.method === 'BankTransfer')
  if (hasCash && hasBank) return 'mixed'
  if (hasCash) return 'cash'
  if (hasBank) return 'bank'
  return 'empty'
}

function InvoiceSources({id}: {id: string}) {
  const details = useQuery({
    queryKey: ['sales-invoice', id],
    queryFn: () => api.get<SalesInvoiceDetails>('/api/sales/' + id),
  })
  if (details.isError) return <p role="alert">{details.error.message}</p>
  if (!details.data) return <p>Đang tải lịch sử thanh toán…</p>
  return <PaymentHistory payments={details.data.payments}/>
}

function maskAccountNumber(value: string) {
  const compact = value.replace(/\s+/g, '')
  return compact.length <= 6 ? compact : `•••• ${compact.slice(-6)}`
}


function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  if (current <= 4) return [1, 2, 3, 4, 5, '…', total]
  if (current >= total - 3) return [1, '…', total - 4, total - 3, total - 2, total - 1, total]
  return [1, '…', current - 1, current, current + 1, '…', total]
}


type ReceiptSources = {
  invoiceVersion: string
  totalAmount: number
  paidAmount: number
  receipts: { id: string; amount: number; paidAtUtc: string; financialAccountId: string; name: string; bankName: string }[]
  accounts: { id: string; name: string; bankName: string; accountNumber: string; cash: boolean }[]
}
type ReceiptRow = { key: string; accountId: string; amount: number }

function SourceChange({id, done}: {id: string; done: () => void}) {
  const [open, setOpen] = useState(false)
  const path = '/api/sales/' + id + '/sources'
  const sources = useQuery({
    queryKey: ['receipt-editor', id],
    enabled: open,
    gcTime: 0,
    staleTime: Infinity,
    queryFn: () => api.get<ReceiptSources>(path)
  })
  if (!open) return <button className="pickup-link" onClick={() => setOpen(true)}>Điều chỉnh khoản thu</button>
  if (sources.isError) return <p role="alert">{sources.error.message}</p>
  if (!sources.data) return <p>Đang tải khoản thu…</p>
  if (!sources.data.receipts.length) return <p>Không có khoản thu đủ điều kiện.</p>
  return <ReceiptEditor sources={sources.data} path={path} done={done}/>
}

function ReceiptEditor({sources, path, done}: {sources: ReceiptSources; path: string; done: () => void}) {
  const {receipts, accounts, invoiceVersion, paidAmount, totalAmount} = sources
  const [edits, setEdits] = useState<Record<string, ReceiptRow[]>>({})
  const [reason, setReason] = useState('')
  const [key, setKey] = useState(() => crypto.randomUUID())
  const groups = receipts.map(receipt => {
    const original = {key: receipt.id, amount: receipt.amount, accountId: receipt.financialAccountId}
    const rows = edits[receipt.id] ?? [original]
    const changed = rows.length !== 1 || rows[0]?.accountId !== original.accountId || rows[0]?.amount !== original.amount
    return {receipt, original, rows, changed}
  })
  const modified = groups.filter(group => group.changed)
  const changes = modified.map(({receipt, rows}) => ({
    paymentId: receipt.id,
    parts: rows.map(({accountId, amount}) => ({accountId, amount}))
  }))
  const paid = modified.reduce((sum, {receipt, rows}) =>
    sum - receipt.amount + rows.reduce((subtotal, row) => subtotal + row.amount, 0), paidAmount)
  const due = totalAmount - paid
  const invalid = modified.some(({rows}) => rows.some(row => !Number.isSafeInteger(row.amount) ||
    row.amount <= 0 || !accounts.some(account => account.id === row.accountId)))
  const canSave = changes.length > 0 && !invalid && due >= 0 && paid >= 0 && Boolean(reason.trim())
  const change = useMutation({
    mutationFn: () => api.post(path, {changes, reason: reason.trim(), key, invoiceVersion}),
    onSuccess: done
  })
  function update(id: string, rows: ReceiptRow[]) {
    change.reset()
    setKey(crypto.randomUUID())
    setEdits(previous => ({...previous, [id]: rows}))
  }
  return <form className="receipt-correction" onSubmit={event => {
    event.preventDefault()
    if (!canSave || change.isPending) return
    const removed = modified.filter(group => !group.rows.length).length
    if (removed && !window.confirm('Xác nhận xóa ' + removed + ' khoản thu đã ghi nhận? Còn phải thu ' + currency.format(due))) return
    change.mutate()
  }}>
    <strong>Điều chỉnh khoản thu</strong>
    {groups.map(({receipt, original, rows, changed}) => {
      const id = receipt.id
      function patch(row: ReceiptRow, values: Partial<ReceiptRow>) {
        update(id, rows.map(item => item.key === row.key ? {...item, ...values} : item))
      }
      return <fieldset key={id} disabled={change.isPending} className="receipt-group">
        <legend>{formatDateTime(receipt.paidAtUtc)} · {receipt.bankName || receipt.name} · {currency.format(receipt.amount)}</legend>
        {rows.map((row, index) => <div key={row.key} className="receipt-row">
          <label>Nguồn tiền
            <select required value={row.accountId} onChange={event => patch(row, {accountId: event.target.value})}>
              <option value="">Chọn nguồn tiền</option>
              {row.accountId && !accounts.some(x => x.id === row.accountId) && <option disabled value={row.accountId}>{receipt.name} (ngừng dùng)</option>}
              {accounts.map(x => <option key={x.id} value={x.id}>{x.cash ? 'Tiền mặt' : x.bankName + ' ' + maskAccountNumber(x.accountNumber || '')} · {x.name}</option>)}
            </select>
          </label>
          <label>Số tiền
            <MoneyInput value={row.amount} onChange={amount => patch(row, {amount})} ariaLabel={'Số tiền dòng ' + (index + 1)}/>
          </label>
          <button type="button" className="receipt-remove" onClick={() => update(id, rows.filter(item => item.key !== row.key))}>Xóa</button>
        </div>)}
        {!rows.length && <p role="status">Khoản thu này sẽ được xóa khi lưu.</p>}
        <div className="receipt-actions">
          <button type="button" onClick={() => update(id, [...rows, {key: crypto.randomUUID(), accountId: '', amount: Math.max(0, due)}])}>
            <Plus size={16}/> Thêm nguồn tiền
          </button>
          {changed && <button type="button" onClick={() => update(id, [original])}>Hoàn tác</button>}
        </div>
      </fieldset>
    })}
    <div className="receipt-balance" role="status">
      <span>Đã thu sau điều chỉnh</span><strong>{currency.format(paid)}</strong>
      <span>{due < 0 ? 'Vượt tổng hóa đơn' : 'Còn phải thu'}</span><strong>{currency.format(Math.abs(due))}</strong>
    </div>
    {invalid && <p role="alert">Chọn nguồn tiền đang hoạt động và nhập số tiền lớn hơn 0 cho từng dòng.</p>}
    {due < 0 && <p role="alert">Giảm số tiền hoặc xóa dòng nhập thừa trước khi lưu.</p>}
    <label>Lý do điều chỉnh (bắt buộc)
      <input required maxLength={500} disabled={change.isPending} placeholder="Ví dụ: Nhập nhầm toàn bộ là tiền mặt" value={reason}
        onChange={event => { setReason(event.target.value); setKey(crypto.randomUUID()); change.reset() }}/>
    </label>
    {change.error && <p role="alert">{change.error.message}</p>}
    <button className="primary-button" disabled={change.isPending || !canSave}>
      {change.isPending ? 'Đang lưu…' : 'Xác nhận điều chỉnh'}
    </button>
  </form>
}

type InvoiceEvent={occurredAtUtc:string;action:string;actor:string;subject:string;changesJson?:string}
const fieldLabels:Record<string,string>={
  DeviceModel:'Model',SerialNumber:'Số serial',Accessories:'Phụ kiện',DeviceCondition:'Tình trạng',
  CustomerRequest:'Yêu cầu',TechnicianAssessment:'Kết quả kiểm tra',Notes:'Ghi chú',PrintNotes:'Ghi chú in',
  Amount:'Giá dịch vụ',WarrantyPeriod:'Bảo hành',TotalAmount:'Tổng tiền',PaidAmount:'Đã thu',
  DiscountAmount:'Giảm giá',UnitPrice:'Đơn giá',Quantity:'Số lượng',ProductName:'Sản phẩm',
  CustomerName:'Khách hàng',CustomerPhone:'Điện thoại',ExpectedReturnAtUtc:'Hẹn trả',PaymentDueDateUtc:'Hạn thu',InvoiceDateUtc:'Ngày lập'
}
function eventDetails(event:InvoiceEvent){
  function value(key:string,v:unknown){
    if(v==null||v==='')return '—'
    if(key.endsWith('Utc'))return formatDateTime(String(v))
    if(key.endsWith('Amount')||key==='UnitPrice')return currency.format(Number(v))
    return String(v)
  }
  try{
    const data=JSON.parse(event.changesJson||'{}')
    if(event.action==='AdminRevision'){
      const names:Record<string,string>={InvoiceDateUtc:'Ngày lập',ExpectedReturnAtUtc:'Dự kiến trả',DeliveredAtUtc:'Bàn giao',ReceivedAtUtc:'Tiếp nhận',RepairStartedAtUtc:'Bắt đầu sửa',CompletedAtUtc:'Hoàn thành',Notes:'Nội dung',PrintNotes:'Ghi chú in',Status:'Trạng thái',SalesOrderStatus:'Giao hàng',RepairStatus:'Sửa chữa'}
      const changes=(a:Record<string,unknown>,b:Record<string,unknown>)=>Object.keys(names).filter(k=>a[k]!==b[k]).map(k=>{
        const render=(v:unknown)=>v&&k.endsWith('Utc')?formatDateTime(String(v)):String(v??'—')
        return names[k]+' · '+render(a[k])+' → '+render(b[k])
      })
      return ['Điều chỉnh quản trị',...changes(data.before,data.after),...data.before.machines.flatMap((m:Record<string,unknown>,i:number)=>changes(m,data.after.machines[i]).map(x=>'Máy '+(i+1)+' · '+x)),data.reason].join('\n')
    }
    if(event.action==='PostedAdjustment'){
      const fields = Array.isArray(data.fields) ? data.fields.map((key:string)=>fieldLabels[key] || key) : []
      return ['Điều chỉnh hóa đơn đã ghi sổ',
        'Tổng tiền: '+currency.format(data.previous)+' → '+currency.format(data.total),
        fields.length && 'Nội dung thay đổi: '+fields.join(', '),
        'Lý do: '+(data.reason || '—')].filter(Boolean).join('\n')
    }
    if(event.action==='RepairProductsAdded')return 'Thêm sản phẩm · '+data.Lines.map((x:{ProductName:string,Quantity:number,LineTotal:number})=>x.Quantity+' × '+x.ProductName+' · '+currency.format(x.LineTotal)).join(', ')
    if(event.action==='RepairQuote')return 'Tổng phiếu · '+currency.format(data.previous)+' → '+currency.format(data.total)
    if(event.action==='Archive')return 'Lưu trữ phiếu'
    if(event.action==='PaymentSource' && Array.isArray(data.parts)){
      const after = data.parts.map((part:{name:string;amount:number}) => part.name+' '+currency.format(part.amount)).join(' + ')
      return 'Điều chỉnh khoản thu · '+data.from+' '+currency.format(data.amount)+' → '+(after || 'Đã xóa')+' · '+data.reason
    }
    if(event.action==='PaymentSource' && data.newAmount!=null && data.newAmount!==data.amount)return 'Sửa khoản thu · '+currency.format(data.amount)+' → '+currency.format(data.newAmount)+' · '+data.from+' → '+data.to+' · '+data.reason
    if(event.action==='PaymentSource')return 'Đổi nguồn tiền · '+currency.format(data.amount)+' · '+data.from+' → '+data.to+' · '+data.reason
    if(event.action==='Appointment')return 'Đổi hẹn trả · '+value('ExpectedReturnAtUtc',data.previous)+' → '+value('ExpectedReturnAtUtc',data.due)
    const fields=Object.entries(data as Record<string,{Old:unknown,New:unknown}>).map(([key,x])=>
      (fieldLabels[key]||key)+' · '+(event.action==='Modified'?value(key,x.Old)+' → ':'')+value(key,x.New))
    return [event.action==='SoftDeleted'?'Đã xóa':event.action==='Added'?'Đã thêm':'Đã chỉnh sửa',...fields].join('\n')
  }catch{return 'Không đọc được chi tiết thay đổi'}
}

function MachineTime({row,field,now}:{row:SalesInvoice,field:'completedAtUtc'|'deliveredAtUtc',now:number}){
  if (row.type === 'Sale') {
    const handedOver = !row.salesOrderStatus || ['Delivered', 'Returned'].includes(row.salesOrderStatus)
    return field === 'deliveredAtUtc' && handedOver && row.deliveredAtUtc
      ? <time dateTime={row.deliveredAtUtc}>{formatDateTime(row.deliveredAtUtc)}</time>
      : <>—</>
  }
  const machines=row.machines??[]
  const dates=machines.flatMap(m=>m[field]?[m[field]]:[]).sort((a,b)=>Date.parse(b)-Date.parse(a))
  const date=dates[0] || (field==='deliveredAtUtc' && ['Delivered','Returned'].includes(row.repairStatus??'')?row.deliveredAtUtc:null)
  if(!date)return <>—</>
  function duration(label:string,ms:number){
    if(!Number.isFinite(ms)||ms<0)return ''
    const minutes=Math.floor(ms/60000)
    const hours=Math.floor(minutes/60)
    return label+' '+(hours>=24?Math.floor(hours/24)+' ngày '+hours%24+' giờ':hours?hours+' giờ '+minutes%60+' phút':(minutes||'<1')+' phút')
  }
  const details=machines.map(m=>{
    if(field!=='completedAtUtc'||!m.completedAtUtc)return ''
    const end=Date.parse(m.completedAtUtc)
    return [
      m.repairStartedAtUtc&&duration('Sửa',end-Date.parse(m.repairStartedAtUtc)),
      !m.deliveredAtUtc&&row.repairReadyCount>0&&duration('Chờ',now-end)
    ].filter(Boolean).join(' · ')
  })
  return <span title={machines.map((m,i)=>[m.model,m[field]?formatDateTime(m[field]):'—',details[i]].filter(Boolean).join(' · ')).join('\n')}>
    {formatDateTime(date)}
    {dates.length>0 && dates.length<machines.length&&<small> · {dates.length}/{machines.length} máy</small>}
    {details.map((detail,i)=>detail&&<small key={i} style={{display:'block'}}>{machines.length>1&&('#'+(i+1)+' · ')}{detail}</small>)}
  </span>
}
