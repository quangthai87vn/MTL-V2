import { ExcelButton } from '../components/Excel'
import { useNavigate } from 'react-router-dom'
import { useQuoteOptions } from '../lib/quoteOptions'
import { WooMenu, WooProgress } from '../components/WooCenter'
import { useWooJobs } from '../lib/useWooJobs'
import { ScanDialog } from '../components/SaleScanner'
import { useMobileLaunch, usePhoneLayout } from '../mobile/layout'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { currency, dateFormat } from '../lib/displayFormat'
import { compactProductSummary } from '../lib/productSummary'
import { labelBars } from '../lib/labelBars'
import './productCards.css'
import { MarketingLink } from '../components/MarketingLink'
import {
  AlertTriangle, ScanBarcode,
  CalendarDays,
  CheckSquare, CheckCircle2, Ellipsis,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ExternalLink,
  ImageOff,
  LayoutGrid,
  PackageOpen,
  PackageX,
  Pencil,
  Plus,
  Printer,
  RefreshCw,
  RotateCcw,
  Rows3,
  Search,
  Settings2,
  Trash2,
  UploadCloud,
  X,
} from 'lucide-react'
import { useMutation, useMutationState, useQuery, useQueryClient } from '@tanstack/react-query'
import { QuickProductDialog, type QuickField, type QuickTarget } from '../components/QuickProductDialog'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { FilterSheet, PageHeader } from '../components/PageHeader'
import { ProductEditorDialog } from '../components/ProductEditorDialog'
import { ProductLabelPrintDialog } from '../components/ProductLabelPrintDialog'
import { StatusBadge } from '../components/StatusBadge'
import { api } from '../lib/api'
import { invalidWooResponse, pullSummary, savedWarning, validCounts, validWooErrors, wooFailure, wooIssue, wooTrace, type WooPullResult } from '../lib/wooFeedback'
import { WooNotice } from '../components/WooNotice'
import { ProductSyncProgress, ProductSyncSpinner } from '../components/ProductSyncProgress'
import type { BulkProductResult, PagedResult, Product, ProductDetails, ProductFilterOptions } from '../types'


type ViewMode = 'grid' | 'card'
type StockFilter = 'all' | 'in_stock' | 'out_of_stock' | 'on_backorder'

type CatalogTask =
  | { kind: 'pull'; mode:'quick'|'full' }
  | { kind: 'push'; product: Product }
  | { kind: 'bulk'; action: string; ids: string[] }

function taskLabel(task: CatalogTask) {
  if (task.kind === 'pull') return 'Đang lấy sản phẩm mới nhất từ WooCommerce…'
  if (task.kind === 'push') return `Đang đồng bộ với WooCommerce · ${task.product.name}`
  const operation = task.action === 'push' ? 'đồng bộ' : task.action === 'draft' ? 'chuyển sang bản nháp'
    : task.action === 'publish' ? 'đăng bán' : 'chuyển vào thùng rác'
  return `Đang ${operation} ${task.ids.length} sản phẩm trên WooCommerce…`
}

