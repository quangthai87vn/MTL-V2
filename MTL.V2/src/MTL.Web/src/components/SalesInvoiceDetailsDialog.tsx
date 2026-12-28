import { AttachPhone, RecipientCheck } from './BillContact'
import { InvoiceCollection } from './InvoiceCollection'
import { canEditExistingInvoice } from '../mobile/invoiceAction'
import { SaleActions } from '../mobile/SaleActions'
import { RepairPickupTime, ReceiptReason } from './RepairPickupTime'
import { CustomerPhone } from '../mobile/CustomerPhone'
import { pickupNow, pickupTimeError, pickupUtc, receiptError, useCanBackdateReceipt, type PickupDraft } from '../lib/pickupTime'
import { MoneyInput } from './InvoiceMoneyInput'
import { Banknote, Building2, CalendarClock, CheckCircle2, CircleX, CreditCard, FileText, PackageCheck, Phone, ReceiptText, RotateCcw, Wrench } from 'lucide-react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import type { PaymentAccount, PaymentMethod, RepairStatus, SalesInvoiceDetails, SalesOrderStatus } from '../types'
import { awaitsPickup } from '../lib/invoiceStatus'
import { repairStatusLabel } from './repairLabels'
import { InvoiceTabs } from './InvoiceTabs'
import { StatusBadge } from './StatusBadge'
import { RepairJourney } from './RepairJourney'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })
const dateTime = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'short', timeStyle: 'short' })

