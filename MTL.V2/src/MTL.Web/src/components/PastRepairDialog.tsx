import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useContext, useEffect, useState, useRef } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { IntakeHistory, MobileLayout } from '../mobile/layout'
import { InvoiceSummary } from '../mobile/Orders'
import { InvoicePrintDialog } from './InvoicePrintDialog'
import { createPortal } from 'react-dom'
import { api } from '../lib/api'
import type { RepairOrder, SalesInvoiceDetails } from '../types'
import { repairStatusLabel, stoppedRepair } from './repairLabels'
import { visitTime, type Visit } from './useRepairHistory'

const money = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND' })

function MachineDetails({ machine }: { machine: RepairOrder }) {
  return <section className="past-machine">
    <h3>{machine.deviceModel}</h3>
    <p>{machine.serialNumber && `S/N ${machine.serialNumber} · `}
      {stoppedRepair(machine) && machine.status === 'Returned' ? 'Ngừng sửa · Đã trả máy' : repairStatusLabel(machine.status)}
      {machine.deliveredAtUtc && ` · ${visitTime.format(new Date(machine.deliveredAtUtc))}`}</p>
    {machine.accessories && <p><b>Phụ kiện</b> · {machine.accessories}</p>}
    {machine.deviceCondition && <p><b>Tình trạng</b> · {machine.deviceCondition}</p>}
    {machine.customerRequest && <p><b>Khách yêu cầu</b> · {machine.customerRequest}</p>}
    {machine.technicianAssessment && <p><b>Kỹ thuật ghi nhận</b> · {machine.technicianAssessment}</p>}
    {machine.services.map(service => <div key={service.id} className="past-invoice-row">
      <span><b>{service.name}</b>{service.notes && ` · ${service.notes}`}
        {service.warrantyPeriod && <small>Bảo hành · {service.warrantyPeriod}</small>}
      </span>
      <strong>{money.format(service.amount)}</strong>
    </div>)}
  </section>
}

export function PastRepairDialog({ visit, customerId, onClose }: {
  visit: Visit
  customerId: string
  onClose: () => void
}) {
  const mobile = useContext(MobileLayout) !== 'web'
  const {user, hasPermission} = useAuth()
  const history = useContext(IntakeHistory)
  const client = useQueryClient()
  const [mode, setMode] = useState<'view'|'print'|'edit'>('view')
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => { if (mode === 'view') dialog.current?.showModal() }, [mode])
  const detail = useQuery({
    queryKey: ['past-repair', customerId, visit.invoiceId],
    queryFn: () => api.get<SalesInvoiceDetails>(`/api/sales/${visit.invoiceId}`),
    retry: false,
    refetchOnWindowFocus: false,
    gcTime: 0,
  })
  const invoice = detail.data
  const machines = invoice?.repairs?.length ? invoice.repairs : invoice?.repair ? [invoice.repair] : []
  const selected = machines.find(machine => machine.id === visit.repairId)
  const matches = invoice?.customerId === customerId && invoice.id === visit.invoiceId && invoice.type === 'Repair'

  if (mobile && mode === 'edit' && history)
    return <history.Editor invoiceId={visit.invoiceId} onClose={() => setMode('view')} onCreated={id => {
      client.setQueryData(['past-repair',customerId,id],client.getQueryData(['sales-invoice',id]))
      for (const key of ['sales-invoices','sales-summary','customer-history','customers'])
        void client.invalidateQueries({queryKey:[key]})
      setMode('view')
    }}/>
  if (mobile && mode === 'print' && matches && selected)
    return createPortal(<InvoicePrintDialog invoiceId={invoice.id} onClose={() => setMode('view')}/>, document.body)
  if (mobile) return createPortal(<dialog ref={dialog} className="bill-preview" onClose={onClose}>
    <div className="bill-sheet">
      <header><h2>Phiếu sửa chữa</h2><button onClick={onClose}>Đóng</button></header>
      <div className="bill-body">
        {detail.isPending ? 'Đang mở phiếu…' : detail.isError ? <button onClick={() => void detail.refetch()}>Thử lại</button>
          : matches && selected ? <InvoiceSummary row={invoice} focusMachine={selected.id}/> : 'Phiếu không khớp lịch sử máy.'}
      </div>
      {matches && selected && <footer>
        {invoice.repairWorkflowEnabled && hasPermission('sales.manage') &&
          (user?.roles.includes('Administrator') || !['Stopped','Cancelled'].includes(invoice.repairStatus ?? '')) &&
          history && !history.openIds.includes(invoice.id) &&
          <button onClick={() => setMode('edit')}>Sửa phiếu</button>}
        <button onClick={() => setMode('print')}>In lại</button>
      </footer>}
    </div>
  </dialog>, document.body)
  return createPortal(<dialog ref={dialog} className="past-repair-dialog" aria-labelledby="past-repair-heading" onClose={onClose}>
    <header>
      <div>
        <h2 id="past-repair-heading">Phiếu sửa chữa {visit.invoiceNumber}</h2>
        <small>Tiếp nhận lúc {visitTime.format(new Date(visit.receivedAtUtc))} · Chỉ xem</small>
      </div>
      <button className="secondary-button" type="button" onClick={() => dialog.current?.close()}>Đóng</button>
    </header>
    <div className="past-repair-body">
      {detail.isLoading && <div role="status">Đang tải phiếu…</div>}
      {detail.isError && <div role="alert">Không tải được phiếu. <button type="button" className="secondary-button" onClick={() => void detail.refetch()}>Thử lại</button></div>}
      {invoice && (!matches || !selected) && <div role="alert">Phiếu đã thay đổi. Hãy tra cứu lại lịch sử của khách hàng.</div>}
      {matches && selected && <>
        <strong>{invoice.customerName}</strong>
        <MachineDetails machine={selected} />
        {machines.length > 1 && <details>
          <summary>Máy khác trên cùng phiếu ({machines.length - 1})</summary>
          {machines.filter(m => m !== selected).map(machine => <MachineDetails key={machine.id} machine={machine} />)}
        </details>}
        {invoice.notes && <p><b>Nội dung phiếu</b> · {invoice.notes}</p>}
        {invoice.printNotes && <p><b>Ghi chú trên phiếu</b> · {invoice.printNotes}</p>}
        {invoice.lines.length > 0 && <section>
          <h3>Sản phẩm và dịch vụ trên phiếu</h3>
          {invoice.lines.map(line => <div className="past-invoice-row" key={line.id}>
            <span>{line.productName} × {line.quantity}
              {line.notes && <small>{line.notes}</small>}
              {line.warrantyPeriod && <small>Bảo hành · {line.warrantyPeriod}</small>}
            </span>
            <strong>{money.format(line.lineTotal)}</strong>
          </div>)}
        </section>}
        {invoice.discounts.map(d => <div key={d.id} className="past-invoice-row"><span>{d.name}</span><strong>{money.format(-d.amount)}</strong></div>)}
        <div className="past-invoice-row past-total"><b>Tổng tiền cả phiếu</b><strong>{money.format(invoice.totalAmount)}</strong></div>
      </>}
    </div>
  </dialog>, document.body)
}
