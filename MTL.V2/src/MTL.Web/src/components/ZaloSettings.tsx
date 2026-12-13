import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { MessageCircle, Save } from 'lucide-react'
import { api } from '../lib/api'
import './zalo.css'

const labels = { customer: 'Tên khách hàng', number: 'Mã hóa đơn', date: 'Ngày lập (dd/mm/yyyy)', total: 'Tổng tiền (VNĐ, chỉ số)', products: 'Sản phẩm và model máy sửa' }
type Settings = {
  configured: boolean
  enabled: boolean
  templateId: string
  fields: Record<keyof typeof labels, string>
  automatic: boolean
  appId: string
}
const path = '/api/zalo/settings'

export function ZaloSettings({ onSaved }: { onSaved: () => void }) {
  const client = useQueryClient()
  const query = useQuery({ queryKey: ['zalo-settings'], queryFn: () => api.get<Settings>(path) })
  const [draft, setDraft] = useState<Settings>()
  const form = draft ?? query.data
  const [secrets, setSecrets] = useState({ secret: '', refresh: '', access: '' })
  const save = useMutation({
    mutationFn: (disconnect: boolean) => api.put<Settings>(path, { ...form, ...secrets, disconnect }),
    onSuccess: data => {
      client.setQueryData(['zalo-settings'], data)
      setDraft(undefined)
      setSecrets({ secret: '', refresh: '', access: '' })
      onSaved()
    },
  })
  if (!form) return <div className="panel settings-form" role="status">{query.error?.message ?? 'Đang tải cấu hình…'}</div>
  const canReuse = query.data?.configured && form.automatic === query.data.automatic &&
    (!form.automatic || form.appId === query.data.appId)
  function credential(key: keyof typeof secrets, name: string) {
    return <label>{name}
      <input type="password" autoComplete="new-password" value={secrets[key]} maxLength={8192} required={!canReuse}
        placeholder={canReuse ? 'Đã lưu · Để trống để giữ nguyên' : 'Nhập ' + name}
        onChange={e => setSecrets({ ...secrets, [key]: e.target.value })} />
    </label>
  }
  return <form className="panel settings-form zalo-settings" onChange={() => save.reset()}
    onSubmit={e => { e.preventDefault(); save.mutate(false) }}>
    <div className="panel-heading"><div><h2>Zalo OA</h2>
      <p>Gửi thủ công từ menu ⋯ trên mọi hóa đơn bán hàng và phiếu sửa chữa. Chọn mẫu phù hợp với cả hai loại phiếu.</p>
    </div><MessageCircle size={26} /></div>
    <fieldset disabled={save.isPending}>
      <label className="zalo-enable"><input type="checkbox" checked={form.enabled}
        onChange={e => setDraft({ ...form, enabled: e.target.checked })} /> Bật gửi thông báo đơn hàng</label>
      <section>
        <h3>Kết nối Zalo Official Account</h3>
        <p>Ứng dụng cần được OA cấp quyền gửi tin qua số điện thoại. <a href="https://developers.zalo.me/docs/official-account/bat-dau/xac-thuc-va-uy-quyen-cho-ung-dung-new" target="_blank" rel="noreferrer">Hướng dẫn lấy token</a></p>
        <div className="zalo-grid">
          <label>Cách xác thực
            <select value={form.automatic ? 'auto' : 'manual'} onChange={e => {
              setDraft({ ...form, automatic: e.target.value === 'auto' })
              setSecrets({ secret: '', refresh: '', access: '' })
            }}>
              <option value="auto">Tự gia hạn khi gửi</option><option value="manual">Nhập Access Token thủ công</option>
            </select>
          </label>
          {form.automatic ? <>
            <label>App ID<input value={form.appId} required inputMode="numeric" pattern="[0-9]{1,32}" onChange={e => setDraft({ ...form, appId: e.target.value.trim() })} /></label>
            {credential('secret', 'Secret Key')}{credential('refresh', 'Refresh Token')}
          </> : credential('access', 'Access Token')}
        </div>
        <p>{form.automatic ? 'Dùng Refresh Token riêng cho MTL. Token sẽ được thay mới sau mỗi lần gia hạn.' : 'Khi Access Token hết hạn, cần nhập lại tại đây.'}</p>
      </section>
      <section>
        <h3>Mẫu thông báo đơn hàng</h3>
        <p>Nhập đúng mã và tên tham số của <a href="https://developers.zalo.me/docs/zbs-template-message/gui-tin-template-qua-sdt/api-gui-tin-qua-sdt/api-gui-tin" target="_blank" rel="noreferrer">mẫu ZBS</a> đã được duyệt. Bỏ trống ô mà mẫu không sử dụng.</p>
        <label>Mã mẫu (Template ID)<input required value={form.templateId} maxLength={128} placeholder="Mã do Zalo cấp"
          onChange={e => setDraft({ ...form, templateId: e.target.value.trim() })} /></label>
        <div className="zalo-grid">{(Object.keys(labels) as (keyof typeof labels)[]).map(key =>
          <label key={key}>{labels[key]}<input value={form.fields[key]} maxLength={64} placeholder="Không sử dụng"
            onChange={e => setDraft({ ...form, fields: { ...form.fields, [key]: e.target.value.trim() } })} /></label>)}</div>
      </section>
      {save.error && <div className="form-alert" role="alert">{save.error.message}</div>}
      {save.isSuccess && <div className="form-success" role="status">{save.data.configured ? 'Đã lưu cấu hình Zalo OA.' : 'Đã xóa cấu hình kết nối.'}</div>}
      <div className="modal-actions">
        {form.configured && <button className="secondary-button" type="button" onClick={() => {
          if (window.confirm('Xóa khóa và cấu hình Zalo OA của công ty? Lịch sử gửi vẫn được giữ lại.')) save.mutate(true)
        }}>Ngắt kết nối</button>}
        <button className="primary-button"><Save size={17} />{save.isPending ? 'Đang lưu…' : 'Lưu cấu hình'}</button>
      </div>
    </fieldset>
  </form>
}
