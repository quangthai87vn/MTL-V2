import { createContext, useContext, useSyncExternalStore } from 'react'

export const MobileLayout = createContext<'web' | 'phone' | 'tablet'>('web')

export type Launch = { create: 'product' | 'Sale' | 'Repair' | 'trade' | 'customer' } | { sku: string } | { invoice: string }
export const MobileLaunch = createContext<Launch | undefined>(undefined)
export function useMobileLaunch() { return useContext(MobileLaunch) }

const phoneMedia = '(max-width: 767px), (max-height: 500px) and (pointer: coarse)'
function subscribe(notify: () => void) {
  const media = window.matchMedia(phoneMedia)
  media.addEventListener('change', notify)
  return () => media.removeEventListener('change', notify)
}

export function useMobileLayout() {
  const phone = useSyncExternalStore(subscribe, () => window.matchMedia(phoneMedia).matches)
  return phone ? 'phone' : 'tablet'
}

export function usePhoneLayout() {
  return useContext(MobileLayout) === 'phone'
}
