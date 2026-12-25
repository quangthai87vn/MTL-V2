import { createContext, useContext, useSyncExternalStore, type ComponentType } from 'react'

// Keep each open ticket's draft separate when viewing the customer's machine history.
export const IntakeHistory = createContext<{
  Editor: ComponentType<{ invoiceId:string; onClose:()=>void; onCreated:(id:string)=>void }>
  openIds: string[]
} | null>(null)

export const MobileLayout = createContext<'web' | 'phone' | 'tablet'>('web')

export type Launch = { create: 'product' | 'Sale' | 'Repair' | 'trade' | 'customer' } | { sku: string } | { invoice: string }
export const MobileLaunch = createContext<Launch | undefined>(undefined)
export function useMobileLaunch() { return useContext(MobileLaunch) }

const phoneMedia = '(max-width: 767px), (max-height: 500px) and (pointer: coarse)'
const desktopMedia = '(min-width: 1024px)'
function subscribe(notify: () => void) {
  const media = [phoneMedia, desktopMedia].map(query => window.matchMedia(query))
  media.forEach(m => m.addEventListener('change', notify))
  return () => media.forEach(m => m.removeEventListener('change', notify))
}

export function useMobileLayout() {
  return useSyncExternalStore(subscribe, () => window.matchMedia(phoneMedia).matches
    ? 'phone' as const : window.matchMedia(desktopMedia).matches ? 'web' as const : 'tablet' as const)
}

export function usePhoneLayout() {
  return useContext(MobileLayout) === 'phone'
}
