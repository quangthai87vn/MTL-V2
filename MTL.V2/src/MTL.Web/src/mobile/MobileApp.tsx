import { WooBell } from '../components/WooCenter'
import { Component, lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { MutationCache, QueryCache, QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query'
import { HashRouter, NavLink, Navigate, useNavigate, useLocation, useNavigationType } from 'react-router-dom'
import { ArrowRight, ChartColumn, ChevronLeft, CircleAlert, Download, Eye, EyeOff, KeyRound, LockKeyhole, LogOut, Mail, Package, PackageOpen, ReceiptText, Share, SquarePlus, Users, X } from 'lucide-react'
import { SessionProvider } from '../auth/AuthProvider'
import { PageActivity } from '../components/PageActivity'
import { Logo } from './Logo'
import { HeaderActions } from './HeaderActions'
import { MobileLayout, MobileLaunch, useMobileLayout } from './layout'
import { installEditorViewport } from './editorViewport'
import { api, apiFetch, ApiError, resetCsrfToken } from '../lib/api'
import type { UserSession } from '../types'

const authKey = ['session']
const client = new QueryClient({
  defaultOptions: { queries: { retry: false, gcTime: 0, networkMode: 'always' } },
})

// A new cache for each signed-in workspace keeps data separate on shared phones.
function workspaceClient() {
  function onError(error: unknown) {
    if (!(error instanceof ApiError)) return
    if (error.status === 401) setSession(null)
    if (error.status === 403) void client.invalidateQueries({ queryKey: authKey })
  }
  return new QueryClient({
    queryCache: new QueryCache({ onError }),
    mutationCache: new MutationCache({ onError }),
    defaultOptions: {
      queries: { retry: false, gcTime: 0, networkMode: 'always', refetchOnWindowFocus: false },
      mutations: { retry: false, networkMode: 'always' },
    },
  })
}

function setSession(user: UserSession | null) {
  resetCsrfToken()
  void client.cancelQueries({ queryKey: authKey })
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
    <dialog ref={ref} aria-label="Cài MTL TECHNOLOGY">
      <header><strong>Cài MTL TECHNOLOGY</strong><button aria-label="Đóng" onClick={() => ref.current?.close()}><X/></button></header>
      <p>Đăng nhập trước khi cài để dùng logo công ty. Trên iPhone, mở trang này trong Safari.</p>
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
      <p>{changing ? 'Dùng ít nhất 12 ký tự gồm chữ hoa, chữ thường, số và ký tự đặc biệt.' : 'Quản lý sản phẩm, khách hàng và hóa đơn'}</p>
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

const Reports = lazy(() => import('../pages/ReportsPage').then(m => ({ default: m.ReportsPage })))
const Products = lazy(() => import('../pages/ProductsPage').then(m => ({ default: m.ProductsPage })))
const Customers = lazy(() => import('../pages/CustomersPage').then(m => ({ default: m.CustomersPage })))
const Quotes = lazy(() => import('../pages/QuotesPage').then(m=>({default:m.QuotesPage})))
const Sales = lazy(() => import('../pages/SalesPage').then(m => ({ default: m.SalesPage })))
const TradeIns = lazy(() => import('../pages/TradeInsPage').then(m => ({ default: m.TradeInsPage })))
const sections = [
  { path: '/sales', permission: 'sales.read', icon: ReceiptText, label: 'Hóa đơn', Page: Sales },
  { path: '/products', permission: 'products.read', icon: Package, label: 'Sản phẩm', Page: Products },
  { path: '/customers', permission: 'customers.read', icon: Users, label: 'Khách hàng', Page: Customers },
  { path: '/trade-ins', permission: 'tradeins.read', icon: PackageOpen, label: 'Thu hàng', Page: TradeIns },
]

// A failed chunk download (unstable connection or a new web release) must
// leave the account and navigation available. Never replay a failed write.
class PageBoundary extends Component<{children: ReactNode}, {failed: boolean}> {
  state = {failed: false}
  static getDerivedStateFromError() { return {failed: true} }

  render() {
    if (!this.state.failed) return this.props.children
    return <div className="pwa-ui"><div className="notice" role="alert">
      <CircleAlert/>Không mở được trang. Kiểm tra kết nối rồi tải lại ứng dụng.
      <button onClick={() => window.location.reload()}>Tải lại</button>
    </div></div>
  }
}

function AccountHeader({ user, title }: {user: UserSession; title?: string}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const navigate = useNavigate()
  const { key, pathname, state } = useLocation()
  const reporting = pathname === '/reports'
  return <div className="pwa-ui pwa-account">
    <header className="pwa-header">
      <Logo companyId={user.companyId} title={title}/>
      {reporting ? <button className="header-tool" aria-label="Quay lại" onClick={() => state?.returnKey ? navigate(-1) : navigate('/',{replace:true})}><ChevronLeft/></button> :
        <>{user.permissions.includes('reports.read') && <button type="button" className="header-tool" aria-label="Báo cáo"
          onClick={()=>navigate('/reports',{state:{returnKey:key,from:pathname}})}><ChartColumn size={22}/></button>}
        <HeaderActions permissions={user.permissions}/></>}
      <WooBell/>
      <button className="avatar" aria-label="Tài khoản" onClick={() => dialog.current?.showModal()}>
        {user.fullName.trim().split(/\s+/).slice(-2).map(part => part[0]).join('').toUpperCase() || 'MTL'}
      </button>
    </header>
    <dialog ref={dialog} aria-label="Tài khoản nhân viên">
      <header><button onClick={() => dialog.current?.close()}><ChevronLeft/> Quay lại</button><Install/></header>
      <h2>{user.fullName}</h2><p>{user.email}</p>
      {user.roles.includes('Administrator') && user.permissions.includes('settings.manage') && <a className="logout" href="/settings?tab=bot">Cấu hình Zalo Bot</a>}
      <Logout/>
    </dialog>
  </div>
}

function Workspace({ user }: {user: UserSession}) {
  const layout = useMobileLayout()
  useEffect(installEditorViewport, [])
  const { pathname, state, key } = useLocation()
  // Only a fresh shortcut can open a form. Back/forward and reload return to the list.
  const launch = useNavigationType() === 'PUSH' ? state?.launch : undefined
  const tabs = sections.filter(tab => user.permissions.includes(tab.permission))
  const reporting = pathname === '/reports' && user.permissions.includes('reports.read')
  const quoting = pathname === '/sales/quotes' && user.permissions.includes('quotes.read')
  const section = quoting ? {Page:Quotes, label:'Báo giá',path:pathname} : tabs.find(tab => tab.path === (reporting ? state?.from : pathname))
  useLayoutEffect(() => {
    if (!reporting) { window.scrollTo(0,0); return }
    const y = window.scrollY
    const restoration = history.scrollRestoration
    history.scrollRestoration = 'manual'
    const overflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    return () => {
      document.body.style.overflow = overflow
      history.scrollRestoration = restoration
      requestAnimationFrame(()=>window.scrollTo(0,y))
    }
  }, [reporting,pathname])
  if (!section && !reporting && tabs[0]) return <Navigate to={tabs[0].path} replace/>
  const Page = section?.Page
  return <MobileLayout value={layout}><div className="pwa-shell" data-layout={layout}>
    <AccountHeader user={user} title={reporting ? 'Báo cáo' : section?.label}/>
    <MobileLaunch key={reporting ? state?.returnKey : key} value={launch}>
    {!Page && reporting ? null : !Page ? <div className="pwa-ui"><section className="notice"><CircleAlert/><h2>Chưa có quyền truy cập</h2>
      <p>Liên hệ quản trị viên để cấp quyền cho tài khoản này.</p><Logout/></section></div>
      : <><PageActivity/><main inert={reporting} key={section.path} id="workspace-content" className="page-content pwa-workspace">
        <PageBoundary>
          <Suspense fallback={<div className="pwa-ui"><div className="notice" role="status"><i className="spinner"/>Đang mở {section.label}…</div></div>}>
            <Page/>
          </Suspense>
        </PageBoundary>
      </main></>}
    </MobileLaunch>
    {reporting && <main className="pwa-report-screen" id="reports-content"><PageBoundary><Suspense fallback={<p role="status">Đang mở báo cáo…</p>}><Reports mobile/></Suspense></PageBoundary></main>}
    {tabs.length > 0 && <nav className="pwa-tabs" aria-label="Điều hướng chính">
      {tabs.map(({path, icon: Icon, label}) => <NavLink key={path} to={path} end={path!=='/sales'}>
        <Icon size={22} aria-hidden="true"/>{label}
      </NavLink>)}
    </nav>}
  </div></MobileLayout>
}

function SignedIn({ user }: {user: UserSession}) {
  const [cache] = useState(workspaceClient)
  return <SessionProvider user={user} setUser={setSession} isLoading={false}>
    <QueryClientProvider client={cache}>
      <HashRouter><Workspace user={user}/></HashRouter>
    </QueryClientProvider>
  </SessionProvider>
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
  if (isPending) return <div className="pwa-ui"><div className="notice" role="status"><i className="spinner"/>Đang mở MTL TECHNOLOGY…</div></div>
  if (isError) return <div className="pwa-ui"><div className="notice"><CircleAlert/>Không kết nối được với MTL.<button onClick={() => refetch()}>Thử lại</button></div></div>
  if (!data || data.mustChangePassword) return <div className="pwa-ui"><SignIn key={data?.id || 'login'} changing={!!data} exit={<Logout/>}/></div>
  return <SignedIn user={data} key={data.companyId + data.id}/>
}

export function MobileApp() {
  return <QueryClientProvider client={client}><App/></QueryClientProvider>
}