export function ProductsPage() {
  const launch = useMobileLaunch()
  const initialSku = launch && 'sku' in launch ? launch.sku : ''
  const jobs=useWooJobs()
  const { hasPermission, user } = useAuth()
  const quotes = useQuoteOptions().data
  const [search, setSearch] = useState(initialSku)
  const [scanning, setScanning] = useState(false)
  const [scannedSku, setScannedSku] = useState(initialSku)
  const typedSearch = useDebouncedSearch(search.trim())
  const deferredSearch = scannedSku || typedSearch
  const phone = usePhoneLayout()
  const [savedView, setViewMode] = useState<ViewMode>(() => {
    const saved = localStorage.getItem('mtl-products-view')
    return saved==='card' || (!saved && window.innerWidth<768) ? 'card' : 'grid'
  })
  const viewMode = phone ? 'card' : savedView
  const [stock, setStock] = useState<StockFilter>('all')
  const [status, setStatus] = useState('')
  const [syncState, setSyncState] = useState('')
  const [category, setCategory] = useState('')
  const [brand, setBrand] = useState('')
  const [warning, setWarning] = useState('all')
  const [sort, setSort] = useState('newest')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(100)
  const [showFilters, setShowFilters] = useState(false)
  const [editorProductId, setEditorProductId] = useState<string | 'new' | null>(
    launch && 'create' in launch && launch.create === 'product' && hasPermission('products.manage') ? 'new' : null)
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set())
  const selectedProductsRef = useRef<Map<string, Product>>(new Map())
  const [labelProducts, setLabelProducts] = useState<Product[] | null>(null)
  const [saveNotice, setSaveNotice] = useState('')
  const [saveWarning, setSaveWarning] = useState('')
  const queryClient = useQueryClient()

  const [more,setMore] = useState<Product | null>(null)
  const [quick,setQuick] = useState<QuickTarget | null>(null)
  const openQuick = (product: Product, field: QuickField) => {
    if (!busy) setQuick({products:[product], field})
  }
  const counts = useQuery({queryKey:['products','counts'],queryFn: () => api.get<Record<string,number>>('/api/products/quick-counts')})
  useEffect(() => {
    if (!saveNotice) return
    const timer = window.setTimeout(() => setSaveNotice(''), 3000)
    return () => window.clearTimeout(timer)
  }, [saveNotice])
  const parameters = new URLSearchParams({ page: String(page), pageSize: String(pageSize), stock, sort })
  if (scannedSku) parameters.set('exactSku', scannedSku)
  else if (deferredSearch) parameters.set('search', deferredSearch)
  if (status) parameters.set('status', status)
  if (syncState) parameters.set('syncState', syncState)
  if (category.startsWith('id:')) parameters.set('categoryId', category.slice(3))
  if (category.startsWith('name:')) parameters.set('category', category.slice(5))
  if (brand) parameters.set('brand', brand)
  if (warning !== 'all') parameters.set('warning', warning)
  const excel = <ExcelButton params={parameters} kind="products" selected={[...selectedIds]} disabled={search.trim()!==deferredSearch}/>
  const query = useQuery({
    queryKey: ['products', scannedSku ? { exactSku: scannedSku } : deferredSearch, stock, status, syncState, category, brand, warning, sort, page, pageSize],
    enabled: search.trim() === deferredSearch,
    queryFn: ({ signal }) => {
      return api.get<PagedResult<Product>>(`/api/products?${parameters.toString()}`, signal)
    },
    placeholderData: phone || scannedSku ? undefined : previous => previous,
    staleTime: scannedSku ? 0 : undefined,
  })
  const filterOptionsQuery = useQuery({
    queryKey: ['product-filter-options'],
    queryFn: () => api.get<ProductFilterOptions>('/api/products/filter-options'),
    staleTime: 5 * 60 * 1000,
  })

  function clearNotices() {
    setSaveNotice('')
    setSaveWarning('')
  }

  // Observe writes on the existing QueryClient even after switching tabs and coming back.
  const mutationKey = ['catalog-sync', user?.companyId, user?.id]
  const [running] = useMutationState({
    filters: { mutationKey, status: 'pending' },
    select: mutation => mutation.state.variables as CatalogTask,
  })
  const catalog = useMutation({
    mutationKey,
    retry: false,
    networkMode: 'always',
    onMutate: clearNotices,
    mutationFn: async (task: CatalogTask) => {
      if (task.kind === 'pull') {
        const result = await api.post<WooPullResult | {jobId:string;status:string}>('/api/integrations/woocommerce/sync/products?mode='+task.mode)
      if (result && typeof result === 'object' && 'jobId' in result) {
        if (!result.jobId || result.status !== 'Queued') throw invalidWooResponse(result)
        await queryClient.invalidateQueries({queryKey:['woo-jobs']})
        return { message:'', warning:'' }
      }
        const message = pullSummary(result)
        const warning = result.errors.length
          ? [result.errors.length + ' mục cần kiểm tra. ' + wooTrace(result.traceId), ...result.errors.map(line => wooIssue(line))].join('\n')
          : ''
        return { message, warning }
      }
      if (task.kind === 'push') {
        const result = await api.post<{ verified: boolean; code?: string }>('/api/products/' + task.product.id + '/push-to-woocommerce')
        if (result?.verified !== true || result.code) throw invalidWooResponse(result)
        return { message: 'Đã đồng bộ và xác minh sản phẩm trên WooCommerce.', warning: '' }
      }
      const result = await api.post<BulkProductResult | {jobId:string;status:string}>('/api/products/bulk', { productIds: task.ids, action: task.action })
      if (result && typeof result === 'object' && 'jobId' in result) {
        if (!result.jobId || result.status !== 'Queued') throw invalidWooResponse(result)
        await queryClient.invalidateQueries({queryKey:['woo-jobs']})
        return { message:'', warning:'' }
      }
      if (!validWooErrors(result?.errors) || !validCounts(result.failed, result.processed) ||
          result.failed + result.processed !== task.ids.length || Boolean(result.failed) !== Boolean(result.errors.length)) throw invalidWooResponse(result)
      const message = 'Đã xử lý ' + result.processed + '/' + task.ids.length + ' sản phẩm.'
      const failures = result.errors.map(line => {
        const id = line.split(':')[0]!
        const product = selectedProductsRef.current.get(id) ?? query.data?.items.find(item => item.id === id)
        return wooIssue(line, product?.sku || product?.name)
      })
      const warning = result.failed || failures.length
        ? [(result.failed || failures.length) + ' sản phẩm lỗi. ' + wooTrace(result.traceId), ...failures].join('\n')
        : ''
      return { message, warning }
    },
    onSuccess: ({message, warning}, task) => {
      // Cached selections can hold pre-pull prices, names and tokens.
      if (task.kind === 'bulk' || task.kind === 'pull') clearSelection()
      if (warning) setSaveWarning(message + ' ' + warning)
      else setSaveNotice(message)
    },
    onError: (reason, task) => {
      const message = wooFailure(reason, task.kind === 'pull'
        ? 'Chưa xác nhận được kết quả lấy từ WordPress. Kiểm tra danh sách trước khi đồng bộ lại.'
        : 'Chưa xác nhận được kết quả. Kiểm tra MTL và WooCommerce trước khi gửi lại.')
      if (task.kind === 'pull') clearSelection()
      setSaveWarning(task.kind === 'push' ? task.product.name + ' · ' + message : message)
    },
    onSettled: () => {
      // Errors can also follow a partial write. Refresh the list and error counts in either case.
      void queryClient.invalidateQueries({ queryKey: ['products'] })
      void queryClient.invalidateQueries({ queryKey: ['product-filter-options'] })
    },
  })
  const task = catalog.isPending ? catalog.variables : running
  const pendingIds = task && new Set(task.kind === 'pull' ? [] : task.kind === 'push' ? [task.product.id] : task.ids)
  const busy = Boolean(task || editorProductId || quick)

  function startTask(next: CatalogTask) {
    // Also guard a second click before React has painted the disabled controls.
    if (busy || queryClient.isMutating({ mutationKey })) return
    if (next.kind === 'pull' && !window.confirm(
      'Lấy sản phẩm từ WordPress? MTL sẽ ưu tiên dữ liệu mới trên WordPress cho các trường đồng bộ và sao lưu bản sửa tại MTL đang lỗi trước khi thay thế.'
    )) return
    catalog.mutate(next)
  }

  function openEditor(id: string) {
    if (busy) return
    clearNotices()
    setEditorProductId(id)
  }

  const total = query.data?.total ?? 0
  const loadingProducts = query.isLoading || search.trim() !== deferredSearch || Boolean(scannedSku && query.isFetching)
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  const firstItem = total === 0 ? 0 : (page - 1) * pageSize + 1
  const lastItem = Math.min(page * pageSize, total)
  const sortField = <FilterSelect label="Sắp xếp" value={sort} onChange={(value) => { setSort(value); setPage(1) }}><option value="newest">Mới xuất bản gần đây</option><option value="updated">Mới cập nhật</option><option value="oldest">Cũ nhất trước</option><option value="price_desc">Giá cao đến thấp</option><option value="price_asc">Giá thấp đến cao</option><option value="name_asc">Tên A–Z</option><option value="stock_desc">Tồn kho nhiều nhất</option></FilterSelect>
  const activeFilterCount = [stock !== 'all', Boolean(status), Boolean(syncState), Boolean(category), Boolean(brand), warning !== 'all', sort !== 'newest'].filter(Boolean).length

  function changeView(mode: ViewMode) {
    setViewMode(mode)
    localStorage.setItem('mtl-products-view', mode)
  }

  function changeSearch(value: string) {
    setScannedSku('')
    setSearch(value)
    setPage(1)
  }

  function lookupSku(code: string) {
    setScanning(false)
    // A repeated scan may follow a stock or price change at another register.
    void queryClient.invalidateQueries({ queryKey: ['products', { exactSku: code }] })
    resetFilters()
    setScannedSku(code)
    setSearch(code)
    window.scrollTo(0, 0)
  }

  function resetFilters() {
    setScannedSku('')
    setSearch('')
    setStock('all')
    setStatus('')
    setSyncState('')
    setCategory('')
    setBrand('')
    setWarning('all')
    setSort('newest')
    setPage(1)
  }

  function toggleSelection(id: string) {
    setSelectedIds((current) => {
      const next = new Set(current)
      if (next.has(id)) {
        next.delete(id)
        selectedProductsRef.current.delete(id)
      } else if (next.size < 100) {
        next.add(id)
        const product = query.data?.items.find((item) => item.id === id)
        if (product) selectedProductsRef.current.set(id, product)
      }
      return next
    })
  }

  function togglePageSelection(products: Product[]) {
    setSelectedIds((current) => {
      const next = new Set(current)
      const allSelected = products.every((product) => next.has(product.id))
      products.forEach((product) => {
        if (allSelected) {
          next.delete(product.id)
          selectedProductsRef.current.delete(product.id)
        } else if (next.size < 100) {
          next.add(product.id)
          selectedProductsRef.current.set(product.id, product)
        }
      })
      return next
    })
  }

  function clearSelection() {
    selectedProductsRef.current.clear()
    setSelectedIds(new Set())
  }

  const sizeField = <label className={phone ? 'sales-filter-field' : undefined}><span>Mỗi trang</span>
    <select value={pageSize} onChange={event => {
      setPageSize(Number(event.target.value))
      setPage(1)
      if (phone && !showFilters) window.scrollTo(0, 0)
    }}>
      {[100, 200, 500].map(size => <option key={size} value={size}>{size}</option>)}
    </select>
  </label>
  const shortcuts = <div className="catalog-shortcuts">
    <nav aria-label="Lọc nhanh toàn danh mục">
      {Object.entries({all:'Tất cả',available:'Còn hàng',soldOut:'Hết hàng',draft:'Bản nháp',failed:'Lỗi đồng bộ'}).map(([key,label]) => {
        const chosen = stock === 'in_stock' ? 'available' : stock === 'out_of_stock' ? 'soldOut' : status === 'Draft' ? 'draft' : syncState === 'Failed' ? 'failed' : stock === 'all' && !status && !syncState ? 'all' : ''
        return <button key={key} aria-pressed={chosen === key} onClick={() => {
          setStock(key === 'available' ? 'in_stock' : key === 'soldOut' ? 'out_of_stock' : 'all')
          setStatus(key === 'draft' ? 'Draft' : '')
          setSyncState(key === 'failed' ? 'Failed' : '')
          setPage(1)
        }}>{label} <span>{counts.data?.[key]?.toLocaleString('vi-VN')}</span></button>
      })}
    </nav>
    {!phone && sortField}
  </div>

  function changePage(value: number) {
    setPage(value)
    if (phone) window.scrollTo(0, 0)
  }

  function openLabelPrint() {
    query.data?.items.forEach((product) => {
      if (selectedIds.has(product.id)) selectedProductsRef.current.set(product.id, product)
    })
    const products = [...selectedIds].map((id) => selectedProductsRef.current.get(id)).filter((product): product is Product => Boolean(product))
    if (products.length > 0) setLabelProducts(products)
  }

  const navigateQuote = useNavigate()
  function runBulk(action: string) {
    if (action === 'quote') {
      navigateQuote('/sales/quotes?new=1',{state:{products:Array.from(selectedProductsRef.current.values())}})
      return
    }
    if (busy) return
    if (action === 'stock') {
      setQuick({ products: Array.from(selectedProductsRef.current.values()), field: 'stock' })
      return
    }
    if (action === 'trash' && !window.confirm(`Đưa ${selectedIds.size} sản phẩm vào thùng rác trên WooCommerce?`)) return
    if (jobs.data?.active) return setSaveWarning('Đang có tác vụ đồng bộ. Vui lòng chờ.')
    startTask({kind: 'bulk', action, ids:[...selectedIds]})
  }

  const bulkBar = hasPermission('products.manage') && selectedIds.size > 0 &&
    <BulkActionBar quote={!!quotes?.manage} count={selectedIds.size} pending={busy} onAction={runBulk} onPrint={openLabelPrint} onClear={clearSelection} />

  return (
    <>
      {more && <dialog className="quick-product" ref={node => { if (node && !node.open) node.showModal() }} onCancel={() => setMore(null)}>
        <div className="catalog-more">
          <header><h2>Thao tác khác</h2><button className="icon-button" aria-label="Đóng" onClick={() => setMore(null)}><X size={18}/></button></header>
          <strong>{more.name}</strong>
          {hasPermission('woocommerce.manage') && <button className="secondary-button" onClick={() => {
            if (!busy && window.confirm('Đẩy toàn bộ dữ liệu sản phẩm lên WooCommerce?')) { startTask({kind: 'push', product: more}); setMore(null) }
          }}>Đồng bộ lại WooCommerce</button>}
          {hasPermission('products.manage') && <>
            <button className="secondary-button" onClick={() => { openEditor('copy:' + more.id); setMore(null) }}>Nhân bản thành bản nháp</button>
            {['draft','trash'].map(action => <button key={action} className={'secondary-button' + (action === 'trash' ? ' danger' : '')} onClick={() => {
              if (!window.confirm(action === 'trash' ? 'Đưa sản phẩm này vào thùng rác trên MTL và WooCommerce?' : 'Ngừng bán và chuyển sản phẩm sang bản nháp trên WooCommerce?')) return
              startTask({kind: 'bulk', action, ids: [more.id]})
              setMore(null)
            }}>{action === 'trash' ? 'Đưa vào thùng rác' : 'Ngừng bán · Chuyển bản nháp'}</button>)}
          </>}
        </div>
      </dialog>}
      {quick && <QuickProductDialog target={quick} close={() => setQuick(null)} done={(message, warning) => {
        setQuick(null)
        clearSelection()
        setSaveNotice(warning ? '' : message)
        setSaveWarning(warning ? [message, warning].filter(Boolean).join(' ') : '')
        void queryClient.invalidateQueries({queryKey:['products']})
        void queryClient.invalidateQueries({queryKey:['product-details']})
      }}/>}
      {scanning && <ScanDialog onClose={() => setScanning(false)} onCode={lookupSku}/>}
      <PageHeader
        phoneTools={{
          filterLabel: 'Bộ lọc sản phẩm', count: activeFilterCount, openFilters: () => setShowFilters(true),
          search, placeholder: 'Tên, SKU, mã Woo…', onSearch: changeSearch, loading: query.isFetching || search.trim() !== deferredSearch,
          scanner: <button type="button" aria-label="Quét mã sản phẩm" onClick={() => setScanning(true)}><ScanBarcode size={24}/></button>,
        }}
        eyebrow=""
        title="SẢN PHẨM"
        description=""
        actions={
          <>
            {excel}
            {hasPermission('woocommerce.manage') && <WooMenu phone={phone} busy={busy} start={mode=>startTask({kind:'pull',mode})}/>}
            {hasPermission('products.manage') && <button type="button" aria-label="Thêm sản phẩm" title="Thêm sản phẩm"
              className="primary-button" disabled={busy} onClick={() => openEditor('new')}><Plus size={18} />{!phone && ' Thêm sản phẩm'}</button>}
          </>
        }
      />

      <WooProgress/>
      {task && <ProductSyncProgress label={taskLabel(task)} />}
      {(query.isError || filterOptionsQuery.isError) && <div className="form-alert"><WooNotice text={wooFailure(query.error ?? filterOptionsQuery.error, 'Chưa tải được danh sách hoặc bộ lọc sản phẩm.')} /></div>}
      {saveNotice && <div role="status" className="form-success catalog-toast">{saveNotice}</div>}
      {saveWarning && <div role="alert" className="form-warning product-save-notice"><WooNotice key={saveWarning} text={saveWarning} /><button className="icon-button" aria-label="Đóng cảnh báo" onClick={() => setSaveWarning('')}><X size={16}/></button></div>}
      {phone && bulkBar}
      <section className="panel product-browser">
        {!phone && <>
          {shortcuts}
          <div className="product-toolbar">
            <label className="search-box product-search">
              {search.trim() !== deferredSearch || query.isFetching ? <span className="search-spinner" aria-hidden="true" /> : <Search size={19} />}
              <input aria-label="Tìm sản phẩm" value={search} onChange={event => changeSearch(event.target.value)} placeholder="Tìm tên, SKU, mã Woo, thương hiệu hoặc danh mục…" />
              {search && <button type="button" className="search-clear" onClick={() => changeSearch('')} aria-label="Xóa nội dung tìm kiếm"><X size={16} /></button>}
            </label>

            <div className="product-toolbar-right">
              <span className="product-total"><strong>{total.toLocaleString('vi-VN')}</strong> sản phẩm</span>
              <button type="button" className={`secondary-button sales-filter-toggle ${showFilters ? 'is-open' : ''}`} onClick={() => setShowFilters((value) => !value)} aria-expanded={showFilters} aria-label="Bộ lọc sản phẩm" aria-controls="product-filter-panel"><Settings2 size={16} /><span>Bộ lọc</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}<ChevronDown className="sales-filter-toggle-chevron" size={15} /></button>
              <div className="view-switcher" aria-label="Kiểu hiển thị">
                <button className={viewMode === 'grid' ? 'is-active' : ''} onClick={() => changeView('grid')} aria-pressed={viewMode === 'grid'} title="Hiển thị dạng danh sách"><Rows3 size={17} /> Danh sách</button>
                <button className={viewMode === 'card' ? 'is-active' : ''} onClick={() => changeView('card')} aria-pressed={viewMode === 'card'} title="Hiển thị dạng thẻ"><LayoutGrid size={17} /> Thẻ</button>
              </div>
            </div>
          </div>
        </>}
        {showFilters && <FilterSheet title="Bộ lọc sản phẩm" close={() => setShowFilters(false)} reset={resetFilters}>
        {phone && shortcuts}
        <div className="sales-filter-panel product-filter-panel" id="product-filter-panel">
          <div className="sales-filter-panel-head">
            <div><strong>Lọc danh mục sản phẩm</strong><span>Thu hẹp danh sách theo kho, trạng thái xuất bản và dữ liệu WooCommerce.</span></div>
            {activeFilterCount > 0 && <button type="button" className="sales-filter-reset" onClick={resetFilters}><RotateCcw size={14} /> Đặt lại bộ lọc</button>}
          </div>
          <div className="sales-filter-grid product-filter-grid">
            {phone && sizeField}
            {phone && sortField}
            <FilterSelect label="Tồn kho" value={stock} onChange={(value) => { setStock(value as StockFilter); setPage(1) }}><option value="all">Tất cả tồn kho</option><option value="in_stock">Còn hàng</option><option value="out_of_stock">Hết hàng</option><option value="on_backorder">Cho phép đặt trước</option></FilterSelect>
            <FilterSelect label="Trạng thái" value={status} onChange={(value) => { setStatus(value); setPage(1) }}><option value="">Tất cả trạng thái</option><option value="Active">Đang bán</option><option value="Draft">Bản nháp</option><option value="Inactive">Tạm ẩn</option><option value="Discontinued">Ngừng kinh doanh</option></FilterSelect>
            <FilterSelect label="Đồng bộ" value={syncState} onChange={(value) => { setSyncState(value); setPage(1) }}><option value="">Tất cả đồng bộ</option><option value="Synced">Đã đồng bộ</option><option value="NotLinked">Chưa liên kết</option><option value="PendingPush">Chờ đẩy lên Woo</option><option value="PendingPull">Chờ lấy từ Woo</option><option value="Conflict">Xung đột</option><option value="Failed">Đồng bộ lỗi</option></FilterSelect>
            <FilterSelect label="Danh mục" value={category} onChange={(value) => { setCategory(value); setPage(1) }}><option value="">Tất cả danh mục</option>{filterOptionsQuery.data?.categories.map((item) => <option key={`${item.wooCategoryId}-${item.path}`} value={item.wooCategoryId ? `id:${item.wooCategoryId}` : `name:${item.name}`}>{`${'— '.repeat(item.depth)}${item.name}`} ({item.count})</option>)}</FilterSelect>
            <FilterSelect label="Thương hiệu" value={brand} onChange={(value) => { setBrand(value); setPage(1) }}><option value="">Tất cả thương hiệu</option>{filterOptionsQuery.data?.brands.map((item) => <option key={item.name} value={item.name}>{item.name} ({item.count})</option>)}</FilterSelect>
            <FilterSelect label="Cảnh báo dữ liệu" value={warning} onChange={(value) => { setWarning(value); setPage(1) }}><option value="all">Tất cả dữ liệu</option><option value="missing_any">Thiếu ảnh hoặc giá</option><option value="missing_image">Thiếu ảnh</option><option value="missing_price">Thiếu giá bán</option></FilterSelect>

          </div>
        </div>
        </FilterSheet>}

        {!phone && bulkBar}

        <div className="product-results" key={JSON.stringify([viewMode, page, pageSize, deferredSearch, stock, status, syncState, category, brand, warning, sort])}>
          {viewMode === 'grid'
            ? <ProductTable onQuick={openQuick} products={query.data?.items ?? []} isLoading={loadingProducts} canPush={hasPermission('woocommerce.manage')} canEdit={hasPermission('products.manage')} selectedIds={selectedIds} onToggle={toggleSelection} onTogglePage={togglePageSelection} onEdit={openEditor} pendingIds={pendingIds} onMore={setMore} />
            : <ProductCards onPrint={p => setLabelProducts([p])} onQuick={openQuick} products={query.data?.items ?? []} isLoading={loadingProducts} canPush={hasPermission('woocommerce.manage')} canEdit={hasPermission('products.manage')} selectedIds={selectedIds} onToggle={toggleSelection} onEdit={openEditor} pendingIds={pendingIds} onMore={setMore} onResetFilters={resetFilters} />}

          {!loadingProducts && query.data?.items.length === 0 && viewMode === 'grid' && <EmptyProducts onResetFilters={resetFilters} />}
        </div>

        <div className="pagination-bar">
          <div className="pagination-summary">
            <span>Hiển thị <strong>{firstItem}–{lastItem}</strong> trên <strong>{total.toLocaleString('vi-VN')}</strong></span>
            {sizeField}
          </div>
          <nav className="pagination" aria-label="Phân trang sản phẩm">
            <button onClick={() => changePage(Math.max(1, page - 1))} disabled={page <= 1} aria-label="Trang trước"><ChevronLeft size={18} /></button>
            {paginationItems(page, pageCount).map((item, index) => item === '…' ? <span key={`ellipsis-${index}`}>…</span> : <button key={item} className={item === page ? 'is-active' : ''} onClick={() => changePage(item)} aria-current={item === page ? 'page' : undefined}>{item}</button>)}
            <button onClick={() => changePage(Math.min(pageCount, page + 1))} disabled={page >= pageCount} aria-label="Trang sau"><ChevronRight size={18} /></button>
          </nav>
        </div>
      </section>

      {editorProductId && <ProductEditorDialog
        duplicate={editorProductId.startsWith('copy:')}
        productId={editorProductId === 'new' ? undefined : editorProductId.replace(/^copy:/,'')}
        filterOptions={filterOptionsQuery.data}
        onClose={() => setEditorProductId(null)}
        onSaved={(savedProduct: ProductDetails, wasEditing: boolean) => {
          setEditorProductId(null)
          setPage(1)
          if (savedProduct.syncWarning || savedProduct.syncErrorCode || savedProduct.syncState !== 'Synced') {
            setSaveNotice('')
            setSaveWarning(savedWarning(savedProduct))
          } else if (!labelBars(savedProduct.sku).length) {
            setSaveNotice('')
            setSaveWarning(`Đã lưu và đồng bộ “${savedProduct.name}”. Chưa thể in tem mã vạch 50 × 30 mm.\nVào Kiểm kê kho hàng, chọn SKU riêng gồm 1–12 ký tự ASCII in được, ví dụ SP-1234.`)
          } else {
            setSaveWarning('')
            setSaveNotice(`${wasEditing ? 'Đã cập nhật' : 'Đã thêm'} “${savedProduct.name}” trong MTL.V2 · WooCommerce — ${syncLabel(savedProduct.syncState)}`)
          }
          void queryClient.invalidateQueries({ queryKey: ['products'] })
          void queryClient.invalidateQueries({ queryKey: ['product-filter-options'] })
        }}
        onDeleted={() => { setEditorProductId(null); clearSelection(); void queryClient.invalidateQueries({ queryKey: ['products'] }); void queryClient.invalidateQueries({ queryKey: ['product-filter-options'] }) }}
      />}
      {labelProducts && <ProductLabelPrintDialog products={labelProducts} onClose={() => setLabelProducts(null)} />}
    </>
  )
}

