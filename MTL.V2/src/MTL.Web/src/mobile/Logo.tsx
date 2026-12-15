import { useEffect } from 'react'
import { squareIcon, useCompanyLogo } from '../lib/branding'

export function Logo({ companyId, title = 'MTL TECHNOLOGY' }: {companyId?: string; title?: string}) {
  const logo = useCompanyLogo(companyId)

  useEffect(() => {
    if (!logo) return
    const manifest = document.querySelector<HTMLLinkElement>('link[rel=manifest]')!
    const apple = document.querySelector<HTMLLinkElement>('link[rel=apple-touch-icon]')!
    const favicon = document.querySelector<HTMLLinkElement>('link[rel=icon]')!
    const original = {manifest: manifest.href, apple: apple.href, favicon: favicon.href}
    const controller = new AbortController()
    let url: string | undefined
    async function installIcons(src: string) {
      const image = new Image()
      image.src = src
      await image.decode()
      if (controller.signal.aborted) return
      apple.href = squareIcon(image, 180, 0, '#fff')
      favicon.href = squareIcon(image, 192, 0, '#fff')
      // Keep the authenticated logo in memory. The installer needs standalone
      // PNGs and absolute URLs when reading the manifest from a blob.
      const response = await fetch(original.manifest, {signal: controller.signal})
      const config = await response.json()
      if (controller.signal.aborted) return
      for (const key of ['id', 'start_url', 'scope']) config[key] = new URL(config[key], original.manifest).href
      config.icons = [
        {src: favicon.href, sizes:'192x192', type:'image/png'},
        {src: squareIcon(image, 512, 0, '#fff'), sizes:'512x512', type:'image/png'},
        {src: squareIcon(image, 512, .22, '#fff'), sizes:'512x512', type:'image/png', purpose:'maskable'},
      ]
      url = URL.createObjectURL(new Blob([JSON.stringify(config)], {type: 'application/manifest+json'}))
      manifest.href = url
    }
    void installIcons(logo).catch(() => { /* Static install icons remain available. */ })
    return () => {
      controller.abort()
      if (url) URL.revokeObjectURL(url)
      manifest.href = original.manifest
      apple.href = original.apple
      favicon.href = original.favicon
    }
  }, [logo])
  return <strong className="logo">
    <img src={logo || '/mobile/icon-180.png'} alt="" onError={event => {
      if (event.currentTarget.src.startsWith('data:')) event.currentTarget.src = '/mobile/icon-180.png'
    }}/>
    {title}
  </strong>
}
