import type { ReactNode } from 'react'
import { ChevronDown } from 'lucide-react'
import { usePhoneLayout } from '../mobile/layout'

export function PhoneSummary({ label, value, children }: { label: string; value: string; children: ReactNode }) {
  if (!usePhoneLayout()) return children
  return <details className="phone-summary">
    <summary><span>{label}</span><strong>{value}</strong><ChevronDown size={17}/></summary>
    {children}
  </details>
}
