import { createRoot } from 'react-dom/client'
import { MobileApp } from './MobileApp'
import '../lib/appearance'
import '../styles.css'
import '../flat.css'
import '../appearance.css'
import './mobile.css'
import './workspace.css'
import './phone.css'

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  // The public proxy can retain sw.js even when nginx requests revalidation.
  const version = import.meta.env.VITE_WEB_VERSION || __WEB_BUILD_UTC__
  void navigator.serviceWorker.register('/mobile/sw.js?v=' + encodeURIComponent(version), {
    scope: '/mobile/', updateViaCache: 'none',
  }).catch(() => {})
}
createRoot(document.getElementById('root')!).render(<MobileApp/>)
