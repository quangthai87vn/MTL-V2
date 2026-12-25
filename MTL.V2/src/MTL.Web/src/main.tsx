import { createRoot } from 'react-dom/client'
import { BrowserRouter, HashRouter } from 'react-router-dom'
import { AuthProvider } from './auth/AuthProvider'
import { App } from './App'
import { installPwaUpdates } from './pwaUpdates'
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
  installPwaUpdates(bridge, import.meta.env.VITE_WEB_VERSION || __WEB_BUILD_UTC__, __WEB_BUILD_UTC__)
}

createRoot(document.getElementById('root')!).render(
  bridge ? <HashRouter>{app}</HashRouter> : <BrowserRouter>{app}</BrowserRouter>,
)
