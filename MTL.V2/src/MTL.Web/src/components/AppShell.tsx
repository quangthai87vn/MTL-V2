import { FileText } from 'lucide-react'
import { useQuoteOptions } from '../lib/quoteOptions'
import { WooBell } from './WooCenter'
import {
  BarChart3, Megaphone,
  Boxes,
  ChevronDown,
  CircleDollarSign,
  LayoutDashboard,
  KeyRound,
  LogOut,
  Menu, PanelLeftClose, PanelLeftOpen,
  PackageSearch,
  PackageOpen,
  ReceiptText,
  Settings,
  ShoppingCart,
  Users,
  X,
  type LucideIcon,
} from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { BrandMark } from './BrandMark'
import { PageActivity } from './PageActivity'
import { ThemeToggle } from './AppearanceSettings'
import { Link, NavLink, useLocation } from 'react-router-dom'
import { useAuth } from '../auth/AuthProvider'
import { ReleaseInfo } from './ReleaseInfo'

type NavItem = {
  label: string
  to: string
  icon: LucideIcon
  permission: string
}

const navItems: NavItem[] = [
  { label: 'Tổng quan', to: '/', icon: LayoutDashboard, permission: 'dashboard.read' },
  { label: 'Sản phẩm', to: '/products', icon: PackageSearch, permission: 'products.read' },
  { label: 'Bán hàng', to: '/sales', icon: ShoppingCart, permission: 'sales.read' },
  { label: 'Báo giá', to: '/sales/quotes', icon: FileText, permission: 'quotes.read' },
  { label: 'Thu hàng', to: '/trade-ins', icon: PackageOpen, permission: 'tradeins.read' },
  { label: 'Nhập hàng', to: '/purchases', icon: ReceiptText, permission: 'purchases.read' },
  { label: 'Kho & serial', to: '/inventory', icon: Boxes, permission: 'inventory.read' },
  { label: 'Khách hàng', to: '/customers', icon: Users, permission: 'customers.read' },
  { label: 'Nhân viên', to: '/employees', icon: CircleDollarSign, permission: 'employees.read' },
  { label: 'Marketing AI', to: '/marketing', icon: Megaphone, permission: 'marketing.read' },
  { label: 'Báo cáo', to: '/reports', icon: BarChart3, permission: 'reports.read' },
  { label: 'Cấu hình', to: '/settings', icon: Settings, permission: 'settings.manage' },
]

export function AppShell({ children }: { children: ReactNode }) {
  const [menuOpen, setMenuOpen] = useState(false)
  const [profileOpen, setProfileOpen] = useState(false)
  const { user, logout, hasPermission } = useAuth()
  const quotes = useQuoteOptions().data
  const { pathname } = useLocation()
  const navKey = 'navigation-hidden:'+user?.companyId+':'+user?.id
  const [hidden, setHidden] = useState(()=>{
    try { return localStorage.getItem(navKey)==='true' } catch { return false }
  })
  function toggleNavigation(){
    setHidden(!hidden)
    try { localStorage.setItem(navKey,String(!hidden)) } catch { /* Keep the session preference. */ }
  }

  return (
    <div className={hidden?'app-shell nav-hidden':'app-shell'} onKeyDown={event=>{
      if(event.key==='Escape'){setMenuOpen(false);setProfileOpen(false)}
    }}>
      <a className="skip-content" href="#workspace-content">Đến nội dung chính</a>
      <aside id="workspace-navigation" className={`sidebar ${menuOpen ? 'is-open' : ''}`}>
        <div className="brand">
          <BrandMark companyId={user?.companyId} />
          <div>
            <strong>MỸ THO LAPTOP</strong>
            <span>Business OS</span>
          </div>
          <button className="icon-button sidebar-close" onClick={() => setMenuOpen(false)} aria-label="Đóng menu">
            <X size={20} />
          </button>
        </div>

        <nav className="main-nav" aria-label="Điều hướng chính">
          <p className="nav-label">Vận hành</p>
          {navItems.filter((item) => hasPermission(item.permission) && (item.permission !== 'quotes.read' || quotes?.enabled)).map((item) => {
            const Icon = item.icon
            return (
              <NavLink
                key={item.to}
                to={item.to}
                end={item.to === '/' || item.to === '/sales'}
                onClick={() => setMenuOpen(false)}
                className={({ isActive }) => (isActive ? 'nav-item is-active' : 'nav-item')}
              >
                <Icon size={18} strokeWidth={1.5} />
                <span>{item.label}</span>
              </NavLink>
            )
          })}
        </nav>

        <div className="sidebar-foot">
          <div className="sidebar-status">
            <span className="system-dot" />
            <strong>Hệ thống hoạt động</strong>
          </div>
          <ReleaseInfo />
        </div>
      </aside>

      {menuOpen && <button className="sidebar-backdrop" onClick={() => setMenuOpen(false)} aria-label="Đóng menu" />}

      <div className="app-main">
        <header className="topbar">
          <button className="icon-button desktop-nav-toggle" onClick={toggleNavigation}
            aria-controls="workspace-navigation" aria-expanded={!hidden} title={hidden?'Hiện menu':'Ẩn menu'}>
            {hidden?<PanelLeftOpen size={20}/>:<PanelLeftClose size={20}/>}
          </button>
          <button className="icon-button mobile-menu" onClick={() => setMenuOpen(true)} aria-controls="workspace-navigation" aria-expanded={menuOpen} aria-label="Mở menu">
            <Menu size={22} />
          </button>
          <div className="topbar-context">
            <span className="topbar-label">Không gian làm việc</span>
            <strong>MỸ THO LAPTOP</strong>
          </div>
          <ThemeToggle />
          <WooBell/>
          <div className="profile-wrap">
            <button className="profile-button" aria-expanded={profileOpen} onClick={() => setProfileOpen((value) => !value)}>
              <span className="avatar">{user?.fullName.slice(0, 1).toUpperCase()}</span>
              <span className="profile-copy">
                <strong>{user?.fullName}</strong>
                <small>{user?.roles[0] ?? 'Nhân viên'}</small>
              </span>
              <ChevronDown size={16} />
            </button>
            {profileOpen && (
              <div className="profile-menu">
                <div>
                  <strong>{user?.email}</strong>
                  <small>Phiên đăng nhập bảo mật</small>
                </div>
                <Link to="/change-password" onClick={() => setProfileOpen(false)}>
                  <KeyRound size={17} /> Đổi mật khẩu
                </Link>
                <button onClick={() => void logout()}>
                  <LogOut size={17} /> Đăng xuất
                </button>
                <ReleaseInfo />
              </div>
            )}
          </div>
        </header>
        <PageActivity />
        <main key={pathname} id="workspace-content" tabIndex={-1} className="page-content">{children}</main>
      </div>
    </div>
  )
}

