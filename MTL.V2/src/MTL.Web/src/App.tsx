import { MarketingPage } from './pages/MarketingPage'
import { Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom'
import { useAuth } from './auth/AuthProvider'
import { AppShell } from './components/AppShell'
import { CustomersPage } from './pages/CustomersPage'
import { ChangePasswordPage } from './pages/ChangePasswordPage'
import { DashboardPage } from './pages/DashboardPage'
import { EmployeesPage } from './pages/EmployeesPage'
import { LoginPage } from './pages/LoginPage'
import { ModulePlaceholderPage } from './pages/ModulePlaceholderPage'
import { ProductsPage } from './pages/ProductsPage'
import { PurchasesPage } from './pages/PurchasesPage'
import { ReportsPage } from './pages/ReportsPage'
import { QuotesPage } from './pages/QuotesPage'
import { SalesPage } from './pages/SalesPage'
import { SettingsPage } from './pages/SettingsPage'
import { TradeInsPage } from './pages/TradeInsPage'

function ProtectedLayout() {
  const { user } = useAuth()
  const location = useLocation()
  if (!user) return <Navigate to="/login" state={{ document: location.pathname + location.search }} replace />
  if (user.mustChangePassword) return <Navigate to="/change-password" replace />
  return <AppShell><Outlet /></AppShell>
}

export function App() {
  const { user, isLoading } = useAuth()
  const linked = useLocation().state?.document
  const afterLogin = typeof linked === 'string' && /^\/sales\/quotes(?:\?(?:id|customer)=[a-f\d-]{36}|\?new=1)?$/i.test(linked) ? linked : typeof linked === 'string' && /^\/(?:sales|trade-ins)\?detail=[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(linked) ? linked : '/'

  if (isLoading) {
    return (
      <div className="app-loader">
        <div className="loader-mark">MTL</div>
        <span>Đang khởi tạo hệ thống…</span>
      </div>
    )
  }

  return (
    <Routes>
      <Route path="/login" element={user ? <Navigate to={user.mustChangePassword ? '/change-password' : afterLogin} replace /> : <LoginPage />} />
      <Route path="/change-password" element={user ? <ChangePasswordPage /> : <Navigate to="/login" replace />} />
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
        <Route path="reports" element={<ReportsPage />} />
        <Route path="settings" element={<SettingsPage />} />
      </Route>
      <Route path="*" element={<Navigate to={user ? '/' : '/login'} replace />} />
    </Routes>
  )
}

