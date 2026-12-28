import { PhonePhoto } from './PhonePhoto'
import { customerSearch, lookupCustomer, type Candidate } from '../lib/customerSearch'
import { useEffect, useId, useRef, useState } from 'react'
import { apiFetch } from '../lib/api'
import { ChevronRight, Search } from 'lucide-react'
import { localPhone } from '../lib/customerProfile'

import type { CustomerDetails } from '../types'

export function Initials({ name }: { name: string }) {
  return (
    <span className="ri-initials" aria-hidden="true">
      {name
        .trim()
        .split(/\s+/)
        .slice(-2)
        .map((s) => s[0])
        .join('')
        .toUpperCase()}
    </span>
  )
}

type Results = { items: Candidate[] }
type DirectoryProps = {
  initial?: string
  scanPhone?: boolean
  seller?: boolean
  busy?: boolean
  change?: (phone: string) => void
  add?: (phone: string) => React.ReactNode
} & (
  | { select: (row: Candidate) => void; resolve?: never }
  | { select?: never; resolve: (customer: CustomerDetails) => void; seller?: false }
)

export function CustomerPicker({ initial = '', seller, scanPhone, busy, change, select, resolve, add }: DirectoryProps) {
  const lookup = useRef<AbortController | null>(null)
  const [picking, pick] = useState<Candidate>()
  const [rejected, reject] = useState<Candidate>()
  useEffect(() => () => lookup.current?.abort(), [])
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
        const data = seller
          ? await apiFetch<Results>('/api/trade-ins/customers/search', {
              method: 'POST',
              body: JSON.stringify({ search: term }),
              signal,
              cache: 'no-store',
            })
          : await customerSearch<Results>(term, signal)
        if (!signal.aborted) results(data.items)
      } catch {
        if (!signal.aborted) error(true)
      }
    }, 300)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [query, term, ready, attempt, seller])
  function reset() {
    lookup.current?.abort()
    pick(undefined)
    reject(undefined)
    request.current?.abort()
    error(false)
    results(undefined)
    highlight(-1)
    hide(false)
  }
  function input(value: string) {
    reset()
    setQuery(value)
    change?.(/^\+?[\d\s.()-]+$/.test(value.trim()) ? localPhone(value) : '')
  }
  function choose(row: Candidate) {
    if (busy || localPhone(row.phone).length < minimum) return
    request.current?.abort()
    if (select) return select(row)
    if (lookup.current && !lookup.current.signal.aborted) return
    const controller = new AbortController()
    lookup.current = controller
    reject(undefined)
    pick(row)
    lookupCustomer(row, controller.signal)
      .then((customer) => {
        if (controller.signal.aborted) return
        if (customer.id !== row.id || localPhone(customer.phone) !== localPhone(row.phone)) throw Error()
        resolve(customer)
      })
      .catch(() => {
        if (!controller.signal.aborted) reject(row)
      })
      .finally(() => {
        if (!controller.signal.aborted) {
          pick(undefined)
          lookup.current = null
        }
      })
  }
  return (
    <section className="ri-card ri-lookup">
      <label>
        Tên hoặc số điện thoại
        <span className="ri-input">
          <Search size={19} />
          <input
            type="search"
            autoComplete="off"
            value={query}
            role="combobox"
            aria-controls={list}
            aria-expanded={!!items?.length && ready}
            aria-autocomplete="list"
            aria-activedescendant={active < 0 ? undefined : list + active}
            disabled={busy}
            maxLength={200}
            placeholder={seller ? 'Tìm người bán' : 'Tìm khách hàng'}
            onCompositionStart={() => {
              reset()
              compose(true)
            }}
            onCompositionEnd={(e) => {
              input(e.currentTarget.value)
              compose(false)
            }}
            onFocus={() => {
              if (dismissed) hide(false)
            }}
            onChange={(e) => {
              if (composing) setQuery(e.currentTarget.value)
              else input(e.currentTarget.value)
            }}
            onKeyDown={(e) => {
              if (composing || e.nativeEvent.isComposing) return
              if (e.key === 'Escape' && ready) {
                e.stopPropagation()
                e.preventDefault()
                reset()
                hide(true)
              } else if (items?.length && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
                e.preventDefault()
                const next =
                  e.key === 'ArrowDown'
                    ? (active + 1) % items.length
                    : active <= 0
                      ? items.length - 1
                      : active - 1
                highlight(next)
                document.getElementById(list + next)?.scrollIntoView({ block: 'nearest' })
              } else if (e.key === 'Enter') {
                e.preventDefault()
                if (items?.[active]) choose(items[active])
              }
            }}
          />
        </span>
      </label>
      {scanPhone && <PhonePhoto disabled={busy || !!picking} use={input}/>}
      {picking && <small role="status">Đang kiểm tra hồ sơ…</small>}
      {rejected && (
        <div role="alert">
          Chưa xác minh được hồ sơ.{' '}
          <button type="button" className="ri-text" onClick={() => choose(rejected)}>
            Thử lại
          </button>
        </div>
      )}
      {!ready ? (
        <small>Nhập từ 2 chữ hoặc 3 chữ số.</small>
      ) : failed ? (
        <div role="alert">
          Không tải được danh sách.{' '}
          <button
            type="button"
            className="ri-text"
            onClick={() => {
              reset()
              retry(attempt + 1)
            }}
          >
            Thử lại
          </button>
        </div>
      ) : !items ? (
        <p role="status">Đang tìm…</p>
      ) : (
        <>
          {!items.length && (
            <p role="status">
              Chưa tìm thấy hồ sơ.{phone.length < minimum && ' Nhập đủ số điện thoại để thêm mới.'}
            </p>
          )}
          {!!items.length && (
            <div role="listbox" id={list} aria-label={seller ? 'Người bán' : 'Khách hàng'}>
              {items.map((c, i) => {
                const invalid = localPhone(c.phone).length < minimum
                return (
                  <button
                    type="button"
                    className="ri-result"
                    role="option"
                    aria-selected={active === i}
                    id={list + i}
                    key={c.id}
                    disabled={busy || !!picking || invalid}
                    onClick={() => choose(c)}
                  >
                    <Initials name={c.fullName} />
                    <span>
                      <strong>{c.fullName}</strong>
                      <small>
                        <b>{invalid ? 'Cần bổ sung số điện thoại' : c.phone}</b> · {c.code}
                      </small>
                    </span>
                    <ChevronRight size={18} />
                  </button>
                )
              })}
            </div>
          )}
          {phone.length >= minimum &&
            phone.length <= 20 &&
            !items.some((c) => localPhone(c.phone) === phone) &&
            !picking &&
            add?.(phone)}
        </>
      )}
    </section>
  )
}
