import { apiFetch } from './api'
import type { Customer, CustomerLookup, PagedResult } from '../types'

export function customerSearch<T = PagedResult<Customer>>(
  search: string,
  signal?: AbortSignal,
  params = new URLSearchParams({ pageSize: '8' }),
  route = 'search',
) {
  const filter = new URLSearchParams(params)
  filter.delete('search')
  return apiFetch<T>('/api/customers/' + route + '?' + filter, {
    method: 'POST',
    body: JSON.stringify({ search }),
    signal,
    cache: 'no-store',
  })
}

export type Candidate = Pick<Customer, 'id' | 'code' | 'fullName' | 'phone'>

export function lookupCustomer(row: Candidate, signal?: AbortSignal) {
  return apiFetch<CustomerLookup>('/api/customers/lookup', {
    method: 'POST', cache: 'no-store', signal, body: JSON.stringify({ phone: row.phone, customerId: row.id }),
  })
}
