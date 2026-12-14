import type { RepairOrder } from '../types'
import { pickupNow, pickupTimeError, useCanBackdateReceipt } from '../lib/pickupTime'

export function RepairPickupTime({ value, onChange, machines, disabled }: {
  value: string
  onChange: (value: string) => void
  machines: RepairOrder[]
  disabled: boolean
}) {
  const error = pickupTimeError(value, machines)
  return <div className="repair-time-picker">
    <label>Ngày giờ trả máy (giờ Việt Nam)
      <input type="datetime-local" required value={value} disabled={disabled} onChange={e=>onChange(e.target.value)} />
    </label>
    <div>
      <button type="button" disabled={disabled} onClick={()=>onChange(pickupNow(-1).slice(0,11) + (value || pickupNow()).slice(11))}>Hôm qua</button>
      <button type="button" disabled={disabled} onClick={()=>onChange(pickupNow())}>Bây giờ</button>
    </div>
    {error && <small role="alert">{error}</small>}
  </div>
}

export function ReceiptReason({ value, onChange, disabled }: {
  value: string
  onChange: (value: string) => void
  disabled: boolean
}) {
  const allowed = useCanBackdateReceipt()
  return allowed ? <label>Lý do nhập lùi ngày thanh toán *
    <input value={value} required maxLength={500} disabled={disabled} onChange={e=>onChange(e.target.value)}
      placeholder="Ví dụ, đã thu tiền hôm qua nhưng quên nhập phiếu" />
  </label> : <small role="alert">Cần người có quyền thu tiền lùi ngày xác nhận khoản thu này. Hãy giữ đúng ngày thực nhận.</small>
}
