import { Banknote, Building2, CalendarClock, CheckCircle2, CircleX, CreditCard, FileText, PackageCheck, Phone, Printer, ReceiptText, RotateCcw, Wrench, X } from 'lucide-react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import type { PaymentAccount, PaymentMethod, RepairStatus, SalesInvoiceDetails, SalesOrderStatus } from '../types'
import { StatusBadge } from './StatusBadge'
import { RepairDates, RepairJourney, RepairPrint } from './RepairJourney'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })
const dateTime = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'short', timeStyle: 'short' })

export function SalesInvoiceDetailsDialog({ invoiceId, onEdit, autoPrintMode, onClose, onChanged }: { invoiceId: string; onEdit?: () => void; autoPrintMode?: 'a4' | 'bill'; onClose: () => void; onChanged: () => void }) {
  const { hasPermission, user } = useAuth()
  const [printMode, setPrintMode] = useState<'a4' | 'bill'>('a4')
  const [referenceNow] = useState(() => Date.now())
  const [collectionMethod, setCollectionMethod] = useState<PaymentMethod>('Cash')
  const [collectionAccountId, setCollectionAccountId] = useState('')
  const [collectionAmount, setCollectionAmount] = useState(0)
  const [collectionDate, setCollectionDate] = useState(() => toDateTimeLocal(new Date()))
  const [debtDueDate, setDebtDueDate] = useState('')
  const [debtReason, setDebtReason] = useState('')
  const [repairAssessment, setRepairAssessment] = useState('')
  const [repairReason, setRepairReason] = useState('')
  const [cancelReason, setCancelReason] = useState('')
  const [returnMethod, setReturnMethod] = useState<PaymentMethod>('Cash')
  const [returnAccountId, setReturnAccountId] = useState('')
  const [returnDate, setReturnDate] = useState(() => toDateTimeLocal(new Date()))
  const [returnBankReference, setReturnBankReference] = useState('')
  const [returnReason, setReturnReason] = useState('')
  const autoPrinted = useRef(false)
  const collectionHydrated = useRef(false)

  const invoiceQuery = useQuery({ queryKey: ['sales-invoice', invoiceId], queryFn: () => api.get<SalesInvoiceDetails>(`/api/sales/${invoiceId}`) })
  const accountsQuery = useQuery({ queryKey: ['sales-payment-accounts'], queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts') })

  function printInvoice(mode: 'a4' | 'bill') {
    setPrintMode(mode)
    window.setTimeout(() => window.print(), 80)
  }

  const invoice = invoiceQuery.data
  const machines = invoice?.repairs?.length ? invoice.repairs : invoice?.repair ? [invoice.repair] : []
  const [printMachineId, setPrintMachineId] = useState('')
  const printMachine = machines.find(machine => machine.id === printMachineId) ?? machines[0]
  const invoiceRepairStatus = invoice?.repairStatus ?? invoice?.repairs?.[0]?.status ?? invoice?.repair?.status ?? 'InProgress'
  const outstanding = invoice?.outstandingAmount ?? 0
  const scheduledPayments = invoice?.payments.filter((payment) => payment.isScheduled) ?? []
  const scheduledAmount = scheduledPayments.reduce((sum, payment) => sum + payment.amount, 0)
  const nextScheduledPayment = scheduledPayments.find((payment) => new Date(payment.paidAtUtc).getTime() > referenceNow) ?? scheduledPayments[0]
  const collectionRemaining = Math.max(0, outstanding - collectionAmount)
  const isRepairDelivered = invoiceRepairStatus === 'Delivered' || invoiceRepairStatus === 'Returned'
  const isRepairAwaitingPickup = invoiceRepairStatus === 'AwaitingPickup' || invoiceRepairStatus === 'ReadyForReturn'
  const repairDocumentTitle = isRepairDelivered ? 'HOÁ ĐƠN SỬA CHỮA' : 'PHIẾU TIẾP NHẬN'
  const isAdministrator = user?.roles.includes('Administrator') ?? false
  const canReturnSale = isAdministrator || (hasPermission('finance.payments.refund') && hasPermission('finance.adjustments.approve') && (hasPermission('inventory.manage') || hasPermission('sales.manage')))
  const workflowMutation = useMutation({
    mutationFn: async (action: 'confirm' | 'reserve' | 'deliver' | 'collect' | 'cancel' | 'returnSale' | 'diagnoseRepair' | 'quoteRepair' | 'approveRepair' | 'completeRepair' | 'deliverRepair') => {
      const options = { idempotencyKey: crypto.randomUUID() }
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
      if (action === 'diagnoseRepair' || action === 'quoteRepair' || action === 'approveRepair' || action === 'completeRepair') {
        const route = action === 'diagnoseRepair' ? 'diagnose' : action === 'quoteRepair' ? 'quote' : action === 'approveRepair' ? 'approve' : 'complete'
        return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/repairs/${route}`, {
          repairOrderIds: null,
          effectiveAtUtc: new Date().toISOString(),
          technicianAssessment: repairAssessment.trim() || null,
          reason: repairReason.trim() || null,
        }, options)
      }
      const payment = collectionAmount > 0 ? {
        method: collectionMethod,
        paymentAccountId: collectionMethod === 'BankTransfer' ? collectionAccountId || null : null,
        amount: collectionAmount,
        paidAtUtc: new Date(collectionDate).toISOString(),
        reference: null,
        notes: null,
      } : null
      if (action === 'collect') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/payments`, payment, options)
      if (action === 'deliverRepair') return api.post<SalesInvoiceDetails>(`/api/sales/${invoiceId}/repairs/deliver`, {
        deliveredAtUtc: new Date().toISOString(),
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
    onSuccess: () => {
      collectionHydrated.current = false
      setCancelReason('')
      setReturnReason('')
      setReturnBankReference('')
      void invoiceQuery.refetch()
      onChanged()
    },
  })
  useEffect(() => {
    if (!invoice || !autoPrintMode || autoPrinted.current) return
    autoPrinted.current = true
    setPrintMode(autoPrintMode)
    window.setTimeout(() => window.print(), 80)
  }, [autoPrintMode, invoice])
  useEffect(() => {
    if (!invoice || collectionHydrated.current) return
    collectionHydrated.current = true
    setCollectionAmount(invoice.type === 'Repair' && !isRepairDelivered && !isRepairAwaitingPickup ? 0 : invoice.outstandingAmount)
    setDebtDueDate(invoice.paymentDueDateUtc ? toDateTimeLocal(new Date(invoice.paymentDueDateUtc)) : '')
    setDebtReason(invoice.deliveryDebtReason ?? '')
    setRepairAssessment(invoice.repairs?.find((repair) => repair.technicianAssessment)?.technicianAssessment ?? '')
  }, [invoice, isRepairDelivered, isRepairAwaitingPickup])

  return <><div className="modal-backdrop sales-details-backdrop" onMouseDown={onClose}>
    <section className={`modal-card sales-details-dialog invoice-print-area print-${printMode}`} onMouseDown={(event) => event.stopPropagation()}>
      <div className="invoice-print-brand">{invoice?.company.logoDataUrl && <img src={invoice.company.logoDataUrl} alt="Logo công ty" />}<div><strong>{invoice?.company.name ?? 'MỸ THO LAPTOP'}</strong>{invoice?.company.address && <span>{invoice.company.address}</span>}<span>{[invoice?.company.phone, invoice?.company.email].filter(Boolean).join(' · ')}</span>{invoice?.company.taxCode && <span>MST: {invoice.company.taxCode}</span>}<span>{invoice?.company.website}</span></div><small>{invoice?.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN BÁN HÀNG'}</small></div>
      <div className="sales-details-head">
        <div><span className="eyebrow accent">{invoice?.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN BÁN HÀNG'}</span><h2>{invoice?.number ?? 'Đang tải…'}</h2>{invoice && <p>{dateTime.format(new Date(invoice.invoiceDateUtc))} · {invoice.customerName}</p>}</div>
        <div className="sales-details-actions">{invoice && onEdit && <button type="button" className="secondary-button no-print" disabled={workflowMutation.isPending} onClick={onEdit}>Chỉnh sửa phiếu</button>}{invoice?.type !== 'Repair' && <><button type="button" className="secondary-button no-print" onClick={() => printInvoice('a4')}><Printer size={17} /> In A4</button><button type="button" className="secondary-button no-print" onClick={() => printInvoice('bill')}><ReceiptText size={17} /> In bill 80mm</button></>}<button type="button" className="icon-button no-print" onClick={onClose} aria-label="Đóng"><X size={20} /></button></div>
      </div>

      {invoiceQuery.isError && <div className="form-alert">{invoiceQuery.error.message}</div>}
      {invoiceQuery.isLoading && <div className="sales-details-loading">Đang tải hóa đơn…</div>}
      {invoice && <>
        {invoice.type === 'Repair' && <RepairJourney machines={machines} onPrint={(machine, bill) => { setPrintMachineId(machine.id); printInvoice(bill ? 'bill' : 'a4') }} />}
        {invoice.type === 'Repair' && !invoice.repairWorkflowEnabled && <p className="sales-details-section">Phiếu đang dùng sổ thanh toán cũ. Chuyển bước cần Financial Core đã đối soát tiền cọc.</p>}
        {workflowMutation.isError && <div className="form-alert no-print">{workflowMutation.error.message}</div>}
        {invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered' && invoice.salesOrderStatus !== 'Cancelled' && invoice.salesOrderStatus !== 'Returned' && <section className="sales-details-section sales-workflow-panel no-print">
          <h3><PackageCheck size={18} /> Xử lý đơn bán hàng</h3>
          <p>Trạng thái nghiệp vụ và thanh toán được xử lý độc lập. Chỉ thao tác bàn giao mới xuất kho và ghi nhận doanh thu.</p>
          <div className="sales-workflow-actions">
            {invoice.salesOrderStatus === 'Draft' && <button type="button" className="secondary-button" disabled={workflowMutation.isPending} onClick={() => workflowMutation.mutate('confirm')}><CheckCircle2 size={16} /> Xác nhận đơn</button>}
            {(invoice.salesOrderStatus === 'Confirmed' || invoice.salesOrderStatus === 'AwaitingDelivery') && <button type="button" className="secondary-button" disabled={workflowMutation.isPending} onClick={() => workflowMutation.mutate('reserve')}><PackageCheck size={16} /> Giữ hàng</button>}
          </div>
          <label className="repair-reason-field"><span>Lý do hủy đơn</span><input value={cancelReason} onChange={(event) => setCancelReason(event.target.value)} placeholder="Bắt buộc; đơn đã thu tiền hoặc giao hàng không thể hủy tại đây" /></label>
          <div className="sales-workflow-actions"><button type="button" className="danger-button" disabled={workflowMutation.isPending || !cancelReason.trim()} onClick={() => window.confirm(`Hủy đơn ${invoice.number}? Hàng đang giữ sẽ được giải phóng.`) && workflowMutation.mutate('cancel')}><CircleX size={16} /> Hủy đơn chưa giao</button></div>
        </section>}
        {invoice.type === 'Sale' && invoice.salesOrderStatus === 'Delivered' && canReturnSale && <section className="sales-details-section sales-return-panel no-print">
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
        </section>}
        {invoice.type === 'Sale' && invoice.salesOrderStatus === 'Returned' && <section className="sales-details-section sales-returned-panel no-print"><CheckCircle2 size={20} /><div><h3>Đã trả hàng và đối soát</h3><p>{invoice.returnedAtUtc ? dateTime.format(new Date(invoice.returnedAtUtc)) : 'Đã hoàn tất'} · Đã hoàn {currency.format(invoice.refundedAmount)}</p></div></section>}
        {invoice.type === 'Repair' && invoice.repairWorkflowEnabled && !isRepairDelivered && invoiceRepairStatus !== 'Cancelled' && <section className="sales-details-section repair-workflow-panel no-print">
          <h3><Wrench size={18} /> Bước tiếp theo</h3>

          {(invoiceRepairStatus === 'Diagnosing' || invoiceRepairStatus === 'Quoted' || invoiceRepairStatus === 'AwaitingCustomerApproval') && <label className="repair-assessment-field"><span>Kết quả kiểm tra / phương án sửa chữa</span><textarea rows={3} value={repairAssessment} onChange={(event) => setRepairAssessment(event.target.value)} placeholder="Nhập kết quả kiểm tra, phương án xử lý hoặc nội dung báo giá…" /></label>}
          <details><summary>Thêm ghi chú</summary><label className="repair-reason-field"><span>Ghi chú chuyển trạng thái</span><input value={repairReason} onChange={(event) => setRepairReason(event.target.value)} placeholder="Không bắt buộc" /></label></details>
          <div className="sales-workflow-actions">
            {invoiceRepairStatus === 'Received' && <button type="button" className="primary-button" disabled={workflowMutation.isPending} onClick={() => workflowMutation.mutate('diagnoseRepair')}><Wrench size={16} /> Bắt đầu chẩn đoán</button>}
            {invoiceRepairStatus === 'Diagnosing' && <button type="button" className="primary-button" disabled={workflowMutation.isPending || !repairAssessment.trim()} onClick={() => workflowMutation.mutate('quoteRepair')}><ReceiptText size={16} /> Gửi báo giá</button>}
            {(invoiceRepairStatus === 'Quoted' || invoiceRepairStatus === 'AwaitingCustomerApproval') && <button type="button" className="primary-button" disabled={workflowMutation.isPending} onClick={() => workflowMutation.mutate('approveRepair')}><CheckCircle2 size={16} /> Khách đồng ý sửa</button>}
            {(invoiceRepairStatus === 'Repairing' || invoiceRepairStatus === 'InProgress' || invoiceRepairStatus === 'AwaitingParts' || invoiceRepairStatus === 'RepairCompleted') && <button type="button" className="primary-button" disabled={workflowMutation.isPending} onClick={() => workflowMutation.mutate('completeRepair')}><PackageCheck size={16} /> Hoàn tất · Chờ khách nhận</button>}
            {isRepairAwaitingPickup && <span className="repair-ready-note"><CheckCircle2 size={16} /> Máy đã sửa xong, có thể in bill và chờ khách nhận.</span>}
          </div>
          <details><summary>Hủy phiếu…</summary><label className="repair-reason-field"><span>Lý do hủy phiếu</span><input value={cancelReason} onChange={(event) => setCancelReason(event.target.value)} placeholder="Bắt buộc; phiếu đã thu tiền hoặc bàn giao không thể hủy tại đây" /></label>
          <div className="sales-workflow-actions"><button type="button" className="danger-button" disabled={workflowMutation.isPending || !cancelReason.trim()} onClick={() => window.confirm(`Hủy phiếu ${invoice.number}? Thao tác sẽ được ghi vào timeline.`) && workflowMutation.mutate('cancel')}><CircleX size={16} /> Hủy phiếu chưa bàn giao</button></div></details>
        </section>}
        {((outstanding > 0 && (invoice.type === 'Sale' || (invoice.type === 'Repair' && invoice.repairWorkflowEnabled && invoiceRepairStatus !== 'Cancelled'))) || (invoice.type === 'Repair' && invoice.repairWorkflowEnabled && isRepairAwaitingPickup)) && <section className="sales-details-section debt-collection-panel no-print">
          <h3><Banknote size={18} /> {invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered' ? 'Bàn giao và thu tiền' : invoice.type === 'Repair' && isRepairAwaitingPickup ? 'Thu tiền và trả máy' : isRepairDelivered ? 'Thu công nợ sửa chữa' : 'Nhận cọc / thu tiền sửa chữa'}</h3>
          <details open={invoice.type === 'Sale' || isRepairAwaitingPickup || isRepairDelivered}><summary>Thông tin thu tiền</summary>
          <div className="debt-collection-grid">
            <label><span>Số tiền nhận lần này</span><input type="number" min={0} max={outstanding} step={1000} value={collectionAmount} onChange={(event) => setCollectionAmount(Math.min(outstanding, Math.max(0, Number(event.target.value))))} /></label>
            <label><span>Phương thức</span><select value={collectionMethod} onChange={(event) => setCollectionMethod(event.target.value as PaymentMethod)}><option value="Cash">Tiền mặt</option><option value="BankTransfer">Chuyển khoản</option></select></label>
            {collectionMethod === 'BankTransfer' && <label><span>Tài khoản nhận tiền</span><select value={collectionAccountId} onChange={(event) => setCollectionAccountId(event.target.value)}><option value="">Chọn tài khoản…</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName}</option>)}</select></label>}
            <label><span>Ngày thực nhận</span><input type="datetime-local" value={collectionDate} onChange={(event) => setCollectionDate(event.target.value)} /></label>
          </div>
          {((invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered') || (invoice.type === 'Repair' && isRepairAwaitingPickup)) && collectionRemaining > 0 && <div className="delivery-debt-approval">
            <label><span>Hạn thanh toán phần còn lại</span><input type="datetime-local" value={debtDueDate} onChange={(event) => setDebtDueDate(event.target.value)} /></label>
            <label><span>Lý do giao hàng còn nợ</span><textarea rows={2} value={debtReason} onChange={(event) => setDebtReason(event.target.value)} placeholder="Bắt buộc có quyền phê duyệt công nợ" /></label>
          </div>}
          <div className="sales-workflow-actions">
            {invoice.type === 'Sale' && invoice.salesOrderStatus !== 'Delivered'
              ? <button type="button" className="primary-button" disabled={workflowMutation.isPending || (collectionMethod === 'BankTransfer' && collectionAmount > 0 && !collectionAccountId) || (collectionRemaining > 0 && (!debtDueDate || !debtReason.trim()))} onClick={() => workflowMutation.mutate('deliver')}><PackageCheck size={16} /> Bàn giao {collectionAmount > 0 ? 'và thu tiền' : ''}</button>
              : invoice.type === 'Repair' && isRepairAwaitingPickup
                ? <button type="button" className="primary-button" disabled={workflowMutation.isPending || (collectionMethod === 'BankTransfer' && collectionAmount > 0 && !collectionAccountId) || (collectionRemaining > 0 && (!debtDueDate || !debtReason.trim()))} onClick={() => workflowMutation.mutate('deliverRepair')}><PackageCheck size={16} /> Trả máy {collectionAmount > 0 ? 'và thu tiền' : ''}</button>
                : <button type="button" className="primary-button" disabled={workflowMutation.isPending || collectionAmount <= 0 || (collectionMethod === 'BankTransfer' && !collectionAccountId)} onClick={() => workflowMutation.mutate('collect')}><Banknote size={16} /> Ghi nhận thu tiền</button>}
          </div>
        </details></section>}
        <div className="sales-details-overview">
          <article><small>Khách hàng</small><strong>{invoice.customerName}</strong><span><Phone size={14} /> {invoice.customerPhone || 'Chưa có số điện thoại'}</span>{invoice.customerAddress && <span>{invoice.customerAddress}</span>}</article>
          <article><small>Nghiệp vụ</small><strong>{invoice.type === 'Sale' ? 'Bán sản phẩm' : 'Tiếp nhận sửa chữa'}</strong>{invoice.type === 'Sale' ? <StatusBadge tone={salesOrderStatusTone(invoice.salesOrderStatus)}>{salesOrderStatusLabel(invoice.salesOrderStatus)}</StatusBadge> : <StatusBadge tone={repairStatusTone(invoiceRepairStatus)}>{repairStatusLabel(invoiceRepairStatus)}</StatusBadge>}</article>
          <article><small>Tổng hóa đơn</small><strong className="details-total">{currency.format(invoice.totalAmount)}</strong><span>Đã thanh toán: {currency.format(invoice.paidAmount)}</span></article>
          <article className={outstanding > 0 || scheduledAmount > 0 ? 'has-debt' : ''}><small>{invoice.isInstallment ? 'Banking đã lên lịch' : 'Còn phải thu'}</small><strong>{currency.format(invoice.isInstallment ? scheduledAmount : outstanding)}</strong>{nextScheduledPayment && <span><CalendarClock size={14} /> Dự kiến {dateTime.format(new Date(nextScheduledPayment.paidAtUtc))}</span>}</article>
        </div>
        <details open={invoice.type !== 'Repair'}><summary>Chi tiết phiếu và lịch sử thanh toán</summary>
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
          <div className="details-totals"><div><span>Tạm tính</span><strong>{currency.format(invoice.subtotal)}</strong></div>{invoice.discounts.map((discount) => <div className="discount" key={discount.id || `${discount.source}-${discount.name}`}><span>{discount.source === 'Voucher' ? 'Voucher' : discount.source === 'Manual' ? 'Giảm nhập tay' : 'Khuyến mãi'} · {discount.name}</span><strong>− {currency.format(discount.amount)}</strong></div>)}<div className="grand"><span>Tổng cộng</span><strong>{currency.format(invoice.totalAmount)}</strong></div></div>
        </section>

        <section className="sales-details-section">
          <h3><CreditCard size={18} /> Lịch sử thanh toán</h3>
          <div className="payment-history">{invoice.payments.map((payment) => {
            return <article className={[payment.isScheduled ? 'is-scheduled' : '', payment.isRefund ? 'is-refund' : ''].filter(Boolean).join(' ')} key={payment.id}><span className="payment-method-icon">{payment.isRefund ? <RotateCcw size={17} /> : payment.method === 'Cash' ? <Banknote size={17} /> : <Building2 size={17} />}</span><div><strong>{payment.isRefund ? `Hoàn tiền qua ${payment.method === 'Cash' ? 'tiền mặt' : payment.paymentAccountName || 'chuyển khoản'}` : payment.isScheduled ? `Dự kiến về ${payment.paymentAccountName || 'tài khoản banking'}` : payment.method === 'Cash' ? 'Tiền mặt' : payment.paymentAccountName || 'Chuyển khoản'}</strong><small>{payment.isRefund ? 'Đã chi hoàn' : payment.isScheduled ? 'Sẽ ghi nhận khi đủ điều kiện' : 'Đã ghi nhận'} · {dateTime.format(new Date(payment.paidAtUtc))}</small></div><b>{payment.isRefund ? '− ' : ''}{currency.format(payment.amount)}</b></article>
          })}{invoice.payments.length === 0 && <p>Chưa phát sinh giao dịch thanh toán.</p>}</div>
        </section>

        {invoice.isInstallment && <section className="installment-detail"><CalendarClock size={18} /><div><strong>Khoản tiền góp đã tự động lên lịch</strong><p>{invoice.installmentProvider || 'Chưa ghi đơn vị'}{invoice.installmentReference ? ` · Hồ sơ ${invoice.installmentReference}` : ''}{invoice.installmentPaymentAccountName ? ` · Tiền góp về ${invoice.installmentPaymentAccountName}` : ''}{nextScheduledPayment ? ` · ${dateTime.format(new Date(nextScheduledPayment.paidAtUtc))}` : ''}</p></div><b>{currency.format(scheduledAmount)}</b></section>}
        </details>

      </>}
    </section>
  </div>
  {invoice && createPortal(invoice.type === 'Repair' && printMachine && (!autoPrintMode || machines.length === 1 || printMachineId)
    ? <RepairPrint invoice={invoice} machine={printMachine} mode={printMode} />
    : <InvoicePrintTemplate invoice={invoice} mode={printMode} />, document.body)}
  </>
}

function InvoicePrintTemplate({ invoice, mode }: { invoice: SalesInvoiceDetails; mode: 'a4' | 'bill' }) {
  const printedAt = formatPrintDateTime(new Date())
  const invoiceDate = formatPrintDate(new Date(invoice.invoiceDateUtc))
  const companyPhone = invoice.company.phone?.replace(/^hotline:\s*/i, '')
  const repairs = invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []
  const repairDocumentTitle = repairs.length > 0 && repairs.every(machine => machine.status === 'Delivered' || machine.status === 'Returned') ? 'HOÁ ĐƠN SỬA CHỮA' : 'PHIẾU TIẾP NHẬN'
  const repairServiceLines = repairs.flatMap((repair, repairIndex) => (repair.services ?? []).map((service, serviceIndex) => ({
    key: `repair-${repair.id || repairIndex}-${service.id}-${serviceIndex}`,
    productName: `${service.name}${service.notes ? ` — ${service.notes}` : ''} cho ${repair.deviceModel}`,
    unitName: 'Dịch vụ',
    warrantyPeriod: service.warrantyPeriod,
    quantity: 1,
    unitPrice: service.amount,
    lineTotal: service.amount,
  })))
  const nonRepairLines = invoice.lines
    .filter((line) => line.sku !== 'DICH-VU-SUA-CHUA')
    .map((line) => ({ ...line, key: line.id }))
  const printLines = invoice.type === 'Repair' && repairServiceLines.length > 0
    ? [...repairServiceLines, ...nonRepairLines]
    : invoice.lines.map((line) => ({ ...line, key: line.id }))

  return <article className={`invoice-print-template print-${mode}`} aria-hidden="true">
    <header className="print-invoice-header">
      <div className="print-company-block">
        {invoice.company.logoDataUrl && <img src={invoice.company.logoDataUrl} alt="Logo công ty" />}
        <div><h1>{invoice.company.name || 'MỸ THO LAPTOP'}</h1>{invoice.company.address && <p>{invoice.company.address}</p>}{companyPhone && <p>Hotline: {companyPhone}</p>}{invoice.company.taxCode && <p className="print-company-tax">MST: {invoice.company.taxCode}</p>}</div>
      </div>
      <div className="print-document-title"><h2>{invoice.type === 'Repair' ? repairDocumentTitle : 'HÓA ĐƠN'}</h2><div className="print-document-meta"><span><b>Số HĐ:</b> {invoice.number}</span><span><b>Ngày xuất:</b> {invoiceDate}</span></div></div>
    </header>

    <section className="print-customer-order">
      <div><h3>THÔNG TIN KHÁCH HÀNG</h3><p className="print-customer-line"><span><b>Khách hàng:</b> {invoice.customerName}</span><span><b>Điện thoại:</b> {invoice.customerPhone || '—'}</span></p>{invoice.customerAddress && <p className="print-customer-address"><b>Địa chỉ:</b> {invoice.customerAddress}</p>}</div>
      <div className="print-order-line"><h3>THÔNG TIN ĐƠN HÀNG</h3><p><b>Người lập:</b> {invoice.issuer.name}</p>{invoice.type === 'Repair' && invoice.expectedReturnAtUtc && <p><b>Dự kiến trả:</b> {formatPrintDate(new Date(invoice.expectedReturnAtUtc))}</p>}</div>
    </section>

    {repairs.length > 0 && <section className="print-repair-info">{repairs.map((repair, index) => <div key={repair.id || `${repair.deviceModel}-${index}`}><p><b>Máy {index + 1}:</b> {repair.deviceModel}</p><RepairDates machine={repair} /><p className="print-repair-meta"><span><b>Phụ kiện nhận kèm:</b> {repair.accessories || '—'}</span><span><b>Tình trạng:</b> {repair.deviceCondition || '—'}</span></p><p><b>Dịch vụ:</b> {repair.services?.length ? repair.services.map((service) => `${service.name}${service.notes ? ` — ${service.notes}` : ''} · ${formatWarrantyLabel(service.warrantyPeriod)} (${formatPrintMoney(service.amount)} đ)`).join(', ') : repair.serviceTypes?.map((item) => item.name).join(', ') || '—'}</p></div>)}</section>}

    {invoice.printNotes && <section className="print-invoice-note"><b>Ghi chú:</b> <span>{invoice.printNotes}</span></section>}

    <table className="print-lines-table">
      <thead><tr><th>STT</th><th>HÀNG HÓA / DỊCH VỤ</th><th>SL</th><th>ĐƠN GIÁ</th><th>THÀNH TIỀN</th></tr></thead>
      <tbody>
        {printLines.map((line, index) => <tr key={line.key}><td>{index + 1}</td><td>{line.productName}<small>{line.unitName}{line.warrantyPeriod ? ` · ${formatWarrantyLabel(line.warrantyPeriod)}` : ''}</small></td><td>{line.quantity.toLocaleString('vi-VN')}</td><td>{formatPrintMoney(line.unitPrice)}</td><td>{formatPrintMoney(line.lineTotal)}</td></tr>)}
        {invoice.discounts.map((discount, index) => <tr className="print-discount-row" key={discount.id || `${discount.source}-${index}`}><td>{printLines.length + index + 1}</td><td>{discount.source === 'Voucher' ? `Voucher ${discount.code || ''} — ${discount.name}` : discount.name}</td><td>1</td><td>−{formatPrintMoney(discount.amount)}</td><td>−{formatPrintMoney(discount.amount)}</td></tr>)}
      </tbody>
    </table>

    <section className="print-payment-summary">
      <h3>THÔNG TIN THANH TOÁN</h3>
      <dl><div><dt>Tổng tiền hàng hóa:</dt><dd>{formatPrintMoney(invoice.subtotal)} đ</dd></div><div><dt>Tiền chiết khấu:</dt><dd>{formatPrintMoney(invoice.discountAmount)} đ</dd></div><div className="print-total"><dt>Thanh toán:</dt><dd>{formatPrintMoney(invoice.totalAmount)} đ</dd></div>{invoice.outstandingAmount > 0 && <div><dt>Còn phải thu:</dt><dd>{formatPrintMoney(invoice.outstandingAmount)} đ</dd></div>}</dl>
    </section>

    <p className="print-amount-words">SỐ TIỀN (BẰNG CHỮ): {numberToVietnamese(invoice.totalAmount).toUpperCase()}.</p>
    <section className="print-signatures"><div><b>Khách hàng</b><span>Ký, họ tên</span></div><div><b>Thủ kho</b><span>Ký, họ tên</span></div><div><b>Triển khai</b><span>Ký, họ tên</span></div><div><b>Người bán hàng</b><span>Ký, họ tên</span></div></section>
    <footer>Hệ thống phần mềm MTL TECHNOLOGY — Ngày in: {printedAt}</footer>
  </article>
}

function formatPrintMoney(value: number) {
  return Math.round(value).toLocaleString('vi-VN')
}

function formatWarrantyLabel(value?: string) {
  if (!value) return 'Bảo hành —'
  return value === 'Không BH' ? value : `Bảo hành ${value}`
}

function formatPrintDateTime(value: Date) {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${pad(value.getDate())}/${pad(value.getMonth() + 1)}/${value.getFullYear()} ${pad(value.getHours())}:${pad(value.getMinutes())}`
}

function formatPrintDate(value: Date) {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${pad(value.getDate())}/${pad(value.getMonth() + 1)}/${value.getFullYear()}`
}

function numberToVietnamese(value: number) {
  const number = Math.max(0, Math.round(value))
  if (number === 0) return 'Không đồng chẵn'
  const scale = ['', 'nghìn', 'triệu', 'tỷ', 'nghìn tỷ', 'triệu tỷ']
  const groups: number[] = []
  let remaining = number
  while (remaining > 0) {
    groups.push(remaining % 1000)
    remaining = Math.floor(remaining / 1000)
  }
  const words: string[] = []
  for (let index = groups.length - 1; index >= 0; index -= 1) {
    const group = groups[index] ?? 0
    if (group === 0) continue
    words.push(readThreeDigits(group, index < groups.length - 1 && group < 100))
    const scaleName = scale[index]
    if (scaleName) words.push(scaleName)
  }
  return `${words.join(' ').replace(/\s+/g, ' ').trim()} đồng chẵn`.replace(/^./, (letter) => letter.toUpperCase())
}

function readThreeDigits(value: number, full: boolean) {
  const digits = ['không', 'một', 'hai', 'ba', 'bốn', 'năm', 'sáu', 'bảy', 'tám', 'chín']
  const digit = (index: number) => digits[index] ?? ''
  const hundred = Math.floor(value / 100)
  const ten = Math.floor((value % 100) / 10)
  const unit = value % 10
  const words: string[] = []
  if (hundred > 0 || full) words.push(`${digit(hundred)} trăm`)
  if (ten > 1) {
    words.push(`${digit(ten)} mươi`)
    if (unit === 1) words.push('mốt')
    else if (unit === 5) words.push('lăm')
    else if (unit > 0) words.push(digit(unit))
  } else if (ten === 1) {
    words.push('mười')
    if (unit === 5) words.push('lăm')
    else if (unit > 0) words.push(digit(unit))
  } else if (unit > 0) {
    if (hundred > 0 || full) words.push('lẻ')
    words.push(digit(unit))
  }
  return words.join(' ')
}

function repairStatusLabel(status?: RepairStatus) {
  if (status === 'Received') return 'Đã tiếp nhận'
  if (status === 'Diagnosing') return 'Đang chẩn đoán'
  if (status === 'Quoted' || status === 'AwaitingCustomerApproval') return 'Chờ khách duyệt báo giá'
  if (status === 'Repairing' || status === 'InProgress') return 'Đang sửa chữa'
  if (status === 'AwaitingParts') return 'Chờ linh kiện'
  if (status === 'RepairCompleted' || status === 'AwaitingPickup' || status === 'ReadyForReturn') return 'Sửa xong · Chờ khách nhận'
  if (status === 'Delivered' || status === 'Returned') return 'Đã trả máy'
  if (status === 'Cancelled') return 'Đã hủy'
  return 'Chưa xác định'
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

