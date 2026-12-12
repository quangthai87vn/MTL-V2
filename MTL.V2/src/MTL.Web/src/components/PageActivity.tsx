import { useIsFetching } from '@tanstack/react-query'

export function PageActivity() {
  const loading = useIsFetching({ predicate: query => query.queryKey[0] !== 'branding' && query.isActive() }) > 0
  return <div className="page-activity" role="status" aria-live="polite">
    {loading && <><i aria-hidden="true" /><span>Đang tải dữ liệu…</span></>}
  </div>
}
