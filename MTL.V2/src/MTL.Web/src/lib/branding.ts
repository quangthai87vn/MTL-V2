import { useQuery } from '@tanstack/react-query'
import { api } from './api'

export function useCompanyLogo(companyId?: string) {
  const { data } = useQuery({
    queryKey: ['branding', companyId],
    queryFn: ({ signal }) => api.get<{ logoDataUrl?: string }>('/api/settings/branding', signal),
    enabled: Boolean(companyId),
    staleTime: 300_000,
    refetchOnWindowFocus: true,
  })
  return data?.logoDataUrl?.startsWith('data:image/') ? data.logoDataUrl : undefined
}

export function squareIcon(image: HTMLImageElement, size: number, padding = 0, background?: string) {
  const canvas = document.createElement('canvas')
  canvas.width = canvas.height = size
  const ctx = canvas.getContext('2d')
  if (!ctx || !image.naturalWidth || !image.naturalHeight) return image.src
  const scale = size * (1 - 2 * padding) / Math.max(image.naturalWidth, image.naturalHeight)
  const width = image.naturalWidth * scale, height = image.naturalHeight * scale
  if (background) {
    ctx.fillStyle = background
    ctx.fillRect(0, 0, size, size)
  }
  ctx.drawImage(image, (size - width) / 2, (size - height) / 2, width, height)
  return canvas.toDataURL('image/png')
}
