import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ContactRound, Save } from 'lucide-react'
import { api } from '../lib/api'

type Settings = { clientId: string | null }
const path = '/api/settings/google-contacts'

export function GoogleContactsSettings({ onSaved }: { onSaved: () => void }) {
  const client = useQueryClient()
  const query = useQuery({ queryKey: ['google-contacts-settings'], queryFn: () => api.get<Settings>(path) })
  const [draft, setDraft] = useState<string>()
  const value = draft ?? query.data?.clientId ?? ''
  const save = useMutation({
    mutationFn: () => api.put<Settings>(path, { clientId: value.trim() || null }),
    onSuccess: data => {
      client.setQueryData(['google-contacts-settings'], data)
      void client.invalidateQueries({ queryKey: ['customer-filter-options'] })
      setDraft(undefined)
      onSaved()
    },
  })
  return <form className="panel settings-form google-contact-settings" onSubmit={e => { e.preventDefault(); save.mutate() }}>
    <div className="panel-heading"><div><h2>Danh bạ Google</h2>
      <p>Lưu từng khách hàng hoặc đồng bộ hàng loạt theo mẫu MTL Nguyễn Văn An. Có thể tải VCF mà không cần kết nối Google.</p></div>
      <ContactRound size={28} /></div>
    <ol>
      <li>Bật <a href="https://console.cloud.google.com/apis/library/people.googleapis.com" target="_blank" rel="noreferrer">People API</a> và thiết lập màn hình đồng ý OAuth.</li>
      <li>Tạo <a href="https://console.cloud.google.com/auth/clients" target="_blank" rel="noreferrer">OAuth Client ID</a> loại ứng dụng web. Thêm <b>{location.origin}</b> vào Authorized JavaScript origins.</li>
      <li>Nhập mã công khai bên dưới. Sau khi lưu, vào <b>Khách hàng → Đồng bộ danh bạ</b>, chọn tài khoản và kiểm tra trùng trước khi xác nhận.</li>
    </ol>
    <label>Client ID của Google
      <input type="text" autoComplete="off" maxLength={256} disabled={!query.data || save.isPending}
        placeholder="123456789-abc.apps.googleusercontent.com" value={value}
        onChange={event => { setDraft(event.target.value); save.reset() }} />
    </label>
    <p>Không nhập mật khẩu hoặc Client Secret. Để trống rồi lưu để tắt kết nối cho công ty.</p>
    {(query.isError || save.isError) && <div className="form-alert">{(query.error ?? save.error)?.message}</div>}
    {save.isSuccess && <div className="form-success">{save.data.clientId ? 'Đã lưu Client ID.' : 'Đã tắt kết nối Google.'}</div>}
    <div className="modal-actions"><button className="primary-button" disabled={!query.data || save.isPending}><Save size={17} /> Lưu cấu hình</button></div>
  </form>
}
