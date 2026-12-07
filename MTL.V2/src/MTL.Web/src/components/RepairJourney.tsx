import { stoppedRepair, stage, groups, repairStatusLabel } from './repairLabels'
import { Check } from 'lucide-react'
import type { RepairOrder } from '../types'

const defaultPhases = ['Tiếp nhận', 'Đang sửa', 'Chờ khách nhận', 'Đã trả máy']
const time = (stamp?: string) => stamp ? new Date(stamp).toLocaleString('vi-VN') : 'Chưa ghi nhận'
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
  Stopped: 'Ngừng sửa', Cancelled: 'Hủy phiếu', Received: 'Nhận máy', Diagnosing: 'Kiểm tra máy', Quoted: 'Báo giá', AwaitingCustomerApproval: 'Chờ khách duyệt',
  Repairing: 'Đang sửa', InProgress: 'Đang sửa', AwaitingParts: 'Chờ linh kiện', RepairCompleted: 'Hoàn tất sửa',
  AwaitingPickup: 'Chờ khách nhận', ReadyForReturn: 'Sẵn sàng trả máy', Delivered: 'Bàn giao', Returned: 'Đã trả máy',
}

export function RepairJourney({ machines, machine, onSelect }: {
  machines: RepairOrder[]
  machine?: RepairOrder
  onSelect: (id: string) => void
}) {
  if (!machine) return null
  const phases = stoppedRepair(machine) ? ['Tiếp nhận', 'Kiểm tra', 'Ngừng sửa · Chờ nhận', 'Đã trả máy'] : defaultPhases
  const current = stage(machine)
  return <section className="sales-details-section journey-panel no-print">
    <h3>Tiến độ sửa chữa</h3>
    {machines.length > 1 && <div className="machine-switch" role="group" aria-label="Xem lịch sử từng máy">
      {machines.map((item, index) => <button key={item.id} type="button" aria-pressed={item.id === machine.id}
        onClick={() => onSelect(item.id)}>{index + 1}. {item.deviceModel} · {eventLabels[item.status] ?? repairStatusLabel(item.status)}</button>)}
    </div>}
    <article key={machine.id}><h4>{machine.deviceModel} {machine.serialNumber && ' · ' + machine.serialNumber}</h4>
      <RepairDates machine={machine} />
      {machine.statusHistory?.filter(item => item.toStatus === 'Stopped' || item.toStatus === 'Cancelled').map(item =>
        <p key={item.changedAtUtc}><b>{eventLabels[item.toStatus]}</b> · {time(item.changedAtUtc)} · {item.actorName} · {item.reason}</p>)}
      {machine.status !== 'Cancelled' && <ol className="repair-journey">{phases.map((label, index) => {
        const { stamp, actor } = milestone(machine, index)
        const events = machine.statusHistory?.filter(event => groups[index]?.includes(event.toStatus)) ?? []
        return <li key={label} className={index < current && stamp ? 'is-complete' : undefined} aria-current={index === current ? 'step' : undefined}>
          <span className="journey-marker" aria-hidden="true">{index < current && stamp ? <Check size={14} /> : index + 1}</span>
          {stamp || events.length || index === current ? <details><summary>{label}</summary>
            {events.length ? events.map((event, i) => <p key={i}><b>{event.fromStatus===event.toStatus ? "Ghi chú" : eventLabels[event.toStatus]}</b><small>{time(event.changedAtUtc)}</small><small>{event.actorName || 'Chưa ghi nhận nhân viên'}</small>{event.reason && <small>{event.reason}</small>}</p>)
              : <p>{stamp ? time(stamp) : 'Chưa ghi nhận thời điểm'} · Chưa có nhật ký chi tiết</p>}
          </details> : <strong>{label}</strong>}
          <small>{stamp ? time(stamp) : index > current && current >= 0 ? 'Chưa đến bước này' : 'Chưa ghi nhận'}</small>{actor && <small>{actor}</small>}
        </li>
      })}</ol>}
    </article>
  </section>
}