function FilterSelect({ label, value, onChange, children }: { label: string; value: string; onChange: (value: string) => void; children: ReactNode }) {
  return <label className="sales-filter-field"><span>{label}</span><span className="sales-filter"><select value={value} onChange={(event) => onChange(event.target.value)}>{children}</select><ChevronDown size={15} /></span></label>
}

function ProductTable({ onQuick, products, isLoading, canPush, canEdit, pendingIds, selectedIds, onToggle, onTogglePage, onEdit, onMore }: { onQuick: (product: Product, field: QuickField) => void; products: Product[]; isLoading: boolean; canPush: boolean; canEdit: boolean; pendingIds?: Set<string>; selectedIds: Set<string>; onToggle: (id: string) => void; onTogglePage: (products: Product[]) => void; onEdit: (id: string) => void; onMore: (product: Product) => void }) {
  const locked = Boolean(pendingIds)
  const allSelected = products.length > 0 && products.every((product) => selectedIds.has(product.id))
  const exceedsLimit = new Set([...selectedIds, ...products.map(p => p.id)]).size > 100
  return <table className="data-table product-table wordpress-product-table"><thead><tr><th className="select-column"><input type="checkbox" checked={allSelected} disabled={locked || !canEdit || products.length === 0 || exceedsLimit} title={exceedsLimit ? "Chọn tối đa 100 sản phẩm mỗi lượt" : undefined} onChange={() => onTogglePage(products)} aria-label="Chọn tất cả sản phẩm trang này" /></th><th>Tên sản phẩm</th><th>SKU</th><th>Tồn kho</th><th>Giá</th><th>Danh mục</th><th>Thẻ</th><th>Thương hiệu</th><th>Xuất bản</th><th>Đồng bộ</th><th>Thao tác</th></tr></thead><tbody>
    {isLoading && <tr><td colSpan={11} className="empty-cell"><RefreshCw className="spin" /> Đang tải dữ liệu…</td></tr>}
    {!isLoading && products.map((product) => {
      const outOfStock = product.availability === 'OutOfStock'
      const onBackorder = product.availability === 'OnBackorder'
      return <tr key={product.id} className={`product-row${outOfStock ? ' is-out-of-stock' : ''}${onBackorder ? ' is-backorder' : ''}`}>
        <td className="select-column"><input type="checkbox" checked={selectedIds.has(product.id)} disabled={locked || !canEdit} onChange={() => onToggle(product.id)} aria-label={`Chọn ${product.name}`} /></td>
        <td><div className="product-cell"><ProductThumbnail product={product} canEdit={canEdit} locked={locked} onEdit={onEdit} /><span className="product-identity"><button type="button" onClick={() => canEdit && onEdit(product.id)} disabled={locked || !canEdit}>{product.name}</button><small>{product.slug ? `/${product.slug}` : 'Chưa có đường dẫn'}</small><ProductWarnings product={product} /></span></div></td>
        <td data-label="SKU" className="product-sku"><CopySku product={product}/></td>
        <td data-label="Tồn kho"><button className="catalog-edit" disabled={locked || !canEdit} title="Sửa trạng thái kho" onClick={() => onQuick(product,'stock')}><AvailabilityBadge product={product} /></button></td>
        <td data-label="Giá"><button className="catalog-edit sale-price" disabled={locked || !canEdit} title="Sửa giá bán" onClick={() => onQuick(product,'price')}>{currency.format(product.salePrice)}</button>{product.regularPrice && product.regularPrice > product.salePrice ? <small className="regular-price">{currency.format(product.regularPrice)}</small> : null}</td>
        <td data-label="Danh mục"><ProductTaxonomy values={product.categoryNames?.length ? product.categoryNames : product.categoryName ? [product.categoryName] : []} empty="Chưa phân loại" /></td>
        <td data-label="Thẻ"><ProductTaxonomy values={(product.tags ?? []).map((tag) => tag.name)} empty="—" compact /></td>
        <td data-label="Thương hiệu">{product.brand || '—'}</td>
        <td data-label="Xuất bản"><StatusBadge tone={product.status === 'Active' ? 'success' : 'neutral'}>{statusLabel(product.status)}</StatusBadge><button className="catalog-edit catalog-date" title="Sửa ngày xuất bản" disabled={locked || !canEdit} onClick={() => onQuick(product,'date')}><CalendarDays size={13} /> {dateFormat.format(new Date(product.createdAtUtc))}</button></td>
        <td data-label="Đồng bộ"><SyncBadge product={product} pending={pendingIds?.has(product.id)} /></td>
        <td><div className="product-row-actions"><MarketingLink product={product.id}/>{product.wooPermalink && <a className="icon-button" href={product.wooPermalink} target="_blank" rel="noreferrer" title="Mở trên website"><ExternalLink size={17} /></a>}{canEdit && <button className="icon-button" title="Chỉnh sửa" disabled={locked} onClick={() => onEdit(product.id)}><Pencil size={17} /></button>}{(canEdit || canPush) && <button className="icon-button" title="Thao tác khác" disabled={locked} onClick={() => onMore(product)}><Ellipsis size={17}/></button>}</div></td>
      </tr>
    })}
  </tbody></table>
}

