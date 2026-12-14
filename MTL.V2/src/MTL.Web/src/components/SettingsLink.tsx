import type { ReactNode } from 'react'
import { Link, useHref } from 'react-router-dom'

export function SettingsLink({ tab, children }: {tab: 'google' | 'zalo'; children: ReactNode}) {
  const to = '/settings?tab=' + tab
  const href = useHref(to)
  // Settings live outside the PWA's hash routes. Keep the open form intact.
  return href.startsWith('#') ? <a href={to} target="_blank" rel="noopener noreferrer">{children}</a>
    : <Link to={to}>{children}</Link>
}
