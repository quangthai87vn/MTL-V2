import { quoteAvailability } from '../lib/quoteOptions'
import { useState } from 'react'
import { useInfiniteQuery } from '@tanstack/react-query'
import { Check, Minus, Package, Plus, Search, X } from 'lucide-react'
import { api } from '../lib/api'
import { currency } from '../lib/displayFormat'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import type { PagedResult, Product } from '../types'
import { intakeStock } from './intakeDraft'

type Item = Product & { availableQuantity?: number; hasSerials?: boolean }
export type Pick = { product: Item; quantity: number }

export function ProductThumb({ src }: { src?: string }) {
  const [failed, fail] = useState('')
  return <span className="ri-thumb">{src && failed !== src
    ? <img src={src} alt="" onError={() => fail(src)} /> : <Package size={22}/>}</span>
}

export function IntakePicker({ lines, cancel, done, sale, quote }: {
  quote?: { inventory: boolean; scope: string[] }
  sale?: boolean
  lines: {productId?: string; quantity: number}[]
  cancel: () => void
  done: (picks: Pick[]) => void
}) {
  const [search, setSearch] = useState('')
  const [expanded, expand] = useState('')
  const [picks, select] = useState<Pick[]>([])
  const term = search.trim()
  const settled = useDebouncedSearch(term, 300)
  const ready = settled === term && term.length >= 2
  const query = useInfiniteQuery({
    queryKey: ['intake-products', settled, quote ? 'quote' : 'in_stock', 'Active', ...(quote?.scope ?? [])],
    enabled: ready, retry: false, initialPageParam: 1,
    queryFn: ({signal, pageParam}) => api.get<PagedResult<Item>>(
      '/api/products?stock=' + (quote ? 'all' : 'in_stock') + '&status=Active&sort=repair&pageSize=12&page=' + pageParam + '&search=' + encodeURIComponent(settled), signal),
    getNextPageParam: page => page.page * page.pageSize < page.total ? page.page + 1 : undefined,
  })
  const rows = query.data?.pages.flatMap(page => page.items) ?? []
  function change(product: Item, delta: number) {
    select(prev => {
      const found = prev.find(p => p.product.id === product.id)
      if (!found) return delta > 0 ? [...prev, {product, quantity: 1}] : prev
      return prev.map(p => p === found ? {...p, quantity:p.quantity + delta} : p).filter(p => p.quantity > 0)
    })
  }
  const count = picks.reduce((n,p) => n + p.quantity, 0)
  const amount = picks.reduce((n,p) => n + p.quantity * p.product.salePrice, 0)
  return <div className="ri-frame ri-picker" role="dialog" aria-label="Chọn sản phẩm" aria-modal="true">
    <header className="ri-head"><h1>Chọn sản phẩm</h1><button onClick={cancel}>Hủy</button></header>
    <div className="ri-search">
      <div><Search size={19}/><input autoFocus placeholder="Tên, SKU hoặc model" aria-label="Tìm sản phẩm" value={search}
        onChange={e => setSearch(e.target.value)} enterKeyHint="search" onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur() }}/>
        {search && <button aria-label="Xóa từ khóa" onClick={e => {
          setSearch(''); e.currentTarget.parentElement?.querySelector('input')?.focus()
        }}><X size={18}/></button>}
      </div>
    </div>
    <div className="ri-scroll" key={settled}>
      <div className="ri-results">
        {term.length < 2 ? <p>Nhập ít nhất 2 ký tự để tìm sản phẩm.</p>
          : !ready || query.isPending ? <p role="status">Đang tìm sản phẩm…</p>
          : query.isError && !query.isFetchNextPageError ? <p role="alert">Không tải được sản phẩm.<button onClick={() => void query.refetch()}>Thử lại</button></p>
          : !rows.length ? <p>{quote ? 'Không tìm thấy sản phẩm.' : 'Không tìm thấy sản phẩm còn hàng.'}</p>
          : rows.map(item => {
            const quantity = picks.find(p => p.product.id === item.id)?.quantity ?? 0
            const existing = lines.reduce((n,l) => l.productId === item.id ? n + l.quantity : n, 0)
            const stock = quote
              ? { label: quoteAvailability(item, existing + quantity, quote.inventory), blocked: undefined }
              : sale && item.trackInventory && (item.availableQuantity == null || item.hasSerials == null)
              ? {label:'Chưa rõ tồn', blocked:'Tải lại để kiểm tra tồn'} : intakeStock(item, existing + quantity)
            return <article key={item.id} className="ri-hit">
              <ProductThumb src={item.primaryImageUrl}/>
              <div>
                <button className="ri-name" aria-expanded={expanded === item.id} onClick={() => expand(expanded === item.id ? '' : item.id)}>
                  {quote && expanded !== item.id ? <span>{item.name.split(' | ')[0]}</span> : <span>{item.name}</span>}
                </button>
                {quote && expanded !== item.id && <small className="qw-config">{item.name.split(' | ').slice(1).join(' · ')}</small>}
                <small>{item.sku} · {stock.label}</small>
                <strong>{currency.format(item.salePrice)}</strong>
                {!quote && item.hasSerials && <small>Chọn serial khi {sale ? 'bàn giao' : 'trả máy'}</small>}
                {existing > 0 && <small>Trên phiếu · {existing}</small>}
                {quantity > 0 && <div className="ri-count"><Check size={16}/> Đã chọn {quantity}
                  <button aria-label={'Giảm ' + item.sku} onClick={() => change(item,-1)}><Minus size={17}/></button>
                </div>}
                {stock.blocked && <small>{stock.blocked}</small>}
              </div>
              <button className="ri-plus" aria-label={'Thêm ' + item.sku} disabled={!!stock.blocked} onClick={() => change(item,1)}><Plus size={21}/></button>
            </article>
          })}
        {ready && query.hasNextPage && <button className="ri-outline" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
          {query.isFetchNextPageError ? 'Thử lại' : query.isFetchingNextPage ? 'Đang tải…' : 'Xem thêm'}
        </button>}
      </div>
    </div>
    <footer className="ri-foot"><div>
      <span><small>Đã chọn {count} sản phẩm</small><strong>{currency.format(amount)}</strong></span>
      <button className="ri-primary" onClick={() => done(picks)}>Xong</button>
    </div></footer>
  </div>
}