function ProductTaxonomy({ values, empty, compact = false }: { values: string[]; empty: string; compact?: boolean }) {
  if (values.length === 0) return <span className="product-taxonomy-empty">{empty}</span>
  const visible = values.slice(0, compact ? 2 : 3)
  return <div className={`product-taxonomy${compact ? ' compact' : ''}`}>{visible.map((value) => <span key={value}>{value}</span>)}{values.length > visible.length && <small>+{values.length - visible.length}</small>}</div>
}

function ProductCards({ onPrint, onQuick, products, isLoading, canPush, canEdit, pendingIds, selectedIds, onToggle, onEdit, onMore, onResetFilters }: { onPrint: (p: Product) => void; onQuick: (product: Product, field: QuickField) => void; products: Product[]; isLoading: boolean; canPush: boolean; canEdit: boolean; pendingIds?: Set<string>; selectedIds: Set<string>; onToggle: (id: string) => void; onEdit: (id: string) => void; onMore: (product: Product) => void; onResetFilters: () => void }) {
  const phone = usePhoneLayout()
  const locked = Boolean(pendingIds)
  if (isLoading) return <div className="product-card-grid" data-selecting={selectedIds.size > 0}>{Array.from({ length: 12 }, (_, index) => <div className="product-card skeleton-card" key={index} />)}</div>
  if (products.length === 0) return <EmptyProducts onResetFilters={onResetFilters} />

  return <div className="product-card-grid" data-selecting={selectedIds.size > 0}>{products.map((product) => {
    const outOfStock = product.availability === 'OutOfStock'
    const onBackorder = product.availability === 'OnBackorder'
    const summary = phone && canEdit ? compactProductSummary(product.name) : null
    const details = <>
      <button className="catalog-edit catalog-date" title="Sửa ngày xuất bản" disabled={locked || !canEdit} onClick={() => onQuick(product,'date')}><CalendarDays size={13} /> {dateFormat.format(new Date(product.createdAtUtc))}</button>
      <SyncBadge product={product} compact pending={pendingIds?.has(product.id)} />
    </>
    return <article className={`product-card${outOfStock ? ' is-out-of-stock' : ''}${onBackorder ? ' is-backorder' : ''}${selectedIds.has(product.id) ? ' is-selected' : ''}`} key={product.id}>
      {canEdit && <label className="card-selector"><input type="checkbox" checked={selectedIds.has(product.id)} disabled={locked} onChange={() => onToggle(product.id)} aria-label={`Chọn ${product.name}`} /><span><CheckSquare size={15} /></span></label>}
      {canEdit ? <button type="button" className="product-card-media product-media-edit" disabled={locked} onClick={() => onEdit(product.id)} aria-label={`Sửa ${product.name}`} title="Nhấp vào ảnh để sửa sản phẩm">
        {product.primaryImageUrl ? <img src={product.primaryImageUrl} alt={product.name} loading="lazy" /> : <div className="product-image-fallback"><PackageOpen size={34} /><span>Chưa có ảnh</span></div>}
      </button> : product.wooPermalink ? <a className="product-card-media" href={product.wooPermalink} target="_blank" rel="noreferrer" title="Mở sản phẩm trên website">
        {product.primaryImageUrl ? <img src={product.primaryImageUrl} alt={product.name} loading="lazy" /> : <div className="product-image-fallback"><PackageOpen size={34} /><span>Chưa có ảnh</span></div>}
      </a> : <div className="product-card-media">
        {product.primaryImageUrl ? <img src={product.primaryImageUrl} alt={product.name} loading="lazy" /> : <div className="product-image-fallback"><PackageOpen size={34} /><span>Chưa có ảnh</span></div>}
      </div>}
      <button className="catalog-edit catalog-stock" title="Sửa trạng thái kho" disabled={locked || !canEdit} onClick={() => onQuick(product,'stock')}><AvailabilityBadge product={product} compact /></button>
      {product.status !== 'Active' && <span className="card-status">{statusLabel(product.status)}</span>}
      <div className="product-card-body">
        <div className="product-card-meta"><span>{product.categoryName ?? product.brand ?? 'Sản phẩm'}</span><CopySku product={product}/></div>
        <button className="product-card-title" type="button" onClick={() => canEdit && onEdit(product.id)}
          disabled={locked || !canEdit} title={product.name} aria-label={summary ? product.name : undefined}>
          {summary ? <>{summary.model}<span className="catalog-specs">{summary.specs}</span></> : product.name}
        </button>
        <ProductWarnings product={product} />
        <div className="card-price"><button className="catalog-edit sale-price" title="Sửa giá bán" disabled={locked || !canEdit} onClick={() => onQuick(product,'price')}>{currency.format(product.salePrice)}</button>{product.regularPrice && product.regularPrice > product.salePrice ? <del>{currency.format(product.regularPrice)}</del> : null}</div>
        {phone && <div className="phone-product-details">{details}</div>}
      </div>
      <footer className="product-card-footer">{!phone && details}<span className="card-actions">
        {canEdit && phone && <button type="button" className="catalog-print" title="In tem" onClick={() => onPrint(product)}>
          <Printer size={18} aria-hidden="true"/> In tem
        </button>}
        {!phone && <MarketingLink product={product.id}/>}{product.wooPermalink && <a className="icon-button" href={product.wooPermalink} target="_blank" rel="noreferrer" title="Mở trên website"><ExternalLink size={16} /></a>}{canEdit && <button className="icon-button" title="Chỉnh sửa" disabled={locked} onClick={() => onEdit(product.id)}><Pencil size={16} /></button>}{(canEdit || canPush) && <button className="icon-button" title="Thao tác khác" disabled={locked} onClick={() => onMore(product)}><Ellipsis size={17} /></button>}</span></footer>
    </article>
  })}</div>
}

