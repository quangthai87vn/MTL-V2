import { createPortal } from 'react-dom'
import { useEffect, useRef, type ReactNode } from 'react'
import { Search, Settings2, X } from 'lucide-react'
import { usePhoneLayout } from '../mobile/layout'

type PhoneTools = {
  filterLabel: string
  count: number
  openFilters: () => void
  search: string
  placeholder: string
  onSearch: (text: string) => void
  loading: boolean
  scanner?: ReactNode
  segments?: ReactNode
}

export function PageHeader({
  eyebrow,
  title,
  description,
  actions,
  phoneTools,
}: {
  eyebrow: string
  title: string
  description: string
  actions?: ReactNode
  phoneTools?: PhoneTools
}) {
  const phone = usePhoneLayout()
  if (phone && phoneTools) {
    const { filterLabel, count, openFilters, search, placeholder, onSearch, loading, scanner, segments } = phoneTools
    return <div className={'phone-page-head' + (segments ? ' bill-tools' : '')}>
      <h1>{title}</h1>
      <div className="phone-actions">
        {!segments && actions}
        <button type="button" className="secondary-button phone-filter-button" aria-label={filterLabel}
          aria-haspopup="dialog" data-active={count > 0} onClick={openFilters}>
          <Settings2 size={20}/>{count > 0 && <b>{count}</b>}
        </button>
      </div>
      <div className="phone-search">
        {loading ? <span className="search-spinner" role="status" aria-label="Đang tìm"/> : <Search size={19}/>}
        <input type="search" enterKeyHint="search" aria-label={'Tìm ' + title.toLowerCase()} value={search}
          placeholder={placeholder} onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur() }} onChange={e => {
            onSearch(e.target.value)
            if (window.scrollY > 0) window.scrollTo(0, 0)
          }}/>
        {scanner}
      </div>
      {segments}
    </div>
  }
  return (
    <div className="page-header">
      <div>
        {eyebrow && <span className="eyebrow accent">{eyebrow}</span>}
        <h1>{title}</h1>
        {description && <p>{description}</p>}
      </div>
      {actions && <div className="page-actions">{actions}</div>}
    </div>
  )
}

// The same filter fields render inline on desktop and in a native modal on phones.
export function FilterSheet({ title, close, reset, children, suspended = false }: {
  title: string; close: () => void; reset: () => void; children: ReactNode; suspended?: boolean
}) {
  const phone = usePhoneLayout()
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const dialog = ref.current
    if (!dialog || suspended) return
    dialog.showModal()
    return () => dialog.close()
  }, [phone, suspended])
  if (!phone) return children
  // Keep the sheet outside scrollable panels when the result list shrinks.
  return createPortal(<dialog ref={ref} className="phone-filter-sheet" aria-label={title} onCancel={close}>
    <header><strong>{title}</strong><button type="button" className="icon-button" aria-label="Đóng bộ lọc" onClick={close}><X size={20}/></button></header>
    <div className="phone-filter-body">{children}</div>
    <footer>
      <button type="button" className="secondary-button" onClick={reset}>Đặt lại</button>
      <button type="button" className="primary-button" onClick={() => { close(); window.scrollTo(0, 0) }}>Xem kết quả</button>
    </footer>
  </dialog>, document.body)
}

