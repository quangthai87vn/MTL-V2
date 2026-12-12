import { useEffect, useRef } from 'react'

// Animate in place so a refresh keeps keyboard focus and the table's scroll position.
export function useResultMotion(version: number | string) {
  const ref = useRef<HTMLTableSectionElement>(null)
  useEffect(() => {
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) return
    const transition = ref.current?.animate([{ opacity: 0.68 }, { opacity: 1 }], { duration: 180, easing: 'ease-out' })
    return () => transition?.cancel()
  }, [version])
  return ref
}