function ProductThumbnail({ product, canEdit, locked, onEdit }: { product: Product; canEdit: boolean; locked: boolean; onEdit: (id: string) => void }) {
  const content = product.primaryImageUrl ? <img src={product.primaryImageUrl} alt="" loading="lazy" /> : <PackageOpen size={19} />
  if (canEdit) {
    return <button type="button" className="product-thumb product-media-edit" disabled={locked} onClick={() => onEdit(product.id)} aria-label={`Sửa ${product.name}`} title="Nhấp vào ảnh để sửa sản phẩm">{content}</button>
  }
  return product.wooPermalink
    ? <a className="product-thumb" href={product.wooPermalink} target="_blank" rel="noreferrer" title="Mở trên website">{content}</a>
    : <span className="product-thumb">{content}</span>
}

function SyncBadge({product, pending, compact}: {product: Product; pending?: boolean; compact?: boolean}) {
  if (pending) return <span role="img" title="Đang xử lý" aria-label="Đang xử lý"><ProductSyncSpinner /></span>
  return <span title={syncLabel(product.syncState)}>{compact && product.syncState === 'Synced'
    ? <CheckCircle2 color="#147653" size={16} aria-label="Đã đồng bộ"/>
    : <StatusBadge tone={syncTone(product.syncState)}>{syncLabel(product.syncState)}</StatusBadge>}</span>
}

