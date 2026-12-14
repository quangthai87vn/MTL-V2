import { createRoot } from 'react-dom/client'
import { MobileApp } from './MobileApp'
import './mobile.css'

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  void navigator.serviceWorker.register('/mobile/sw.js', {scope: '/mobile/'}).catch(() => {})
}
createRoot(document.getElementById('root')!).render(<MobileApp/>)
