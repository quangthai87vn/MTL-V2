import { Component, useRef, type ReactNode } from 'react'
import { Link, NavLink, useLocation, useNavigate } from 'react-router-dom'
import { ChartColumn, ChevronLeft, CircleAlert, Download, LogOut, Package, PackageOpen, ReceiptText, Share, SquarePlus, Users, X } from 'lucide-react'
import { useAuth } from '../auth/AuthProvider'
import { Logo } from './Logo'
import type { UserSession } from '../types'

export function Install() {
  const ref = useRef<HTMLDialogElement>(null)
  return <div className="install">
    <button type="button" className="action" onClick={() => ref.current?.showModal()}><Download size={17}/> Cài ứng dụng</button>
    <dialog ref={ref} aria-label="Cài MTL TECHNOLOGY">
      <header><strong>Cài MTL TECHNOLOGY</strong><button type="button" aria-label="Đóng" onClick={() => ref.current?.close()}><X/></button></header>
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

const sections = [
  { path: '/sales', permission: 'sales.read', icon: ReceiptText, label: 'Hóa đơn' },
  { path: '/products', permission: 'products.read', icon: Package, label: 'Sản phẩm' },
  { path: '/customers', permission: 'customers.read', icon: Users, label: 'Khách hàng' },
  { path: '/trade-ins', permission: 'tradeins.read', icon: PackageOpen, label: 'Thu hàng' },
]

// A failed chunk download (unstable connection or a new web release) must
// leave the account and navigation available. Never replay a failed write.
export class PageBoundary extends Component<{children: ReactNode}, {failed: boolean}> {
  state = {failed: false}
  static getDerivedStateFromError() { return {failed: true} }

  render() {
    if (!this.state.failed) return this.props.children
    return <div className="pwa-ui"><div className="notice" role="alert">
      <CircleAlert/>Không mở được trang. Kiểm tra kết nối rồi tải lại ứng dụng.
      <button type="button" onClick={() => window.location.reload()}>Tải lại</button>
    </div></div>
  }
}

export function PhoneBrand({ user }: {user: UserSession}) {
  const navigate = useNavigate()
  const { key, pathname, state } = useLocation()
  const reporting = pathname === '/reports'
  const title = pathname === '/sales/quotes' ? 'Báo giá' : reporting ? 'Báo cáo' : sections.find(s => s.path === pathname)?.label
  return <>
      <Logo companyId={user.companyId} title={title}/>
      {reporting ? <button type="button" className="header-tool" aria-label="Quay lại" onClick={() => state?.returnKey ? navigate(-1) : navigate('/sales',{replace:true})}><ChevronLeft/></button> :
        user.permissions.includes('reports.read') && <button type="button" className="header-tool" aria-label="Báo cáo"
          onClick={()=>navigate('/reports',{state:{returnKey:key,from:pathname}})}><ChartColumn size={22}/></button>}
  </>
}

export function PhoneAccount({user}:{user:UserSession}) {
  const { logout } = useAuth()
  const dialog = useRef<HTMLDialogElement>(null)
  return <>
      <button type="button" className="avatar" aria-label="Tài khoản" onClick={() => dialog.current?.showModal()}>
        {user.fullName.trim().split(/\s+/).slice(-2).map(part => part[0]).join('').toUpperCase() || 'MTL'}
      </button>
    <dialog ref={dialog} aria-label="Tài khoản nhân viên">
      <header><button type="button" onClick={() => dialog.current?.close()}><ChevronLeft/> Quay lại</button><Install/></header>
      <h2>{user.fullName}</h2><p>{user.email}</p>
      {user.roles.includes('Administrator') && user.permissions.includes('settings.manage') && <Link className="logout" to="/settings?tab=bot">Cấu hình Zalo Bot</Link>}
      <Link className="logout" to="/">Tất cả chức năng</Link>
      <button type="button" className="logout" onClick={() => void logout()}><LogOut size={19}/> Đăng xuất</button>
    </dialog>
  </>
}

export function PhoneTabs() {
  const { hasPermission } = useAuth()
  const tabs = sections.filter(s => hasPermission(s.permission))
  return <nav className="pwa-tabs" aria-label="Điều hướng chính">
      {tabs.map(({path, icon: Icon, label}) => <NavLink key={path} to={path} end={path!=='/sales'}>
        <Icon size={22} aria-hidden="true"/>{label}
      </NavLink>)}
    </nav>
}
