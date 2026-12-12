import { useMemo, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Download, ExternalLink, UserRoundPlus } from 'lucide-react'
import { api } from '../lib/api'
import { loadGoogle, prepareContacts, saveGoogleContact, vCards, type Contact } from '../lib/customerContacts'

const batch = 3000

export function CustomerContactsDialog({ source, clientId, onClose }: {
  source: Contact | string; clientId?: string | null; onClose: () => void
}) {
  const bulk = typeof source === 'string'
  const list = useQuery({
    queryKey: ['customer-contacts', bulk ? source : null],
    queryFn: () => api.get<Contact[]>('/api/customers/contacts?' + source),
    enabled: bulk, gcTime: 0, retry: false, refetchOnWindowFocus: false,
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

  const one = !bulk && contacts[0]
  return <div className="modal-backdrop" onMouseDown={() => { if (!save.isPending) onClose() }}>
    <section role="dialog" aria-modal="true" aria-label="Danh bạ Google" className="modal-card crm-contacts"
      onMouseDown={e => e.stopPropagation()} onKeyDown={e => { if (e.key === 'Escape' && !save.isPending) onClose() }}>
      <div className="modal-head"><h2>{bulk ? 'Tải danh bạ khách hàng' : 'Lưu vào danh bạ Google'}</h2>
        <button className="secondary-button" autoFocus disabled={save.isPending} onClick={onClose}>Đóng</button></div>
      {bulk && list.isLoading && <p role="status">Đang chuẩn bị danh bạ…</p>}
      {list.isError && <p role="alert" className="form-alert">{list.error.message}</p>}
      {bulk && list.data && <>
        <b>{contacts.length.toLocaleString('vi-VN')} liên hệ từ {list.data.length.toLocaleString('vi-VN')} hồ sơ khớp bộ lọc trên tất cả các trang</b>
        <p>Giữ hồ sơ cập nhật gần nhất khi trùng số điện thoại hoặc email. Bỏ qua {duplicates} hồ sơ trùng và {invalid} hồ sơ thiếu tên hoặc thông tin liên hệ hợp lệ.</p>
      </>}
      {!bulk && !one && <p role="alert">Cần có tên và ít nhất một số điện thoại hoặc email hợp lệ. Hãy sửa hồ sơ trước khi lưu.</p>}
      {contacts[0] && <>
        <div className="crm-preview"><small>{bulk ? 'Mẫu liên hệ trong tệp' : 'Thông tin sẽ lưu'}</small>
          <strong>{contacts[0].fullName}</strong><span>{[contacts[0].phone, contacts[0].email].filter(Boolean).join(' · ')}</span>
        </div>
        {one && (clientId ? <>
          <p>Chọn tài khoản Google và cấp quyền Danh bạ để kiểm tra trùng rồi lưu liên hệ này.</p>
          {!sdk.data ? <button className="primary-button" disabled={sdk.isPending} onClick={() => sdk.mutate()}>
            {sdk.isPending ? 'Đang kết nối…' : 'Kết nối Google'}</button>
            : <button className="primary-button" disabled={save.isPending || save.isSuccess} onClick={() => save.mutate()}>
              <UserRoundPlus size={16} />{save.isPending ? 'Đang xử lý…' : 'Chọn tài khoản và lưu'}</button>}
          {(sdk.isError || save.isError) && <p className="form-alert" role="alert">{(sdk.error ?? save.error)?.message}</p>}
          {save.data && <p role="status" className="form-success">{save.data}</p>}
        </> : <p>Để lưu trực tiếp, hãy thêm Client ID tại <b>Cấu hình → Danh bạ Google</b>. Hiện có thể nhập tệp VCF bên dưới.</p>)}
        <p>Tải tệp VCF rồi mở <a href="https://contacts.google.com/" target="_blank" rel="noreferrer">Google Danh bạ <ExternalLink size={13} /></a> bằng tài khoản Gmail cần lưu. Chọn <b>Nhập → Chọn tệp → Nhập</b>.</p>
        {contacts.length > batch && <p>Nhập lần lượt từng tệp, tối đa 3.000 liên hệ mỗi tệp.</p>}
        <div className="crm-files">{Array.from({ length: Math.ceil(contacts.length / batch) }, (_, index) =>
          <button className="secondary-button" key={index} onClick={() => download(index)}>
            <Download size={16} />{downloaded.includes(index) ? 'Tải lại' : 'Tải'} VCF
            {bulk && ' · Tệp ' + (index + 1) + ' (' + Math.min(batch, contacts.length - index * batch).toLocaleString('vi-VN') + ' liên hệ)'}
          </button>)}</div>
        <small>Tệp chỉ gồm tên, điện thoại và email. Kiểm tra đúng tài khoản trước khi nhập để tránh trùng liên hệ.</small>
      </>}
    </section>
  </div>
}
