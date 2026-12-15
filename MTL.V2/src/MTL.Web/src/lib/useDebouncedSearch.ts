import { useEffect, useState } from 'react'

export function useDebouncedSearch(value: string, delay = 200) {
  const [settled, setSettled] = useState(value)
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), value ? delay : 0)
    return () => window.clearTimeout(timer)
  }, [value, delay])
  return value ? settled : ''
}
