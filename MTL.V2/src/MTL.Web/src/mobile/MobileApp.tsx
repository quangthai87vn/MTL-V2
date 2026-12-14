import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { QueryCache, QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query'
import { ArrowRight, ChevronLeft, CircleAlert, Download, Eye, EyeOff, KeyRound, LockKeyhole, LogOut, Mail, Share, SquarePlus, X } from 'lucide-react'
import { api, apiFetch, ApiError, resetCsrfToken } from '../lib/api'
import type { UserSession } from '../types'
import { Orders } from './Orders'

const authKey = ['session']
const client = new QueryClient({
  defaultOptions: { queries: { retry: false, gcTime: 0, networkMode: 'always' } },
  queryCache: new QueryCache({
    onError(error, query) {
      if (error instanceof ApiError && error.status === 401) setSession(null)
      if (error instanceof ApiError && error.status === 403 && query.queryKey[0] !== 'session') {
        void client.invalidateQueries({ queryKey: authKey })
      }
    },
  }),
})

function setSession(user: UserSession | null) {
  resetCsrfToken()
  void client.cancelQueries({ queryKey: authKey })
  // Active observers go away on sign-out (gcTime 0). Removing them before
  // unmount can start a second request with an expired session.
  client.removeQueries({ queryKey: ['sales'], type: 'inactive' })
  client.setQueryData(authKey, user)
}

async function session(signal: AbortSignal) {
  try {
    return await apiFetch<UserSession>('/api/auth/me', { signal, cache: 'no-store' })
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null
    throw error
  }
}

function Install() {
  const ref = useRef<HTMLDialogElement>(null)
  return <div className="install">
    <button className="action" onClick={() => ref.current?.showModal()}><Download size={17}/> Cài ứng dụng</button>
    <dialog ref={ref} aria-label="Cài MTL Staff">
      <header><strong>Cài MTL Staff</strong><button aria-label="Đóng" onClick={() => ref.current?.close()}><X/></button></header>
      <p>Mở trang này trong Safari trên iPhone.</p>
      <ol>
        <li>Nhấn <Share size={18}/> <b>Chia sẻ</b> trong thanh công cụ hoặc menu của Safari.</li>
        <li>Chọn <SquarePlus size={18}/> <b>Thêm vào MH chính</b>.</li>
        <li>Bật <b>Mở dưới dạng ứng dụng web</b> nếu có, rồi nhấn <b>Thêm</b>.</li>
      </ol>
      <p>Trên Android, mở menu Chrome và chọn <b>Thêm vào màn hình chính</b>.</p>
    </dialog>
  </div>
}

function PasswordField({ label, name, isNew = false }: {label: string; name: string; isNew?: boolean}) {
  const [visible, toggle] = useState(false)
  return <div>
    <label htmlFor={name}>{label}</label>
    <div className="input"><LockKeyhole/>
      <input id={name} name={name} type={visible ? 'text' : 'password'} required minLength={isNew ? 12 : undefined}
        autoComplete={isNew ? 'new-password' : 'current-password'} placeholder={isNew ? 'Tối thiểu 12 ký tự' : 'Nhập mật khẩu'}/>
      <button type="button" aria-label={(visible ? 'Ẩn ' : 'Hiện ') + label.toLowerCase()} onClick={() => toggle(!visible)}>
        {visible ? <EyeOff/> : <Eye/>}
      </button>
    </div>
  </div>
}

function SignIn({ changing, exit }: {changing: boolean; exit: ReactNode}) {
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    const password = form.get('password')
    const newPassword = form.get('newPassword')
    if (changing && newPassword !== form.get('confirm')) {
      setMessage('Mật khẩu xác nhận chưa khớp.')
      return
    }
    setBusy(true)
    setMessage('')
    try {
      resetCsrfToken()
      const user = changing
        ? await api.post<UserSession>('/api/auth/change-password', { currentPassword: password, newPassword })
        : await api.post<UserSession>('/api/auth/login', {
            email: String(form.get('email')).trim(), password, rememberMe: form.has('remember'),
          })
      setSession(user)
    } catch (error) {
      if (changing && error instanceof ApiError && error.status === 401) setSession(null)
      setMessage(error instanceof ApiError && error.message.length < 240
        ? error.message : 'Không thể kết nối MTL. Vui lòng thử lại.')
    } finally {
      setBusy(false)
    }
  }
  return <main className="login">
    <header><Logo/>{!changing && <Install/>}</header>
    <form onSubmit={submit}>
      {changing ? <KeyRound size={44}/> : <img className="hero" alt="" src="/mobile/lookup.svg"/>}
      <h1>{changing ? 'Đổi mật khẩu' : 'Đăng nhập'}</h1>
      <p>{changing ? 'Dùng ít nhất 12 ký tự gồm chữ hoa, chữ thường, số và ký tự đặc biệt.' : 'Tra cứu đơn hàng tại Mỹ Tho Laptop'}</p>
      <fieldset disabled={busy}>
        {!changing && <div>
          <label htmlFor="email">Email nhân viên</label>
          <div className="input"><Mail/><input autoComplete="username" autoCapitalize="none" spellCheck={false}
            name="email" id="email" placeholder="ten@mytholaptop.vn" type="email" required/></div>
        </div>}
        <PasswordField label={changing ? 'Mật khẩu hiện tại' : 'Mật khẩu'} name="password"/>
        {changing ? <>
          <PasswordField label="Mật khẩu mới" name="newPassword" isNew/>
          <PasswordField label="Xác nhận mật khẩu mới" name="confirm" isNew/>
        </> : <label className="remember">Duy trì đăng nhập<input type="checkbox" name="remember" role="switch"/></label>}
        {message && <div role="alert">{message}</div>}
        <button className="primary" disabled={busy}>
          {busy ? <><i className="spinner"/> Đang xử lý…</> : <>{changing ? 'Lưu và tiếp tục' : 'Đăng nhập'} <ArrowRight size={20}/></>}
        </button>
      </fieldset>
      {changing && !busy && exit}
    </form>
  </main>
}

