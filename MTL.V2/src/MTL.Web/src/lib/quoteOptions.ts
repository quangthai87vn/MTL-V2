import { useQuery } from '@tanstack/react-query'
import { useAuth } from '../auth/AuthProvider'
import { api } from './api'

export type QuoteOptions = {
  enabled: boolean
  manage: boolean
  convert: boolean
  price: boolean
  pay: boolean
  debt: boolean
  deliver: boolean
  later: boolean
  today: string
  until: string
}

export function useQuoteOptions() {
  const { user, hasPermission } = useAuth()
  return useQuery({
    queryKey: ['quote-options', user?.id],
    enabled: hasPermission('quotes.read'),
    queryFn: () => api.get<QuoteOptions>('/api/quotes/options'),
    staleTime: 30000,
  })
}
