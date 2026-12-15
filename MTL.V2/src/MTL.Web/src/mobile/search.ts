export function searchTerm(input: string) {
  const text = input.trim()
  const compact = text.replace(/[\s().-]/g, '')
  if (/^\+84\d{9}$/.test(compact)) return '0' + compact.slice(3)
  return /^0\d{9}$/.test(compact) ? compact : text
}

type InvoiceSearch = {
  term: string
  type: string
  page: number
  pageSize: number
  recordView: string
  sort: string
  asc: boolean
  from?: string
  to?: string
}

export function invoiceListParams({ term, type, page, pageSize, recordView, sort, asc, from, to }: InvoiceSearch) {
  const params = new URLSearchParams({ recordView, sort, asc: String(asc), page: String(page), pageSize: String(pageSize) })
  if (type) params.set('type', type)
  if (from) params.set('from', from)
  if (to) params.set('to', to)
  if (term) params.set('search', term)
  return params
}
