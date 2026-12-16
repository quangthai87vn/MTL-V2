import { useState } from 'react'
import { createPortal } from 'react-dom'
import { useQuery } from '@tanstack/react-query'
import { ChevronRight, Phone } from 'lucide-react'
import { api } from '../lib/api'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import type { Customer, CustomerLookup, PagedResult } from '../types'
import { useAuth } from '../auth/AuthProvider'

export type Client = { id?: string; phone: string; name: string }
export type Selected = CustomerLookup | { id?: undefined; fullName: string; phone: string; email?: string; address?: string; notes?: string }

export function Initials({ name }: { name: string }) {
  return <span className="ri-initials" aria-hidden="true">{name.trim().split(/\s+/).slice(-2).map(s => s[0]).join('').toUpperCase()}</span>
}

export function IntakeCustomer({ phone, name, setPhone, setName, select, busy, footer, create }: {
  create?: (phone: string) => void
  footer: HTMLDivElement | null
  phone: string; name: string; setPhone: (s: string) => void; setName: (s: string) => void
  select: (row?: Customer) => void; busy: boolean
}) {
  const { hasPermission } = useAuth()
  const digits = phone.replace(/\D/g, '')
  const settled = useDebouncedSearch(digits, 300)
  const ready = digits.length >= 3 && digits === settled
  const found = useQuery({
    queryKey: ['sales-customer-suggestions', digits],
    enabled: ready, retry: false, gcTime: 0,
    queryFn: ({signal}) => api.get<PagedResult<Customer>>('/api/customers?search=' + digits + '&page=1&pageSize=8', signal),
  })
  const rows = found.data?.items.filter(c => c.phone?.replace(/\D/g, '').includes(digits)) ?? []
  const showNew = digits.length >= 8 && !rows.some(c => c.phone?.replace(/\D/g, '') === digits)
  const [newPhone, add] = useState('')
  return <section className="ri-card ri-lookup">
    <label>Số điện thoại
      <span className="ri-input"><Phone size={19}/><input type="tel" inputMode="tel" autoComplete="off" value={phone}
        maxLength={25} placeholder="Gõ từ 3 số để tìm khách" onChange={e => { setPhone(e.target.value.replace(/[^0-9+ .()-]/g,'')); add('') }}/></span>
    </label>
    {digits.length >= 3 && (!ready || found.isFetching ? <p role="status">Đang tìm khách…</p>
      : found.isError ? <p role="alert">Không tải được danh sách khách. <button onClick={() => void found.refetch()}>Thử lại</button></p>
      : <>
        {rows.length === 0 && <p>Chưa tìm thấy khách có số này.{digits.length < 8 && ' Nhập đủ số để thêm khách.'}</p>}
        {rows.map(c => <button className="ri-result" key={c.id} disabled={busy} onClick={() => select(c)}>
          <Initials name={c.fullName}/><span><strong>{c.fullName}</strong><small>{c.phone} · {c.code}</small></span><ChevronRight size={18}/>
        </button>)}
        {showNew && (!hasPermission('customers.manage') ? <p>Liên hệ người có quyền thêm khách hàng.</p>
          : create ? <button className="ri-primary" onClick={() => create(digits)}>+ Thêm khách hàng</button>
          : rows.length && newPhone !== digits && !name
            ? <button className="ri-text" onClick={() => add(digits)}>+ Thêm khách mới</button>
            : <div className="ri-new">
              <label>Tên khách hàng<input maxLength={200} value={name} onChange={e => setName(e.target.value)} placeholder="Nhập họ tên khách"/></label>
              {footer && createPortal(<button className="ri-primary" disabled={busy || !name.trim()} onClick={() => select()}>Tiếp tục</button>, footer)}
            </div>)}
      </>)}
  </section>
}
