import {customerSearch, type Candidate} from '../lib/customerSearch'
import { useEffect, useId, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { apiFetch } from '../lib/api'
import { ChevronRight, Search } from 'lucide-react'
import { localPhone } from '../lib/customerProfile'

import type { CustomerLookup } from '../types'
import { useAuth } from '../auth/AuthProvider'

export type Client = { id?: string; phone: string; name: string }
export type Selected = CustomerLookup | { id?: undefined; fullName: string; phone: string; email?: string; address?: string; notes?: string }

export function Initials({ name }: { name: string }) {
  return <span className="ri-initials" aria-hidden="true">{name.trim().split(/\s+/).slice(-2).map(s => s[0]).join('').toUpperCase()}</span>
}

type Results = { items: Candidate[] }
type DirectoryProps = {
  initial: string
  seller?: boolean
  busy: boolean
  change: (phone: string) => void
  select: (row: Candidate) => void
  add: (phone: string) => React.ReactNode
}

export function CustomerFinder({ initial, seller, busy, change, select, add }: DirectoryProps) {
  const [query, setQuery] = useState(initial)
  const [composing, compose] = useState(false)
  const [items, results] = useState<Candidate[]>()
  const [failed, error] = useState(false)
  const [attempt, retry] = useState(0)
  const [active, highlight] = useState(-1)
  const [dismissed, hide] = useState(false)
  const request = useRef<AbortController | null>(null)
  const list = useId()
  const term = query.trim().replace(/\s+/g, ' ')
  const phone = /^\+?[\d .()-]+$/.test(term) ? localPhone(term) : ''
  const ready = !composing && !dismissed && ((term.match(/\p{L}/gu)?.length ?? 0) >= 2 || phone.length >= 3)
  const minimum = seller ? 9 : 8
  useEffect(() => {
    if (!ready) return
    const controller = new AbortController()
    request.current = controller
    const timer = window.setTimeout(async () => {
      const signal = controller.signal
      if (signal.aborted) return
      try {
        const data = seller ? await apiFetch<Results>('/api/trade-ins/customers/search', {
          method:'POST', body:JSON.stringify({ search:term }), signal, cache:'no-store',
        }) : await customerSearch<Results>(term, signal)
        if (!signal.aborted) results(data.items)
      } catch {
        if (!signal.aborted) error(true)
      }
    }, 300)
    return () => { window.clearTimeout(timer); controller.abort() }
  }, [query, term, ready, attempt, seller])
  function reset() {
    request.current?.abort()
    error(false); results(undefined); highlight(-1); hide(false)
  }
  function input(value:string) {
    reset(); setQuery(value)
    change(/^\+?[\d\s.()-]+$/.test(value.trim()) ? localPhone(value) : '')
  }
  function choose(row:Candidate) {
    if (busy || localPhone(row.phone).length < minimum) return
    request.current?.abort()
    select(row)
  }
  return <section className="ri-card ri-lookup">
    <label>Tên hoặc số điện thoại
      <span className="ri-input"><Search size={19}/><input type="search" autoComplete="off" value={query}
        role="combobox" aria-controls={list} aria-expanded={!!items?.length && ready} aria-autocomplete="list"
        aria-activedescendant={active < 0 ? undefined : list + active}
        disabled={busy} maxLength={200} placeholder={seller?'Tìm người bán':'Tìm khách hàng'}
        onCompositionStart={()=>{ reset(); compose(true) }}
        onCompositionEnd={e=>{ input(e.currentTarget.value); compose(false) }}
        onFocus={()=>{if(dismissed)hide(false)}}
        onChange={e=>{ if(composing)setQuery(e.currentTarget.value); else input(e.currentTarget.value) }}
        onKeyDown={e=>{
          if (composing || e.nativeEvent.isComposing) return
          if (e.key === 'Escape' && ready) {
            e.stopPropagation(); e.preventDefault(); reset(); hide(true)
          } else if (items?.length && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
            e.preventDefault()
            const next = e.key === 'ArrowDown' ? (active+1)%items.length : active<=0 ? items.length-1 : active-1
            highlight(next)
            document.getElementById(list + next)?.scrollIntoView({block:'nearest'})
          } else if (e.key === 'Enter') {
            e.preventDefault()
            if (items?.[active]) choose(items[active])
          }
        }}/></span>
    </label>
    {!ready ? <small>Nhập từ 2 chữ hoặc 3 chữ số.</small> :
      failed ? <div role="alert">Không tải được danh sách. <button className="ri-text" onClick={()=>{reset(); retry(attempt+1)}}>Thử lại</button></div>
      : !items ? <p role="status">Đang tìm…</p> : <>
        {!items.length && <p role="status">Chưa tìm thấy hồ sơ.{phone.length < minimum && ' Nhập đủ số điện thoại để thêm mới.'}</p>}
        {!!items.length && <div role="listbox" id={list} aria-label={seller?'Người bán':'Khách hàng'}>
          {items.map((c,i) => {
            const invalid = localPhone(c.phone).length < minimum
            return <button type="button" className="ri-result" role="option" aria-selected={active===i} id={list+i}
              key={c.id} disabled={busy || invalid} onClick={()=>choose(c)}>
              <Initials name={c.fullName}/><span><strong>{c.fullName}</strong>
                <small><b>{invalid?'Cần bổ sung số điện thoại':c.phone}</b> · {c.code}</small></span><ChevronRight size={18}/>
            </button>
          })}
        </div>}
        {phone.length>=minimum && phone.length<=20 && !items.some(c=>localPhone(c.phone)===phone) && add(phone)}
      </>}
  </section>
}

export function IntakeCustomer({ phone, name, setPhone, setName, select, busy, footer, create }: {
  create?: (phone: string) => void
  footer: HTMLDivElement | null
  phone: string; name: string; setPhone: (s: string) => void; setName: (s: string) => void
  select: (row?: Candidate) => void; busy: boolean
}) {
  const {hasPermission} = useAuth()
  const [adding, add] = useState(false)
  if (!hasPermission('customers.read')) return <p>Không có quyền tra cứu khách hàng.</p>
  return <CustomerFinder initial={phone} busy={busy} select={select}
    change={value=>{ setPhone(value); setName(''); add(false) }}
    add={digits=>!hasPermission('customers.manage') ? <p>Liên hệ người có quyền thêm khách hàng.</p>
      : create || !adding ? <button className="ri-primary" disabled={busy}
        onClick={()=>create ? create(digits) : add(true)}>+ Thêm khách hàng</button>
      : <div className="ri-new">
        <label>Tên khách hàng<input maxLength={200} value={name} onChange={e=>setName(e.target.value)} placeholder="Nhập họ tên khách"/></label>
        {footer && createPortal(<button className="ri-primary" disabled={busy || !name.trim()} onClick={()=>select()}>Tiếp tục</button>,footer)}
      </div>}/>
}
