import { useEffect, useMemo, useRef, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Download, ExternalLink, UserRoundPlus } from 'lucide-react'
import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import { loadGoogle, prepareContacts, previewGoogleSync, saveGoogleContact, vCards, type Contact } from '../lib/customerContacts'

const batch = 3000
const fmt = (n: number) => n.toLocaleString('vi-VN')

export function CustomerContactsDialog({ source, clientId, loadingSettings, settingsError, onClose }: {
  loadingSettings: boolean; settingsError: boolean
  source: Contact | string; clientId?: string | null; onClose: () => void
}) {
  const { hasPermission } = useAuth()
  const bulk = typeof source === 'string'
  const list = useQuery({
    queryKey: ['customer-contacts', bulk ? source : null],
    queryFn: () => api.get<Contact[]>('/api/customers/contacts?' + source),
    enabled: bulk, refetchOnReconnect: false, gcTime: 0, retry: false, refetchOnWindowFocus: false,
  })
  const { contacts, invalid, duplicates } = useMemo(() =>
    prepareContacts(typeof source === 'string' ? list.data ?? [] : [source]), [source, list.data])
  const [downloaded, setDownloaded] = useState<number[]>([])
  const sdk = useMutation({ mutationFn: loadGoogle })
  const save = useMutation({
    mutationFn: () => saveGoogleContact(sdk.data!, clientId!, contacts[0]!),
    retry: false, gcTime: 0,
  })

  function download(index: number) {
    const rows = contacts.slice(index * batch, (index + 1) * batch)
    const url = URL.createObjectURL(new Blob([vCards(rows)], { type: 'text/vcard;charset=utf-8' }))
    const link = document.createElement('a')
    link.href = url
    link.download = bulk ? 'MTL-danh-ba-' + (index + 1) + '.vcf' : 'MTL-lien-he.vcf'
    link.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 30000)
    setDownloaded(previous => [...previous, index])
  }

  const [preview, setPreview] = useState<Awaited<ReturnType<typeof previewGoogleSync>>>()
  const [progress, setProgress] = useState({ confirmed: 0, attempted: 0 })
  const [stopping, setStopping] = useState(false)
  const stop = useRef<AbortController | null>(null)
  useEffect(() => () => stop.current?.abort(), [])
  const check = useMutation({
    mutationFn: async () => {
      const plan = await previewGoogleSync(sdk.data!, clientId!, contacts)
      setPreview(plan)
    },
    retry: false, gcTime: 0,
  })
  const sync = useMutation({
    mutationFn: async () => {
      const controller = new AbortController()
      stop.current = controller
      await preview!.create(setProgress, controller.signal)
    },
    retry: false, gcTime: 0,
  })
  const busy = save.isPending || sync.isPending
  const complete = sync.isSuccess && preview && progress.confirmed === preview.total
  function resetPreview() {
    setPreview(undefined)
    setProgress({ confirmed: 0, attempted: 0 })
    setStopping(false)
    sync.reset()
    check.reset()
  }

  return <div className="modal-backdrop" onMouseDown={() => { if (!busy) onClose() }}>
    <section role="dialog" aria-modal="true" aria-label="Danh bạ Google" className="modal-card crm-contacts"
      onMouseDown={e => e.stopPropagation()} onKeyDown={e => { if (e.key === 'Escape' && !busy) onClose() }}>
      <div className="modal-head"><h2>{bulk ? 'Đồng bộ danh bạ Google' : 'Lưu vào danh bạ Google'}</h2>
        <button className="secondary-button" autoFocus disabled={busy} onClick={onClose}>Đóng</button></div>
      {bulk && list.isLoading && <p role="status">Đang chuẩn bị danh bạ…</p>}
      {list.isError && <p role="alert" className="form-alert">{list.error.message}</p>}
      {bulk && list.data && <>
        <b>{contacts.length.toLocaleString('vi-VN')} liên hệ từ {list.data.length.toLocaleString('vi-VN')} hồ sơ khớp bộ lọc trên tất cả các trang</b>
        <p>Giữ hồ sơ cập nhật gần nhất khi trùng số điện thoại hoặc email. Bỏ qua {duplicates} hồ sơ trùng và {invalid} hồ sơ thiếu tên hoặc thông tin liên hệ hợp lệ.</p>
      </>}
      {!bulk && !contacts[0] && <p role="alert">Cần có tên và ít nhất một số điện thoại hoặc email hợp lệ. Hãy sửa hồ sơ trước khi lưu.</p>}
      {contacts[0] && <>
        <div className="crm-preview"><small>{bulk ? 'Mẫu tên trong danh bạ' : 'Thông tin sẽ lưu'}</small>
          <strong>{contacts[0].fullName}</strong><span>{[contacts[0].phone, contacts[0].email].filter(Boolean).join(' · ')}</span>
        </div>
        {loadingSettings ? <p role="status">Đang kiểm tra cấu hình Google…</p>
          : settingsError ? <p role="alert">Không tải được cấu hình danh bạ. Hãy tải lại trang hoặc dùng tệp VCF.</p>
          : clientId ? <>
          {bulk && !preview && <p>Chọn Gmail để đối chiếu số điện thoại và email. Anh/chị sẽ xác nhận trước khi thêm liên hệ mới. Danh bạ hiện có được giữ nguyên.</p>}
          {!bulk && <p>Chọn tài khoản Google và cấp quyền Danh bạ để kiểm tra trùng rồi lưu liên hệ này.</p>}
          {!sdk.data ? <button className="primary-button" disabled={sdk.isPending} onClick={() => sdk.mutate()}>
            {sdk.isPending ? 'Đang kết nối…' : 'Kết nối Google'}</button>
            : !bulk ? <button className="primary-button" disabled={save.isPending || save.isSuccess} onClick={() => save.mutate()}>
              <UserRoundPlus size={16} />{save.isPending ? 'Đang xử lý…' : 'Chọn tài khoản và lưu'}</button>
            : !preview ? <button className="primary-button" disabled={check.isPending} onClick={() => check.mutate()}>
              {check.isPending ? 'Đang đối chiếu danh bạ…' : 'Chọn tài khoản và kiểm tra trùng'}</button>
            : <div className="crm-sync">
              <div><small>Tài khoản nhận</small><strong>{preview.email}</strong></div>
              <div className="crm-sync-stats">
                <span>Đã có trên Google <b>{fmt(preview.existing)}</b></span>
                <span>Liên hệ mới <b>{fmt(preview.total)}</b></span>
              </div>
              {sync.isIdle && (preview.total > 0
                ? <button className="primary-button" onClick={() => sync.mutate()}>Xác nhận thêm {fmt(preview.total)} liên hệ</button>
                : <div className="form-success" role="status">Tất cả liên hệ hợp lệ đã có trên Google.</div>)}
              {!sync.isIdle && <>
                <progress aria-label="Liên hệ Google đã xác nhận" max={preview.total} value={progress.confirmed} />
                <strong role="status">{complete ? 'Đã đồng bộ' : sync.isPending ? 'Google đã xác nhận' : 'Đã dừng'} · {fmt(progress.confirmed)}/{fmt(preview.total)} liên hệ mới</strong>
                {sync.isPending && <button className="secondary-button" disabled={stopping} onClick={() => {
                  stop.current?.abort()
                  setStopping(true)
                }}>{stopping ? 'Đang chờ Google xác nhận…' : 'Dừng sau đợt này'}</button>}
                {!sync.isPending && !complete && <small>
                  Chưa xác nhận {fmt(progress.attempted - progress.confirmed)} · Chưa gửi {fmt(preview.total - progress.attempted)}.
                  Đợi Google cập nhật rồi kiểm tra lại trước khi tiếp tục.
                </small>}
              </>}
              {!sync.isPending && !complete && <button className="secondary-button" onClick={resetPreview}>
                {sync.isIdle ? 'Đổi tài khoản' : 'Kiểm tra lại danh bạ'}</button>}
            </div>}
          {(sdk.error || save.error || check.error || sync.error) && <div role="alert" className="form-alert">
            {(sdk.error ?? save.error ?? check.error ?? sync.error)?.message}</div>}
          {save.data && <p role="status" className="form-success">{save.data}</p>}
        </> : <p role="status">
          Chưa có Google Client ID cho công ty trên <b>{location.host}</b>.{' '}
          {hasPermission('settings.manage')
            ? <>Mở <Link to="/settings?tab=google">Cấu hình → Danh bạ Google</Link> để thiết lập đồng bộ.</>
            : 'Vui lòng liên hệ quản trị viên để thiết lập đồng bộ.'}
        </p>}
        <details open={!clientId}>
          <summary>Tải danh bạ dạng VCF</summary>
        <p>Tải tệp VCF rồi mở <a href="https://contacts.google.com/" target="_blank" rel="noreferrer">Google Danh bạ <ExternalLink size={13} /></a> bằng tài khoản Gmail cần lưu. Chọn <b>Nhập → Chọn tệp → Nhập</b>.</p>
        {contacts.length > batch && <p>Nhập lần lượt từng tệp, tối đa 3.000 liên hệ mỗi tệp.</p>}
        <div className="crm-files">{Array.from({ length: Math.ceil(contacts.length / batch) }, (_, index) =>
          <button className="secondary-button" key={index} onClick={() => download(index)}>
            <Download size={16} />{downloaded.includes(index) ? 'Tải lại' : 'Tải'} VCF
            {bulk && ' · Tệp ' + (index + 1) + ' (' + Math.min(batch, contacts.length - index * batch).toLocaleString('vi-VN') + ' liên hệ)'}
          </button>)}</div>
        </details>
        <small>Chỉ gửi tên, điện thoại và email. Nếu đã đồng bộ, hãy bỏ qua bước nhập VCF.</small>
      </>}
    </section>
  </div>
}
