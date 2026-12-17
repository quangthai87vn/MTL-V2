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
  const script = '/mobile/sw.js?v=' + encodeURIComponent(version)
  const register = (url: string) => navigator.serviceWorker.register(url, {
    scope: '/mobile/', updateViaCache: 'none',
  })
  // A proxy may cache an error during rollout. Retry once with a stable key for this build.
  void register(script)
    .catch(() => register(script + '&build=' + encodeURIComponent(__WEB_BUILD_UTC__)))
    .catch(() => {})
}
createRoot(document.getElementById('root')!).render(<MobileApp/>)
