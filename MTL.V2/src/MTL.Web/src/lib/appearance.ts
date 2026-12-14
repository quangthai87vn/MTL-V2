import { useSyncExternalStore } from 'react'

type Appearance = { mode: 'light' | 'dark' | 'system', accent: string }
export const defaults: Appearance = { mode: 'light', accent: '#ce1c2e' }
const key = 'mtl.appearance.v1'
const systemDark = window.matchMedia('(prefers-color-scheme: dark)')
const listeners = new Set<() => void>()

function readSettings(): Appearance {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? 'null')
    if (saved && ['dark', 'light', 'system'].includes(saved.mode) && /^#[\da-f]{6}$/i.test(saved.accent)) return saved
  } catch { /* Storage may be disabled. */ }
  return document.documentElement.dataset.defaultTheme === 'system' ? { ...defaults, mode: 'system' } : defaults
}

// Keep white button labels legible even for light colors chosen in the picker.
function buttonColor(hex: string) {
  const rgb = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16))
  const linear = (c: number) => c <= 10 ? c / 3294.6 : ((c / 255 + 0.055) / 1.055) ** 2.4
  while (rgb.reduce((sum, c, i) => sum + linear(c) * [0.2126, 0.7152, 0.0722][i]!, 0) > 0.183) {
    for (let i = 0; i < 3; i++) rgb[i] = Math.floor(rgb[i]! * 0.96)
  }
  return 'rgb(' + rgb.join(', ') + ')'
}

function apply(settings: Appearance) {
  const dark = settings.mode === 'system' ? systemDark.matches : settings.mode === 'dark'
  const root = document.documentElement
  root.dataset.theme = dark ? 'dark' : 'light'
  root.style.setProperty('--accent', buttonColor(settings.accent))
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', dark ? '#111822' : '#f5f6f8')
  return { ...settings, dark }
}

let current = apply(readSettings())
function update(settings: Appearance) {
  current = apply(settings)
  listeners.forEach(listener => listener())
}
systemDark.addEventListener('change', () => {
  if (current.mode === 'system') update(current)
})
window.addEventListener('storage', event => {
  if (event.key === key || event.key === null) update(readSettings())
})
export function setAppearance({ mode, accent }: Appearance) {
  update({ mode, accent })
  try { localStorage.setItem(key, JSON.stringify({ mode, accent })) } catch { /* Session only. */ }
}
function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}
export function useAppearance() {
  return useSyncExternalStore(subscribe, () => current)
}
