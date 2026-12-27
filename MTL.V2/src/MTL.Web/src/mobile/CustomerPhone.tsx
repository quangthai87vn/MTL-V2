import { useContext, type ReactNode } from 'react'
import { Phone } from 'lucide-react'
import { dialHref } from './dial'
import { MobileLayout } from './layout'

type Props = {
  number?: string | null
  className?: string
  desktop?: boolean
  icon?: boolean
  children?: ReactNode
}

export function CustomerPhone({ number, desktop = false, className = '', icon = true, children }: Props) {
  const layout = useContext(MobileLayout)
  const href = dialHref(number)
  if ((!desktop && layout === 'web') || !href) return children ?? number ?? null

  return <a href={href} className={`customer-call ${className}`} aria-label={`Gọi ${number}`}
    onClick={event => event.stopPropagation()}>
    {icon && <Phone size={15} aria-hidden="true"/>}{number}
  </a>
}