function ProductWarnings({ product }: { product: Product }) {
  if (product.primaryImageUrl && product.salePrice > 0) return null
  return <span className="product-warnings">
    {!product.primaryImageUrl && <span><ImageOff size={12} /> Thiếu ảnh</span>}
    {product.salePrice <= 0 && <span><AlertTriangle size={12} /> Thiếu giá</span>}
  </span>
}

function AvailabilityBadge({ product, compact = false }: { product: Product; compact?: boolean }) {
  if (product.availability === 'OutOfStock') return <span className="stock-badge out"><PackageX size={14} /> Hết hàng</span>
  if (product.availability === 'OnBackorder') return <span className="stock-badge backorder"><PackageOpen size={14} /> Đặt trước</span>
  const quantity = product.trackInventory ? `${compact ? 'Còn ' : ''}${product.stockQuantity.toLocaleString('vi-VN')}${compact ? '' : ' sản phẩm'}` : 'Còn hàng'
  return <span className="stock-badge in">{quantity}</span>
}

function EmptyProducts({ onResetFilters }: { onResetFilters: () => void }) {
  return <div className="product-empty"><span><PackageOpen size={34} /></span><h3>Không tìm thấy sản phẩm</h3><p>Thử thay đổi từ khóa hoặc xóa các bộ lọc đang áp dụng.</p><button className="secondary-button" onClick={onResetFilters}><X size={16} /> Xóa bộ lọc</button></div>
}