export function SalesInvoiceDetailsDialog({ initialPickup, onPickup, drawer, onPrintQuick, onEditQuick, deleting = false, compact, inline, invoiceId, onEdit, onDelete, deleteError, onClose, onChanged }: { onPickup?: (row:SalesInvoiceDetails)=>void; initialPickup?:PickupDraft; drawer?: string; onPrintQuick?:()=>void; onEditQuick?:()=>void; deleting?: boolean; compact?: boolean; inline?: { beforeChange: () => boolean; busy: (value: boolean) => void; actionsOpen: boolean; toggle: () => void; deleting: boolean }; invoiceId: string; onEdit?: () => void; onDelete?: (invoice: SalesInvoiceDetails) => void; deleteError?: string; onClose: () => void; onChanged: () => void }) {
  const { hasPermission, user } = useAuth()
  const [referenceNow] = useState(() => Date.now())
  const [collectionMethod, setCollectionMethod] = useState<PaymentMethod>('Cash')
  const [collectionAccountId, setCollectionAccountId] = useState('')
  const [collectionAmount, setCollectionAmount] = useState(0)
  const [verifiedToken,verify]=useState<string>()
  const [checkedMachines,checkMachines]=useState<string>()
  const [pickupTime,setPickupTime]=useState(()=>initialPickup?.pickupTime ?? pickupNow())
  const [collectionDate, setCollectionDate] = useState(() => initialPickup?.paidTime ?? (drawer === 'partial' ? pickupNow() : toDateTimeLocal(new Date())))
  const [receiptReason, setReceiptReason] = useState(initialPickup?.receiptReason ?? '')
  const canBackdate = useCanBackdateReceipt()
  const [debtDueDate, setDebtDueDate] = useState('')
  const [debtReason, setDebtReason] = useState('')
  const [repairReason, setRepairReason] = useState(initialPickup?.note ?? '')
  const [cancelReason, setCancelReason] = useState('')
  const [returnMethod, setReturnMethod] = useState<PaymentMethod>('Cash')
  const [returnAccountId, setReturnAccountId] = useState('')
  const [returnDate, setReturnDate] = useState(() => toDateTimeLocal(new Date()))
  const [returnBankReference, setReturnBankReference] = useState('')
  const [returnReason, setReturnReason] = useState('')
  const collectionHydrated = useRef(false)

  const invoiceQuery = useQuery({ queryKey: ['sales-invoice', invoiceId], queryFn: () => api.get<SalesInvoiceDetails>(`/api/sales/${invoiceId}`) })
  const accountsQuery = useQuery({ queryKey: ['sales-payment-accounts'], queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts') })


  const invoice = invoiceQuery.data
  const wizardActions = invoice?.type==='Sale' && invoice.saleWizardEnabled
  const [saleBusy,setSaleBusy]=useState(false)
  const machines = invoice?.repairs?.length ? invoice.repairs : invoice?.repair ? [invoice.repair] : []
  const [selectedId, setSelectedId] = useState('')
  const selectedMachine = machines.find(machine => machine.id === selectedId) ?? machines[0]
  const invoiceRepairStatus = invoice?.repairStatus ?? invoice?.repairs?.[0]?.status ?? invoice?.repair?.status ?? 'InProgress'
  const outstanding = invoice?.outstandingAmount ?? 0
  const scheduledPayments = invoice?.payments.filter((payment) => payment.isScheduled) ?? []
  const scheduledAmount = scheduledPayments.reduce((sum, payment) => sum + payment.amount, 0)
  const nextScheduledPayment = scheduledPayments.find((payment) => new Date(payment.paidAtUtc).getTime() > referenceNow) ?? scheduledPayments[0]
  const collectionRemaining = Math.max(0, outstanding - collectionAmount)
  const handedOver = machines.filter(machine => ['Delivered','Returned'].includes(machine.status))
  const remaining = machines.filter(machine => !['Delivered','Returned','Cancelled'].includes(machine.status))
  const ready = remaining.filter(machine => awaitsPickup(machine.status))
  const requireMachineCheck = machines.length>1 && (!checkedMachines || checkedMachines!==invoice?.concurrencyToken)
  const isRepairDelivered = machines.length > 0 && handedOver.length === machines.length
  const [fee, setFee] = useState(0)
  const [stopReason, setStopReason] = useState('Khách không đồng ý báo giá')
  const [note, setNote] = useState('')
  const stopped = invoiceRepairStatus === 'Stopped'
  const locked = invoice?.type === 'Repair' && (invoiceRepairStatus === 'Cancelled' || isRepairDelivered)
  const refund = Math.max(0, (invoice?.paidAmount ?? 0) - fee)
  const isRepairAwaitingPickup = ready.length > 0 && ready.length === remaining.length
  const collectingAtPickup = isRepairAwaitingPickup && collectionAmount > 0
  const paymentError = collectingAtPickup ? receiptError(collectionDate, receiptReason, canBackdate) : ''
  const earlierReceipt = collectingAtPickup && !!collectionDate && collectionDate.slice(0,10) < pickupNow().slice(0,10)
  const quickPickup = drawer!=='partial' && invoice?.type==='Repair' && ready.length > 0
  const repairDocumentTitle = stopped ? 'NGỪNG SỬA · CHỜ NHẬN' : invoiceRepairStatus === 'Cancelled' ? 'PHIẾU ĐÃ HỦY' : isRepairDelivered ? 'HOÁ ĐƠN SỬA CHỮA' : 'PHIẾU TIẾP NHẬN'
  const isAdministrator = user?.roles.includes('Administrator') ?? false
  const allowSaleDelete = invoice?.type === 'Sale' && !invoice.payments.length && !invoice.paidAmount &&
    ['Draft', 'Confirmed', 'AwaitingDelivery'].includes(invoice.salesOrderStatus ?? '') &&
    (!invoice.archiveOnDelete || isAdministrator)
  const canEdit = invoice && canEditExistingInvoice(
    { ...invoice, repairStatus: invoiceRepairStatus }, isAdministrator, hasPermission('sales.manage'),
  )
  const canReturnSale = isAdministrator || (hasPermission('finance.payments.refund') && hasPermission('finance.adjustments.approve') && (hasPermission('inventory.manage') || hasPermission('sales.manage')))
  const canAdjust = isAdministrator || hasPermission('finance.adjustments.approve')
  const canRefund = isAdministrator || hasPermission('finance.payments.refund')
  const workflowMutation = useMutation({
    mutationFn: async (action: 'stop' | 'refundCancel' | 'confirm' | 'reserve' | 'deliver' | 'collect' | 'cancel' | 'returnSale' | 'startRepair' | 'saveNote' | 'approveRepair' | 'completeRepair' | 'deliverRepair') => {
      if (inline) {
        if (!inline.beforeChange()) throw new Error('Lưu thay đổi trên phiếu trước khi chuyển bước.')
        inline.busy(true)
      }
      const options = { idempotencyKey: crypto.randomUUID() }
      if (action === 'stop' || action === 'refundCancel') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/repairs/stop`, {
        fee, expectedPaid: invoice?.paidAmount, reason: [stopReason, note.trim()].filter(Boolean).join(' · '),
        method: returnMethod, paymentAccountId: returnMethod === 'BankTransfer' ? returnAccountId || null : null,
        bankReference: returnBankReference.trim() || null, cancel: action === 'refundCancel', concurrencyToken: invoice?.concurrencyToken,
      }, options)
      if (action === 'confirm') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/confirm`, { confirmedAtUtc: new Date().toISOString(), reason: 'Xác nhận trên giao diện bán hàng' }, options)
      if (action === 'reserve') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/reserve`, { lines: null, reservedAtUtc: new Date().toISOString(), reason: 'Giữ hàng trên giao diện bán hàng' }, options)
      if (action === 'cancel') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/cancel`, { cancelledAtUtc: new Date().toISOString(), reason: cancelReason.trim() }, options)
      if (action === 'returnSale') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/return`, {
        returnedAtUtc: new Date(returnDate).toISOString(),
        method: returnMethod,
        paymentAccountId: returnMethod === 'BankTransfer' ? returnAccountId || null : null,
        bankReference: returnBankReference.trim() || null,
        reason: returnReason.trim(),
        concurrencyToken: invoice?.concurrencyToken,
      }, options)
      if (action === 'startRepair' || action === 'saveNote' || action === 'approveRepair' || action === 'completeRepair') {
        if (!selectedMachine?.id) throw new Error('Chọn máy cần cập nhật.')
        const route = action === 'startRepair' ? 'start' : action === 'saveNote' ? 'note' : action === 'approveRepair' ? 'approve' : 'complete'
        return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/repairs/${route}`, {
          repairOrderIds: [selectedMachine.id],
          effectiveAtUtc: new Date().toISOString(),
          technicianAssessment: null,
          reason: repairReason.trim() || null,
        }, options)
      }
      const payment = collectionAmount > 0 ? {
        method: collectionMethod,
        paymentAccountId: collectionMethod === 'BankTransfer' ? collectionAccountId || null : null,
        amount: collectionAmount,
        paidAtUtc: action === 'deliverRepair' ? pickupUtc(collectionDate) : new Date(collectionDate).toISOString(),
        reference: null,
        notes: action === 'deliverRepair' && earlierReceipt ? receiptReason.trim() : null,
      } : null
      if (action === 'collect') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/payments`, payment, options)
      if (action === 'deliverRepair' && (pickupTimeError(pickupTime, ready) || paymentError)) throw new Error('Kiểm tra ngày giờ trả máy và thu tiền.')
      if (action === 'deliverRepair' && (!isRepairAwaitingPickup || requireMachineCheck)) throw new Error('Kiểm tra lại danh sách máy bàn giao.')
      if (action === 'deliverRepair') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/repairs/deliver`, {
        repairOrderIds: ready.map(machine=>machine.id), concurrencyToken: invoice?.concurrencyToken,
        recipientVerified: !invoice?.customerPhone && !!verifiedToken && verifiedToken===invoice?.concurrencyToken,
        deliveredAtUtc: pickupUtc(pickupTime),
        payments: payment ? [payment] : [],
        paymentDueDateUtc: collectionRemaining > 0 && debtDueDate ? new Date(debtDueDate).toISOString() : null,
        debtReason: collectionRemaining > 0 ? debtReason.trim() || null : null,
        reason: repairReason.trim() || 'Bàn giao thiết bị cho khách',
      }, options)
      return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/deliver`, {
        deliveredAtUtc: new Date().toISOString(),
        lines: null,
        payments: payment ? [payment] : [],
        paymentDueDateUtc: collectionRemaining > 0 && debtDueDate ? new Date(debtDueDate).toISOString() : null,
        debtReason: collectionRemaining > 0 ? debtReason.trim() || null : null,
      }, options)
    },
    onSettled: () => inline?.busy(false),
    onSuccess: async (_, action) => {
      collectionHydrated.current = false
      setCancelReason('')
      setReturnReason('')
      setReturnBankReference('')
      setRepairReason('')
      await invoiceQuery.refetch()
      onChanged()
      if ((drawer && action !== 'saveNote' && action !== 'startRepair' && action !== 'approveRepair' && !(action === 'completeRepair' && machines.length > 1)) || compact || (inline && (action === 'stop' || action === 'refundCancel'))) onClose()
    },
  })
  useEffect(() => {
    if (!invoice || collectionHydrated.current) return
    collectionHydrated.current = true
    setCollectionAmount(invoice.type === 'Repair' && !isRepairDelivered && !isRepairAwaitingPickup ? 0 : invoice.outstandingAmount)
    setDebtDueDate(invoice.paymentDueDateUtc ? toDateTimeLocal(new Date(invoice.paymentDueDateUtc)) : '')
    setDebtReason(invoice.deliveryDebtReason ?? '')
  }, [invoice, isRepairDelivered, isRepairAwaitingPickup])

  const saleReturn = invoice && invoice.type === 'Sale' && invoice.salesOrderStatus === 'Delivered' && canReturnSale && <section className="sales-details-section sales-return-panel no-print">
          <h3><RotateCcw size={18} /> Trả toàn bộ hàng và hoàn tiền</h3>
          <p>Thao tác sẽ tạo credit note, đảo doanh thu, nhập lại toàn bộ hàng/serial và hoàn đúng số tiền đã thực thu. Không thể hoàn tác bằng cách sửa hóa đơn.</p>
          <div className="sales-return-summary"><span>Giá trị trả hàng <strong>{currency.format(invoice.totalAmount)}</strong></span><span>Tiền cần hoàn <strong>{currency.format(invoice.paidAmount)}</strong></span></div>
          <div className="sales-return-grid">
            <label><span>Ngày trả hàng / hoàn tiền</span><input type="datetime-local" value={returnDate} onChange={(event) => setReturnDate(event.target.value)} /></label>
            <label><span>Phương thức hoàn</span><select value={returnMethod} onChange={(event) => setReturnMethod(event.target.value as PaymentMethod)}><option value="Cash">Tiền mặt</option><option value="BankTransfer">Chuyển khoản</option></select></label>
            {returnMethod === 'BankTransfer' && invoice.paidAmount > 0 && <label><span>Tài khoản chi hoàn</span><select value={returnAccountId} onChange={(event) => setReturnAccountId(event.target.value)}><option value="">Chọn tài khoản…</option>{accountsQuery.data?.filter((account) => account.isActive && account.bankName).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select></label>}
            {returnMethod === 'BankTransfer' && invoice.paidAmount > 0 && <label><span>Mã giao dịch ngân hàng</span><input value={returnBankReference} onChange={(event) => setReturnBankReference(event.target.value)} placeholder="Không bắt buộc" /></label>}
          </div>
          <label className="repair-reason-field"><span>Lý do trả hàng</span><textarea rows={2} value={returnReason} onChange={(event) => setReturnReason(event.target.value)} placeholder="Bắt buộc; nội dung sẽ lưu trong audit và credit note" /></label>
          <div className="sales-workflow-actions"><button type="button" className="danger-button" disabled={workflowMutation.isPending || !returnReason.trim() || !returnDate || (invoice.paidAmount > 0 && returnMethod === 'BankTransfer' && !returnAccountId)} onClick={() => window.confirm(`Xác nhận trả toàn bộ hóa đơn ${invoice.number}? Hệ thống sẽ hoàn ${currency.format(invoice.paidAmount)} và nhập lại toàn bộ hàng.`) && workflowMutation.mutate('returnSale')}><RotateCcw size={16} /> Xác nhận trả hàng {invoice.paidAmount > 0 ? 'và hoàn tiền' : ''}</button></div>
        </section>
  const saleCancel = invoice && <>
          <label className="repair-reason-field"><span>Lý do hủy đơn</span><input value={cancelReason} onChange={(event) => setCancelReason(event.target.value)} placeholder="Bắt buộc; đơn đã thu tiền hoặc giao hàng không thể hủy tại đây" /></label>
          <div className="sales-workflow-actions"><button type="button" className="danger-button" disabled={workflowMutation.isPending || !cancelReason.trim()} onClick={() => window.confirm(`Hủy đơn ${invoice.number}? Hàng đang giữ sẽ được giải phóng.`) && workflowMutation.mutate('cancel')}><CircleX size={16} /> Hủy đơn chưa giao</button></div>
  </>
  const repairActions = invoice && invoice.repairWorkflowEnabled && !locked && !stopped && !handedOver.length && <section className="repair-stop">
      {!compact && <button type="button" className="invoice-action-toggle" aria-expanded={(compact || inline?.actionsOpen)}
        disabled={deleting || inline?.deleting || workflowMutation.isPending} onClick={inline?.toggle}>
        <CircleX size={16} /> Ngừng sửa, hủy hoặc xóa phiếu
      </button>}
      {(compact || inline?.actionsOpen) && <div className="invoice-action-body">
        {!compact && deleteError && <div className="form-alert" role="alert">{deleteError}</div>}
            <p>Áp dụng cho {machines.length} máy trên phiếu {invoice.number}.{refund > 0 && ' Chỉ xác nhận khi đã hoàn tiền cho khách.'}</p>
            <div className="debt-collection-grid">
              <label>Lý do<select value={stopReason} onChange={e => setStopReason(e.target.value)}>
                {['Khách không đồng ý báo giá', 'Khách thay đổi nhu cầu', 'Không sửa được', 'Không có linh kiện', 'Chi phí quá cao', 'Khác'].map(reason => <option key={reason}>{reason}</option>)}
              </select></label>
              <label>Ghi chú<input maxLength={280} value={note} onChange={e => setNote(e.target.value)} /></label>
              <label>Phí kiểm tra cả phiếu<MoneyInput value={fee} onChange={setFee} /></label>
              {refund > 0 && <>
                <label>Hoàn qua<select value={returnMethod} onChange={e => setReturnMethod(e.target.value as PaymentMethod)}><option value="Cash">Tiền mặt</option><option value="BankTransfer">Chuyển khoản</option></select></label>
            {returnMethod === 'BankTransfer' && invoice.paidAmount > 0 && <label><span>Tài khoản chi hoàn</span><select value={returnAccountId} onChange={(event) => setReturnAccountId(event.target.value)}><option value="">Chọn tài khoản…</option>{accountsQuery.data?.filter((account) => account.isActive && account.bankName).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select></label>}
                {returnMethod === 'BankTransfer' && <label>Mã giao dịch<input value={returnBankReference} onChange={e => setReturnBankReference(e.target.value)} /></label>}
              </>}
            </div>
            <p>Đã thu <b>{currency.format(invoice.paidAmount)}</b> · Hoàn khách <b>{currency.format(refund)}</b> · Còn thu khi trả máy <b>{currency.format(Math.max(0, fee - invoice.paidAmount))}</b></p>
            {invoice.paidAmount > 0 && (!canAdjust || (refund > 0 && !canRefund)) && <p>Cần quyền duyệt điều chỉnh và quyền hoàn tiền nếu có chi hoàn.</p>}
            <fieldset disabled={deleting || inline?.deleting || workflowMutation.isPending || fee < 0 || fee > invoice.totalAmount || !Number.isInteger(fee) || (stopReason === 'Khác' && !note.trim()) ||
              (invoice.paidAmount > 0 && !canAdjust) || (refund > 0 && (!canRefund || (returnMethod === 'BankTransfer' && (!returnAccountId || !returnBankReference.trim()))))}>
              <button type="button" className="primary-button" onClick={() => window.confirm(`Ngừng sửa cả phiếu ${invoice.number}, phí ${currency.format(fee)}, xác nhận đã hoàn ${currency.format(refund)}. Máy vẫn ở cửa hàng?`) && workflowMutation.mutate('stop')}>Ngừng sửa · Chờ khách nhận</button>
              {fee === 0 && <button type="button" className="secondary-button" onClick={() => {
                if (!window.confirm(`Xác nhận đã trả toàn bộ máy, hoàn ${currency.format(refund)} và hủy phiếu ${invoice.number}?`)) return
                workflowMutation.mutate('refundCancel')
              }}>{refund > 0 ? 'Hoàn tiền và hủy phiếu' : 'Hủy phiếu'}</button>}
              {onDelete && invoiceRepairStatus === 'Received' && machines.every(machine=>machine.status==='Received') && !invoice.payments.length && !invoice.paidAmount &&
                <button type="button" className="secondary-button danger" onClick={() => onDelete(invoice)}>Xóa phiếu nhập nhầm</button>}
            </fieldset>
      </div>}
    </section>
  const archive = useMutation({
    mutationFn: () => api.post(`/api/sales/${invoiceId}/archive`, {}),
    onSuccess: () => { onChanged(); onClose() },
  })
  if (drawer==='collect' && invoice?.repairWorkflowEnabled)
    return <InvoiceCollection key={invoice.id} invoice={invoice} canPost={!deleting && !workflowMutation.isPending}
      directClose={onClose} done={()=>{onChanged();onClose()}}/>
  if (compact) {
    const busy = workflowMutation.isPending || archive.isPending || deleting || inline?.deleting
    const repair = invoice?.type === 'Repair'
    const closed = repair ? invoiceRepairStatus === 'Cancelled' : invoice?.salesOrderStatus === 'Returned' || invoice?.salesOrderStatus === 'Cancelled'
    const delivered = invoice?.salesOrderStatus === 'Delivered'
    const title = closed ? 'Lưu trữ phiếu' : repair ? 'Ngừng sửa hoặc hủy phiếu' : delivered ? 'Trả hàng' : 'Hủy đơn hàng'
    return <dialog className="invoice-decision" ref={node => { if (node && !node.open) node.showModal() }}
      onCancel={event => { event.preventDefault(); if (!busy) onClose() }}>
      <header><h2>{invoice ? title : 'Kiểm tra phiếu'}</h2><button type="button" className="secondary-button" disabled={busy} onClick={onClose}>Đóng</button></header>
      {invoiceQuery.isError ? <p role="alert">{invoiceQuery.error.message}</p> : !invoice || invoiceQuery.isFetching ? <p>Đang tải phiếu…</p> : <>
        <p><strong>{invoice.number}</strong> · {invoice.customerName}</p>
        {(workflowMutation.error || archive.error || deleteError) && <p className="form-alert" role="alert">{workflowMutation.error?.message || archive.error?.message || deleteError}</p>}
        {closed ? <>
          <p>Ẩn phiếu khỏi danh sách mặc định. Bạn có thể xem lại trong bộ lọc “Đã lưu trữ”. Lịch sử giao dịch được giữ nguyên.</p>
          <button type="button" className="primary-button" disabled={busy} onClick={() => archive.mutate()}>Xác nhận lưu trữ</button>
        </> : repair ? repairActions || <p>Phiếu này không thể hủy. Kiểm tra tiến độ bàn giao máy.</p>
          : delivered ? saleReturn || <p>Bạn chưa có quyền trả hàng và hoàn tiền.</p>
          : invoice.paidAmount > 0 ? <p>Đơn chưa giao đã thu {currency.format(invoice.paidAmount)}. Cần xử lý hoàn tiền trước khi hủy.</p>
          : <fieldset disabled={busy}>{saleCancel}
            {allowSaleDelete && onDelete && <button type="button" className="secondary-button danger" onClick={() => onDelete(invoice)}>
              {invoice.archiveOnDelete ? 'Hủy và lưu trữ phiếu nhập nhầm' : 'Xóa phiếu nhập nhầm'}
            </button>}
          </fieldset>}
      </>}
    </dialog>
  }
  const canAct = isAdministrator || hasPermission('sales.manage') || (!drawer && invoice?.type !== 'Repair')
  const confirmAction = (action: Parameters<typeof workflowMutation.mutate>[0], description:string) => {
    if (!drawer || (drawer==='status' && action==='startRepair') || window.confirm(invoice?.number+' · '+description+'?')) workflowMutation.mutate(action)
  }
  function selectMachine(id: string) {
    if (workflowMutation.isPending || id === selectedMachine?.id) return
    if (repairReason.trim() && !window.confirm('Bỏ ghi chú chưa lưu để chuyển máy?')) return
    setRepairReason('')
    setSelectedId(id)
    workflowMutation.reset()
  }
  const machineStatus = selectedMachine?.status
  const received = machineStatus === 'Received' || machineStatus === 'Diagnosing'
  const awaitingApproval = machineStatus === 'Quoted' || machineStatus === 'AwaitingCustomerApproval'
  const latest = selectedMachine?.statusHistory?.filter(item=>item.reason && item.fromStatus===item.toStatus)
    .sort((a,b)=>Date.parse(b.changedAtUtc)-Date.parse(a.changedAtUtc))[0]
  const scope = selectedMachine && machines.length>1 ? ' · Máy '+(machines.indexOf(selectedMachine)+1)+' · '+selectedMachine.deviceModel : ''
  const progressFields = invoice && !inline?.actionsOpen && invoice.repairWorkflowEnabled && !locked && selectedMachine && remaining.includes(selectedMachine) && !awaitsPickup(machineStatus) &&
    <fieldset disabled={workflowMutation.isPending} className="repair-progress-fields">
      {machineStatus !== 'Received' && <label className="repair-reason-field">
        <span>Ghi chú sửa chữa{scope}</span>
        <textarea rows={2} maxLength={1000} value={repairReason} onChange={event=>setRepairReason(event.target.value)}
          placeholder="Ví dụ: Đã thay phím, đang kiểm tra lại máy…"
          onKeyDown={event=>{
            if ((event.ctrlKey || event.metaKey) && event.key==='Enter' && repairReason.trim()){
              event.preventDefault()
              workflowMutation.mutate('saveNote')
            }
          }}/>
        {latest && <small role="status">{dateTime.format(new Date(latest.changedAtUtc))} · {latest.actorName} · {latest.reason}</small>}
      </label>}
      <div className="sales-workflow-actions">
        {machineStatus !== 'Received' && <button type="button" className="secondary-button" disabled={!repairReason.trim()}
          title="Ctrl + Enter" onClick={()=>workflowMutation.mutate('saveNote')}>Lưu ghi chú</button>}
        {received ? <button type="button" className="primary-button" onClick={()=>confirmAction('startRepair','Bắt đầu sửa'+scope)}>Bắt đầu sửa</button>
          : awaitingApproval ? <button type="button" className="primary-button" onClick={()=>confirmAction('approveRepair','Khách đồng ý sửa'+scope)}>Khách đồng ý sửa</button>
          : <button type="button" className="primary-button" onClick={()=>confirmAction('completeRepair','Hoàn tất sửa chữa'+scope)}>Sửa xong · Chờ nhận</button>}
      </div>
    </fieldset>
  if (drawer==='status' && !invoice) return <dialog className="pickup-box" ref={node=>{if(node&&!node.open)node.showModal()}} onCancel={onClose}>
    <p>{invoiceQuery.error?.message ?? 'Đang tải phiếu…'}</p><button className="secondary-button" onClick={onClose}>Đóng</button>
  </dialog>
  if (drawer==='status' && invoice?.type==='Repair' && canAct && invoice.repairWorkflowEnabled && !locked && (machines.length > 1 || progressFields || workflowMutation.isPending)) {
    return <dialog className="pickup-box repair-note-box" aria-label="Tiến độ sửa chữa"
      ref={node=>{if(node&&!node.open) node.showModal()}}
      onCancel={e=>{e.preventDefault();if(!workflowMutation.isPending)onClose()}}>
      <header><h2>{repairStatusLabel(machineStatus)}</h2>
        <button className="secondary-button" disabled={workflowMutation.isPending} onClick={onClose}>Đóng</button></header>
      <small>{invoice.number} · {invoice.customerName}</small>
      <AttachPhone invoice={invoice} disabled={workflowMutation.isPending}/>
      {selectedMachine && machines.length > 1 ? <label>Chọn máy cập nhật
        <select disabled={workflowMutation.isPending} value={selectedMachine.id} onChange={e=>selectMachine(e.target.value)}>
          {machines.map((m,i)=><option key={m.id} value={m.id}>{i+1}. {m.deviceModel} {m.serialNumber} · {repairStatusLabel(m.status)}</option>)}
        </select>
      </label> : <strong>{selectedMachine?.deviceModel}</strong>}
      {quickPickup && onPickup && <button className="pickup-link" disabled={workflowMutation.isPending} onClick={()=>onPickup(invoice)}>Chọn máy bàn giao ({ready.length})</button>}
      {progressFields}
      {workflowMutation.error && <p role="alert">{workflowMutation.error.message}</p>}
    </dialog>
  }
  if (inline) return invoice && <div className="inline-repair-progress">
    <RepairJourney machines={machines} machine={selectedMachine} onSelect={selectMachine} />
    {workflowMutation.isError && <div role="alert" className="form-alert">{workflowMutation.error.message}</div>}
    {progressFields}
    {inline.actionsOpen && repairActions}
  </div>

  return <><div className={'modal-backdrop sales-details-backdrop '+(drawer?'ic-drawer':'')} onMouseDown={()=>{if(!workflowMutation.isPending && !saleBusy)onClose()}}>
    <section className="modal-card sales-details-dialog" role="dialog" aria-modal="true" aria-label="Chi tiết hóa đơn" onKeyDown={e=>{if(drawer && e.key==='Escape' && !saleBusy && !workflowMutation.isPending)onClose()}} onMouseDown={(event) => event.stopPropagation()}>
      <div className="invoice-print-brand">{invoice?.company.logoDataUrl && <img src={invoice.company.logoDataUrl} alt="Logo công ty" />}<div><strong>{invoice?.company.name ?? 'MỸ THO LAPTOP'}</strong>{invoice?.company.address && <span>{invoice.company.address}</span>}<span>{[invoice?.company.phone, invoice?.company.email].filter(Boolean).join(' · ')}</span>{invoice?.company.taxCode && <span>MST: {invoice.company.taxCode}</span>}<span>{invoice?.company.website}</span></div><small>{invoice?.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN BÁN HÀNG'}</small></div>
      <div className="sales-details-head" inert={saleBusy}>
        <div><span className="eyebrow accent">{invoice?.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN BÁN HÀNG'}</span><h2>{invoice?.number ?? 'Đang tải…'}</h2>{invoice?.notes?.startsWith('Từ báo giá BG') && <strong>{invoice.notes}</strong>}{invoice && <p>{dateTime.format(new Date(invoice.invoiceDateUtc))} · {invoice.customerName}</p>}</div>
        {(!onEdit || !canEdit) && <div className="sales-details-actions">
          {quickPickup && onPickup && invoice && <button className="primary-button" disabled={workflowMutation.isPending} onClick={()=>onPickup(invoice)}>Trả máy</button>}
          {drawer && <button className="secondary-button invoice-print-action" autoFocus disabled={workflowMutation.isPending} onClick={onPrintQuick}>In phiếu</button>}
          {onEditQuick && canEdit && <button className="secondary-button" disabled={workflowMutation.isPending} onClick={onEditQuick}>Sửa</button>}
          <button type="button" className="secondary-button invoice-close-action no-print" disabled={workflowMutation.isPending} onClick={onClose}>Đóng</button>
        </div>}
      </div>
      {invoice && canEdit && onEdit && <InvoiceTabs editing={false} repair={invoice.type === 'Repair'} busy={saleBusy || workflowMutation.isPending} switchView={() => {
        if (!(repairReason.trim() || cancelReason.trim() || returnReason.trim()) ||
          window.confirm('Bỏ nội dung chưa lưu và mở thông tin phiếu?')) onEdit()
      }} />}

      {invoiceQuery.isError && <div className="form-alert">{invoiceQuery.error.message}</div>}
      {invoiceQuery.isLoading && <div className="sales-details-loading">Đang tải hóa đơn…</div>}
      {invoice && <>
        <AttachPhone invoice={invoice} disabled={workflowMutation.isPending}/>
        {drawer && <div className="ic-summary"><strong>{invoice.customerName} · <CustomerPhone number={invoice.customerPhone}/></strong>
          {invoice.lines.map(line=><div key={line.id}><span>{line.quantity} × {line.productName}</span><b>{currency.format(line.lineTotal)}</b></div>)}
          <div>Tổng cộng <b>{currency.format(invoice.totalAmount)}</b></div>
          <div>Đã ghi nhận <b>{currency.format(invoice.paidAmount)}</b></div>
          <div>Còn nợ <b className="late">{currency.format(outstanding)}</b></div></div>}
        {invoice.type === 'Repair' && (!onEdit || locked) && <RepairJourney machines={machines} machine={selectedMachine} onSelect={selectMachine} />}
        {invoice.type === 'Repair' && !invoice.repairWorkflowEnabled && <p className="sales-details-section">Phiếu đang dùng sổ thanh toán cũ. Chuyển bước cần Financial Core đã đối soát tiền cọc.</p>}
        {drawer && canAct && invoice.type==='Repair' && drawer!=='collect' && drawer!=='partial' && progressFields}
        {workflowMutation.isError && <div className="form-alert no-print">{workflowMutation.error.message}</div>}
        {wizardActions && <SaleActions row={invoice} accounts={accountsQuery.data??[]} initial={drawer}
          busy={setSaleBusy} changed={onChanged} close={onClose}/>}
        {!wizardActions && canAct && invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered' && invoice.salesOrderStatus !== 'Cancelled' && invoice.salesOrderStatus !== 'Returned' && <section className="sales-details-section sales-workflow-panel no-print">
          <h3><PackageCheck size={18} /> Xử lý đơn bán hàng</h3>
          <p>Trạng thái nghiệp vụ và thanh toán được xử lý độc lập. Chỉ thao tác bàn giao mới xuất kho và ghi nhận doanh thu.</p>
          <div className="sales-workflow-actions">
            {invoice.salesOrderStatus === 'Draft' && <button type="button" className="secondary-button" disabled={workflowMutation.isPending} onClick={() => confirmAction('confirm', 'Xác nhận đơn')}><CheckCircle2 size={16} /> Xác nhận đơn</button>}
            {(invoice.salesOrderStatus === 'Confirmed' || invoice.salesOrderStatus === 'AwaitingDelivery') && <button type="button" className="secondary-button" disabled={workflowMutation.isPending} onClick={() => confirmAction('reserve', 'Giữ hàng')}><PackageCheck size={16} /> Giữ hàng</button>}
          </div>
          {saleCancel}
        </section>}
        {!drawer && !saleBusy && saleReturn}
        {invoice.type === 'Sale' && invoice.salesOrderStatus === 'Returned' && <section className="sales-details-section sales-returned-panel no-print"><CheckCircle2 size={20} /><div><h3>Đã trả hàng và đối soát</h3><p>{invoice.returnedAtUtc ? dateTime.format(new Date(invoice.returnedAtUtc)) : 'Đã hoàn tất'} · Đã hoàn {currency.format(invoice.refundedAmount)}</p></div></section>}
        {drawer==='partial' && <p role="status">{isRepairAwaitingPickup
          ? 'Bàn giao toàn bộ máy còn lại: '+ready.map(m=>m.deviceModel).join(' · ')
          : 'Danh sách máy đã thay đổi. Đóng phiếu và chọn lại máy bàn giao.'}</p>}
        {!quickPickup && invoice.type === 'Repair' && invoice.repairWorkflowEnabled && isRepairAwaitingPickup && !isRepairDelivered && !locked && <section className="sales-details-section repair-workflow-panel no-print">
          {machines.length>1 && <div className="bill-later"><label><input type="checkbox" checked={!requireMachineCheck}
            onChange={e=>checkMachines(e.target.checked?invoice.concurrencyToken:undefined)}/>
            Tôi đã đối chiếu toàn bộ máy còn lại · {ready.map(m=>[m.deviceModel,m.serialNumber].filter(Boolean).join(' ')).join(' · ')}</label></div>}
          {!invoice.customerPhone && <RecipientCheck checked={!!verifiedToken && verifiedToken===invoice.concurrencyToken} change={yes=>verify(yes?invoice.concurrencyToken:undefined)}/>}
          <RepairPickupTime value={pickupTime} onChange={setPickupTime} machines={ready} disabled={workflowMutation.isPending} />
          {isRepairAwaitingPickup && <label className="repair-reason-field">Ghi chú bàn giao<textarea rows={2} value={repairReason} onChange={e => setRepairReason(e.target.value)} /></label>}

        </section>}
        {!wizardActions && !quickPickup && canAct && (drawer!=='partial' || isRepairAwaitingPickup) && ((outstanding > 0 && (invoice.type === 'Sale' || (invoice.type === 'Repair' && invoice.repairWorkflowEnabled && invoiceRepairStatus !== 'Cancelled'))) || (invoice.type === 'Repair' && invoice.repairWorkflowEnabled && isRepairAwaitingPickup)) && <section className="sales-details-section debt-collection-panel no-print">
          <h3><Banknote size={18} /> {stopped ? (outstanding > 0 ? "Thu phí kiểm tra và trả máy" : "Trả máy không sửa") : invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered' ? 'Bàn giao và thu tiền' : invoice.type === 'Repair' && isRepairAwaitingPickup ? 'Thu tiền và trả máy' : isRepairDelivered ? 'Thu công nợ sửa chữa' : 'Nhận cọc / thu tiền sửa chữa'}</h3>
          <details open={drawer==='collect' || invoice.type === 'Sale' || isRepairAwaitingPickup || isRepairDelivered}><summary>Thông tin thu tiền</summary>
          <div className="debt-collection-grid">
            <label><span>Số tiền nhận lần này</span><MoneyInput value={collectionAmount} onChange={amount => setCollectionAmount(Math.min(outstanding, amount))} /></label>
            <label><span>Phương thức</span><select value={collectionMethod} onChange={(event) => setCollectionMethod(event.target.value as PaymentMethod)}><option value="Cash">Tiền mặt</option><option value="BankTransfer">Chuyển khoản</option></select></label>
            {collectionMethod === 'BankTransfer' && <label><span>Tài khoản nhận tiền</span><select value={collectionAccountId} onChange={(event) => setCollectionAccountId(event.target.value)}><option value="">Chọn tài khoản…</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select></label>}
            <label><span>Ngày thực nhận</span><input type="datetime-local" value={collectionDate} onChange={(event) => setCollectionDate(event.target.value)} /></label>
            {earlierReceipt && <ReceiptReason value={receiptReason} onChange={setReceiptReason} disabled={workflowMutation.isPending}/>}
          </div>
          {paymentError && <small role="alert">{paymentError}</small>}
          {((invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered') || (invoice.type === 'Repair' && isRepairAwaitingPickup)) && collectionRemaining > 0 && (!invoice.customerPhone ? <p role="alert">Bổ sung SĐT trước khi ghi nợ.</p> : <div className="delivery-debt-approval">
            <label><span>Hạn thanh toán phần còn lại</span><input type="datetime-local" value={debtDueDate} onChange={(event) => setDebtDueDate(event.target.value)} /></label>
            <label><span>Lý do giao hàng còn nợ</span><textarea rows={2} value={debtReason} onChange={(event) => setDebtReason(event.target.value)} placeholder="Bắt buộc có quyền phê duyệt công nợ" /></label>
          </div>)}
          <div className="sales-workflow-actions">
            {canAct && invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered'
              ? <button type="button" className="primary-button" disabled={workflowMutation.isPending || (!invoice.customerPhone && collectionRemaining>0) || (collectionMethod === 'BankTransfer' && collectionAmount > 0 && !collectionAccountId) || (collectionRemaining > 0 && (!debtDueDate || !debtReason.trim()))} onClick={() => confirmAction('deliver', 'Bàn giao' + ' · '+currency.format(collectionAmount))}><PackageCheck size={16} /> Bàn giao {collectionAmount > 0 ? 'và thu tiền' : ''}</button>
              : invoice.type === 'Repair' && isRepairAwaitingPickup
                ? <button type="button" className="primary-button" disabled={requireMachineCheck || (!invoice.customerPhone && (!verifiedToken || verifiedToken!==invoice.concurrencyToken || collectionRemaining>0)) || workflowMutation.isPending || !!pickupTimeError(pickupTime, ready) || !!paymentError || (collectionMethod === 'BankTransfer' && collectionAmount > 0 && !collectionAccountId) || (collectionRemaining > 0 && (!debtDueDate || !debtReason.trim()))} onClick={() => confirmAction('deliverRepair', 'Trả máy' + ' · '+currency.format(collectionAmount))}><PackageCheck size={16} /> Trả máy {collectionAmount > 0 ? 'và thu tiền' : ''}</button>
                : <button type="button" className="primary-button" disabled={workflowMutation.isPending || collectionAmount <= 0 || (collectionMethod === 'BankTransfer' && !collectionAccountId)} onClick={() => confirmAction('collect', 'Thu tiền' + ' · '+currency.format(collectionAmount))}><Banknote size={16} /> Ghi nhận thu tiền</button>}
          </div>
        </details></section>}
        {!drawer && <div className="sales-details-overview">
          <article><small>Khách hàng</small><strong>{invoice.customerName}</strong><span><Phone size={14} /> <CustomerPhone number={invoice.customerPhone} icon={false}>{invoice.customerPhone || 'Chưa có số điện thoại'}</CustomerPhone></span>{invoice.customerAddress && <span>{invoice.customerAddress}</span>}</article>
          <article><small>Nghiệp vụ</small><strong>{invoice.type === 'Sale' ? 'Bán sản phẩm' : 'Tiếp nhận sửa chữa'}</strong>{invoice.type === 'Sale' ? <StatusBadge tone={salesOrderStatusTone(invoice.salesOrderStatus)}>{salesOrderStatusLabel(invoice.salesOrderStatus)}</StatusBadge> : <StatusBadge tone={repairStatusTone(invoiceRepairStatus)}>{repairStatusLabel(invoiceRepairStatus)}</StatusBadge>}</article>
          <article><small>Tổng hóa đơn</small><strong className="details-total">{currency.format(invoice.totalAmount)}</strong><span>Đã thanh toán: {currency.format(invoice.paidAmount)}</span></article>
          <article className={outstanding > 0 || scheduledAmount > 0 ? 'has-debt' : ''}><small>{invoice.isInstallment ? 'Banking đã lên lịch' : 'Còn phải thu'}</small><strong>{currency.format(invoice.isInstallment ? scheduledAmount : outstanding)}</strong>{nextScheduledPayment && <span><CalendarClock size={14} /> Dự kiến {dateTime.format(new Date(nextScheduledPayment.paidAtUtc))}</span>}</article>
        </div>}
        {!onEdit && <details open={drawer==='details' || (!drawer && invoice.type !== 'Repair')}><summary>Chi tiết phiếu và lịch sử thanh toán</summary>
        <div className="invoice-issued-by"><span>Người xuất hóa đơn</span><strong>{invoice.issuer.name}</strong>{invoice.issuer.email && <small>{invoice.issuer.email}</small>}</div>

        {invoice.notes && <section className="invoice-purpose-detail"><FileText size={18} /><div><small>NỘI DUNG HIỂN THỊ NỘI BỘ</small><strong>{invoice.notes}</strong></div></section>}
        {invoice.printNotes && <section className="invoice-purpose-detail print-note-preview"><ReceiptText size={18} /><div><small>GHI CHÚ TRÊN BILL</small><strong>{invoice.printNotes}</strong></div></section>}

        {(invoice.repairs?.length || invoice.repair) && <section className="sales-details-section repair-details">
          <h3><Wrench size={18} /> Thông tin máy sửa chữa ({invoice.repairs?.length || 1})</h3>
          <div className="repair-overall-status"><span>Trạng thái xử lý toàn phiếu</span><StatusBadge tone={repairStatusTone(invoiceRepairStatus)}>{repairStatusLabel(invoiceRepairStatus)}</StatusBadge>{invoice.expectedReturnAtUtc && <strong><CalendarClock size={15} /> Dự kiến trả {dateTime.format(new Date(invoice.expectedReturnAtUtc))}</strong>}</div>
          <div className="repair-detail-list">{(invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []).map((repair, index) => <article key={repair.id || `${repair.deviceModel}-${index}`}><header><strong>Máy {index + 1}: {repair.deviceModel}</strong><span>{repair.services?.map((item) => item.name).join(' · ') || repair.serviceTypes?.map((item) => item.name).join(' · ') || 'Chưa gắn loại dịch vụ'}</span></header><dl><div><dt>Serial / Service Tag</dt><dd>{repair.serialNumber || '—'}</dd></div><div><dt>Phụ kiện nhận kèm</dt><dd>{repair.accessories || 'Không ghi nhận'}</dd></div><div><dt>Tổng dịch vụ</dt><dd>{currency.format(repair.estimatedCost)}</dd></div><div><dt>Trạng thái</dt><dd>{repairStatusLabel(repair.status)}</dd></div><div className="full"><dt>Dịch vụ & chi phí</dt><dd>{repair.services?.length ? repair.services.map((service) => `${service.name}${service.notes ? ` — ${service.notes}` : ''} · ${formatWarrantyLabel(service.warrantyPeriod)}: ${currency.format(service.amount)}`).join(' · ') : 'Chưa tách chi phí dịch vụ'}</dd></div><div className="full"><dt>Tình trạng / yêu cầu</dt><dd>{[repair.deviceCondition, repair.customerRequest].filter(Boolean).join(' · ') || 'Không ghi nhận'}</dd></div>{repair.technicianAssessment && <div className="full"><dt>Kết quả kiểm tra</dt><dd>{repair.technicianAssessment}</dd></div>}</dl>{repair.statusHistory?.length > 0 && <div className="repair-status-timeline">{repair.statusHistory.map((entry, historyIndex) => <span key={`${entry.changedAtUtc}-${historyIndex}`}><b>{repairStatusLabel(entry.toStatus)}</b><small>{dateTime.format(new Date(entry.changedAtUtc))}{entry.reason ? ` · ${entry.reason}` : ''}</small></span>)}</div>}</article>)}</div>
        </section>}

        <section className="sales-details-section">
          <h3><FileText size={18} /> Chi tiết hóa đơn</h3>
          <div className="details-lines"><div className="details-line details-line-head"><span>Nội dung</span><span>SL</span><span>Đơn giá</span><span>Thành tiền</span></div>{invoice.lines.map((line) => <div className="details-line" key={line.id}><span><strong>{line.productName}</strong><small>{line.sku} · {line.unitName} · BH {line.warrantyPeriod || '—'}</small></span><span>{line.quantity.toLocaleString('vi-VN')}</span><span>{currency.format(line.unitPrice)}</span><span>{currency.format(line.lineTotal)}</span></div>)}</div>
          <div className="details-totals"><div><span>Tạm tính</span><strong>{currency.format(invoice.subtotal)}</strong></div>{invoice.discounts.map((discount) => <div className="discount" key={discount.id || `${discount.source}-${discount.name}`}><span>{discount.source === 'Voucher' ? 'Voucher' : discount.source === 'Manual' ? 'Giảm nhập tay' : 'Khuyến mãi'} · {discount.name}</span><strong>{discount.amount === 0 ? 'Quà tặng · 0 ₫' : '− ' + currency.format(discount.amount)}</strong></div>)}<div className="grand"><span>Tổng cộng</span><strong>{currency.format(invoice.totalAmount)}</strong></div></div>
        </section>

        <section className="sales-details-section">
          <h3><CreditCard size={18} /> Lịch sử thanh toán</h3>
          <div className="payment-history">{invoice.payments.map((payment) => {
            return <article className={[payment.isScheduled ? 'is-scheduled' : '', payment.isRefund ? 'is-refund' : ''].filter(Boolean).join(' ')} key={payment.id}><span className="payment-method-icon">{payment.isRefund ? <RotateCcw size={17} /> : payment.method === 'Cash' ? <Banknote size={17} /> : <Building2 size={17} />}</span><div><strong>{payment.isRefund ? `Hoàn tiền qua ${payment.method === 'Cash' ? 'tiền mặt' : payment.paymentAccountName || 'chuyển khoản'}` : payment.isScheduled ? `Dự kiến về ${payment.paymentAccountName || 'tài khoản banking'}` : payment.method === 'Cash' ? 'Tiền mặt' : payment.paymentAccountName || 'Chuyển khoản'}</strong><small>{payment.isRefund ? 'Đã chi hoàn' : payment.isScheduled ? 'Sẽ ghi nhận khi đủ điều kiện' : 'Đã ghi nhận'} · {dateTime.format(new Date(payment.paidAtUtc))}</small></div><b>{payment.isRefund ? '− ' : ''}{currency.format(payment.amount)}</b></article>
          })}{invoice.payments.length === 0 && <p>Chưa phát sinh giao dịch thanh toán.</p>}</div>
        </section>

        {invoice.isInstallment && <section className="installment-detail"><CalendarClock size={18} /><div><strong>Khoản tiền góp đã tự động lên lịch</strong><p>{invoice.installmentProvider || 'Chưa ghi đơn vị'}{invoice.installmentReference ? ` · Hồ sơ ${invoice.installmentReference}` : ''}{invoice.installmentPaymentAccountName ? ` · Tiền góp về ${invoice.installmentPaymentAccountName}` : ''}{nextScheduledPayment ? ` · ${dateTime.format(new Date(nextScheduledPayment.paidAtUtc))}` : ''}</p></div><b>{currency.format(scheduledAmount)}</b></section>}
          {!compact && deleteError && <div className="form-alert">{deleteError}</div>}
          {allowSaleDelete && onDelete && <button type="button" className="secondary-button danger no-print invoice-delete" disabled={workflowMutation.isPending || deleting} onClick={() => onDelete(invoice)}>{invoice.archiveOnDelete ? 'Hủy và lưu trữ phiếu' : 'Xóa phiếu'}</button>}
        </details>}

      </>}
    </section>
  </div>
  </>
}

function repairStatusTone(status?: RepairStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'RepairCompleted' || status === 'AwaitingPickup' || status === 'ReadyForReturn' || status === 'Delivered' || status === 'Returned') return 'success'
  if (status === 'Cancelled') return 'danger'
  if (status === 'Diagnosing' || status === 'Quoted' || status === 'InProgress') return 'warning'
  return 'neutral'
}

function salesOrderStatusLabel(status?: SalesOrderStatus) {
  if (status === 'Draft') return 'Bản nháp'
  if (status === 'Confirmed') return 'Đã xác nhận'
  if (status === 'AwaitingDelivery') return 'Chờ giao hàng'
  if (status === 'Delivered') return 'Đã giao hàng'
  if (status === 'Cancelled') return 'Đã hủy'
  if (status === 'Returned') return 'Đã trả hàng'
  return 'Chưa xác định'
}

function salesOrderStatusTone(status?: SalesOrderStatus): 'success' | 'danger' | 'warning' | 'neutral' {
  if (status === 'Delivered') return 'success'
  if (status === 'Cancelled' || status === 'Returned') return 'danger'
  if (status === 'Confirmed' || status === 'AwaitingDelivery') return 'warning'
  return 'neutral'
}

function toDateTimeLocal(value: Date) {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${value.getFullYear()}-${pad(value.getMonth() + 1)}-${pad(value.getDate())}T${pad(value.getHours())}:${pad(value.getMinutes())}`
}


function formatWarrantyLabel(value?: string) {
  if (!value) return 'Bảo hành —'
  return value === 'Không BH' ? value : `Bảo hành ${value}`
}
