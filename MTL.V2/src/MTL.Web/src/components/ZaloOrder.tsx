import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Send } from 'lucide-react'
import { SettingsLink } from './SettingsLink'
import { api } from '../lib/api'
import { formatDateTime } from '../lib/displayFormat'
import { processingLabel, salesOrderLabel } from '../lib/invoiceStatus'
import type { SalesInvoice } from '../types'
import './zalo.css'

type DocumentStatus = Pick<SalesInvoice, 'type' | 'status' | 'repairStatus' | 'salesOrderStatus'> & { archived: boolean }
type Preview = { document: DocumentStatus; phone: string; customer: string; number: string; templateId: string; parameters: Record<string, string>; fingerprint: string }
type Receipt = { state: 'Accepted' | 'Pending' | 'Unknown' | 'Rejected'; trackingId: string; messageId?: string; requestedAtUtc: string; errorCode?: number }

export function ZaloOrder({ id, settings }: { id: string; settings: boolean }) {
  const [confirmed, setConfirmed] = useState(false)
  const url = '/api/zalo/orders/' + id
  const review = useQuery({
    queryKey: ['zalo-order', id], queryFn: ({ signal }) => api.get<Preview | Receipt | { state: 'Disabled' }>(url, signal),
    gcTime: 0, retry: false, refetchOnWindowFocus: false, refetchOnReconnect: false,
  })
  const send = useMutation({
    mutationFn: (fingerprint: string) => api.post<Receipt>(url, { fingerprint, confirmed }), retry: false,
  })
  const data = send.data ?? review.data
  if (review.error || send.error) return <p role="alert" className="form-alert">{(review.error ?? send.error)?.message} {send.error && 'Mở lại để kiểm tra trạng thái trước khi gửi tiếp.'}</p>
  if (!data) return <p role="status">Đang kiểm tra phiếu…</p>
  if ('state' in data) {
    if (data.state === 'Disabled') return <div className="zalo-order">
      <p>Zalo OA chưa được bật cho công ty.</p>
      {settings ? <SettingsLink tab="zalo">Mở cấu hình Zalo OA</SettingsLink> : <p>Liên hệ quản trị viên để thiết lập kết nối.</p>}
    </div>
    return <div className="zalo-order" role="status">
      {data.state === 'Accepted' ? <p className="form-success">Zalo đã tiếp nhận thông báo. Mã tin {data.messageId}</p>
        : data.state === 'Rejected' ? <p className="form-alert">Zalo từ chối tin (mã {data.errorCode}). {data.errorCode === -124 ? 'Cần cập nhật token trong Cấu hình → Zalo OA.' : 'Kiểm tra mẫu, số nhận và quyền gửi.'} Mở lại phiếu để thử lại sau khi xử lý.</p>
        : <p className="form-alert">{data.state === 'Pending' ? 'Đang chờ phản hồi. Mở lại để kiểm tra.' : 'Chưa xác định được kết quả.'} Đã khóa gửi lại để tránh trùng. Có thể đối soát với Zalo bằng mã dưới đây.</p>}
      <p>{formatDateTime(data.requestedAtUtc)} · Mã đối soát</p><code>{data.trackingId}</code>
    </div>
  }
  const doc = data.document
  const repair = doc.type === 'Repair'
  const status = doc.status === 'Refunded' ? 'Đã hoàn tiền' : doc.status === 'Cancelled' ? 'Đã hủy'
    : repair ? processingLabel(doc.repairStatus) : salesOrderLabel(doc.salesOrderStatus)
  return <div className="zalo-order">
    <h3>{repair ? 'Phiếu sửa chữa' : 'Hóa đơn bán hàng'} · {status}{doc.archived && ' · Lưu trữ'}</h3>
    <p>{data.customer} · <strong>+{data.phone}</strong></p>
    <p>Dữ liệu gửi theo mẫu ZBS <b>{data.templateId}</b></p>
    <dl>{Object.entries(data.parameters).map(([name, value]) => <div key={name}><dt>{name}</dt><dd>{value}</dd></div>)}</dl>
    <p>Zalo hiển thị nội dung theo mẫu đã duyệt. Mỗi phiếu gửi một lần và có thể phát sinh phí.</p>
    <label className="zalo-enable"><input type="checkbox" checked={confirmed} disabled={send.isPending}
      onChange={e => setConfirmed(e.target.checked)} />Tôi đã kiểm tra người nhận và mẫu tin phù hợp với trạng thái phiếu.</label>
    <button type="button" className="primary-button" disabled={!confirmed || send.isPending} onClick={() => send.mutate(data.fingerprint)}>
      <Send size={16} />{send.isPending ? 'Đang gửi…' : 'Xác nhận gửi Zalo'}</button>
  </div>
}
