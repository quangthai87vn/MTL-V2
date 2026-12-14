import type { SalesInvoiceType } from '../types'

export function searchTerm(input: string) {
  const text = input.trim()
  const compact = text.replace(/[\s().-]/g, '')
  if (/^\+84\d{9}$/.test(compact)) return '0' + compact.slice(3)
  return /^0\d{9}$/.test(compact) ? compact : text
}

export function ordersPath(term: string, type: SalesInvoiceType | '', page: number, period?: {from?: string; to?: string}) {
  const params = new URLSearchParams({
    recordView: 'active', sort: 'date', asc: 'false', page: String(page), pageSize: '20',
  })
  if (type) params.set('type', type)
  if (period?.from) params.set('from', period.from)
  if (period?.to) params.set('to', period.to)
  if (term) params.set('search', term)
  return '/api/sales?' + params
}
