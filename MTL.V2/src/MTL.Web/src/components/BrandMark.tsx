import { useEffect } from 'react'
import { squareIcon, useCompanyLogo } from '../lib/branding'

export function BrandMark({ companyId }: { companyId?: string }) {
  const logo = useCompanyLogo(companyId)
  useEffect(() => {
    if (!logo) return
    const icons = document.querySelectorAll<HTMLLinkElement>('link[rel="icon"], link[rel="apple-touch-icon"]')
    const image = new Image()
    image.onload = () => {
      const url = squareIcon(image, 180)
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
