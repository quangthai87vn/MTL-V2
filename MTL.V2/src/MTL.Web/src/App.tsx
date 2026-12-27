import { ExcelResults } from './components/Excel'
import { lazy, Suspense, useEffect } from 'react'
import { Navigate, Outlet, Route, Routes, useLocation, useNavigationType } from 'react-router-dom'
import { useAuth } from './auth/AuthProvider'
import { AppShell } from './components/AppShell'
import { PageBoundary } from './mobile/MobileApp'
import { MobileLaunch, MobileLayout, useMobileLayout, usePhoneLayout } from './mobile/layout'
import { installEditorViewport } from './mobile/editorViewport'
import { destination } from './mobile/routes'

const MarketingPage = lazy(() => import('./pages/MarketingPage').then(m => ({ default: m.MarketingPage })))
const CustomersPage = lazy(() => import('./pages/CustomersPage').then(m => ({ default: m.CustomersPage })))
const ChangePasswordPage = lazy(() => import('./pages/ChangePasswordPage').then(m => ({ default: m.ChangePasswordPage })))
const DashboardPage = lazy(() => import('./pages/DashboardPage').then(m => ({ default: m.DashboardPage })))
const EmployeesPage = lazy(() => import('./pages/EmployeesPage').then(m => ({ default: m.EmployeesPage })))
const LoginPage = lazy(() => import('./pages/LoginPage').then(m => ({ default: m.LoginPage })))
const ModulePlaceholderPage = lazy(() => import('./pages/ModulePlaceholderPage').then(m => ({ default: m.ModulePlaceholderPage })))
const ProductsPage = lazy(() => import('./pages/ProductsPage').then(m => ({ default: m.ProductsPage })))
const PurchasesPage = lazy(() => import('./pages/PurchasesPage').then(m => ({ default: m.PurchasesPage })))
const ReportsPage = lazy(() => import('./pages/ReportsPage').then(m => ({ default: m.ReportsPage })))
const QuotesPage = lazy(() => import('./pages/QuotesPage').then(m => ({ default: m.QuotesPage })))
const SalesPage = lazy(() => import('./pages/SalesPage').then(m => ({ default: m.SalesPage })))
const SettingsPage = lazy(() => import('./pages/SettingsPage').then(m => ({ default: m.SettingsPage })))
const TradeInsPage = lazy(() => import('./pages/TradeInsPage').then(m => ({ default: m.TradeInsPage })))

const permissions:Record<string,string> = {
  '/sales':'sales.read', '/sales/quotes':'quotes.read', '/trade-ins':'tradeins.read',
  '/products':'products.read','/customers':'customers.read','/reports':'reports.read',
}

function ProtectedLayout() {
  const { user, hasPermission } = useAuth()
  const location = useLocation()
  const navigation = useNavigationType()
  const {search,state,key} = location
  const pathname = location.pathname.toLowerCase().replace(/\/+$/, '') || '/'
  const target = destination(pathname + search)
  if (!user || user.mustChangePassword)
    return <Navigate to={user ? '/change-password' : '/login'} state={{ document:target }} replace />
  if (pathname !== location.pathname && permissions[pathname])
    return <Navigate to={target} replace />
  const permission = permissions[pathname]
  const denied = permission && !hasPermission(permission)
  if (denied) {
    const fallback = Object.keys(permissions).find(path => hasPermission(permissions[path]!))
    if (fallback) return <Navigate to={fallback} replace />
  }
  // Replace one-shot voice requests before mounting the wizard and its Back guard.
  if (pathname === '/sales' && target.startsWith('/sales?voice=')) {
    const voice = new URLSearchParams(search).get('voice')
    return <Navigate to="/sales" replace state={{launch:{create:'Repair'},voice}}/>
  }
  const launch = navigation === 'PUSH' || (navigation === 'REPLACE' && state?.voice) ? state?.launch : undefined
  return <AppShell><ExcelResults/>
    <MobileLaunch key={pathname === '/sales' ? 'sales:' + (new URLSearchParams(search).get('invoice') ?? '') : key} value={launch}>
      <PageBoundary>
        <Suspense fallback={<p role="status">Đang mở trang…</p>}>
          {denied ? <p role="alert">Chưa có quyền truy cập. Liên hệ quản trị viên.</p> : <Outlet />}
        </Suspense>
      </PageBoundary>
    </MobileLaunch>
  </AppShell>
}

function Reports() {
  return <ReportsPage mobile={usePhoneLayout()}/>
}

export function App() {
  const { user } = useAuth()
  const layout = useMobileLayout()
  const {state} = useLocation()
  const afterLogin = destination(state?.document)
  useEffect(installEditorViewport, [])
  return <MobileLayout value={layout}><Suspense fallback={<p role="status">Đang mở MTL…</p>}>
    <Routes>
      <Route path="/login" element={user ? <Navigate to={user.mustChangePassword ? '/change-password' : afterLogin} state={user.mustChangePassword ? state : null} replace /> : <LoginPage />} />
      <Route path="/change-password" element={user ? <ChangePasswordPage /> : <Navigate to="/login" state={state} replace />} />
      <Route element={<ProtectedLayout />}>
        <Route index element={<DashboardPage />} />
        <Route path="products" element={<ProductsPage />} />
        <Route path="customers" element={<CustomersPage />} />
        <Route path="employees" element={<EmployeesPage />} />
        <Route path="sales/quotes" element={<QuotesPage />} />
        <Route path="sales" element={<SalesPage />} />
        <Route path="trade-ins" element={<TradeInsPage />} />
        <Route path="purchases" element={<PurchasesPage />} />
        <Route path="inventory" element={<ModulePlaceholderPage module="inventory" />} />
        <Route path="marketing" element={<MarketingPage />} />
        <Route path="reports" element={<Reports />} />
        <Route path="settings" element={<SettingsPage />} />
      </Route>
      <Route path="*" element={<Navigate to={user ? '/' : '/login'} replace />} />
    </Routes>
  </Suspense></MobileLayout>
}
