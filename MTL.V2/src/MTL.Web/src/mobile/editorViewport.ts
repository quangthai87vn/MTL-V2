// Safari can pan and shrink the visual viewport without changing 100dvh
// when the keyboard opens. Keep the fixed editor inside the visible area.
export function installEditorViewport() {
  if (!window.visualViewport) return
  const viewport = window.visualViewport
  const root = document.documentElement
  let frame = 0
  function sync() {
    cancelAnimationFrame(frame)
    frame = requestAnimationFrame(() => {
      if (viewport.scale !== 1) return
      root.style.setProperty('--editor-top', viewport.offsetTop + 'px')
      root.style.setProperty('--editor-height', viewport.height + 'px')
      root.toggleAttribute('data-compact-editor', viewport.height < 400)

      const field = document.activeElement
      if (!(field instanceof HTMLElement) || !field.matches('input,select,textarea,[contenteditable=true]')) return
      const form = field.closest<HTMLElement>('dialog.quick-product,.sales-editor,.product-editor-modal,.customer-editor-dialog,.tradein-editor-layout')
      if (!form) return
      const bounds = form.getBoundingClientRect()
      const header = form.querySelector(':scope > header, :scope > form > header')
      const footer = form.querySelector(':scope > .modal-actions, :scope > form > .primary-button')
      const top = (header?.getBoundingClientRect().bottom ?? bounds.top) + 8
      const bottom = (footer?.getBoundingClientRect().top ?? bounds.bottom) - 8
      const box = field.getBoundingClientRect()
      // Let Safari track the caret inside long descriptions.
      if (box.height > bottom - top) return
      if (box.top < top) form.scrollTop += box.top - top
      else if (box.bottom > bottom) form.scrollTop += box.bottom - bottom
    })
  }
  viewport.addEventListener('resize', sync)
  viewport.addEventListener('scroll', sync)
  document.addEventListener('focusin', sync)
  sync()
  return () => {
    viewport.removeEventListener('resize', sync)
    viewport.removeEventListener('scroll', sync)
    document.removeEventListener('focusin', sync)
    cancelAnimationFrame(frame)
    root.style.removeProperty('--editor-top')
    root.style.removeProperty('--editor-height')
    root.removeAttribute('data-compact-editor')
  }
}