function BulkActionBar({ quote, count, pending, onAction, onPrint, onClear }: { quote:boolean; count: number; pending: boolean; onAction: (action: string) => void; onPrint: () => void; onClear: () => void }) {
  const phone = usePhoneLayout()
  const menu = useRef<HTMLDialogElement>(null)
  function run(action: string) {
    menu.current?.close()
    onAction(action)
  }
  const print = <button type="button" className="primary-button bulk-print-button" onClick={onPrint} disabled={pending}>
    <Printer size={16} /> In tem
  </button>
  const clear = <button type="button" className="icon-button" onClick={onClear} disabled={pending} aria-label="Bỏ chọn"><X size={18} /></button>
  const actions = <>
    {quote && <button type="button" className="secondary-button" disabled={pending} onClick={()=>onAction('quote')}>Lập báo giá</button>}
    <button type="button" className="secondary-button" onClick={() => run('stock')} disabled={pending}>Trạng thái kho</button>
    <button type="button" className="secondary-button" onClick={() => run('push')} disabled={pending}><UploadCloud size={16} /> Đồng bộ Woo</button>
    <button type="button" className="secondary-button" onClick={() => run('publish')} disabled={pending}>Đăng bán</button>
    <button type="button" className="secondary-button" onClick={() => run('draft')} disabled={pending}>Chuyển bản nháp</button>
    <button type="button" className="bulk-trash" onClick={() => run('trash')} disabled={pending}><Trash2 size={16} /> Thùng rác</button>
  </>
  if (phone) return <div className="product-bulk-phone">
    <strong role="status">Đã chọn {count}<small>Tối đa 100 sản phẩm</small></strong>
    {print}
    <button type="button" className="icon-button" aria-label="Thao tác khác cho sản phẩm đã chọn"
      aria-haspopup="dialog" disabled={pending} onClick={() => menu.current?.showModal()}><Ellipsis size={20}/></button>
    {clear}
    <dialog ref={menu} className="quick-product" aria-labelledby="catalog-bulk-title">
      <div className="catalog-more">
        <header><h2 id="catalog-bulk-title">Đã chọn {count} sản phẩm</h2>
          <button type="button" className="icon-button" aria-label="Đóng" onClick={() => menu.current?.close()}><X size={18}/></button>
        </header>
        {actions}
      </div>
    </dialog>
  </div>
  return <div className="bulk-action-bar">
    <div><CheckSquare size={18} /><strong>Đã chọn {count} sản phẩm</strong><small>Tối đa 100 sản phẩm mỗi lượt</small></div>
    <span className="bulk-buttons">{print}{actions}{clear}</span>
  </div>
}

