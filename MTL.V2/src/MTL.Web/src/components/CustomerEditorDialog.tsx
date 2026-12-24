import { useState, useEffect, useRef, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { refreshProfiles } from '../lib/customerCache'
import { useQueryClient } from '@tanstack/react-query'
import { api, ApiError } from '../lib/api'
import { customerLabels } from '../lib/customerProfile'
import { useAuth } from '../auth/AuthProvider'
import type { CustomerDetails } from '../types'
import './customerProfile.css'

const labels = {
  ...customerLabels,
  email: 'Email',
  taxCode: 'Mã số thuế',
  birthday: 'Ngày sinh',
  notes: 'Ghi chú hồ sơ',
}
type Key = keyof typeof labels
const keys = Object.keys(labels) as Key[]
type Values = Partial<Record<Key, string | null>>
type Data = Values & { version?: string }
type Context = { source?: 'quote' | 'sale' | 'repair' | 'directory'; documentId?: string }
type Props = Context & {
  customerId?: string
  initialValues?: Values
  onClose: () => void
  onSaved: (value: CustomerDetails, previous?: Values) => void
}

export function CustomerCard({
  id,
  name,
  phone,
  code,
  address,
  change,
  save,
  source,
  documentId,
  readonly,
}: Context & {
  id?: string
  name: string
  phone?: string | null
  code?: string
  address?: string | null
  change?: () => void
  save: Props['onSaved']
  readonly?: boolean
}) {
  const { hasPermission } = useAuth()
  const [open, set] = useState(false)
  const [saved, mark] = useState('')
  return (
    <section className="kh-card">
      <div>
        <strong>{name}</strong>
        <small>
          <b>{phone}</b> {code}
        </small>
        {address && <small>{address}</small>}
        {id && id === saved && <small role="status">Đã lưu hồ sơ</small>}
      </div>
      <div>
        {id && !readonly && hasPermission('customers.manage') && (
          <button type="button" onClick={() => set(true)}>
            Sửa hồ sơ
          </button>
        )}
        {change && (
          <button type="button" onClick={change}>
            Đổi khách
          </button>
        )}
      </div>
      {id && open && (
        <CustomerEditorDialog
          key={id}
          customerId={id}
          source={source}
          documentId={documentId}
          onClose={() => set(false)}
          onSaved={(v, old) => {
            set(false)
            mark(v.id)
            save(v, old)
          }}
        />
      )}
    </section>
  )
}

export function CustomerEditorDialog(props: Props) {
  return <Editor key={props.customerId ?? 'new'} {...props} />
}

function Editor({ customerId, initialValues, onClose, onSaved, source = 'directory', documentId }: Props) {
  const ref = useRef<HTMLDialogElement>(null)
  const [base, setBase] = useState<Data | undefined>(() => (customerId ? undefined : {}))
  const [edits, edit] = useState<Values>(customerId ? {} : (initialValues ?? {}))
  const [err, error] = useState('')
  const [stale, compare] = useState(false)
  const [attempt, retry] = useState(0)
  const [busy, wait] = useState(false)
  const lock = useRef(false)
  const client = useQueryClient()
  const { hasPermission } = useAuth()
  const allowed = hasPermission('customers.manage')
  const draft = { ...base, ...edits }
  const changed = keys.filter((k) => (base?.[k] ?? '') !== (draft[k] ?? ''))
  const cancel = () => {
    if (!lock.current && (!changed.length || window.confirm('Bỏ thay đổi hồ sơ chưa lưu?'))) onClose()
  }
  const close = useRef(cancel)
  useEffect(() => {
    close.current = cancel
  })
  useEffect(() => {
    const d = ref.current!
    d.showModal()
    const guard = () => history.pushState({ ...history.state, profileGuard: true }, '', location.href)
    const nested = !!history.state?.intakeGuard
    if (!nested && !history.state?.profileGuard) guard()
    function back(e: PopStateEvent) {
      e.stopImmediatePropagation()
      if (nested) history.pushState({ ...history.state, intakeGuard: true }, '', location.href)
      else guard()
      close.current()
    }
    function resize() {
      d.style.height = (visualViewport?.height ?? window.innerHeight) + 'px'
      d.style.top = (visualViewport?.offsetTop ?? 0) + 'px'
      requestAnimationFrame(() => {
        if (d.contains(document.activeElement)) document.activeElement?.scrollIntoView({ block: 'nearest' })
      })
    }
    resize()
    window.addEventListener('popstate', back, true)
    window.visualViewport?.addEventListener('resize', resize)
    window.visualViewport?.addEventListener('scroll', resize)
    return () => {
      d.close()
      window.removeEventListener('popstate', back, true)
      window.visualViewport?.removeEventListener('resize', resize)
      window.visualViewport?.removeEventListener('scroll', resize)
      queueMicrotask(() => {
        if (!nested && !document.querySelector('dialog.kh-panel[open]') && history.state?.profileGuard)
          history.back()
      })
    }
  }, [])
  useEffect(() => {
    if (!customerId || !allowed) return
    const ac = new AbortController()
    void api
      .get<Data>('/api/customers/' + customerId + '/profile', ac.signal)
      .then((v) => {
        if (!ac.signal.aborted) {
          setBase(v)
          error('')
          compare(attempt > 0)
        }
      })
      .catch((e) => {
        if (!ac.signal.aborted) error(e.message)
      })
    return () => ac.abort()
  }, [customerId, allowed, attempt])
  async function submit(e: FormEvent) {
    e.stopPropagation()
    e.preventDefault()
    if (!base || lock.current || !allowed) return
    lock.current = true
    wait(true)
    error('')
    try {
      if (stale && !window.confirm('Đã đối chiếu phiên bản mới và muốn lưu các trường vừa sửa?')) return
      const body = {
        fields: changed,
        clearFields: changed.filter((k) => !draft[k]?.trim()),
        fullName: draft.fullName,
        expectedVersion: base.version,
        source,
        documentId,
        ...Object.fromEntries(changed.map((k) => [k, draft[k] || null])),
      }
      const result = customerId
        ? await api.put<CustomerDetails>('/api/customers/' + customerId, body)
        : await api.post<CustomerDetails>('/api/customers', body)
      refreshProfiles(client)
      onSaved(result, base)
    } catch (ex) {
      error(ex instanceof ApiError ? ex.message : 'Không lưu được. Kiểm tra kết nối và thử lại.')
      if (ex instanceof ApiError && ex.status === 409 && customerId) compare(true)
    } finally {
      lock.current = false
      wait(false)
    }
  }
  return createPortal(
    <dialog
      className="kh-panel"
      ref={ref}
      aria-label="Hồ sơ khách hàng"
      onCancel={(e) => {
        e.preventDefault()
        cancel()
      }}
    >
      <form onSubmit={submit} autoComplete="off">
        <header>
          <strong>{customerId ? 'Sửa hồ sơ' : 'Thêm khách hàng'}</strong>
          <button type="button" onClick={cancel} aria-label="Đóng">
            ×
          </button>
        </header>
        <div className="kh-scroll">
          {!allowed ? (
            'Cần quyền quản lý khách hàng.'
          ) : !base ? (
            !err && 'Đang tải hồ sơ…'
          ) : (
            <>
              <p>Lưu trực tiếp vào danh bạ. Hủy phiếu sau đó vẫn giữ thay đổi này.</p>
              {keys.map((k) => (
                <label key={k}>
                  {labels[k]}
                  {k === 'fullName' ? ' *' : ''}
                  {stale && changed.includes(k) && (
                    <small>Trong hồ sơ · {k === 'citizenId' ? 'Đã ẩn' : base[k] || 'Trống'}</small>
                  )}
                  <input
                    name={k}
                    autoComplete="off"
                    type={
                      k === 'email' ? 'email' : k === 'birthday' ? 'date' : k === 'phone' ? 'tel' : 'text'
                    }
                    inputMode={k === 'citizenId' ? 'numeric' : undefined}
                    maxLength={
                      k === 'citizenId' ? 12 : k === 'fullName' ? 200 : k === 'address' ? 500 : undefined
                    }
                    pattern={k === 'citizenId' ? '[0-9]{12}' : undefined}
                    required={k === 'fullName' || (k === 'citizenId' && !!base[k])}
                    readOnly={k === 'citizenId' && base[k]?.length === 12}
                    value={draft[k] ?? ''}
                    disabled={busy}
                    onChange={(e) => edit({ ...edits, [k]: e.target.value })}
                  />
                </label>
              ))}
            </>
          )}
        </div>
        <footer>
          {err && (
            <p role="alert">
              {err}{' '}
              {customerId && (
                <button
                  type="button"
                  onClick={() => {
                    setBase(undefined)
                    retry(attempt + 1)
                  }}
                >
                  Đối chiếu lại
                </button>
              )}
            </p>
          )}
          <button type="button" disabled={busy} onClick={cancel}>
            Hủy
          </button>
          <button disabled={busy || !allowed || !base || !changed.length || !draft.fullName?.trim()}>
            {busy ? 'Đang lưu…' : 'Lưu hồ sơ'}
          </button>
        </footer>
      </form>
    </dialog>,
    document.body,
  )
}
