import { createRoot } from 'react-dom/client'
import { BrowserRouter, HashRouter } from 'react-router-dom'
import { AuthProvider } from './auth/AuthProvider'
import { App } from './App'
import { legacyEntry } from './mobile/routes'
import './lib/appearance'
import './styles.css'
import './flat.css'
import './appearance.css'
import './mobile/mobile.css'
import './mobile/workspace.css'
import './mobile/phone.css'
import './mobile/adaptive.css'

const bridge = legacyEntry()
const app = <AuthProvider><App /></AuthProvider>

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  // The public proxy can retain sw.js even when nginx requests revalidation.
  const version = import.meta.env.VITE_WEB_VERSION || __WEB_BUILD_UTC__
  // Do not create a second scope for new installs. Old registrations update in place.
  const scope = bridge ? '/mobile/' : '/'
  const script = scope + 'sw.js?v=' + encodeURIComponent(version)
  const register = (url: string) => navigator.serviceWorker.register(url, {
    scope, updateViaCache: 'none',
  })
  // A proxy may cache an error during rollout. Retry once with a stable key for this build.
  void register(script)
    .catch(() => register(script + '&build=' + encodeURIComponent(__WEB_BUILD_UTC__)))
    .catch(() => {})
}
createRoot(document.getElementById('root')!).render(
  bridge ? <HashRouter>{app}</HashRouter> : <BrowserRouter>{app}</BrowserRouter>,
)