function paginationItems(current: number, total: number): Array<number | '…'> {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1)
  const pages = new Set([1, total, current - 1, current, current + 1])
  const sorted = [...pages].filter((value) => value >= 1 && value <= total).sort((a, b) => a - b)
  const result: Array<number | '…'> = []
  sorted.forEach((value, index) => {
    const previous = sorted[index - 1]
    if (previous !== undefined && value - previous > 1) result.push('…')
    result.push(value)
  })
  return result
}

function statusLabel(status: Product['status']) {
  return ({ Active: 'Đang bán', Draft: 'Bản nháp', Inactive: 'Tạm ẩn', Discontinued: 'Ngừng bán' })[status]
}

function syncLabel(state: Product['syncState']) {
  return ({ NotLinked: 'Chưa liên kết', Synced: 'Đã đồng bộ', PendingPush: 'Chờ đẩy', PendingPull: 'Chờ lấy', Conflict: 'Xung đột', Failed: 'Lỗi' })[state]
}

function syncTone(state: Product['syncState']): 'success' | 'danger' | 'warning' | 'neutral' {
  if (state === 'Synced') return 'success'
  if (state === 'Failed' || state === 'Conflict') return 'danger'
  if (state === 'PendingPush' || state === 'PendingPull') return 'warning'
  return 'neutral'
}

function CopySku({product}:{product:Product}){
  const [copied,mark]=useState(false)
  if(!product.sku)return <span>Thiếu SKU</span>
  return <button type="button" className="sku-copy" title="Sao chép SKU" onClick={async e=>{const el=e.currentTarget;try{await navigator.clipboard.writeText(product.sku);el.title='Đã sao chép';mark(true);window.setTimeout(()=>mark(false),1300)}catch{window.prompt('Sao chép SKU',product.sku)}}}>{copied?'Đã chép':product.sku}</button>
}
