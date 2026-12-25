// Update the active scope and repair any existing MTL scope when /sales opens.
// Never create a second registration just because an old link was followed.
export function updateScopes(existing: readonly ServiceWorkerRegistration[], origin: string, bridge: boolean) {
  return ['/', '/mobile/'].filter(scope => {
    const entry = existing.find(r => r.scope === origin + scope)
    if (!entry) return scope === (bridge ? '/mobile/' : '/')
    const workers = [entry.active, entry.installing, entry.waiting].filter(w => w != null)
    return workers.length > 0 && workers.every(worker => {
      const url = new URL(worker.scriptURL)
      return url.origin === origin && [scope + 'sw.js', scope + 'pwa-worker'].includes(url.pathname)
    })
  })
}

export function installPwaUpdates(bridge: boolean, version: string, builtAt: string) {
  const sw = navigator.serviceWorker
  const suffix = '?v=' + encodeURIComponent(version) + '&build=' + encodeURIComponent(builtAt)
  let busy = false
  let repaired = false
  let interacted = false
  const touch = () => { interacted = true }
  for (const event of ['pointerdown', 'keydown', 'input', 'change', 'submit', 'touchstart']) {
    document.addEventListener(event, touch, { capture: true, once: true, passive: true })
  }

  async function repair() {
    if (busy) return
    busy = true
    try {
      const entries = await sw.getRegistrations()
      const scopes = updateScopes(entries, location.origin, bridge)
      const results = await Promise.allSettled(scopes.map(async scope => {
        const options = { scope, updateViaCache: 'none' } as const
        try {
          await sw.register(scope + 'pwa-worker' + suffix, options)
          return true
        } catch {
          // Older origins during a rolling update still serve the original URL.
          await sw.register(scope + 'sw.js' + suffix, options)
          return false
        }
      }))
      repaired = results.every(r => r.status === 'fulfilled' && r.value)
    } catch {
      // A denied or temporarily unavailable worker must not block the SPA.
      repaired = false
    } finally {
      busy = false
    }
  }

  // Never force a reload on controllerchange. Only an untouched, unobstructed
  // sales list can refresh on resume. An active session upgrades at next launch.
  function idleList() {
    const url = location.pathname + location.search + location.hash
    return !interacted && !document.hidden && (url === '/sales' || url === '/mobile/#/sales') &&
      !!document.querySelector('[data-page="/sales"] :is(.invoice-index,.bill-browser)') &&
      !document.querySelector('dialog[open],[role="dialog"],.modal-backdrop,.ri-root,form:focus-within')
  }
  let checking = false
  async function resume() {
    if (document.hidden || !navigator.onLine || checking) return
    if (!repaired) void repair()
    if (!idleList()) return
    checking = true
    try {
      const result = await fetch('/pwa-release', { cache: 'no-store', credentials: 'omit', redirect: 'error' })
      if (!result.ok || !result.headers.get('Content-Type')?.includes('application/json')) return
      const release = await result.json()
      if (Date.parse(release?.builtAt) > Date.parse(builtAt) && idleList()) location.reload()
    } catch {
      // Retry on the next resume without interrupting a sale.
    } finally {
      checking = false
    }
  }
  void repair()
  window.addEventListener('online', resume)
  document.addEventListener('visibilitychange', resume)
  window.addEventListener('pageshow', e => { if (e.persisted) void resume() })
}
