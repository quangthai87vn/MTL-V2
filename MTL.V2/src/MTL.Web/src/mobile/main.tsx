import { createRoot } from 'react-dom/client'
import { MobileApp } from './MobileApp'
import '../lib/appearance'
import '../styles.css'
import '../flat.css'
import '../appearance.css'
import './mobile.css'
import './workspace.css'

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  void navigator.serviceWorker.register('/mobile/sw.js', {scope: '/mobile/'}).catch(() => {})
}
createRoot(document.getElementById('root')!).render(<MobileApp/>)
