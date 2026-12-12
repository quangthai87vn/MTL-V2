import { useEffect, useState } from 'react'

export function useDebouncedSearch(value: string) {
  const [settled, setSettled] = useState(value)
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), value ? 200 : 0)
    return () => window.clearTimeout(timer)
  }, [value])
  return value ? settled : ''
}
