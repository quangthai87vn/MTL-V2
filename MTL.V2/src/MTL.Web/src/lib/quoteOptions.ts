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
  goodsWarranty: string
  serviceWarranty: string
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

export function quoteAvailability(
  item: { availability: string; trackInventory?: boolean; availableQuantity?: number },
  quantity: number,
  allowed: boolean,
) {
  return allowed &&
    item.availability === 'InStock' &&
    item.trackInventory &&
    item.availableQuantity != null &&
    item.availableQuantity >= Math.max(quantity, 1)
    ? 'Khả dụng ' + item.availableQuantity
    : 'Cần xác nhận hàng'
}

export const quoteLabels: Record<string, string> = {
  Draft:'Nháp', Issued:'Phát hành', Sent:'Đã gửi', Accepted:'Đã chốt', Converted:'Đã chuyển',
  Expired:'Hết hạn', Rejected:'Từ chối', Cancelled:'Đã hủy',
}
