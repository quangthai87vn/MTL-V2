import type { QueryClient } from '@tanstack/react-query'
export function refreshProfiles(client: QueryClient) {
  const predicate = ({ queryKey }: { queryKey: readonly unknown[] }) =>
    /customer|trade-ins/.test(String(queryKey[0]))
  client.removeQueries({ predicate, type: 'inactive' })
  void client.invalidateQueries({ predicate })
}
export function inherited(label: string, draft?: string | null, old?: string | null, next?: string | null) {
  if (draft && draft !== old && draft !== next && old !== next)
    return window.confirm(
      label + ' khác trên phiếu. Dùng thông tin vừa lưu vào hồ sơ? Chọn Hủy để giữ trên phiếu.',
    )
      ? (next ?? '')
      : draft
  return draft && draft !== old ? draft : (next ?? '')
}
