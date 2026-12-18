import { useEffect, useState } from 'react'

export function ProductSyncSpinner() {
  return <span className="search-spinner product-sync-spinner" aria-hidden="true" />
}

// Each write is one HTTP request. The API only confirms saving and verification
// in its final response, so elapsed time must not be presented as a percentage.
export function ProductSyncProgress({ label }: { label: string }) {
  const [slow, setSlow] = useState(false)
  useEffect(() => {
    const timer = window.setTimeout(() => setSlow(true), 12000)
    return () => window.clearTimeout(timer)
  }, [])
  return <div className="product-sync-progress" role="status" aria-atomic="true">
    <ProductSyncSpinner />
    <div>{label}{slow && <small>Vẫn đang chờ phản hồi. Vui lòng giữ trang này mở.</small>}</div>
  </div>
}
