import { useState } from 'react'
import { createPortal } from 'react-dom'
import { useAuth } from '../auth/AuthProvider'
import { CustomerPicker } from '../components/CustomerPicker'
import type { Candidate } from '../lib/customerSearch'
import type { CustomerLookup } from '../types'

export type Client = { deferred?: boolean; id?: string; phone: string; name: string }
export type Selected = CustomerLookup | { id?: undefined; fullName: string; phone: string; email?: string; address?: string; notes?: string }

export function IntakeCustomer({ phone, name, setPhone, setName, select, busy, footer, create }: {
  create?: (phone: string) => void
  footer: HTMLDivElement | null
  phone: string; name: string; setPhone: (s: string) => void; setName: (s: string) => void
  select: (row?: Candidate) => void; busy: boolean
}) {
  const {hasPermission} = useAuth()
  const [adding, add] = useState(false)
  if (!hasPermission('customers.read')) return <p>Không có quyền tra cứu khách hàng.</p>
  return <CustomerPicker scanPhone initial={phone} busy={busy} select={select}
    change={value=>{ setPhone(value); setName(''); add(false) }}
    add={digits=>!hasPermission('customers.manage') ? <p>Liên hệ người có quyền thêm khách hàng.</p>
      : create || !adding ? <button className="ri-primary" disabled={busy}
        onClick={()=>create ? create(digits) : add(true)}>+ Thêm khách hàng</button>
      : <div className="ri-new">
        <label>Tên khách hàng<input maxLength={200} value={name} onChange={e=>setName(e.target.value)} placeholder="Nhập họ tên khách"/></label>
        {footer && createPortal(<button className="ri-primary" disabled={busy || !name.trim()} onClick={()=>select()}>Tiếp tục</button>,footer)}
      </div>}/>
}
