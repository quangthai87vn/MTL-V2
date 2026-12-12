import { useEffect } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'

export function BrandMark({ companyId }: { companyId?: string }) {
  const { data } = useQuery({
    queryKey: ['branding', companyId],
    queryFn: ({ signal }) => api.get<{ logoDataUrl?: string }>('/api/settings/branding', signal),
    enabled: Boolean(companyId),
    staleTime: 300_000,
  })
  const logo = data?.logoDataUrl?.startsWith('data:image/') ? data.logoDataUrl : undefined
  useEffect(() => {
    if (!logo) return
    const icons = document.querySelectorAll<HTMLLinkElement>('link[rel="icon"], link[rel="apple-touch-icon"]')
    const image = new Image()
    image.onload = () => {
      const canvas = document.createElement('canvas')
      canvas.width = canvas.height = 180
      const ctx = canvas.getContext('2d')
      if (!ctx || !image.width || !image.height) return
      const scale = 180 / Math.max(image.width, image.height)
      const width = image.width * scale, height = image.height * scale
      ctx.drawImage(image, (180 - width) / 2, (180 - height) / 2, width, height)
      const url = canvas.toDataURL('image/png')
      icons.forEach(link => { link.href = url })
    }
    image.src = logo
    return () => {
      image.onload = null
      icons.forEach(link => { link.href = '/mtl.svg' })
    }
  }, [logo])
  return logo ? <img className="brand-mark" src={logo} alt="Logo công ty" /> : <div className="brand-mark">MTL</div>
}
