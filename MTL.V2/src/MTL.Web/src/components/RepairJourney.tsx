import type { RepairOrder, SalesInvoiceDetails } from '../types'

const phases = ['Tiếp nhận', 'Đang sửa', 'Chờ khách nhận', 'Đã trả máy']
const forms = ['PHIẾU TIẾP NHẬN', 'PHIẾU BÁO GIÁ', 'TEM MÁY SỬA XONG', 'HOÁ ĐƠN SỬA CHỮA']
const groups = [
  ['Received'],
  ['Diagnosing', 'Quoted', 'AwaitingCustomerApproval', 'Repairing', 'InProgress', 'AwaitingParts'],
  ['RepairCompleted', 'AwaitingPickup', 'ReadyForReturn'],
  ['Delivered', 'Returned'],
]
const money = (amount: number) => amount.toLocaleString('vi-VN') + ' đ'
const time = (stamp?: string) => stamp ? new Date(stamp).toLocaleString('vi-VN') : 'Chưa ghi nhận'
const stage = (machine: RepairOrder) => groups.findIndex(group => group.includes(machine.status))
function milestone(machine: RepairOrder, index: number) {
  const stamp = [machine.receivedAtUtc, machine.diagnosedAtUtc ?? machine.repairStartedAtUtc, machine.completedAtUtc, machine.deliveredAtUtc][index]
  const events = machine.statusHistory?.filter(event => groups[index]?.includes(event.toStatus)) ?? []
  const event = events.find(item => stamp && Date.parse(item.changedAtUtc) === Date.parse(stamp)) ?? events[0]
  return { stamp: stamp ?? event?.changedAtUtc, actor: event?.actorName }
}

export function RepairDates({ machine }: { machine: RepairOrder }) {
  return <div className="repair-dates"><span>Ngày tiếp nhận: {time(machine.receivedAtUtc)}</span><span>Ngày dự kiến trả: {time(machine.expectedReturnAtUtc)}</span><span>Ngày hoàn thành: {time(machine.completedAtUtc)}</span></div>
}

const eventLabels: Record<string, string> = {
  Received: 'Nhận máy', Diagnosing: 'Kiểm tra máy', Quoted: 'Báo giá', AwaitingCustomerApproval: 'Chờ khách duyệt',
  Repairing: 'Đang sửa', InProgress: 'Đang xử lý', AwaitingParts: 'Chờ linh kiện', RepairCompleted: 'Hoàn tất sửa',
  AwaitingPickup: 'Chờ khách nhận', ReadyForReturn: 'Sẵn sàng trả máy', Delivered: 'Bàn giao', Returned: 'Đã trả máy',
}

export function RepairJourney({ machines, onPrint }: { machines: RepairOrder[]; onPrint: (machine: RepairOrder, bill: boolean) => void }) {
  return <section className="sales-details-section no-print"><h3>Tiến độ sửa chữa</h3>{machines.map(machine => {
    const current = stage(machine)
    return <article key={machine.id}><h4>{machine.deviceModel} {machine.serialNumber && ' · ' + machine.serialNumber}</h4>
      <RepairDates machine={machine} />
      <ol className="repair-journey">{phases.map((label, index) => {
        const { stamp, actor } = milestone(machine, index)
        const events = machine.statusHistory?.filter(event => groups[index]?.includes(event.toStatus)) ?? []
        return <li key={label} aria-current={index === current ? 'step' : undefined}>
          {stamp || events.length || index === current ? <details><summary>{label}</summary>
            {events.length ? events.map((event, i) => <p key={i}><b>{eventLabels[event.toStatus]}</b><small>{time(event.changedAtUtc)}</small><small>{event.actorName || 'Chưa ghi nhận nhân viên'}</small>{event.reason && <small>{event.reason}</small>}</p>)
              : <p>{stamp ? time(stamp) : 'Chưa ghi nhận thời điểm'} · Chưa có nhật ký chi tiết</p>}
          </details> : <strong>{label}</strong>}
          <small>{stamp ? time(stamp) : index > current && current >= 0 ? 'Chưa đến bước này' : 'Chưa ghi nhận'}</small>{actor && <small>{actor}</small>}
        </li>
      })}</ol>
      {current >= 0 && <div className="sales-workflow-actions">{[current === 2, current !== 2].map(bill => <button key={String(bill)} type="button" className="secondary-button" onClick={() => onPrint(machine, bill)}>In {forms[current]?.toLowerCase()} · {bill ? '80 mm' : 'A4'}</button>)}</div>}
    </article>
  })}</section>
}

export function RepairPrint({ invoice, machine, mode }: { invoice: SalesInvoiceDetails; machine: RepairOrder; mode: string }) {
  const index = stage(machine)
  const { stamp, actor } = milestone(machine, index < 0 ? 0 : index)
  return <article className={`invoice-print-template print-${mode}`} aria-hidden="true">
    <header className="print-invoice-header"><div className="print-company-block"><div><h1>{invoice.company.name}</h1><p>{invoice.company.phone}</p></div></div>
      <div className="print-document-title"><h2>{forms[index] ?? 'Phiếu sửa chữa'}</h2><b>{invoice.number}</b></div></header>
    <section className="print-repair-info"><div><p><b>Khách hàng:</b> {invoice.customerName} · {invoice.customerPhone}</p><p><b>Thiết bị:</b> {machine.deviceModel} · {machine.serialNumber || 'Chưa ghi serial'}</p>
      <p><b>{phases[index] ?? 'Tiếp nhận'}:</b> {time(stamp)} {actor && ' · ' + actor}</p>
      <RepairDates machine={machine} />
      {index === 0 && <><p>Hiện trạng: {machine.deviceCondition}</p><p>Yêu cầu: {machine.customerRequest}</p></>}
      {(index === 0 || index === 3) && <p>Phụ kiện: {machine.accessories || '—'}</p>}
      {index === 1 && <p>Kết quả kiểm tra: {machine.technicianAssessment || 'Chờ cập nhật'}</p>}
      {machine.services.map(service => <p key={service.id}>{service.name} {service.notes} · {service.warrantyPeriod || 'Chưa ghi bảo hành'} · {money(service.amount)}</p>)}
      <p><b>{index <= 1 ? 'Giá dự kiến của máy' : 'Chi phí dịch vụ của máy'}:</b> {money(machine.estimatedCost)}</p>
    </div></section>
    <section className="print-payment-summary"><h3>Thanh toán toàn phiếu</h3><dl><div><dt>Tổng giá trị</dt><dd>{money(invoice.totalAmount)}</dd></div><div><dt>Đã thu</dt><dd>{money(invoice.paidAmount)}</dd></div><div><dt>Còn thu</dt><dd>{money(invoice.outstandingAmount)}</dd></div></dl></section>
    {index === 3 && <p>Người giao __________________  Khách nhận __________________</p>}
    <footer>Số liệu tại thời điểm in · {new Date().toLocaleString('vi-VN')}</footer>
  </article>
}
