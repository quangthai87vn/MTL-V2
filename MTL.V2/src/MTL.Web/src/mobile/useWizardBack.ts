import { useEffect, useRef, type RefObject } from 'react'

export function useWizardBack(root: RefObject<HTMLDivElement | null>, back: () => void, unsaved = false) {
  useEffect(() => {
    if (!unsaved) return
    function warn(event:BeforeUnloadEvent) {
      event.preventDefault()
      event.returnValue = true
    }
    window.addEventListener('beforeunload',warn)
    return () => window.removeEventListener('beforeunload',warn)
  }, [unsaved])
  const handleBack = useRef(back)
  useEffect(() => { handleBack.current = back })
  useEffect(() => {
    const guard = () => history.pushState({...history.state, intakeGuard: true}, '', location.href)
    if (!history.state?.intakeGuard) guard()
    // A past repair can open its own editor while the current draft stays mounted.
    const activeEditor = () => Array.from(document.querySelectorAll('.ri-root')).at(-1) === root.current
    function pop(e: PopStateEvent) {
      if (!activeEditor() || document.querySelector('dialog.kh-panel[open],dialog.mtl-pay-dialog[open]')) return
      e.stopImmediatePropagation()
      guard()
      handleBack.current()
    }
    function key(e: KeyboardEvent) {
      if (e.isComposing || (e.target instanceof HTMLElement &&
          e.target.matches('.ri-lookup [role="combobox"][aria-expanded="true"]'))) return
      if (activeEditor() && e.key === 'Escape' && !document.querySelector('dialog[open]')) {
        e.preventDefault(); e.stopImmediatePropagation(); handleBack.current()
      }
    }
    const old = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    window.addEventListener('popstate', pop, true)
    window.addEventListener('keydown', key, true)
    return () => {
      document.body.style.overflow = old
      window.removeEventListener('popstate', pop, true)
      window.removeEventListener('keydown', key, true)
      queueMicrotask(() => {
        if (!document.querySelector('.ri-root') && history.state?.intakeGuard) history.back()
      })
    }
  }, [root])
  useEffect(() => {
    const viewport = window.visualViewport
    function reveal() {
      requestAnimationFrame(() => {
        const field = document.activeElement
        if (field instanceof HTMLElement && root.current?.contains(field) && field.matches('input,textarea,select'))
          field.scrollIntoView({block:'nearest'})
      })
    }
    viewport?.addEventListener('resize', reveal)
    return () => viewport?.removeEventListener('resize', reveal)
  }, [root])
}