function Logo() {
  return <strong className="logo"><img src="/mobile/icon-180.png" alt="MTL"/> Staff</strong>
}

function Logout() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(false)
  async function signOut() {
    setBusy(true)
    try {
      resetCsrfToken()
      await api.post('/api/auth/logout')
      setSession(null)
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 401) setSession(null)
      else setError(true)
    } finally { setBusy(false) }
  }
  return <>
    {error && <p role="alert">Chưa đăng xuất được. Kiểm tra kết nối và thử lại.</p>}
    <button className="logout" disabled={busy} onClick={signOut}><LogOut size={19}/> {busy ? 'Đang đăng xuất…' : 'Đăng xuất'}</button>
  </>
}

function StaffHome({ user }: {user: UserSession}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const allowed = user.permissions.includes('sales.read')
  return <main>
    <header>
      <Logo/>
      <button className="avatar" aria-label="Tài khoản" onClick={() => dialog.current?.showModal()}>
        {user.fullName.trim().split(/\s+/).slice(-2).map(part => part[0]).join('').toUpperCase() || 'MTL'}
      </button>
    </header>
    <dialog ref={dialog} aria-label="Tài khoản nhân viên">
      <header><button onClick={() => dialog.current?.close()}><ChevronLeft/> Quay lại</button><Install/></header>
      <h2>{user.fullName}</h2><p>{user.email}</p>
      <Logout/>
    </dialog>
    {allowed ? <Orders user={user}/> : <section className="notice"><CircleAlert/><h2>Chưa có quyền xem đơn</h2>
      <p>Liên hệ quản trị viên để cấp quyền xem đơn hàng cho tài khoản này.</p><Logout/></section>}
  </main>
}

function App() {
  const { data, isPending, isError, refetch } = useQuery({ queryKey: authKey, queryFn: ({ signal }) => session(signal) })
  useEffect(() => {
    function resume(event: PageTransitionEvent) {
      if (event.persisted) window.location.reload()
    }
    window.addEventListener('pageshow', resume)
    return () => window.removeEventListener('pageshow', resume)
  }, [])
  if (isPending) return <div className="notice" role="status"><i className="spinner"/>Đang mở MTL Staff…</div>
  if (isError) return <div className="notice"><CircleAlert/>Không kết nối được với MTL.<button onClick={() => refetch()}>Thử lại</button></div>
  if (!data || data.mustChangePassword) return <SignIn key={data?.id || 'login'} changing={!!data} exit={<Logout/>}/>
  return <StaffHome user={data} key={data.companyId + data.id}/>
}

export function MobileApp() {
  return <QueryClientProvider client={client}><App/></QueryClientProvider>
}
