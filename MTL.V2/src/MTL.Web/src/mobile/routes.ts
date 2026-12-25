const guid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i
const legacy = ['/sales','/sales/quotes','/products','/customers','/trade-ins','/reports']
const internal = [...legacy,'/','/employees','/purchases','/inventory','/marketing','/settings']

// Only reconstruct known destinations. Never navigate using an untrusted URL.
export function destination(value: unknown, shortcut = false) {
  const fallback = shortcut ? '/sales' : '/'
  if (typeof value !== 'string') return fallback
  const [path,query] = value.split('?')
  if (!path || !(shortcut ? legacy : internal).includes(path)) return fallback
  const params = new URLSearchParams(query)
  const allowed = path === '/sales/quotes' ? ['id','customer','new']
    : path === '/sales' ? ['detail','invoice','voice'] : path === '/trade-ins' ? ['detail'] : []
  for (const key of allowed) {
    const item = params.get(key)
    if (!item) continue
    if (key === 'invoice' && /^(HD|SC|BH)[A-Z0-9-]{1,48}$/i.test(item)) return '/sales?invoice=' + item
    if (key === 'new' ? item === '1' : guid.test(item) || (key === 'voice' && item === 'new'))
      return path + '?' + key + '=' + item
  }
  return path
}

export function legacyEntry() {
  if (!/^\/mobile(?:\/(?:index\.html)?)?$/.test(location.pathname)) return false
  const target = destination(location.hash.slice(1) || '/sales' + location.search, true)
  const installed = matchMedia('(display-mode: standalone)').matches ||
    (navigator as Navigator & {standalone?:boolean}).standalone === true
  // The old icon can still be scoped to /mobile/. Keep all its navigation in scope.
  history.replaceState(null, '', installed ? '/mobile/#' + target : target)
  return installed
}
