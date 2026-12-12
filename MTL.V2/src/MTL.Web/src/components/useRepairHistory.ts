import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import type { RepairStatus } from '../types'

export const visitTime = new Intl.DateTimeFormat('vi-VN', {
  timeZone: 'Asia/Ho_Chi_Minh', day: '2-digit', month: '2-digit', year: 'numeric',
  hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
})

export type Visit = {
  repairId: string
  deviceModel: string
  serialNumber?: string
  invoiceNumber: string
  invoiceId: string
  receivedAtUtc: string
  invoiceDateUtc: string
  status: RepairStatus
  stopped: boolean
  customerRequest: string
  technicianAssessment?: string
  invoiceNotes?: string
  services: { name: string; notes?: string }[]
}

export function modelKey(model: string) {
  return model.normalize('NFC').trim().replace(/\s+/g, ' ').toLocaleLowerCase('vi')
}

// The API orders visits newest first. Keep the most recent spelling for each suggestion.
function groupModels(visits: Visit[]) {
  const models = new Map<string, [Visit, ...Visit[]]>()
  for (const visit of visits) {
    const key = modelKey(visit.deviceModel)
    if (!key) continue
    const group = models.get(key)
    if (group) group.push(visit)
    else models.set(key, [visit])
  }
  return models
}

export function useRepairHistory(customerId?: string, invoiceId?: string) {
  return useQuery({
    queryKey: ['customer-repair-history', customerId, invoiceId],
    queryFn: () => api.get<Visit[]>(`/api/customers/${customerId}/repair-history${invoiceId ? '?excludeInvoiceId=' + invoiceId : ''}`),
    enabled: !!customerId,
    select: groupModels,
    retry: false,
    gcTime: 0,
  })
}
