import { FileText, History } from 'lucide-react'
import { useState } from 'react'
import { PastRepairDialog } from './PastRepairDialog'
import { repairStatusLabel } from './repairLabels'
import { modelKey, visitTime, type useRepairHistory, type Visit } from './useRepairHistory'
import './repairModelHistory.css'

function VisitDetails({ visit, customerId }: { visit: Visit; customerId: string }) {
  const [open, setOpen] = useState(false)
  const services = visit.services.map(s => s.notes ? `${s.name} (${s.notes})` : s.name).join(' · ')
  const status = visit.stopped && visit.status === 'Returned' ? 'Ngừng sửa · Đã trả máy' : repairStatusLabel(visit.status)
  return <div className="model-visit">
    <div className="model-visit-meta">
      <strong>Tiếp nhận lúc {visitTime.format(new Date(visit.receivedAtUtc))}</strong>
      <span>{visit.invoiceNumber}</span>
      <span>{status}</span>
      {visit.serialNumber && <span>S/N {visit.serialNumber}</span>}
      <button type="button" className="model-view-invoice" aria-haspopup="dialog" title={visit.invoiceNumber} onClick={() => setOpen(true)}>
        <FileText size={15} /> Xem phiếu
      </button>
    </div>
    {open && <PastRepairDialog visit={visit} customerId={customerId} onClose={() => setOpen(false)} />}
    {services && <div><b>Dịch vụ trên phiếu</b> · {services}</div>}
    {visit.invoiceNotes && <div><b>Nội dung phiếu</b> · {visit.invoiceNotes}</div>}
    {visit.customerRequest && <div><b>Khách yêu cầu</b> · {visit.customerRequest}</div>}
    {visit.technicianAssessment && <div><b>Kỹ thuật ghi nhận</b> · {visit.technicianAssessment}</div>}
    {!services && !visit.invoiceNotes && !visit.customerRequest && !visit.technicianAssessment &&
      <div>Phiếu chưa ghi nội dung sửa chữa cho máy này.</div>}
  </div>
}

export function RepairModelHistory({ history, customerId, model, onSelect }: {
  history: ReturnType<typeof useRepairHistory>
  customerId: string
  model: string
  onSelect: (model: string) => void
}) {
  const [expanded, setExpanded] = useState(false)
  if (history.isLoading) return <small className="model-history-hint" role="status">Đang tìm máy đã tiếp nhận…</small>
  if (history.isError) return <div className="model-history-hint">Chưa tải được lịch sử. Bạn vẫn có thể nhập model. <button type="button" onClick={() => void history.refetch()}>Thử lại</button></div>
  if (!history.data?.size) return null

  const key = modelKey(model)
  const visits = history.data.get(key)
  if (visits) return <section className="model-history" aria-label="Lịch sử sửa chữa theo model" key={key}>
    <div className="model-history-title"><History size={16} /> Lịch sử {visits[0].deviceModel} · {visits.length} lần tiếp nhận</div>
    <VisitDetails key={visits[0].repairId} visit={visits[0]} customerId={customerId} />
    {visits.length > 1 && <details>
      <summary>Xem {visits.length - 1} lần trước</summary>
      {visits.slice(1).map(visit => <VisitDetails key={visit.repairId} visit={visit} customerId={customerId} />)}
    </details>}
  </section>

  const matches = [...history.data].filter(([name]) => name.includes(key))
  if (!matches.length) return <small className="model-history-hint">Model mới của khách này. Máy sẽ có trong gợi ý sau khi lưu phiếu.</small>
  return <div className="model-suggestions" role="group" aria-label="Máy đã tiếp nhận của khách">
    <span className="model-history-title"><History size={16} /> Máy đã tiếp nhận</span>
    {matches.slice(0, expanded ? matches.length : 4).map(([name, group]) =>
      <button type="button" className="model-choice" key={name} onClick={() => { setExpanded(false); onSelect(group[0].deviceModel) }}>
        <span>{group[0].deviceModel}</span>
        <small>{group.length > 1 ? `${group.length} lần · Gần nhất` : 'Lúc'} {visitTime.format(new Date(group[0].receivedAtUtc))}</small>
      </button>)}
    {matches.length > 4 && <button type="button" className="model-expand" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
      {expanded ? 'Thu gọn' : `Xem thêm ${matches.length - 4} model`}
    </button>}
  </div>
}
