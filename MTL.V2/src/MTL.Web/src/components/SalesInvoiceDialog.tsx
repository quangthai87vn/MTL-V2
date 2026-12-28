import { AttachPhone, LaterChoice } from './BillContact'
import { PhonePhoto } from './PhonePhoto'
import { InvoiceCollection } from './InvoiceCollection'
import {customerSearch} from '../lib/customerSearch'
import { composeRepairNote, manualRepairNote, repairSummary } from '../lib/repairNotes'
import { SaleWizard } from '../mobile/SaleWizard'
import { SalePayment } from '../mobile/SalePayment'
import { salePermissions } from '../mobile/invoiceAction'
import { needsSaleDebtApproval, settlementFor } from '../mobile/saleDraft'
import { pickupNow, pickupUtc, receiptError, useCanBackdateReceipt } from '../lib/pickupTime'
import { IntakeHistory } from '../mobile/layout'
import { accessoryFields, accessoryText, requestText, savedPhotos } from '../mobile/intakeDraft'
import { useVoice } from './useVoice'
import { RepairIntake } from '../mobile/RepairIntake'
import { StoreChoices, type PrintMode } from './StorePrint'
import { SaleScanner } from './SaleScanner'
import { useDebouncedSearch } from '../lib/useDebouncedSearch'
import { PaymentHistory } from './PaymentHistory'
import { RepairModelHistory } from './RepairModelHistory'
import { useRepairHistory } from './useRepairHistory'
import {AdminRevision} from './AdminRevision'
import { awaitsPickup } from '../lib/invoiceStatus'
import { MoneyInput } from './InvoiceMoneyInput'
import { InvoiceTabs } from './InvoiceTabs'
import { SalesInvoiceDetailsDialog } from './SalesInvoiceDetailsDialog'
import {
  Banknote,
  CalendarDays,
  CheckCircle2,
  ChevronDown,
  ClipboardPenLine,
  Clock3,
  CreditCard,
  History,
  PackagePlus,
  Percent,
  Phone,
  Plus,
  Printer,
  ReceiptText,
  Save,
  Search,
  Trash2,
  UserRoundCog,
  Wrench,
  X,
} from 'lucide-react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useContext, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import {inherited} from '../lib/customerCache'
import {localPhone} from '../lib/customerProfile'
import { CustomerEditorDialog,CustomerCard } from './CustomerEditorDialog'
import { useAuth } from '../auth/AuthProvider'
import { api } from '../lib/api'
import type { Customer, CustomerDetails, CustomerLookup, InstallmentProvider, InvoiceSettings, PaymentAccount, PaymentMethod, Product, Promotion, RepairStatus, SalesDiscountSource, SalesInvoiceDetails, SalesInvoiceType, SalesOrderStatus, SalesSettlementMode, ServiceType, VoucherValidation } from '../types'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })

const warrantyOptions = ['Không BH', '1 tuần', '1 tháng', '3 tháng', '6 tháng', '12 tháng', '18 tháng', '24 tháng', '36 tháng']
const unitOptions = ['Cái', 'Chiếc', 'Bộ', 'Máy', 'Dịch vụ']

export type CartLine = {
  product?: Product
  reserved?: boolean
  lineId?: string
  serialText?: string
  notes?: string
  key: string
  productId?: string
  sku: string
  name: string
  quantity: number
  unitName: string
  warrantyPeriod: string
  unitPrice: number
  discountAmount: number
  serviceTypeId: string
}

export type RepairDeviceDraft = {
  key: string
  id?: string
  deviceModel: string
  serialNumber: string
  accessoryChoices?: string
  issues?: string
  accessories: string
  deviceCondition: string
  customerRequest: string
  services: { serviceTypeId: string; notes: string; warrantyPeriod: string; amount: number; pending?:boolean }[]
}

type PaymentMode = 'Cash' | 'BankTransfer' | 'Mixed'

export type PaymentDraft = {
  key: string
  method: PaymentMethod
  paymentAccountId: string
  amount: number
  reference: string
  notes: string
}

export type DiscountDraft = {
  key: string
  source: SalesDiscountSource
  promotionId?: string
  voucherCode?: string
  name: string
  amount: number
}

const newPayment = (method: PaymentMethod = 'Cash'): PaymentDraft => ({ key: crypto.randomUUID(), method, paymentAccountId: '', amount: 0, reference: '', notes: '' })
const newRepairDevice = (): RepairDeviceDraft => ({ key: crypto.randomUUID(), deviceModel: '', serialNumber: '', accessories: '', deviceCondition: '', customerRequest: '', services: [] })

export function SalesInvoiceDialog(props: Omit<Parameters<typeof InvoiceEditor>[0], 'startNew'>) {
  const [next, restart] = useState(0)
  return <InvoiceEditor key={next} {...props} {...(next ? {invoiceId:undefined,copyFrom:undefined,preset:undefined,initialType:'Sale' as const} : {})}
    startNew={() => restart(n => n+1)}/>
}

function InvoiceEditor({ voice, startNew, preset, onPickup, copyFrom, showActions = false, deleting = false, onDelete, deleteError, initialType = 'Sale', onOverview, onPrint, invoiceId, onClose, onCreated }: { voice?: string; startNew: () => void; preset?: CustomerLookup; copyFrom?: string; showActions?: boolean; deleting?: boolean; onDelete?: (invoice: SalesInvoiceDetails) => void; deleteError?: string; initialType?: SalesInvoiceType; onPickup?: (row:SalesInvoiceDetails)=>void; onOverview?: (row?:SalesInvoiceDetails) => void; onPrint?: () => void; invoiceId?: string; onClose: () => void; onCreated: (id: string, printMode?: PrintMode, type?: SalesInvoiceType, intakeAction?: 'view' | 'close') => void }) {
  const { user, hasPermission } = useAuth()
  const canBackdate = useCanBackdateReceipt()
  const access = salePermissions(user?.roles ?? [], hasPermission)
  const parentIntake = useContext(IntakeHistory)
  const enableVoice=!invoiceId && !copyFrom && initialType==='Repair' && hasPermission('customers.read') && !preset
  const voiceFeatures=useVoice(enableVoice)
  const creatingIntake = !invoiceId && !copyFrom && initialType === 'Repair'
  const [hydrated, setHydrated] = useState('')
  const [revision,showRevision]=useState(false)
  const administrator = user?.roles.includes('Administrator') ?? false
  const client = useQueryClient()
  const [progressBusy, setProgressBusy] = useState(false)
  const [actionsOpen, setActionsOpen] = useState(showActions)
  const actionPanel = useRef<HTMLDivElement>(null)
  const dirty = useRef(false)
  function toggleActions() {
    if (!actionsOpen && dirty.current) {
      window.alert('Hãy lưu thay đổi hoặc mở lại phiếu trước khi hủy hay xóa.')
      return
    }
    setActionsOpen(!actionsOpen)
  }
  function showProgress() {
    if (!dirty.current || window.confirm('Bỏ thay đổi chưa lưu và mở tiến độ phiếu?')) onOverview?.(invoiceQuery.data)
  }
  const editToken = useRef<string | undefined>(undefined)
  const [savedMessage,setSavedMessage]=useState('')
  const hydratedInvoiceId = useRef<string | null>(null)
  const paymentDueCustomized = useRef(false)
  const editorForm = useRef<HTMLFormElement | null>(null)
  const checkout=useRef<HTMLDialogElement>(null)
  const [checkoutPrint,setCheckoutPrint]=useState<PrintMode>()
  const pendingPrintMode = useRef<PrintMode | undefined>(undefined)
  const lastSaleRequest = useRef<ReturnType<typeof buildRequest> | undefined>(undefined)
  const requestIdentity = useRef<{ fingerprint: string; key: string } | undefined>(undefined)
  const [invoiceType, setInvoiceType] = useState<SalesInvoiceType>(initialType)
  const [customerName, setCustomerName] = useState(preset?.fullName ?? '')
  const [customerPhone, setCustomerPhone] = useState(preset?.phone ?? '')
  const [customerEmail, setCustomerEmail] = useState(preset?.email ?? '')
  const [customerAddress, setCustomerAddress] = useState(preset?.address ?? '')
  const [customerNotes, setCustomerNotes] = useState(preset?.notes ?? '')
  const [savedProfile,rememberProfile]=useState<CustomerDetails>()
  const [customerHistory, setCustomerHistory] = useState<CustomerLookup | null>(preset ?? null)
  const [customerId, setCustomerId] = useState<string | undefined>(preset?.id)
  const [deferContact, defer] = useState(false)
  const [showCustomerEditor, setShowCustomerEditor] = useState(false)
  const [customerSuggestionOpen, setCustomerSuggestionOpen] = useState(false)
  const [invoiceDate, setInvoiceDate] = useState(toDateTimeLocal(new Date()))
  const [expectedReturnAt, setExpectedReturnAt] = useState('')
  const [productSearch, setProductSearch] = useState('')
  const [cart, setCart] = useState<CartLine[]>([])
  const [showManualLine, setShowManualLine] = useState(false)
  const [manualLineName, setManualLineName] = useState('')
  const [manualLineUnit, setManualLineUnit] = useState('Dịch vụ')
  const [manualLineWarranty, setManualLineWarranty] = useState('3 tháng')
  const [manualLinePrice, setManualLinePrice] = useState(0)
  const [promotionId, setPromotionId] = useState('')
  const [voucherCode, setVoucherCode] = useState('')
  const [showManualDiscount, setShowManualDiscount] = useState(false)
  const [manualDiscountName, setManualDiscountName] = useState('')
  const [manualDiscountAmount, setManualDiscountAmount] = useState(0)
  const [discounts, setDiscounts] = useState<DiscountDraft[]>([])
  const [payments, setPayments] = useState<PaymentDraft[]>([newPayment()])
  const [paymentReceivedAt, setPaymentReceivedAt] = useState(()=>pickupNow())
  const [paymentMode, setPaymentMode] = useState<PaymentMode>('Cash')
  const [salesOrderStatus, setSalesOrderStatus] = useState<SalesOrderStatus>('Delivered')
  const [settlementMode, setSettlementMode] = useState<SalesSettlementMode>(initialType === 'Repair' ? 'PayLater' : 'FullPayment')
  const [receiptAmount, setReceiptAmount] = useState(0)
  const [reserveInventory, setReserveInventory] = useState(false)
  const [deliveryDebtReason, setDeliveryDebtReason] = useState('')
  const [isInstallment, setIsInstallment] = useState(false)
  const [installmentProvider, setInstallmentProvider] = useState('')
  const [installmentReference, setInstallmentReference] = useState('')
  const [installmentPaymentAccountId, setInstallmentPaymentAccountId] = useState('')
  const [paymentDueDate, setPaymentDueDate] = useState('')
  const [notes, setNotes] = useState('')
  const [printNotes, setPrintNotes] = useState('')
  const [validationError, setValidationError] = useState('')
  const [ordersFor, setOrdersFor] = useState('')
  const [showPrintChooser, setShowPrintChooser] = useState(false)

  const [repairDevices, setRepairDevices] = useState<RepairDeviceDraft[]>([newRepairDevice()])
  const [initialStatus, setRepairStatus] = useState<RepairStatus>('Received')
  const typedPhone = localPhone(customerPhone)
  const settledPhone = useDebouncedSearch(typedPhone)

  const sourceId = invoiceId || copyFrom
  const sourceQuery = useQuery({
    queryKey: [invoiceId ? 'mobile-editor' : 'sales-invoice', sourceId],
    queryFn: () => api.get<SalesInvoiceDetails>('/api/sales/' + sourceId), enabled: Boolean(sourceId),
    gcTime:0, retry:false, refetchOnWindowFocus:false, refetchOnReconnect:false,
  })
  const invoiceQuery = copyFrom ? {...sourceQuery,data:undefined} : sourceQuery
  const saved = copyFrom ? undefined : sourceQuery.data
  const repairStatus = copyFrom ? initialStatus : saved?.repairStatus ?? initialStatus
  const savedMachines = saved?.repairs?.length
    ? saved.repairs
    : saved?.repair ? [saved.repair] : []
  const deliveredIds = new Set(savedMachines
    .filter(machine => machine.deliveredAtUtc || ['Delivered', 'Returned'].includes(machine.status))
    .map(machine => machine.id))
  const allHandedOver = (saved?.type ?? invoiceType) === 'Repair' && (savedMachines.length
    ? savedMachines.every(machine => deliveredIds.has(machine.id))
    : ['Delivered', 'Returned'].includes(repairStatus))
  const repairLocked = allHandedOver || ((saved?.type ?? invoiceType) === 'Repair' && repairStatus === 'Cancelled')
  // Legacy writers keep their existing endpoint contract, regardless of viewport.
  const saleWizard = (sourceId ? sourceQuery.data?.type : initialType) === 'Sale' && saved?.saleWizardEnabled !== false
  const editingSale = saleWizard && !!invoiceId
  const editingIntake = !!invoiceId && !copyFrom && saved?.type === 'Repair' && saved.repairWorkflowEnabled
  const intake = creatingIntake || editingIntake
  const slots = useQuery({
    queryKey: ['intake-photos', invoiceId], enabled: editingIntake, gcTime:0, retry:false,
    refetchOnWindowFocus:false, refetchOnReconnect:false,
    queryFn: ({signal}) => api.get<{machineId:string; slot:number}[]>('/api/sales/' + invoiceId + '/intake-photos', signal),
  })
  const posted = !!invoiceId && !!saved && (saved.type === 'Sale'
    ? (editingSale && (!!saved.inventoryPostedAtUtc || !!saved.revenueRecognizedAtUtc || saved.paidAmount > 0 ||
        saved.isInstallment || ['Returned','Cancelled'].includes(saved.salesOrderStatus ?? ''))) || saved.salesOrderStatus === 'Delivered' || (administrator && (saved.paidAmount>0 || ['Cancelled','Returned'].includes(saved.salesOrderStatus??'')))
    : administrator || (allHandedOver && repairStatus !== 'Cancelled'))
  const adjusting = posted && administrator
  const notesOnly = posted && !administrator
  const locked = (repairLocked && !posted) || (notesOnly && !hasPermission('sales.manage'))
  const fieldsLocked = locked || notesOnly
  const autoRepairNote = (saved?.type ?? invoiceType) === 'Repair' && !fieldsLocked && (!invoiceId || savedMachines.length > 0)
  const pickupReady = invoiceType === 'Repair' && !repairLocked && awaitsPickup(repairStatus) && !!onPickup
  function pickupFromEditor() {
    if (dirty.current) { window.alert('Vui lòng lưu thay đổi trên phiếu trước khi trả máy.'); return }
    if (invoiceQuery.data) onPickup?.(invoiceQuery.data)
  }
  const actionAvailable = !notesOnly && invoiceId && invoiceQuery.data && (invoiceType === 'Sale' ||
    (invoiceQuery.data.repairWorkflowEnabled && !repairLocked && repairStatus !== 'Stopped'))
  const reviewing = Boolean(actionAvailable && actionsOpen)
  useEffect(() => {
    if (!reviewing) return
    const frame = requestAnimationFrame(() => {
      const toggle = actionPanel.current?.querySelector<HTMLButtonElement>('.invoice-action-toggle')
      toggle?.focus({ preventScroll: true })
      toggle?.scrollIntoView({ block: 'center' })
    })
    return () => cancelAnimationFrame(frame)
  }, [reviewing, invoiceType])
  const accountsQuery = useQuery({ queryKey: ['sales-payment-accounts'], queryFn: () => api.get<PaymentAccount[]>('/api/sales/payment-accounts') })
  const installmentProvidersQuery = useQuery({ queryKey: ['sales-installment-providers'], queryFn: () => api.get<InstallmentProvider[]>('/api/sales/installment-providers') })
  const promotionsQuery = useQuery({ queryKey: ['sales-promotions'], queryFn: () => api.get<Promotion[]>('/api/sales/promotions') })
  const serviceTypesQuery = useQuery({ queryKey: ['sales-service-types'], queryFn: () => api.get<ServiceType[]>('/api/sales/service-types') })
  const invoiceSettingsQuery = useQuery({ queryKey: ['invoice-settings'], queryFn: () => api.get<InvoiceSettings>('/api/settings/invoice') })
  const settledProduct = useDebouncedSearch(productSearch.trim())
  const waitingForProduct = settledProduct !== productSearch.trim()
  const productQuery = useQuery({
    queryKey: ['sales-product-search', settledProduct],
    queryFn: ({ signal }) => api.get<{ items: Product[] }>(`/api/products?search=${encodeURIComponent(settledProduct)}&stock=in_stock&status=Active&pageSize=12`, signal),
    enabled: !waitingForProduct && settledProduct.length >= 2,
  })
  const customerSuggestionsQuery = useQuery({
    queryKey: ['sales-customer-suggestions', typedPhone],
    queryFn: ({ signal }) => customerSearch(typedPhone,signal),
    enabled: typedPhone === settledPhone && customerSuggestionOpen && typedPhone.length >= 3 && !customerHistory,
  })
  const savedCustomerHistoryQuery = useQuery({
    queryKey: ['sales-customer-history', customerId, typedPhone],
    queryFn: () => api.post<CustomerLookup>('/api/customers/lookup',{phone:typedPhone,customerId}),
    enabled: Boolean(invoiceId && customerId && typedPhone.length >= 8 && !customerHistory),
    retry: false,
  })
  const selectedCustomerHistory = customerHistory ?? savedCustomerHistoryQuery.data ?? null
  const historyCustomerId = invoiceType === 'Repair' && !repairLocked && !fieldsLocked &&
    hasPermission('customers.read') && hasPermission('sales.read') && (editingIntake || repairDevices.some(device => !device.id))
    ? customerId : undefined
  const repairHistory = useRepairHistory(historyCustomerId, invoiceId)

  const latestLookup=useRef('')
  useEffect(()=>{latestLookup.current=normalizePhone(customerPhone)},[customerPhone])
  const lookupMutation = useMutation({
    mutationFn: ({ phone, selectedCustomerId }: { phone: string; selectedCustomerId?: string }) => api.post<CustomerLookup>('/api/customers/lookup',{phone,customerId:selectedCustomerId}),
    onSuccess: (customer,params) => {
      if(normalizePhone(params.phone)!==latestLookup.current)return
      setCustomerId(customer.id)
      setCustomerHistory(customer)
      setCustomerName(customer.fullName)
      setCustomerPhone(customer.phone ?? customerPhone)
      setCustomerEmail(customer.email ?? '')
      setCustomerAddress(customer.address ?? '')
      setCustomerNotes(customer.notes ?? '')
      setCustomerSuggestionOpen(false)
    },
    onError: (error) => {
      setCustomerHistory(null)
      setCustomerSuggestionOpen(true)
      setValidationError(error.message)
    },
  })

  /* eslint-disable react-hooks/set-state-in-effect -- hydrate the multi-section invoice editor from the selected record */
  useEffect(() => {
    const invoice = sourceQuery.data
    if (!invoice || invoiceSettingsQuery.isLoading || hydratedInvoiceId.current === invoice.id) return
    hydratedInvoiceId.current = invoice.id
    setHydrated(invoice.id)
    editToken.current = invoice.concurrencyToken
    const retainLines = !copyFrom && (saleWizard || invoice.type === 'Repair' || invoice.salesOrderStatus === 'Delivered')
    setInvoiceType(invoice.type)
    defer(!copyFrom && !invoice.customerPhone?.trim() && !invoice.customerId)
    setCustomerId(invoice.customerId)
    setCustomerName(invoice.customerName)
    setCustomerPhone(invoice.customerPhone ?? '')
    setCustomerEmail(invoice.customerEmail ?? '')
    setCustomerAddress(invoice.customerAddress ?? '')
    if (!copyFrom) setInvoiceDate(toDateTimeLocal(new Date(invoice.invoiceDateUtc)))
    setCart(invoice.lines.filter((line) => invoice.type !== 'Repair' || line.sku !== 'DICH-VU-SUA-CHUA').map((line) => ({
      key: saleWizard && copyFrom ? crypto.randomUUID() : line.id,
      reserved: editingSale && line.reserved,
      serialText: retainLines ? line.serialNumbers?.join(', ') : undefined,
      lineId: retainLines ? line.id : undefined,
      notes: retainLines ? line.notes : undefined,
      productId: line.productId,
      sku: line.sku,
      name: line.productName,
      quantity: line.quantity,
      unitName: line.unitName,
      warrantyPeriod: editingIntake || saleWizard ? line.warrantyPeriod ?? '' : line.warrantyPeriod || '3 tháng',
      unitPrice: line.unitPrice,
      discountAmount: line.discountAmount,
      serviceTypeId: invoice.serviceTypes?.find((item) => item.code === detectProductServiceTypeCode(line.productName))?.id ?? '',
    })))
    if (copyFrom) {
      setSettlementMode('PayLater')
      setSalesOrderStatus('Draft')
      setDiscounts([])
      setPayments([newPayment()])
      setRepairDevices((invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []).map(repair => ({
        ...newRepairDevice(), deviceModel:repair.deviceModel,
        services:(repair.services || []).map(service=>({serviceTypeId:service.id, notes:'', warrantyPeriod:service.warrantyPeriod || '3 tháng', amount:service.amount}))
      })))
      return
    }
    setDiscounts((invoice.discounts ?? []).map((discount) => ({
      key: discount.id || crypto.randomUUID(),
      source: discount.source,
      promotionId: discount.promotionId,
      voucherCode: discount.code,
      name: discount.name,
      amount: discount.amount,
    })))
    const immediatePayments = invoice.payments.filter((payment) => !payment.isScheduled)
    setPayments([newPayment()])
    const latestActualPayment = [...immediatePayments].sort((left, right) => right.paidAtUtc.localeCompare(left.paidAtUtc))[0]
    setPaymentReceivedAt(invoice.paidAmount >= invoice.totalAmount && latestActualPayment
      ? new Date(Date.parse(latestActualPayment.paidAtUtc) + 7 * 3600000).toISOString().slice(0,16)
      : pickupNow())
    setPaymentMode('Cash')
    setSalesOrderStatus(invoice.salesOrderStatus ?? 'Delivered')
    setSettlementMode(invoice.type === 'Repair' ? 'PayLater' : invoice.paymentStatus === 'Paid'
      ? 'FullPayment'
      : invoice.paymentStatus === 'PartiallyPaid' ? 'PartialPayment' : 'PayLater')
    setReceiptAmount(0)
    if (editingSale) setSettlementMode('PayLater')
    setReserveInventory(editingSale && invoice.lines.some(l => l.reserved))
    setDeliveryDebtReason(invoice.deliveryDebtReason ?? '')
    setIsInstallment(invoice.isInstallment)
    setInstallmentProvider(invoice.installmentProvider ?? '')
    setInstallmentReference(invoice.installmentReference ?? '')
    setInstallmentPaymentAccountId(invoice.installmentPaymentAccountId ?? '')
    setPaymentDueDate(invoice.paymentDueDateUtc ? toDateTimeLocal(new Date(invoice.paymentDueDateUtc)) : '')
    paymentDueCustomized.current = Boolean(invoice.paymentDueDateUtc)
    const hydratedRepairs = invoice.repairs?.length ? invoice.repairs : invoice.repair ? [invoice.repair] : []
    if (invoice.type === 'Repair') {
      setNotes(autoRepairNote ? manualRepairNote(invoice.notes, hydratedRepairs, invoice.lines) : invoice.notes ?? '')
    } else {
      const automatic = !editingSale && !administrator && invoice.salesOrderStatus !== 'Delivered' && isAutomaticSaleNote(invoice.notes, invoice.lines)
      setNotes(automatic ? '' : invoice.notes ?? '')
    }
    setPrintNotes(invoice.printNotes ?? '')
    setRepairStatus(normalizeProcessingStatus(invoice.repairStatus ?? hydratedRepairs[0]?.status))
    setExpectedReturnAt(invoice.expectedReturnAtUtc
      ? toDateTimeLocal(new Date(invoice.expectedReturnAtUtc))
      : !editingIntake && hydratedRepairs[0]?.expectedReturnAtUtc
        ? toDateTimeLocal(new Date(hydratedRepairs[0].expectedReturnAtUtc))
        : editingIntake ? '' : addDaysToLocalDateTime(toDateTimeLocal(new Date(invoice.invoiceDateUtc)), invoiceSettingsQuery.data?.defaultRepairTurnaroundDays ?? 5))
    setRepairDevices(hydratedRepairs.length ? hydratedRepairs.map((repair) => ({
      key: repair.id || crypto.randomUUID(),
      id: repair.id,
      deviceModel: repair.deviceModel,
      serialNumber: repair.serialNumber ?? '',
      ...(editingIntake ? accessoryFields(repair.accessories ?? '') : {accessories:repair.accessories ?? ''}),
      deviceCondition: repair.deviceCondition ?? '',
      customerRequest: repair.customerRequest ?? '',
      services: repair.services?.length
        ? repair.services.map((service) => ({ serviceTypeId: service.id, notes: service.notes ?? '', warrantyPeriod: service.warrantyPeriod || '3 tháng', amount: service.amount }))
        : (repair.serviceTypes ?? []).map((service, index) => ({ serviceTypeId: service.id, notes: '', warrantyPeriod: '3 tháng', amount: index === 0 ? repair.estimatedCost : 0 })),
    })) : [newRepairDevice()])
  }, [sourceQuery.data, invoiceSettingsQuery.data, invoiceSettingsQuery.isLoading, copyFrom, administrator, editingIntake, editingSale, saleWizard, autoRepairNote])

  useEffect(() => {
    if (!invoiceSettingsQuery.data || invoiceId) return
    setExpectedReturnAt((current) => current || addDaysToLocalDateTime(invoiceDate, invoiceSettingsQuery.data.defaultRepairTurnaroundDays))
  }, [invoiceDate, invoiceId, invoiceSettingsQuery.data])
  /* eslint-enable react-hooks/set-state-in-effect */

  const saleSubtotal = useMemo(() => cart.reduce((sum, line) => sum + line.quantity * line.unitPrice - line.discountAmount, 0), [cart])
  const repairSubtotal = useMemo(() => repairDevices.reduce((sum, device) => sum + device.services.reduce((deviceSum, service) => deviceSum + service.amount, 0), 0), [repairDevices])
  const subtotal = invoiceType === 'Repair' ? repairSubtotal + saleSubtotal : saleSubtotal
  const selectedPromotion = promotionsQuery.data?.find((item) => item.id === promotionId)
  const resolvedDiscounts = useMemo(() => discounts.map((discount) => {
    if ((posted || editingIntake || editingSale) && saved?.subtotal === subtotal && saved.discounts.some(item => item.id === discount.key)) return discount
    if (discount.source !== 'Promotion' || !discount.promotionId) return discount
    const promotion = promotionsQuery.data?.find((item) => item.id === discount.promotionId)
    if (!promotion) return discount
    const amount = promotion.isActive && subtotal >= promotion.minimumOrderAmount
      ? calculateDiscount(promotion.discountType, promotion.value, promotion.maximumDiscountAmount, subtotal)
      : 0
    return { ...discount, amount }
  }), [discounts, promotionsQuery.data, subtotal, posted, saved, editingIntake, editingSale])
  const promotionDiscount = Math.min(subtotal, resolvedDiscounts.filter((item) => item.source !== 'Voucher').reduce((sum, item) => sum + item.amount, 0))
  const voucherDiscount = Math.min(subtotal - promotionDiscount, resolvedDiscounts.filter((item) => item.source === 'Voucher').reduce((sum, item) => sum + item.amount, 0))
  const savedDiscounts = (editingIntake || editingSale) && saved && saved.discounts.length === discounts.length &&
    saved.discounts.every(d => discounts.some(row => row.key === d.id))
  const unchangedPrice = savedDiscounts && saved?.subtotal === subtotal
  const reduction = savedDiscounts && !discounts.length ? saved!.discountAmount : promotionDiscount + voucherDiscount
  const total = unchangedPrice ? saved!.totalAmount : Math.max(0, subtotal - reduction + (editingIntake || editingSale ? saved?.taxAmount ?? 0 : 0))
  const historicalActualPayments = useMemo(
    () => saved?.payments.filter((payment) => !payment.isScheduled) ?? [],
    [saved],
  )
  const historicalActualTotal = historicalActualPayments.reduce((sum, payment) => sum + payment.amount, 0)
  const preservedHistoricalPayments = useMemo(() => {
    if (posted || invoiceType !== 'Sale' || isInstallment || historicalActualTotal <= total) return historicalActualPayments
    let remaining = total
    return historicalActualPayments.flatMap((payment) => {
      const amount = Math.min(payment.amount, remaining)
      remaining -= amount
      return amount > 0 ? [{ ...payment, amount }] : []
    })
  }, [posted, historicalActualPayments, historicalActualTotal, invoiceType, isInstallment, total])
  const existingSettledAmount = (adjusting || editingIntake || editingSale) && saved ? saved.paidAmount : preservedHistoricalPayments.reduce((sum, payment) => sum + payment.amount, 0)
  const receiptOutstanding = Math.max(0, total - existingSettledAmount)
  const acceptsImmediatePayment = true
  const partialMode = invoiceType === 'Sale' && salesOrderStatus === 'Delivered' ? 'PartialPayment' : 'Deposit'
  const isPartialReceipt = settlementMode === 'Deposit' || settlementMode === 'PartialPayment'
  const canCollectPayment = acceptsImmediatePayment && receiptOutstanding > 0 && !posted && !editingIntake && !editingSale
  const resolvedPayments = useMemo(() => {
    if (posted || editingSale || editingIntake) return []
    const cash = payments.find((payment) => payment.method === 'Cash') ?? newPayment('Cash')
    const bank = payments.find((payment) => payment.method === 'BankTransfer') ?? newPayment('BankTransfer')
    if (isInstallment) return invoiceId ? [] : [{ ...cash, amount: Math.max(0, cash.amount || 0), reference: '' }]
    if (receiptOutstanding <= 0) return []
    const targetAmount = settlementMode === 'FullPayment'
      ? receiptOutstanding
      : settlementMode === 'PayLater' ? 0 : Math.min(receiptOutstanding, Math.max(0, receiptAmount))
    if (settlementMode === 'PayLater') return []
    if (paymentMode === 'Cash') return [{ ...cash, amount: targetAmount, reference: '' }]
    if (paymentMode === 'BankTransfer') return [{ ...bank, amount: targetAmount, reference: '' }]
    const cashAmount = Math.min(targetAmount, Math.max(0, cash.amount || 0))
    return [{ ...cash, amount: cashAmount, reference: '' }, { ...bank, amount: targetAmount - cashAmount, reference: '' }]
  }, [posted, editingSale, editingIntake, invoiceId, isInstallment, paymentMode, payments, receiptAmount, receiptOutstanding, settlementMode])
  const requestedPaymentTotal = resolvedPayments.reduce((sum, payment) => sum + Math.max(0, payment.amount || 0), 0)
  const paid = existingSettledAmount + requestedPaymentTotal
  const outstanding = Math.max(0, total - paid)
  const newReceiptAmount = requestedPaymentTotal
  const suggestedNotes = useMemo(() => {
    if (invoiceType !== 'Repair') return cart.map(line => line.name.trim()).filter(Boolean).join(' + ')
    const source = sourceQuery.data
    const machines = source?.repairs?.length ? source.repairs : source?.repair ? [source.repair] : []
    return repairSummary(repairDevices, cart, serviceTypesQuery.data, machines)
  }, [cart, invoiceType, repairDevices, serviceTypesQuery.data, sourceQuery.data])
  const invoicePurpose = autoRepairNote ? composeRepairNote(suggestedNotes, notes)
    : invoiceType === 'Repair' || posted || editingSale ? notes.trim() : notes.trim() || suggestedNotes
  const repairNoteField = <label className="invoice-notes-field">
    <span>Ghi chú nội bộ{autoRepairNote && ' · Tự cập nhật'}</span>
    {autoRepairNote && <small style={{ overflowWrap:'anywhere' }}>{suggestedNotes}</small>}
    <textarea aria-label={autoRepairNote ? 'Ghi chú nội bộ bổ sung' : 'Ghi chú nội bộ'}
      value={notes} placeholder={autoRepairNote ? 'Thêm ghi chú riêng cho nhân viên' : 'Nội dung dành cho nhân viên'}
      onChange={event => setNotes(event.target.value)} rows={2}/>
  </label>
  const findingCustomers = typedPhone !== settledPhone || customerSuggestionsQuery.isFetching
  const customerSuggestions = findingCustomers ? [] : customerSuggestionsQuery.data?.items ?? []
  const exactCustomers = customerSuggestions.filter((customer) => normalizePhone(customer.phone ?? '') === typedPhone)
  const exactCustomer = exactCustomers.length === 1 ? exactCustomers[0] : undefined
  const canCreateCustomer = typedPhone.length >= 8 && !customerId && exactCustomers.length === 0 && !findingCustomers && !customerSuggestionsQuery.isError

  function validateVoucher(code: string) {
    return api.get<VoucherValidation>(`/api/sales/vouchers/validate?code=${encodeURIComponent(code.trim())}&subtotal=${subtotal}`)
  }

  const voucherMutation = useMutation({
    mutationFn: () => validateVoucher(voucherCode),
    onSuccess: (validated) => {
      setDiscounts((current) => current.some((item) => item.source === 'Voucher' && item.voucherCode === validated.code)
        ? current
        : [...current, { key: crypto.randomUUID(), source: 'Voucher', voucherCode: validated.code, name: validated.name, amount: validated.discountAmount }])
      setVoucherCode('')
    },
  })

  function createInvoice(body: object, idempotencyKey: string) {
    return api.post<SalesInvoiceDetails>('/api/sales', body, { idempotencyKey })
  }

  function saveInvoice(body: object) {
    const fingerprint = JSON.stringify(body)
    if (requestIdentity.current?.fingerprint !== fingerprint) requestIdentity.current = { fingerprint, key: crypto.randomUUID() }
    const options = { idempotencyKey: requestIdentity.current.key }
    if (posted) return api.put<SalesInvoiceDetails>('/api/sales/' + invoiceId + '/adjust', body, options)
    return invoiceId ? api.put<SalesInvoiceDetails>('/api/sales/' + invoiceId, body, options) : createInvoice(body, options.idempotencyKey)
  }
  const createMutation = useMutation({
    mutationFn: saveInvoice,
    onSuccess: (invoice) => {
      const printMode = pendingPrintMode.current
      pendingPrintMode.current = undefined
      dirty.current = false
      hydratedInvoiceId.current = null
      if (invoiceId && invoiceType === 'Repair') {
        editToken.current=invoice.concurrencyToken
        setSavedMessage('Đã lưu phiếu '+invoice.number+' · Tổng tiền '+currency.format(invoice.totalAmount))
      }
      if (posted || (invoiceId && invoiceType === 'Repair')) client.setQueryData(['sales-invoice', invoice.id], invoice)
      onCreated(invoice.id, printMode, invoiceType)
    },
    onError: () => { if(!checkout.current?.open) pendingPrintMode.current = undefined },
  })

  function productLine(product: Product): CartLine {
    const detectedCode = detectProductServiceTypeCode(product.name, product.categoryName)
    const serviceTypeId = serviceTypesQuery.data?.find(item => item.code === detectedCode)?.id ?? ''
    return {key:crypto.randomUUID(), productId:product.id, sku:product.sku, name:product.name, quantity:1, unitName:saleWizard ? product.unit || 'Cái' : 'Cái', warrantyPeriod:'3 tháng', unitPrice:product.salePrice, discountAmount:0, serviceTypeId}
  }

  function addProduct(product: Product) {
    setCart(current => {
      const existing = current.find(line => !line.lineId && line.productId === product.id)
      if (existing) return current.map(line => line.key === existing.key ? {...line, quantity:line.quantity + 1} : line)
      return [...current, productLine(product)]
    })
    setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher'))
    setProductSearch('')
  }

  function addManualLine() {
    if (!manualLineName.trim()) return
    setCart((current) => [...current, { key: crypto.randomUUID(), sku: 'DICH-VU', name: manualLineName.trim(), quantity: 1, unitName: manualLineUnit.trim() || 'Dịch vụ', warrantyPeriod: manualLineWarranty, unitPrice: Math.max(0, manualLinePrice), discountAmount: 0, serviceTypeId: '' }])
    setManualLineName('')
    setManualLinePrice(0)
    setShowManualLine(false)
    setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher'))
  }

  function addPromotionDiscount() {
    const promotion = promotionsQuery.data?.find((item) => item.id === promotionId)
    if (!promotion || discounts.some((item) => item.source === 'Promotion' && item.promotionId === promotion.id)) return
    const amount = subtotal >= promotion.minimumOrderAmount
      ? calculateDiscount(promotion.discountType, promotion.value, promotion.maximumDiscountAmount, subtotal)
      : 0
    setDiscounts((current) => [...current, { key: crypto.randomUUID(), source: 'Promotion', promotionId: promotion.id, name: promotion.name, amount }])
    setPromotionId('')
  }

  function addManualDiscount() {
    const name = manualDiscountName.trim()
    const amount = Math.max(0, manualDiscountAmount)
    if (!name || amount <= 0) return
    setDiscounts((current) => [...current, {
      key: crypto.randomUUID(),
      source: 'Manual',
      name,
      amount,
    }])
    setManualDiscountName('')
    setManualDiscountAmount(0)
    setShowManualDiscount(false)
  }

  function profileSaved(customer:CustomerDetails,old?:Partial<Record<'address'|'email'|'notes',string|null>>){
    if(customer.id!==customerId)return
    rememberProfile(customer)
    setCustomerHistory(null)
    setCustomerPhone(customer.phone??'')
    setCustomerName(customer.fullName)
    setCustomerEmail(inherited('Email',customerEmail,old?.email,customer.email))
    setCustomerAddress(inherited('Địa chỉ',customerAddress,old?.address,customer.address))
    setCustomerNotes(inherited('Ghi chú',customerNotes,old?.notes,customer.notes))
    setCustomerSuggestionOpen(false)
  }
  const cardProps={id:customerId,name:customerName,phone:customerPhone,code:savedProfile?.id===customerId?savedProfile?.code:selectedCustomerHistory?.code,address:customerAddress,
    documentId:invoiceId,save:profileSaved}
  function customerSaved(customer: CustomerDetails) {
    setCustomerId(customer.id)
    setCustomerName(customer.fullName)
    setCustomerPhone(customer.phone ?? '')
    setCustomerEmail(customer.email ?? '')
    setCustomerAddress(customer.address ?? '')
    setCustomerNotes(customer.notes ?? '')
    setShowCustomerEditor(false)
    if (!saleWizard && customer.phone) lookupMutation.mutate({ phone: customer.phone, selectedCustomerId: customer.id })
  }

  function updateCartLine(key: string, changes: Partial<CartLine>) {
    setCart((current) => current.map((line) => line.key === key ? { ...line, ...changes } : line))
    setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher'))
  }

  function updateRepairDevice(key: string, changes: Partial<RepairDeviceDraft>) {
    setRepairDevices((current) => current.map((device) => device.key === key ? { ...device, ...changes } : device))
  }

  function setIntakeDevices(devices: RepairDeviceDraft[]) {
    if (!editingIntake && repairDevices.some(d => !devices.includes(d) && d.services.some(s => s.amount > 0))) {
      setDiscounts(rows => rows.filter(row => row.source !== 'Voucher'))
    }
    setRepairDevices(devices)
  }

  function toggleRepairServiceType(key: string, serviceTypeId: string) {
    setRepairDevices(devices => devices.map(device => {
      if (device.key !== key) return device
      const existing = device.services.some(s => s.serviceTypeId === serviceTypeId)
      const service = {serviceTypeId, notes:'', warrantyPeriod:'3 tháng', amount:0}
      const services = existing ? device.services.filter(s => s.serviceTypeId !== serviceTypeId)
        : intake ? [{...service,pending:true}, ...device.services] : [...device.services,service]
      return {...device,services}
    }))
    if (intake && !repairDevices.find(d => d.key === key)?.services.find(s => s.serviceTypeId === serviceTypeId)?.amount) return
    setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher'))
  }

  function updateRepairServiceAmount(key: string, serviceTypeId: string, amount: number, pending = false) {
    setRepairDevices((current) => current.map((device) => device.key === key
      ? { ...device, services: device.services.map((service) => service.serviceTypeId === serviceTypeId ? { ...service, amount, pending } : service) }
      : device))
    setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher'))
  }

  function updateRepairServiceNotes(key: string, serviceTypeId: string, notes: string) {
    setRepairDevices((current) => current.map((device) => device.key === key
      ? { ...device, services: device.services.map((service) => service.serviceTypeId === serviceTypeId ? { ...service, notes } : service) }
      : device))
  }

  function updateRepairServiceWarranty(key: string, serviceTypeId: string, warrantyPeriod: string) {
    setRepairDevices((current) => current.map((device) => device.key === key
      ? { ...device, services: device.services.map((service) => service.serviceTypeId === serviceTypeId ? { ...service, warrantyPeriod } : service) }
      : device))
  }

  function updatePayment(key: string, changes: Partial<PaymentDraft>) {
    setPayments((current) => current.map((payment) => payment.key === key ? { ...payment, ...changes } : payment))
  }

  function changePaymentMode(mode: PaymentMode) {
    setPaymentMode(mode)
    const cash = payments.find((payment) => payment.method === 'Cash')
    const bank = payments.find((payment) => payment.method === 'BankTransfer')
    const targetAmount = settlementMode === 'FullPayment'
      ? receiptOutstanding
      : settlementMode === 'PayLater' ? 0 : Math.min(receiptOutstanding, Math.max(0, receiptAmount))
    if (mode === 'Cash') setPayments([{ ...(cash ?? newPayment('Cash')), amount: targetAmount, reference: '' }])
    else if (mode === 'BankTransfer') setPayments([{ ...(bank ?? newPayment('BankTransfer')), amount: targetAmount, reference: '' }])
    else {
      const cashPayment = cash ?? newPayment('Cash')
      const bankPayment = bank ?? newPayment('BankTransfer')
      const cashAmount = Math.min(targetAmount, Math.max(0, cashPayment.amount || 0))
      setPayments([{ ...cashPayment, amount: cashAmount, reference: '' }, { ...bankPayment, amount: targetAmount - cashAmount, reference: '' }])
    }
  }

  function changeSaleMode(nextInstallment: boolean) {
    setIsInstallment(nextInstallment)
    if (nextInstallment) {
      setSettlementMode('Deposit')
      const cash = payments.find((payment) => payment.method === 'Cash') ?? newPayment('Cash')
      setPaymentMode('Cash')
      setPayments([cash])
      if (!paymentDueDate) {
        setPaymentDueDate(addDaysToLocalDateTime(invoiceDate, 2))
        paymentDueCustomized.current = false
      }
      return
    }
    setInstallmentPaymentAccountId('')
    setPaymentDueDate('')
    paymentDueCustomized.current = false
    setSettlementMode('FullPayment')
    setPaymentMode('Cash')
    const cash = payments.find((payment) => payment.method === 'Cash') ?? newPayment('Cash')
    setPayments([{ ...cash, amount: receiptOutstanding, reference: '' }])
  }

  function changeContactMode(next:boolean){
    defer(next)
    latestLookup.current=''
    setCustomerId(undefined);setCustomerHistory(null);rememberProfile(undefined)
    setCustomerName('');setCustomerPhone('');setCustomerEmail('');setCustomerAddress('');setCustomerNotes('')
    setCustomerSuggestionOpen(false);setOrdersFor('');lookupMutation.reset()
    if(next){
      setVoucherCode('')
      if(isInstallment){
        changeSaleMode(false)
        setInstallmentProvider('')
        setInstallmentReference('')
      }
      setDiscounts(rows=>rows.filter(item=>item.source!=='Voucher'))
    }
  }
  const later = {checked:deferContact,change:changeContactMode,name:customerName,rename:setCustomerName}

  function changeSettlementMode(mode: SalesSettlementMode) {
    setSettlementMode(mode)
    if (mode === 'PayLater') {
      setReceiptAmount(0)
      return
    }
    if (mode === 'FullPayment') {
      setReceiptAmount(receiptOutstanding)
      return
    }
    setReceiptAmount((current) => current > 0
      ? Math.min(current, receiptOutstanding)
      : Math.min(receiptOutstanding, Math.max(1, Math.round(total * (mode === 'Deposit' ? 0.3 : 0.5)))))
  }

  function changeInvoiceDate(value: string) {
    const days = invoiceSettingsQuery.data?.defaultRepairTurnaroundDays ?? 5
    const previousDefault = addDaysToLocalDateTime(invoiceDate, days)
    setInvoiceDate(value)
    const nextDefault = addDaysToLocalDateTime(value, days)
    setExpectedReturnAt((current) => !current || current === previousDefault ? nextDefault : current)
    if (isInstallment && !paymentDueCustomized.current) setPaymentDueDate(addDaysToLocalDateTime(value, 2))
  }

  function selectCustomer(customer: Customer) {
    if (!customer.phone) return
    setCustomerId(customer.id)
    setCustomerPhone(customer.phone)
    setCustomerSuggestionOpen(false)
    setValidationError('')
    lookupMutation.mutate({ phone: customer.phone, selectedCustomerId: customer.id })
  }

  function submit(event: FormEvent) {
    event.preventDefault()
    if (!posted && invoiceType==='Sale' && !checkout.current?.open) {
      setCheckoutPrint(pendingPrintMode.current)
      setValidationError('')
      createMutation.reset()
      checkout.current?.showModal()
      return
    }
    const submitError = getSubmitError()
    if (submitError) {
      setValidationError(submitError)
      event.currentTarget.scrollTo({ top: 0, behavior: 'smooth' })
      return
    }
    setValidationError('')
    const excess=adjusting && saved && saved.totalAmount!==total ? Math.max(0,saved.paidAmount-total) : 0
    if(excess && !confirm('Phiếu thu dư '+currency.format(excess)+'. Giữ nguyên khoản đã thu và lưu giá mới? Chưa thực hiện hoàn tiền.'))return
    createMutation.mutate(buildRequest(excess))
  }

  function buildRequest(excess = 0) {
    return {
      confirmedExcess: excess || undefined,
      type: invoiceType,
      intakeEdit: editingIntake || undefined,
      saleWizard: saleWizard || undefined,
      deferContact: deferContact || undefined,
      customerId: deferContact ? undefined : customerId,
      customerName,
      customerPhone: deferContact ? '' : customerPhone,
      customerEmail: deferContact ? null : customerEmail || null,
      customerAddress: deferContact ? null : customerAddress || null,
      customerNotes: deferContact ? null : customerNotes || null,
      invoiceDateUtc: (posted || editingIntake || editingSale) && saved && invoiceDate === toDateTimeLocal(new Date(saved.invoiceDateUtc))
        ? saved.invoiceDateUtc : fromDateTimeLocal(invoiceDate),
      lines: cart.map((line) => ({
        lineId: line.lineId,
        serialNumbers: editingSale ? undefined : adjusting || editingIntake ? line.serialText?.split(/[,;\n]/).map(value => value.trim()).filter(Boolean) : undefined,
        productId: line.productId,
        productName: line.name,
        quantity: line.quantity,
        unitName: line.unitName,
        warrantyPeriod: line.warrantyPeriod,
        unitPrice: line.unitPrice,
        discountAmount: line.discountAmount,
        serviceTypeIds: line.serviceTypeId ? [line.serviceTypeId] : [],
        notes: line.notes ?? null,
      })),
      promotionId: null,
      manualDiscountName: null,
      manualDiscountAmount: 0,
      voucherCode: null,
      discounts: resolvedDiscounts.map((discount) => ({
        source: discount.source,
        promotionId: discount.promotionId ?? null,
        voucherCode: discount.voucherCode ?? null,
        name: discount.name,
        amount: discount.amount,
        notes: editingIntake || editingSale ? saved?.discounts.find(d => d.id === discount.key)?.notes ?? null : null,
      })),
      payments: editingIntake || editingSale || posted ? [] : [
        ...preservedHistoricalPayments.map((payment) => ({
          method: payment.method,
          paymentAccountId: payment.method === 'BankTransfer' ? payment.paymentAccountId ?? null : null,
          amount: payment.amount,
          paidAtUtc: payment.paidAtUtc,
          reference: payment.reference ?? null,
          notes: payment.notes ?? null,
        })),
        ...resolvedPayments.filter((payment) => payment.amount > 0).map((payment) => ({
          method: payment.method,
          paymentAccountId: payment.method === 'BankTransfer' ? payment.paymentAccountId || null : null,
          amount: payment.amount,
          paidAtUtc: pickupUtc(paymentReceivedAt),
          reference: null,
          notes: payment.notes.trim() || null,
        })),
      ],
      isInstallment,
      installmentProvider: installmentProvider || null,
      installmentReference: installmentReference || null,
      installmentPaymentAccountId: editingSale ? saved?.installmentPaymentAccountId ?? null : isInstallment && outstanding > 0 ? installmentPaymentAccountId || null : null,
      paymentDueDateUtc: editingSale ? saved?.paymentDueDateUtc ?? null : (isInstallment || (invoiceType === 'Sale' && salesOrderStatus === 'Delivered' && outstanding > 0)) && paymentDueDate
        ? fromDateTimeLocal(paymentDueDate)
        : null,
      salesOrderStatus: invoiceType === 'Sale' ? salesOrderStatus : null,
      settlementMode: editingSale ? 'PayLater' : saleWizard && !isInstallment
        ? settlementFor(salesOrderStatus, settlementMode, receiptAmount, receiptOutstanding) : isInstallment ? 'Deposit' : isPartialReceipt ? partialMode : settlementMode,
      reserveInventory: invoiceType === 'Sale' && salesOrderStatus !== 'Delivered' && reserveInventory,
      deliveryDebtReason: editingSale ? saved?.deliveryDebtReason ?? null : invoiceType === 'Sale' && salesOrderStatus === 'Delivered' && outstanding > 0
        ? deliveryDebtReason.trim() || null
        : null,
      serviceTypeIds: invoiceType === 'Sale' ? [...new Set([...(editingSale ? saved?.serviceTypes?.map(t => t.id) ?? [] : []),
        ...cart.map((line) => line.serviceTypeId).filter(Boolean)])] : [],
      repair: null,
      repairStatus,
      expectedReturnAtUtc: (posted || editingIntake) && saved?.expectedReturnAtUtc && expectedReturnAt===toDateTimeLocal(new Date(saved.expectedReturnAtUtc)) ? saved.expectedReturnAtUtc : invoiceType === 'Repair' && expectedReturnAt ? fromDateTimeLocal(expectedReturnAt) : null,
      repairEditToken: posted || editingSale || (invoiceId && invoiceType==='Repair') ? editToken.current : undefined,
      expectedRepairTotal: notesOnly ? saved?.totalAmount : posted || saleWizard || (invoiceId && invoiceType==='Repair') ? total : null,
      repairs: invoiceType === 'Repair' ? repairDevices.map((device) => ({
        id: creatingIntake ? device.key : device.id ?? null,
        newMachineId: editingIntake && !device.id ? device.key : undefined,
        deviceModel: device.deviceModel,
        serialNumber: device.serialNumber || null,
        accessories: (intake ? accessoryText(device) : device.accessories) || null,
        deviceCondition: device.deviceCondition || null,
        customerRequest: (intake ? requestText(device) : device.customerRequest.trim()) || null,
        technicianAssessment: editingIntake ? savedMachines.find(m => m.id === device.id)?.technicianAssessment ?? null : null,
        estimatedCost: device.services.reduce((sum, service) => sum + service.amount, 0),
        expectedReturnAtUtc: editingIntake ? savedMachines.find(m => m.id === device.id)?.expectedReturnAtUtc ?? null : null,
        serviceTypeIds: device.services.map((service) => service.serviceTypeId),
        services: device.services.map(({serviceTypeId,notes,warrantyPeriod,amount}) =>
          ({serviceTypeId,notes,warrantyPeriod,amount})),
        notes: editingIntake ? savedMachines.find(m => m.id === device.id)?.notes ?? null : null,
      })) : [],
      notes: invoicePurpose || null,
      printNotes: printNotes.trim() || null,
    }
  }

  function saveAndPrint(mode: PrintMode) {
    pendingPrintMode.current = mode
    setShowPrintChooser(false)
    editorForm.current?.requestSubmit()
  }

  function paymentIssue() {
    if (posted || editingIntake || editingSale) return ''
    if (invoiceType==='Repair' && total===0 && settlementMode!=='PayLater') return 'Chưa có giá trị thu. Chọn Thanh toán sau.'
    return validateReceipt()
  }

  function getSubmitError() {
    if (locked) return 'Bạn không thể chỉnh sửa phiếu này.'
    if ((posted || editingIntake || editingSale) && (!saved || saved.concurrencyToken !== editToken.current || !editToken.current)) return 'Phiếu đã thay đổi. Hãy mở lại trước khi lưu.'
    if (notesOnly) return ''
    if (posted && !adjusting && historicalActualTotal > total) return 'Tổng mới thấp hơn số đã thu. Hãy xử lý hoàn tiền trước.'
    if (invoiceType === 'Repair' && savedMachines.some(machine => !repairDevices.some(device => device.id === machine.id))) {
      return 'Danh sách máy đã thay đổi. Hãy mở lại phiếu trước khi lưu.'
    }
    if (deferContact && (isInstallment || discounts.some(d=>d.source==='Voucher') || (!invoiceId && invoiceType==='Sale' && salesOrderStatus==='Delivered' && outstanding>0)))
      return 'Bổ sung SĐT trước khi ghi nợ, trả góp hoặc dùng voucher.'
    if (!deferContact && ((!posted && !editingIntake) || customerId !== saved?.customerId) && customerPhone.replace(/\D/g, '').length < 8) return 'Hãy nhập số điện thoại khách hàng hợp lệ.'
    if (!deferContact && ((!posted && !editingIntake) || customerId !== saved?.customerId) && ((!customerId && !intake) || !customerName.trim())) {
      if (exactCustomers.length > 1) return `Số điện thoại này có ${exactCustomers.length} hồ sơ khách hàng. Hãy chọn đúng một hồ sơ trong danh sách.`
      if (exactCustomer) return `Hãy chọn hồ sơ ${exactCustomer.fullName} trước khi lưu.`
      return 'Hãy chọn khách hàng đã có hoặc tạo hồ sơ khách hàng mới trước khi lưu.'
    }
    if (invoiceType === 'Sale' && cart.length === 0) return 'Hãy chọn ít nhất một sản phẩm hoặc dịch vụ.'
    if (invoiceType === 'Repair') {
      if (editingIntake && savedMachines.some(machine =>
        (machine.services?.length || !machine.serviceTypes?.length) &&
        (machine.services ?? []).reduce((sum, service) => sum + service.amount, 0) !== machine.estimatedCost))
        return 'Báo giá cũ không khớp chi tiết dịch vụ. Hãy đối chiếu trước khi sửa phiếu.'
      if (!adjusting && invoiceId && existingSettledAmount>total) return 'Tổng mới thấp hơn số đã thu '+currency.format(existingSettledAmount)+'. Hãy xử lý hoàn tiền trước.'
      if (repairDevices.length === 0) return 'Phiếu tiếp nhận cần ít nhất một máy sửa chữa.'
      if (!posted && (!editingIntake || saved?.expectedReturnAtUtc) && !expectedReturnAt) return 'Hãy chọn ngày dự kiến trả cho phiếu sửa chữa.'
      const invalidIndex = repairDevices.findIndex((device) => !device.deviceModel.trim())
      if (invalidIndex >= 0) {
        return `Máy ${invalidIndex + 1}: hãy nhập model máy.`
      }
    }
    return paymentIssue()
  }

  function validateReceipt() {
    if (saleWizard && isInstallment && (!installmentProvidersQuery.data?.some(x=>x.isActive && x.name===installmentProvider)
      || !accountsQuery.data?.some(a=>a.id===installmentPaymentAccountId && a.isActive)))
      return 'Chọn đơn vị trả góp và tài khoản nhận đang hoạt động.'
    if (newReceiptAmount > 0) {
      const dateError = receiptError(paymentReceivedAt, resolvedPayments.find(x=>x.amount > 0)?.notes ?? '', canBackdate)
      if (dateError) return dateError
      const account = isInstallment ? installmentPaymentAccountId : resolvedPayments.find(x=>x.method==='BankTransfer')?.paymentAccountId
      if (account && !accountsQuery.data?.some(a=>a.id===account && a.isActive)) return 'Chọn lại tài khoản nhận đang hoạt động.'
    }
    if (!isInstallment && isPartialReceipt && receiptAmount > receiptOutstanding) {
      return 'Số tiền nhập vượt quá số tiền còn phải thu.'
    }
    if (paid > total) return 'Số tiền đã nhận không được vượt tổng hóa đơn.'
    if (!isInstallment && (settlementMode === 'Deposit' || settlementMode === 'PartialPayment') && newReceiptAmount <= 0) {
      return partialMode === 'Deposit' ? 'Hãy nhập số tiền khách đặt cọc.' : 'Hãy nhập số tiền khách thanh toán lần này.'
    }
    if (invoiceType === 'Sale' && needsSaleDebtApproval(salesOrderStatus, outstanding, saleWizard && isInstallment)) {
      if (saleWizard && !access.debt) return 'Chưa có quyền giao nợ. Chọn Chờ giao hoặc Thu đủ.'
      if (!paymentDueDate) return 'Giao hàng còn công nợ cần ngày đến hạn thanh toán.'
      if (!deliveryDebtReason.trim()) return 'Giao hàng còn công nợ cần lý do được quản lý phê duyệt.'
    }
    if (isInstallment && !installmentProvider) return 'Hãy chọn đơn vị trả góp.'
    if (isInstallment && paid <= 0) return 'Hãy nhập số tiền mặt khách trả trước.'
    if (isInstallment && outstanding <= 0) return 'Tiền trả trước phải nhỏ hơn tổng hóa đơn trả góp.'
    if (isInstallment && outstanding > 0 && !installmentPaymentAccountId) return 'Hãy chọn tài khoản sẽ nhận tiền góp.'
    if (isInstallment && outstanding > 0 && !paymentDueDate) return 'Hãy chọn ngày dự kiến nhận tiền góp.'
    if (canCollectPayment && !isInstallment && settlementMode !== 'PayLater' && paymentMode === 'Mixed') {
      const cashAmount = resolvedPayments.find((payment) => payment.method === 'Cash')?.amount ?? 0
      if (cashAmount <= 0 || cashAmount >= newReceiptAmount) return 'Thanh toán kết hợp cần số tiền mặt lớn hơn 0 và nhỏ hơn khoản thu lần này.'
    }
    const invalidBankPayment = resolvedPayments.find((payment) => payment.method === 'BankTransfer' && payment.amount > 0 && !payment.paymentAccountId)
    if (invalidBankPayment) return 'Mỗi khoản chuyển khoản cần chọn tài khoản ngân hàng nhận tiền.'
    const missingBackdateReason = newReceiptAmount > 0 && isPastLocalBusinessDate(paymentReceivedAt)
      && resolvedPayments.some((payment) => payment.amount > 0 && !payment.notes.trim())
    if (missingBackdateReason) return 'Giao dịch có ngày thực nhận trước hôm nay cần nhập lý do lùi ngày.'
    return ''
  }

  const productSection = <section inert={reviewing || fieldsLocked} className="sales-section">
    <div className="sales-section-title"><span><PackagePlus size={19} /></span><div><h3>SẢN PHẨM & DỊCH VỤ</h3></div>
      {invoiceType === 'Sale' && !reviewing && !fieldsLocked && hasPermission('products.read') &&
        <SaleScanner cart={cart} onAdd={product => {
          dirty.current = true
          setSavedMessage('')
          addProduct(product)
        }}/>}
    </div>
    <div className="product-entry-toolbar">{!intake && <label className="sale-product-search"><Search size={18} /><input value={productSearch} onChange={(event) => setProductSearch(event.target.value)} placeholder="Nhập ít nhất 2 ký tự để tìm sản phẩm…" /></label>}<button type="button" className="secondary-button" onClick={() => setShowManualLine((current) => !current)}><Plus size={16} /> {intake && showManualLine ? 'Thu gọn dịch vụ' : 'Thêm dịch vụ nhập tay'}</button></div>
    {showManualLine && <div className="manual-line-entry">
      <label><span>Tên sản phẩm / dịch vụ *</span><input value={manualLineName} onChange={(event) => setManualLineName(event.target.value)} placeholder="Ví dụ: Cài Windows và phần mềm" /></label>
      <label><span>Đơn vị</span><select value={manualLineUnit} onChange={(event) => setManualLineUnit(event.target.value)}>{unitOptions.map((unit) => <option key={unit}>{unit}</option>)}</select></label>
      <label><span>Bảo hành</span><select value={manualLineWarranty} onChange={(event) => setManualLineWarranty(event.target.value)}>{warrantyOptions.map((warranty) => <option key={warranty}>{warranty}</option>)}</select></label>
      <label><span>Đơn giá</span><MoneyInput value={manualLinePrice} onChange={setManualLinePrice} /></label>
      <button type="button" className="primary-button" disabled={!manualLineName.trim()} onClick={addManualLine}><Plus size={16} /> Thêm vào hóa đơn</button>
    </div>}
    {!intake && productSearch.trim().length >= 2 && <div className="sale-product-results">
      {(waitingForProduct || productQuery.isFetching) && <p role="status"><span className="search-spinner" aria-hidden="true" /> Đang tìm sản phẩm…</p>}
      {!waitingForProduct && productQuery.data?.items.map((product) => <button type="button" key={product.id} onClick={() => addProduct(product)}><span className="sale-result-image">{product.primaryImageUrl ? <img src={product.primaryImageUrl} alt="" /> : <PackagePlus size={19} />}</span><span><strong>{product.name}</strong><small>{product.stockQuantity.toLocaleString('vi-VN')} sản phẩm · {product.sku}</small></span><b>{currency.format(product.salePrice)}</b><Plus size={17} /></button>)}
      {!waitingForProduct && !productQuery.isFetching && productQuery.data?.items.length === 0 && <p>Không tìm thấy sản phẩm còn hàng.</p>}
    </div>}
    <div className="sales-cart">
      {cart.length === 0 && <div className="sales-cart-empty"><PackagePlus size={28} /><span>Chưa chọn sản phẩm</span></div>}
      {cart.map((line) => <article key={line.key}>
        <div className="sales-cart-name"><strong>{line.name}</strong><small>{line.sku}</small>
          {adjusting && line.productId && <input aria-label={`Serial ${line.name}`} placeholder="Serial, cách nhau bằng dấu phẩy" value={line.serialText ?? ''} onChange={event => updateCartLine(line.key, { serialText: event.target.value })} />}</div>
        <label><span>Loại dịch vụ</span><select disabled={!!line.lineId && !adjusting} value={line.serviceTypeId} onChange={(event) => updateCartLine(line.key, { serviceTypeId: event.target.value })}><option value="">Chưa gắn</option>{serviceTypesQuery.data?.filter((item) => item.isActive).map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>
        <label><span>Số lượng</span><input disabled={!!line.lineId && !adjusting} type="number" min={1} step={1} value={line.quantity} onChange={(event) => updateCartLine(line.key, { quantity: Math.max(1, Number(event.target.value)) })} /></label>
        <label><span>Đơn vị</span><select disabled={!!line.lineId && !adjusting} value={line.unitName} onChange={(event) => updateCartLine(line.key, { unitName: event.target.value })}>{withCurrentOption(unitOptions, line.unitName).map((unit) => <option key={unit}>{unit}</option>)}</select></label>
        <label><span>Bảo hành</span><select disabled={!!line.lineId && !adjusting} value={line.warrantyPeriod} onChange={(event) => updateCartLine(line.key, { warrantyPeriod: event.target.value })}>{withCurrentOption(warrantyOptions, line.warrantyPeriod).map((warranty) => <option key={warranty}>{warranty}</option>)}</select></label>
        <label><span>Đơn giá</span>{line.lineId && !adjusting ? <strong>{currency.format(line.unitPrice)}</strong> : <MoneyInput value={line.unitPrice} onChange={(value) => updateCartLine(line.key, { unitPrice: value })} />}</label>
        <strong className="sales-line-total">{currency.format(line.quantity * line.unitPrice - line.discountAmount)}</strong>
        <button disabled={!!line.lineId && !adjusting} type="button" className="icon-button" onClick={() => { setCart((current) => current.filter((item) => item.key !== line.key)); setDiscounts((current) => posted || (invoiceId && invoiceType === 'Repair') ? current : current.filter((item) => item.source !== 'Voucher')) }} aria-label={`Xóa ${line.name}`}><Trash2 size={16} /></button>
      </article>)}
    </div>
  </section>

  const discountSection = <section inert={reviewing || fieldsLocked} className="sales-section">
    <div className="sales-section-title"><span><Percent size={19} /></span><div><h3>KHUYẾN MÃI & VOUCHER</h3></div></div>
    <div className="sales-discount-grid">
      <label><span>Chương trình khuyến mãi</span><div className="discount-add-control"><span className="select-shell"><select value={promotionId} onChange={(event) => setPromotionId(event.target.value)}><option value="">Chọn chương trình…</option>{promotionsQuery.data?.filter((item) => item.isActive).map((item) => <option key={item.id} value={item.id}>{item.name} ({discountText(item.value, item.discountType)})</option>)}</select><ChevronDown size={15} /></span><button type="button" className="secondary-button" disabled={!selectedPromotion || subtotal < selectedPromotion.minimumOrderAmount || discounts.some((item) => item.source === 'Promotion' && item.promotionId === promotionId)} onClick={addPromotionDiscount}><Plus size={16} /> Thêm</button><button type="button" className="secondary-button manual-discount-button" onClick={() => setShowManualDiscount((current) => !current)}><Plus size={16} /> Thêm khuyến mãi nhập tay</button></div></label>
      {deferContact ? <small>Chọn khách có SĐT để dùng voucher.</small> : <label><span>Mã voucher</span><div className="voucher-input"><input value={voucherCode} onChange={(event) => setVoucherCode(event.target.value.toUpperCase())} placeholder="Nhập mã…" /><button type="button" className="secondary-button" disabled={!voucherCode.trim() || subtotal <= 0 || voucherMutation.isPending || discounts.some((item) => item.source === 'Voucher' && item.voucherCode === voucherCode.trim())} onClick={() => voucherMutation.mutate()}>{voucherMutation.isPending ? 'Đang kiểm tra…' : 'Thêm voucher'}</button></div></label>}
      {(intake || saleWizard) && selectedPromotion && subtotal < selectedPromotion.minimumOrderAmount &&
        <p role="alert">Đơn tối thiểu {currency.format(selectedPromotion.minimumOrderAmount)}</p>}
    </div>
    {showManualDiscount && <div className="manual-discount-entry">
      <label><span>Nội dung / lý do *</span><input value={manualDiscountName} onChange={(event) => setManualDiscountName(event.target.value)} placeholder="Ví dụ: Thu lại SSD của khách" /></label>
      <label><span>Số tiền giảm *</span><MoneyInput value={manualDiscountAmount} onChange={setManualDiscountAmount} ariaLabel="Số tiền khuyến mãi nhập tay" /></label>
      <button type="button" className="primary-button" disabled={!manualDiscountName.trim() || manualDiscountAmount <= 0 || subtotal <= 0} onClick={addManualDiscount}><Plus size={16} /> Thêm vào hóa đơn</button>
    </div>}
    <div className="sales-discount-lines">
      {resolvedDiscounts.map((discount) => <article key={discount.key}>
        <span className={`discount-source source-${discount.source.toLowerCase()}`}>{discount.source === 'Promotion' ? 'Khuyến mãi' : discount.source === 'Voucher' ? 'Voucher' : 'Nhập tay'}</span>
        <div><strong>{discount.name}</strong>{discount.voucherCode && <small>Mã: {discount.voucherCode}</small>}</div>
        <b>{discount.amount === 0 ? (saleWizard ? 'Tặng kèm' : 'Quà tặng · 0 ₫') : '− ' + currency.format(discount.amount)}</b>
        {(intake || saleWizard) && discount.source === 'Promotion' && promotionsQuery.data?.some(o => o.id === discount.promotionId && o.minimumOrderAmount > subtotal) &&
          <small role="alert">Chưa đủ giá trị đơn tối thiểu</small>}
        <button type="button" className="icon-button" onClick={() => setDiscounts((current) => current.filter((item) => item.key !== discount.key))} aria-label={`Xóa ${discount.name}`}><Trash2 size={16} /></button>
      </article>)}
      {resolvedDiscounts.length === 0 && <div className="discount-lines-empty">Chưa áp dụng dòng khuyến mãi hoặc voucher nào.</div>}
    </div>
    {voucherMutation.isError && <div className="inline-note danger">{voucherMutation.error.message}</div>}
  </section>

  const savedPayment = (canPost: boolean) => saved && invoiceId ? (
    <InvoiceCollection key={saved.id} invoice={saved} canPost={canPost && !progressBusy && !createMutation.isPending && !deleting}
      beforeOpen={()=>canPost && (intake || saleWizard || !dirty.current)}
      done={()=>onCreated(saved.id, undefined, saved.type, 'view')}/>
  ) : null
  const paymentSection = <section className="sales-summary-card summary-payment-card">
    <div className="summary-payment-title"><span><Banknote size={18} /></span><div><h3>Nguồn tiền thanh toán</h3></div></div>
    {invoiceType === 'Sale' && <div className="sales-workflow-controls">
      <strong>Thời điểm giao hàng</strong>
      <div className="sale-mode-options">
        <button type="button" className={salesOrderStatus === 'Delivered' ? 'is-active' : ''} onClick={() => { setSalesOrderStatus('Delivered'); setReserveInventory(false) }}><CheckCircle2 size={17} /><span><strong>Giao ngay</strong><small>Xuất kho và ghi nhận doanh thu khi lưu</small></span></button>
        <button type="button" className={salesOrderStatus !== 'Delivered' ? 'is-active' : ''} onClick={() => setSalesOrderStatus('Confirmed')}><Clock3 size={17} /><span><strong>Chờ giao</strong><small>Chưa xuất kho, chưa ghi nhận doanh thu</small></span></button>
      </div>
      {salesOrderStatus !== 'Delivered' && <label className="reservation-toggle"><input type="checkbox" checked={reserveInventory} onChange={(event) => setReserveInventory(event.target.checked)} /><span><strong>Giữ hàng cho đơn này</strong><small>Chỉ giảm số lượng khả dụng; tồn kho thực tế chưa thay đổi.</small></span></label>}
    </div>}
    {invoiceType === 'Sale' && <div className="sale-mode-options sale-mode-first"><button type="button" className={!isInstallment ? 'is-active' : ''} onClick={() => changeSaleMode(false)}><CheckCircle2 size={17} /><span><strong>Bán trực tiếp</strong></span></button><button type="button" disabled={deferContact} title={deferContact?'Trả góp cần khách hàng có SĐT':undefined} className={isInstallment ? 'is-active' : ''} onClick={() => changeSaleMode(true)}><Clock3 size={17} /><span><strong>Bán trả góp</strong></span></button></div>}

    {!isInstallment && <div className="settlement-control">
      <strong>Thanh toán lần này</strong>
      <div className="settlement-mode-options" data-type={invoiceType} role="group" aria-label="Mức thanh toán">
        <button type="button" className={settlementMode === 'FullPayment' ? 'is-active' : ''} onClick={() => changeSettlementMode('FullPayment')}>Thanh toán đủ</button>
        <button type="button" className={isPartialReceipt ? 'is-active' : ''} onClick={() => {changeSettlementMode(partialMode); if (!isPartialReceipt) setReceiptAmount(0)}}>{partialMode === 'Deposit' ? 'Nhận đặt cọc' : 'Thu một phần'}</button>
        <button type="button" className={settlementMode === 'PayLater' ? 'is-active' : ''} onClick={() => changeSettlementMode('PayLater')}>Thanh toán sau</button>
      </div>
      {(settlementMode === 'Deposit' || settlementMode === 'PartialPayment') && <label className="payment-backdate-reason"><span>Số tiền thực nhận *</span><MoneyInput value={receiptAmount} onChange={setReceiptAmount} ariaLabel="Số tiền thực nhận lần này" /><small>Chỉ khoản tiền này được ghi tăng quỹ/tài khoản khi lưu.</small></label>}
      {settlementMode === 'PayLater' && <div className="payment-auto-row"><Clock3 size={18} /><span><strong>Chưa thu tiền</strong><small className="payment-hint">Lưu đơn không tạo giao dịch tiền.</small></span></div>}
    </div>}

    {preservedHistoricalPayments.length > 0 && <PaymentHistory payments={preservedHistoricalPayments}/>}
    {!acceptsImmediatePayment && <div className="payment-auto-row"><Clock3 size={18} /><span><strong>{existingSettledAmount > 0 ? `Đã nhận cọc ${currency.format(existingSettledAmount)}` : 'Chưa ghi nhận thanh toán'}</strong><small>Phiếu đang xử lý không tự thu thêm tiền hoặc làm tăng quỹ.</small></span></div>}
    {total > 0 && !canCollectPayment && <div className="payment-auto-row"><CheckCircle2 size={18} /><span><strong>Đã thanh toán đủ</strong><small>{currency.format(existingSettledAmount)}</small></span></div>}

    {canCollectPayment && !isInstallment && settlementMode !== 'PayLater' && <div className="payment-mode-options" role="group" aria-label="Hình thức thanh toán">
      <button type="button" className={paymentMode === 'Cash' ? 'is-active' : ''} onClick={() => changePaymentMode('Cash')}><Banknote size={17} /><span><strong>Tiền mặt</strong></span></button>
      <button type="button" className={paymentMode === 'BankTransfer' ? 'is-active' : ''} onClick={() => changePaymentMode('BankTransfer')}><CreditCard size={17} /><span><strong>Chuyển khoản</strong></span></button>
      <button type="button" className={paymentMode === 'Mixed' ? 'is-active' : ''} onClick={() => changePaymentMode('Mixed')}><Plus size={17} /><span><strong>Tiền mặt + Chuyển khoản</strong></span></button>
    </div>}

    {isInstallment && <div className="installment-flow-card">
      <div className="installment-flow-explainer"><Clock3 size={18} /><span><strong>Dự kiến nhận từ đơn vị trả góp</strong></span><b>{currency.format(outstanding)}</b></div>
      <div className="sales-form-grid installment-fields">
        {invoiceId
          ? <div className="payment-readonly"><span>Tiền đã nhận thực tế</span><strong>{currency.format(existingSettledAmount)}</strong></div>
          : <label><span>Tiền mặt trả trước *</span><MoneyInput value={resolvedPayments[0]?.amount ?? 0} onChange={(value) => updatePayment(resolvedPayments[0]!.key, { amount: value })} /></label>}
        <label><span>Đơn vị trả góp *</span><select value={installmentProvider} onChange={(event) => setInstallmentProvider(event.target.value)}><option value="">Chọn đơn vị trả góp…</option>{installmentProvidersQuery.data?.filter((provider) => provider.isActive).map((provider) => <option key={provider.id} value={provider.name}>{provider.name}</option>)}{installmentProvider && !installmentProvidersQuery.data?.some((provider) => provider.name === installmentProvider) && <option value={installmentProvider}>{installmentProvider}</option>}</select></label>
        <label><span>Ngân hàng nhận tiền góp *</span><select aria-label="Ngân hàng nhận tiền góp" value={installmentPaymentAccountId} onChange={(event) => setInstallmentPaymentAccountId(event.target.value)} required={outstanding > 0}><option value="">{accountsQuery.isLoading ? 'Đang tải ngân hàng…' : accountsQuery.isError ? 'Không tải được tài khoản' : accountsQuery.data?.some(account => account.isActive) ? 'Chọn tài khoản ngân hàng…' : 'Chưa có tài khoản đang hoạt động'}</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName} · {account.accountNumber}</option>)}</select></label>
        <div className="installment-date-field"><span>Ngày dự kiến nhận tiền góp *</span><VietnameseDateInput key={`payment-due-${paymentDueDate}`} ariaLabel="Ngày dự kiến nhận tiền góp" value={paymentDueDate} onChange={(value) => { paymentDueCustomized.current = true; setPaymentDueDate(value) }} required={outstanding > 0} /><small>Mặc định sau 2 ngày kể từ ngày lập hóa đơn.</small></div>
      </div>
    </div>}

    {canCollectPayment && !isInstallment && settlementMode !== 'PayLater' && paymentMode === 'Cash' && <div className="payment-auto-row"><Banknote size={18} /><span><strong>Thanh toán tiền mặt</strong><small>{currency.format(newReceiptAmount)}</small></span></div>}
    {canCollectPayment && !isInstallment && settlementMode !== 'PayLater' && paymentMode === 'BankTransfer' && (() => {
      const bank = resolvedPayments.find((payment) => payment.method === 'BankTransfer')!
      return <div className="payment-simple-grid is-bank-only"><label><span>Tài khoản nhận tiền *</span><select value={bank.paymentAccountId} onChange={(event) => updatePayment(bank.key, { paymentAccountId: event.target.value })}><option value="">Chọn tài khoản ngân hàng…</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName} · {account.accountNumber}</option>)}</select></label></div>
    })()}
    {canCollectPayment && !isInstallment && settlementMode !== 'PayLater' && paymentMode === 'Mixed' && (() => {
      const cash = resolvedPayments.find((payment) => payment.method === 'Cash')!
      const bank = resolvedPayments.find((payment) => payment.method === 'BankTransfer')!
      return <div className="payment-simple-grid mixed"><label><span>Số tiền mặt *</span><MoneyInput value={cash.amount} onChange={(value) => updatePayment(cash.key, { amount: value })} /></label><div className="payment-readonly"><span>Chuyển khoản tự tính</span><strong>{currency.format(bank.amount)}</strong></div><label><span>Tài khoản nhận tiền *</span><select value={bank.paymentAccountId} onChange={(event) => updatePayment(bank.key, { paymentAccountId: event.target.value })}><option value="">Chọn tài khoản ngân hàng…</option>{accountsQuery.data?.filter((account) => account.isActive).map((account) => <option key={account.id} value={account.id}>{account.name} · {account.bankName} · {account.accountNumber}</option>)}</select></label></div>
    })()}
    {invoiceType === 'Sale' && !isInstallment && salesOrderStatus === 'Delivered' && outstanding > 0 && <div className="delivery-debt-fields">
      <div className="installment-date-field"><span>Hạn thanh toán công nợ *</span><VietnameseDateInput key={`debt-due-${paymentDueDate}`} ariaLabel="Hạn thanh toán công nợ" value={paymentDueDate} onChange={(value) => { paymentDueCustomized.current = true; setPaymentDueDate(value) }} required /><small>Giao hàng còn nợ cần quyền phê duyệt công nợ.</small></div>
      <label className="payment-backdate-reason"><span>Lý do giao hàng còn công nợ *</span><textarea rows={2} value={deliveryDebtReason} onChange={(event) => setDeliveryDebtReason(event.target.value)} placeholder="Ví dụ: Quản lý duyệt công nợ đến ngày hẹn" required /></label>
    </div>}
    {newReceiptAmount > 0 && <label className="payment-backdate-reason"><span>Ngày thực nhận *</span><input type="datetime-local" value={paymentReceivedAt} onChange={(event) => setPaymentReceivedAt(event.target.value)} required /><small>Ngày lập phiếu và ngày thực nhận tiền được lưu độc lập.</small></label>}
    {newReceiptAmount > 0 && isPastLocalBusinessDate(paymentReceivedAt) && <label className="payment-backdate-reason"><span>Lý do nhập lùi ngày *</span><textarea rows={2} value={resolvedPayments.find((payment) => payment.amount > 0)?.notes ?? ''} onChange={(event) => setPayments((current) => current.map((payment) => ({ ...payment, notes: event.target.value })))} placeholder="Ví dụ: Nhập bổ sung giao dịch thực nhận ngày trước theo chứng từ đối soát" required /><small>Lý do này được lưu vào từng giao dịch thanh toán để phục vụ audit.</small></label>}
  </section>

  if ((saleWizard || (copyFrom && initialType==='Sale')) &&
    (invoiceSettingsQuery.isPending || invoiceSettingsQuery.isError || (sourceId && (hydrated!==sourceId || sourceQuery.isError)))) {
    return <div className="ri-root"><div className="ri-content ri-loading" role="dialog">
      {invoiceSettingsQuery.isError || sourceQuery.isError ? <><p>Chưa tải được dữ liệu bán hàng.</p>
        <button onClick={()=>void (invoiceSettingsQuery.isError ? invoiceSettingsQuery : sourceQuery).refetch()}>Thử lại</button></> : 'Đang mở hóa đơn…'}
      <button onClick={onClose}>Đóng</button></div></div>
  }
  if (invoiceId && (sourceQuery.isError || !saved || saved.id !== invoiceId || hydrated !== invoiceId ||
      (editingIntake && (slots.isError || !slots.data)))) {
    const failed = sourceQuery.isError || slots.isError || (saved && saved.id !== invoiceId)
    return <div className="ri-root"><div className="ri-content ri-loading" role="dialog">
      {failed ? <><p role="alert">{slots.isError ? 'Chưa tải được danh sách ảnh.' : 'Chưa tải được phiếu.'}</p>
        <button className="ri-primary" onClick={() => void (slots.isError ? slots.refetch() : sourceQuery.refetch())}>Thử lại</button></> :
        <p role="status">Đang mở phiếu…</p>}
      <button onClick={onClose}>Đóng</button>
    </div></div>
  }
  if (sourceId && invoiceQuery.isLoading) return <div className="sales-editor-backdrop"><div className="sales-editor-loading">Đang tải hóa đơn để chỉnh sửa…</div></div>
  if (sourceId && invoiceQuery.isError) return <div className="sales-editor-backdrop"><div className="sales-editor-loading"><div className="form-alert">{invoiceQuery.error.message}</div><button className="secondary-button" disabled={progressBusy || deleting} onClick={onClose}>Đóng</button></div></div>

  if (saleWizard) {
    const original = editingSale ? saved : undefined
    const readonly = (!administrator && !hasPermission('sales.manage')) || !!original && (!original.saleWizardEnabled || original.archived ||
      !original.salesOrderStatus || (notesOnly && original.salesOrderStatus !== 'Delivered') ||
      (!administrator && ['Returned','Cancelled'].includes(original.salesOrderStatus)))
    const mode = settlementFor(salesOrderStatus,settlementMode,receiptAmount,receiptOutstanding)
    const accounts = accountsQuery.data ?? []
    const accountName = (id:string) => accounts.find(a=>a.id===id)?.name
    const dueChanged = paymentDueCustomized.current
    return <>
    <SaleWizard adminRevision={administrator && original && !original.archived ? () => showRevision(true) : undefined}
      cardProps={cardProps} original={original} copy={!!copyFrom} readonly={!!readonly} notesOnly={notesOnly}
      canSearch={hasPermission('products.read')} canManageCustomer={hasPermission('customers.manage')}
      customer={{id:customerId,name:customerName,phone:customerPhone,deferred:deferContact}} later={later}
      customerExtra={customerId && hasPermission('customers.read') && <>
        <button onClick={()=>setOrdersFor(ordersFor ? '' : customerId)}>Lịch sử mua hàng</button>
        {ordersFor===customerId && <CustomerOrders key={customerId} customerId={customerId}/>}</>}
      selectCustomer={customer=>{setCustomerHistory(null);setOrdersFor('');customerSaved(customer)}}
      products={cart} setProducts={setCart} productLine={productLine}
      serviceTypes={serviceTypesQuery.data ?? []} warrantyOptions={warrantyOptions} unitOptions={unitOptions}
      offers={discountSection} discounts={resolvedDiscounts} voucherBusy={voucherMutation.isPending}
      offerError={voucherCode.trim() || promotionId || (showManualDiscount && (manualDiscountName.trim() || manualDiscountAmount))
        ? 'Áp dụng hoặc xóa ưu đãi đang nhập.'
        : resolvedDiscounts.some(d=>d.source==='Promotion' && !original?.discounts.some(x=>x.id===d.key && original.subtotal===subtotal)
          && !promotionsQuery.data?.some(t=>t.id===d.promotionId && t.isActive && t.minimumOrderAmount<=subtotal))
          ? 'Ưu đãi không còn hợp lệ. Mở Ưu đãi để bỏ hoặc thay đổi.' : ''}
      resetVouchers={()=>setDiscounts(rows=>rows.filter(d=>d.source!=='Voucher'))}
      recheck={async ()=>{
        if (discounts.some(d=>d.source==='Promotion' && !original?.discounts.some(x=>x.id===d.key && original.subtotal===subtotal))) {
          const latest=(await promotionsQuery.refetch({throwOnError:true})).data
          if(discounts.some(d=>d.source==='Promotion' && !original?.discounts.some(x=>x.id===d.key && original.subtotal===subtotal) &&
            !latest?.some(x=>x.id===d.promotionId && x.isActive && x.minimumOrderAmount<=subtotal &&
              (!x.endsAtUtc || Date.parse(x.endsAtUtc)>=Date.now()) && (!x.startsAtUtc || Date.parse(x.startsAtUtc)<=Date.now()) &&
              calculateDiscount(x.discountType,x.value,x.maximumDiscountAmount,subtotal)===resolvedDiscounts.find(r=>r.key===d.key)?.amount)))
            throw new Error('Ưu đãi đã thay đổi. Kiểm tra lại giỏ hàng.')
        }
        for(const d of discounts) if(d.voucherCode && !original?.discounts.some(x=>x.id===d.key)){
          const v=await validateVoucher(d.voucherCode)
          if(v.discountAmount!==d.amount) throw new Error('Giá trị voucher đã thay đổi. Hãy áp dụng lại.')
        }
      }}
      snapshot={JSON.stringify([deferContact,customerId,customerName,customerPhone,cart,discounts,invoiceDate,notes,printNotes,salesOrderStatus,
        reserveInventory,settlementMode,receiptAmount,paymentMode,payments.map(({method,amount,paymentAccountId,notes})=>[method,amount,paymentAccountId,notes]),
        paymentReceivedAt,isInstallment,installmentProvider,installmentReference,installmentPaymentAccountId,paymentDueDate,deliveryDebtReason])}
      restore={()=>{
        defer(deferContact)
        setCustomerId(customerId);setCustomerName(customerName);setCustomerPhone(customerPhone);setCustomerEmail(customerEmail)
        setCustomerAddress(customerAddress);setCustomerNotes(customerNotes);setCustomerHistory(customerHistory)
        setCart(cart);setDiscounts(discounts);setPromotionId(promotionId);setVoucherCode(voucherCode);voucherMutation.reset()
        setShowManualDiscount(showManualDiscount);setManualDiscountName(manualDiscountName);setManualDiscountAmount(manualDiscountAmount)
        setPaymentMode(paymentMode);setSettlementMode(settlementMode);setReceiptAmount(receiptAmount);setPayments(payments)
        setSalesOrderStatus(salesOrderStatus);setReserveInventory(reserveInventory);setPaymentReceivedAt(paymentReceivedAt)
        setIsInstallment(isInstallment);setInstallmentProvider(installmentProvider);setInstallmentReference(installmentReference)
        setInstallmentPaymentAccountId(installmentPaymentAccountId);setDeliveryDebtReason(deliveryDebtReason)
        setPaymentDueDate(paymentDueDate);paymentDueCustomized.current=dueChanged
        setInvoiceDate(invoiceDate);setNotes(notes);setPrintNotes(printNotes)
      }}
      total={total} received={requestedPaymentTotal} outstanding={outstanding} status={salesOrderStatus}
      savedPayment={original?.repairWorkflowEnabled ? savedPayment : undefined}
      payment={original ? <section className="ri-card"><strong>Thanh toán</strong>
        <p>Đã ghi nhận {currency.format(original.paidAmount)} · Còn {currency.format(original.outstandingAmount)}</p>
        {original.isInstallment && <p>Trả góp · {original.installmentProvider} · {original.installmentReference}</p>}
        {original.payments.length>0 && <PaymentHistory payments={original.payments}/>}
        <p>Bàn giao và thu thêm tại Chi tiết phiếu.</p></section>
      : <SalePayment status={salesOrderStatus} delivery={v=>{
        setSalesOrderStatus(v)
        if(v==='Delivered'||v==='Draft')setReserveInventory(false)
        if(!isInstallment && isPartialReceipt)setSettlementMode(settlementFor(v,settlementMode,receiptAmount,receiptOutstanding))
      }} reserve={reserveInventory} hold={setReserveInventory} allowReserve={access.reserve} allowDebt={access.debt}
      total={total} remaining={outstanding} settlement={mode} amount={receiptAmount} receive={v=>{
        setReceiptAmount(v);if(v>0 && v===receiptOutstanding) changeSettlementMode('FullPayment')
      }} settle={v=>{changeSettlementMode(v);if(v==='Deposit'||v==='PartialPayment')setReceiptAmount(0)}}
      mode={paymentMode} method={changePaymentMode} payments={payments} update={updatePayment}
      accounts={accounts} providers={installmentProvidersQuery.data??[]} receivedAt={paymentReceivedAt} date={setPaymentReceivedAt}
      due={paymentDueDate} setDue={v=>{setPaymentDueDate(v);paymentDueCustomized.current=true}}
      reason={deliveryDebtReason} setReason={setDeliveryDebtReason}
      installment={isInstallment} finance={v=>{changeSaleMode(v);setPayments([newPayment()]);setDeliveryDebtReason('')
        if(v)setPaymentDueDate(addDaysToLocalDateTime(invoiceDate,2))
        else {setInstallmentProvider('');setInstallmentReference('')}
      }} provider={installmentProvider} setProvider={setInstallmentProvider} reference={installmentReference}
      setReference={setInstallmentReference} partnerBank={installmentPaymentAccountId} setPartnerBank={setInstallmentPaymentAccountId}/>}
      summary={<>
        <p>{reserveInventory && 'Giữ hàng · '}{original ? 'Đã ghi nhận '+currency.format(original.paidAmount)
          : !requestedPaymentTotal ? 'Chưa thu' : (isInstallment ? 'Trả trước' : mode==='FullPayment' ? 'Thu đủ' : mode==='Deposit' ? 'Đặt cọc' : 'Thu một phần')}</p>
        {resolvedPayments.filter(x=>x.amount>0).map(x=><p key={x.key}>{x.method==='Cash'?'Tiền mặt':accountName(x.paymentAccountId) || 'Chuyển khoản'} · {currency.format(x.amount)}</p>)}
        {!!requestedPaymentTotal && <small>Thực nhận · {paymentReceivedAt.replace('T',' ')}</small>}
        {isInstallment && <p>{installmentProvider} · {accountName(installmentPaymentAccountId)} · Dự kiến {currency.format(outstanding)} vào {paymentDueDate.replace('T',' ')}</p>}
        {!isInstallment && salesOrderStatus==='Delivered' && outstanding>0 && <p>Hạn {paymentDueDate.replace('T',' ')} · {deliveryDebtReason}</p>}
        <strong>Còn lại · {currency.format(outstanding)}</strong>
      </>}
      info={<>
        <p>Người lập · {original?.issuer.name || user?.fullName}</p>
        <label>Ngày lập<input type="datetime-local" disabled={!!original} value={invoiceDate} onChange={e=>changeInvoiceDate(e.target.value)}/></label>
        <label>Ghi chú nội bộ<textarea value={notes} rows={2} placeholder={suggestedNotes} onChange={e=>setNotes(e.target.value)}/></label>
        <label>Ghi chú trên phiếu in<textarea value={printNotes} maxLength={2000} rows={2} onChange={e=>setPrintNotes(e.target.value)}/></label>
      </>}
      validate={()=> !invoiceDate ? 'Chọn ngày lập hóa đơn.' : getSubmitError()}
      save={async retry=>{
        if (readonly) throw new Error('Không có quyền lưu.')
        const excess=adjusting && original && total!==original.totalAmount ? Math.max(0,original.paidAmount-total):0
        if(!retry && excess && !confirm('Thu dư '+currency.format(excess)+'. Giữ nguyên khoản đã thu và lưu giá mới? Chưa thực hiện hoàn tiền.'))
          throw new Error('Chưa lưu thay đổi.')
        if(!retry) lastSaleRequest.current=buildRequest(excess)
        if(!lastSaleRequest.current) throw new Error('Hãy kiểm tra lại yêu cầu.')
        const result=await saveInvoice(lastSaleRequest.current)
        if(!result.id || result.type!=='Sale' || (original && (result.id!==original.id || result.number!==original.number)))
          throw new Error('Phản hồi không khớp mã phiếu.')
        client.setQueryData(['sales-invoice',result.id],result)
        for(const key of ['sales-invoices','sales-summary','customer-history','customers','intake-products','products','invoice-print','dashboard-summary','report-panel','revenue-report'])
          void client.invalidateQueries({queryKey:[key]})
        return result
      }} onClose={onClose} onNew={startNew} finish={(id,action)=>onCreated(id,undefined,'Sale',action)}/>
    {revision && administrator && original && !original.archived &&
      <AdminRevision invoice={original} close={()=>showRevision(false)}
        saleWorkflow={onOverview ? () => { showRevision(false); onOverview(original) } : undefined}
        done={updated=>{
          showRevision(false)
          client.setQueryData(['sales-invoice',updated.id],updated)
          void client.invalidateQueries()
          onCreated(updated.id, undefined, 'Sale', 'view')
        }}/>}
    </>
  }

  if (intake) {
    const original: SalesInvoiceDetails | undefined = editingIntake ? saved : undefined
    const readOnly = !!original && (locked || original.archived || (!administrator && !hasPermission('sales.manage')) || !original.repairWorkflowEnabled ||
      !savedMachines.length || (!administrator && (['Stopped','Cancelled'].includes(repairStatus) ||
        savedMachines.some(m => m.statusHistory?.some(h => h.toStatus === 'Stopped')))))
    const quoteLocked = !!original && !adjusting && (notesOnly || !!original.inventoryPostedAtUtc ||
      !!original.revenueRecognizedAtUtc || !!original.deliveredAtUtc || original.payments.some(pay => pay.isRefund || pay.isScheduled))
    return <>
    <IntakeHistory.Provider value={{Editor:SalesInvoiceDialog, openIds:[...(parentIntake?.openIds ?? []), ...(original ? [original.id] : [])]}}>
    <RepairIntake cardProps={cardProps} voiceAllowed={!!(enableVoice && (voiceFeatures.data?.pwa||voiceFeatures.data?.zaloText||voiceFeatures.data?.zaloVoice))}
    startVoice={voice}
    setDue={value=>setExpectedReturnAt(toDateTimeLocal(new Date(value)))}
    original={original} readOnly={readOnly} notesOnly={notesOnly} quoteLocked={quoteLocked}
    lockedMachines={adjusting ? [] : savedMachines.filter(m => deliveredIds.has(m.id) || m.status === 'Stopped' || m.status === 'Cancelled').map(m => m.id)}
    canAddMachine={!quoteLocked && !allHandedOver}
    initialPhotos={original ? savedPhotos(original.id, slots.data ?? []) : {}}
    canChangeCustomer={!original || (adjusting && !!original.customerPhone)} canSearch={hasPermission('products.read')}
    adminRevision={administrator && original && !original.archived ? () => showRevision(true) : undefined}
    extra={changed => <>
      {customerId && hasPermission('customers.read') && <>
        <p>{customerName} · {customerPhone}</p>
        {customerEmail && <p>{customerEmail}</p>}{customerAddress && <p>{customerAddress}</p>}
        <button onClick={() => setOrdersFor(ordersFor ? '' : customerId)}>Lịch sử mua hàng</button>
        {!!ordersFor && <CustomerOrders key={customerId} customerId={customerId}/>}
      </>}
      {onOverview && original && <button disabled={changed} onClick={() => onOverview(original)}>Tiến độ và thanh toán</button>}
      {pickupReady && <button disabled={changed} onClick={pickupFromEditor}>Trả máy</button>}
      {changed && original && <small>Lưu thay đổi trước khi chuyển nghiệp vụ.</small>}
    </>}
    restore={() => {
      defer(deferContact)
      setCustomerId(customerId); setCustomerName(customerName); setCustomerPhone(customerPhone)
      setCustomerEmail(customerEmail); setCustomerAddress(customerAddress); setCustomerNotes(customerNotes); setCustomerHistory(customerHistory)
      setRepairDevices(repairDevices); setInvoiceDate(invoiceDate); setExpectedReturnAt(expectedReturnAt)
      setNotes(notes); setPrintNotes(printNotes); setCart(cart); setDiscounts(discounts)
      setShowManualLine(showManualLine); setManualLineName(manualLineName); setManualLinePrice(manualLinePrice)
      setManualLineWarranty(manualLineWarranty); setManualLineUnit(manualLineUnit)
      setPromotionId(promotionId); setVoucherCode(voucherCode); voucherMutation.reset()
      setShowManualDiscount(showManualDiscount); setManualDiscountName(manualDiscountName); setManualDiscountAmount(manualDiscountAmount)
      setSettlementMode(settlementMode); setPaymentMode(paymentMode); setReceiptAmount(receiptAmount)
      setPayments(payments); setPaymentReceivedAt(paymentReceivedAt)
    }}
    addPicks={picks => {
      if (!picks.length) return
      const additions = picks.flatMap(({product,quantity}) => product.hasSerials
        ? Array.from({length:quantity}, () => productLine(product))
        : [{...productLine(product), quantity}])
      setCart(rows => [...rows, ...additions])
      if (!original) setDiscounts(rows => rows.filter(d => d.source !== 'Voucher'))
    }}
    customer={{ id: customerId, phone: customerPhone, name: customerName, deferred:deferContact }} later={later}
    selectCustomer={value => {
      setCustomerId(value.id)
      setCustomerName(value.fullName)
      setCustomerPhone(value.phone ?? '')
      setCustomerEmail(value.email ?? '')
      setCustomerAddress(value.address ?? '')
      setCustomerNotes(value.notes ?? '')
      setCustomerHistory(value.id ? value as CustomerLookup : null)
    }}
    devices={repairDevices} change={updateRepairDevice} setDevices={setIntakeDevices} newDevice={newRepairDevice}
    history={historyCustomerId ? { id: historyCustomerId, source: repairHistory } : undefined}
    services={serviceTypesQuery} toggleService={toggleRepairServiceType}
    prices={(device,remove) => device.services.map(service => {
      const name = savedMachines.find(m => m.id === device.id)?.services?.find(s => s.id === service.serviceTypeId)?.name ??
        serviceTypesQuery.data?.find(s => s.id === service.serviceTypeId)?.name ?? 'Dịch vụ'
      const id = service.serviceTypeId
      const inputId = 'ri-amount-' + device.key + '-' + id
      return <div key={id} className="ri-service">
        <div className="ri-row"><strong>{name}</strong>
          <button type="button" aria-label={'Xóa dịch vụ ' + name} onClick={()=>remove(id,name)}><Trash2 size={18}/></button></div>
        <div className="ri-pair">
          <label>Báo giá (VNĐ)<MoneyInput id={inputId} ariaLabel={'Giá dịch vụ ' + name} value={service.amount}
            pending={service.pending} onEmpty={()=>updateRepairServiceAmount(device.key,id,0,true)}
            onChange={v=>updateRepairServiceAmount(device.key,id,v)}/></label>
          <label>Bảo hành<input list={inputId+'-bh'} value={service.warrantyPeriod} maxLength={50}
            onChange={e=>updateRepairServiceWarranty(device.key,id,e.target.value)}/></label>
          <datalist id={inputId+'-bh'}>{warrantyOptions.map(w=><option key={w} value={w}/>)}</datalist>
        </div>
        <label>Mô tả dịch vụ<input maxLength={500} value={service.notes} placeholder="Chi tiết, linh kiện, tình trạng…"
          onChange={e=>updateRepairServiceNotes(device.key,id,e.target.value)}/></label>
      </div>
    })}
    invoiceDate={invoiceDate} due={expectedReturnAt} issuer={original?.issuer?.name || user?.fullName || 'Nhân viên'}
    dates={<div className="ri-pair">
      {original && !adjusting ? <div>Ngày lập phiếu<p>{new Date(original.invoiceDateUtc).toLocaleDateString('vi-VN')}</p></div> : <div>Ngày lập phiếu<VietnameseDateInput key={invoiceDate} ariaLabel="Ngày lập phiếu" value={invoiceDate} onChange={adjusting ? setInvoiceDate : changeInvoiceDate} required/></div>}
      <div>Ngày hẹn trả *<VietnameseDateInput key={expectedReturnAt} ariaLabel="Ngày dự kiến trả máy" value={expectedReturnAt} onChange={setExpectedReturnAt} required/></div>
    </div>}
    notes={notes} internalNote={invoicePurpose} printNotes={printNotes} notesFields={<>
      {repairNoteField}
      <label>Ghi chú trên phiếu in<textarea value={printNotes} placeholder="Thông tin dành cho khách" maxLength={2000} onChange={e => setPrintNotes(e.target.value)} rows={2}/></label>
    </>}
    savedPayment={original ? savedPayment : undefined}
    payment={original ? null : paymentSection}
    paymentError={original ? '' : paymentIssue()}
    paymentSummary={<>
      <p>{!requestedPaymentTotal ? 'Thanh toán sau' : outstanding > 0 ? 'Nhận đặt cọc' : 'Thu đủ'}</p>
      {resolvedPayments.filter(x=>x.amount>0).map(x=><p key={x.key}>
        {x.method==='Cash'?'Tiền mặt':accountsQuery.data?.find(a=>a.id===x.paymentAccountId)?.bankName || 'Chuyển khoản'} · {currency.format(x.amount)}
      </p>)}
      {!!requestedPaymentTotal && <small>Thực nhận · {paymentReceivedAt.replace('T',' ')} (giờ Việt Nam)</small>}
    </>}
    repairSubtotal={repairSubtotal} saleSubtotal={saleSubtotal} reduction={reduction} products={productSection} promotions={discountSection}
    lines={cart} discounts={resolvedDiscounts} subtotal={subtotal} total={total} paid={paid} outstanding={outstanding}
    voucherBusy={voucherMutation.isPending} paymentMode={settlementMode}
    pendingLine={showManualLine && !!(manualLineName.trim() || manualLinePrice)}
    pendingOffer={!!(voucherCode.trim() || promotionId || (showManualDiscount && (manualDiscountName.trim() || manualDiscountAmount)))}
    recheckOffers={async () => {
      if (discounts.some(d => d.source === 'Promotion')) await promotionsQuery.refetch({throwOnError: true})
      const vouchers = await Promise.all(discounts.filter(d => d.voucherCode && !original?.discounts.some(old => old.id === d.key)).map(async d => {
        const result = await validateVoucher(d.voucherCode!)
        return { ...d, amount: result.discountAmount, name: result.name }
      }))
      setDiscounts(rows => rows.map(row => vouchers.find(v => v.key === row.key) ?? row))
    }}
    validate={getSubmitError} request={buildRequest} create={createInvoice}
    update={async () => {
      if (!original || !invoiceId || original.id !== invoiceId || readOnly) throw new Error('Không thể sửa phiếu này.')
      const excess = adjusting && original.totalAmount !== total ? Math.max(0,original.paidAmount - total) : 0
      if (excess && !confirm('Thu dư ' + currency.format(excess) + '. Giữ nguyên khoản đã thu và lưu giá mới? Chưa thực hiện hoàn tiền.'))
        throw new Error('Chưa lưu thay đổi.')
      const result = await saveInvoice(buildRequest(excess))
      if (result.id !== original.id || result.number !== original.number || result.type !== 'Repair') throw new Error('Phản hồi không khớp mã phiếu.')
      return result
    }}
    onClose={onClose} onFinish={(invoice, action) => {
      client.setQueryData(['sales-invoice', invoice.id], invoice)
      client.removeQueries({queryKey:['intake-photos',invoice.id], type:'inactive'})
      void client.invalidateQueries({queryKey:['intake-photos', invoice.id], refetchType:'none'})
      void client.invalidateQueries({queryKey:['customer-repair-history']})
      void client.invalidateQueries({queryKey:['invoice-print',invoice.id]})
      onCreated(invoice.id, undefined, 'Repair', action)
    }}/>
    </IntakeHistory.Provider>
    {revision && administrator && original && !original.archived && <AdminRevision invoice={original} close={() => showRevision(false)}
      pickup={pickupReady ? pickupFromEditor : undefined}
      cancelRepair={actionAvailable && !deliveredIds.size && onOverview ? () => onOverview(original) : undefined}
      saleWorkflow={onOverview ? () => onOverview(original) : undefined}
      done={updated => {
        client.setQueryData(['sales-invoice',updated.id],updated)
        void client.invalidateQueries()
        onCreated(updated.id, undefined, 'Repair', 'view')
      }}/>}
    </>
  }
  return <><div className="sales-editor-backdrop">
    <form onChangeCapture={event => {
      setSavedMessage('')
      if (!(event.target instanceof Element && event.target.closest('.inline-repair-progress, .mtl-balance'))) dirty.current = true
    }} ref={editorForm} className="sales-editor" onSubmit={event => { if (progressBusy || reviewing || deleting || createMutation.isPending) event.preventDefault(); else submit(event) }} noValidate>
      <header className="sales-editor-head">
        <div><h2 className="invoice-page-title">{invoiceType === 'Sale' ? 'HÓA ĐƠN BÁN HÀNG' : allHandedOver ? 'HOÁ ĐƠN SỬA CHỮA' : 'PHIẾU TIẾP NHẬN'}</h2>{invoiceId && <strong>{invoiceQuery.data?.number}</strong>}</div>
        <div>
          {administrator&&saved&&<button type="button" className="secondary-button" disabled={progressBusy||createMutation.isPending} onClick={()=>{
            if(dirty.current){window.alert('Hãy lưu các thay đổi đang nhập trước khi điều chỉnh trạng thái.');return}
            showRevision(true)
          }}>Điều chỉnh quản trị</button>}
          {invoiceId && pickupReady && <button type="button" className="primary-button" disabled={progressBusy || reviewing || createMutation.isPending} onClick={pickupFromEditor}>Trả máy</button>}
          {invoiceId && onPrint && <button type="button" className="secondary-button invoice-print-action" disabled={progressBusy || createMutation.isPending}
            onClick={() => { if (!dirty.current || window.confirm('In bản đã lưu? Thay đổi chưa lưu sẽ không có trên phiếu in.')) onPrint() }}>
            <Printer size={18} /> In phiếu</button>}
          {!invoiceId && <button type="button" className="secondary-button invoice-print-action save-print-button" disabled={progressBusy || createMutation.isPending} onClick={() => setShowPrintChooser(true)}><Printer size={18} /> Lưu và in phiếu</button>}
          {reviewing ? <button type="button" className="secondary-button" disabled={deleting || progressBusy} key="back-to-edit" onClick={event => { event.preventDefault(); toggleActions() }}>Quay lại chỉnh sửa</button>
            : <button className="primary-button invoice-save-action" disabled={locked || deleting || progressBusy || createMutation.isPending} onClick={() => { pendingPrintMode.current = undefined }}><Save size={18} /> {createMutation.isPending ? 'Đang lưu…' : notesOnly ? 'Lưu ghi chú' : invoiceId ? 'Lưu thay đổi' : invoiceType === 'Repair' ? 'Lưu phiếu tiếp nhận' : 'Lưu hóa đơn'}</button>}
          <button type="button" className="secondary-button invoice-close-action" disabled={progressBusy || deleting || createMutation.isPending} onClick={onClose}><X size={18} aria-hidden="true" />Đóng</button>
        </div>
      </header>
      {invoiceType === 'Sale' && onOverview && <InvoiceTabs editing repair={false} busy={createMutation.isPending} switchView={showProgress} />}

      {savedMessage && !createMutation.isPending && !createMutation.isError && !validationError && <div role="status" className="sales-editor-alert" style={{color:'#067353'}}>{savedMessage}</div>}
      {validationError && <div className="form-alert sales-editor-alert">{validationError}</div>}
      {createMutation.isError && <div className="form-alert sales-editor-alert">{createMutation.error.message}</div>}

      <div ref={actionPanel} className="sales-editor-layout invoice-workspace" onClickCapture={event => {
        if (event.target instanceof Element && event.target.closest('button:not(.status-link)') && !event.target.closest('.mtl-balance, .purchase-log, .orders-toggle, .inline-repair-progress, .repair-stop, .model-expand, .model-history-hint, .model-history, .past-repair-dialog')) dirty.current = true
      }}>
        <aside className="sales-editor-summary" inert={reviewing}>
          <div className="sales-summary-card">
            <div className="sales-section-title"><span><ClipboardPenLine size={19} /></span><div><h3>THÔNG TIN HOÁ ĐƠN</h3></div></div>
            {!invoiceId && <LaterChoice {...later} repair={invoiceType==='Repair'} disabled={fieldsLocked}/>}
            {saved && <AttachPhone invoice={saved} done={onClose}/>}
            {!deferContact && <div inert={fieldsLocked} className="invoice-customer-block">
              {!invoiceId && <PhonePhoto use={number=>{changeContactMode(false);setCustomerPhone(number);setCustomerSuggestionOpen(true)}}/>}
              <div className="customer-lookup-row">
                <label><span>Số điện thoại khách hàng *</span><div className="customer-phone-field"><Phone size={17} /><input type="tel" inputMode="numeric" value={customerPhone} onFocus={() => setCustomerSuggestionOpen(true)} onBlur={() => window.setTimeout(() => setCustomerSuggestionOpen(false), 150)} onChange={(event) => { setCustomerPhone(normalizePhone(event.target.value)); setCustomerId(undefined); setCustomerHistory(null); setCustomerEmail(''); setCustomerAddress(''); setCustomerNotes(''); setCustomerSuggestionOpen(true); lookupMutation.reset() }} placeholder="Gõ từ 3 số để tìm khách hàng…" autoComplete="off" required />
                  {customerSuggestionOpen && typedPhone.length >= 3 && <div className="customer-phone-suggestions">
                    {customerSuggestionsQuery.isError && !findingCustomers && <p role="alert">Không tải được gợi ý. Vui lòng bấm Tra cứu.</p>}
                    {findingCustomers && <p role="status"><span className="search-spinner" aria-hidden="true" /> Đang lọc khách hàng…</p>}
                    {customerSuggestions.map((customer) => <button type="button" key={customer.id} onMouseDown={(event) => event.preventDefault()} onClick={() => selectCustomer(customer)}><span className="suggestion-avatar">{customer.fullName.slice(0, 1).toUpperCase()}</span><span><strong>{customer.fullName}</strong><small>{customer.phone} · {customer.code}</small></span><b>{currency.format(customer.totalSpent)}</b></button>)}
                    {customerSuggestionsQuery.isSuccess && !findingCustomers && customerSuggestions.length === 0 && <p>Chưa có khách hàng khớp số điện thoại này.</p>}
                  </div>}
                </div></label>
                <button type="button" className="secondary-button" disabled={customerPhone.replace(/\D/g, '').length < 8 || lookupMutation.isPending} onClick={() => exactCustomer ? selectCustomer(exactCustomer) : lookupMutation.mutate({ phone: customerPhone })}><Search size={16} /> {lookupMutation.isPending ? 'Đang tìm…' : 'Tra cứu'}</button>
              </div>
              {exactCustomer && !customerId && <div className="customer-choice-callout existing"><CheckCircle2 size={17} /><span><strong>Số điện thoại đã tồn tại</strong><small>Chọn hồ sơ {exactCustomer.fullName} để dùng lịch sử mua hàng.</small></span><button type="button" className="secondary-button" onClick={() => selectCustomer(exactCustomer)}>Chọn khách hàng</button></div>}
              {exactCustomers.length > 1 && !customerId && <div className="customer-choice-callout existing"><CheckCircle2 size={17} /><span><strong>Có {exactCustomers.length} hồ sơ cùng số điện thoại</strong><small>Hãy chọn đúng khách hàng trong danh sách để tránh lưu nhầm hồ sơ.</small></span><button type="button" className="secondary-button" onClick={() => setCustomerSuggestionOpen(true)}>Chọn hồ sơ</button></div>}
              {canCreateCustomer && hasPermission("customers.manage") && <div className="customer-choice-callout new"><UserRoundCog size={17} /><span><strong>Đây là số điện thoại mới</strong><small>Tạo hồ sơ khách hàng trước khi lưu hóa đơn để quản lý thông tin đầy đủ.</small></span><button type="button" className="secondary-button" onClick={() => setShowCustomerEditor(true)}>Tạo khách hàng mới</button></div>}
              {lookupMutation.isError && !canCreateCustomer && exactCustomers.length === 0 && <div className="inline-note neutral">{lookupMutation.error.message}</div>}
              {customerId && <CustomerCard {...cardProps} source={invoiceType==='Sale'?'sale':'repair'} change={fieldsLocked?undefined:()=>{
                if(invoiceType==='Repair'&&!confirm('Đổi khách trên phiếu sửa chữa? Kiểm tra máy và ảnh trước khi lưu.'))return
                setCustomerId(undefined);setCustomerHistory(null);setCustomerName('');setCustomerPhone('');setCustomerEmail('');setCustomerAddress('');setCustomerNotes('');lookupMutation.reset()
              }}/>}
              {customerId && <div className="customer-found"><CheckCircle2 size={17} /><div><strong>{customerName}{selectedCustomerHistory?.code ? ` · ${selectedCustomerHistory.code}` : ''}</strong><small>{selectedCustomerHistory ? <>Tổng mua <b className="vnd-value">{currency.format(selectedCustomerHistory.totalSpent)}</b></> : 'Đã chọn hồ sơ khách hàng'}</small></div>
                <button type="button" className="secondary-button customer-detail-button orders-toggle" aria-expanded={ordersFor === customerId}
                  onClick={() => setOrdersFor(ordersFor === customerId ? '' : customerId)}><History size={17} /> Đơn đã mua</button>
                </div>}
              {customerId && ordersFor === customerId && <CustomerOrders key={customerId} customerId={customerId} />}
            </div>}
            <div className="summary-invoice-code"><span>Mã phiếu</span><strong>{invoiceQuery.data?.number ?? 'Tự động khi lưu'}</strong></div>
            <div inert={fieldsLocked} className="summary-invoice-meta">
              <label><span>Người lập phiếu</span><input value={invoiceQuery.data?.issuer.name ?? user?.fullName ?? 'Nhân viên'} readOnly /></label>
              <div className="invoice-date-pair">
                <div className="invoice-meta-field"><span>Ngày lập phiếu</span><VietnameseDateInput key={`invoice-date-${invoiceDate}`} ariaLabel="Ngày lập phiếu" value={invoiceDate} onChange={posted ? setInvoiceDate : changeInvoiceDate} required /></div>
                {invoiceType === 'Repair' && (!posted || adjusting) && <div className="invoice-meta-field"><span>Ngày dự kiến trả máy</span><VietnameseDateInput key={`expected-return-${expectedReturnAt}`} ariaLabel="Ngày dự kiến trả máy" value={expectedReturnAt} onChange={setExpectedReturnAt} required /></div>}
              </div>
              {invoiceType === 'Sale'
                ? <label><span>Trạng thái giao hàng</span><select disabled={posted} value={salesOrderStatus} onChange={(event) => setSalesOrderStatus(event.target.value as SalesOrderStatus)}>
                  <option value="Draft">Nháp</option>
                  <option value="Confirmed">Đã xác nhận</option>
                  <option value="AwaitingDelivery">Chờ giao hàng</option>
                  <option value="Delivered">Đã giao hàng</option>
                </select></label>
                : null}
            </div>
            <div className="summary-divider" />
            <h3>{invoiceType === 'Sale' ? `${cart.length} sản phẩm` : `${repairDevices.length} máy sửa chữa`}</h3>
            <dl>
              {invoiceType === 'Repair' && <>
                <div><dt>Chi phí sửa chữa</dt><dd>{currency.format(repairSubtotal)}</dd></div>
                <div><dt>Sản phẩm và dịch vụ thêm</dt><dd>{currency.format(saleSubtotal)}</dd></div>
              </>}
              <div><dt>Tạm tính</dt><dd>{currency.format(subtotal)}</dd></div>{promotionDiscount > 0 && <div className="discount"><dt>Khuyến mãi</dt><dd>− {currency.format(promotionDiscount)}</dd></div>}{voucherDiscount > 0 && <div className="discount"><dt>Voucher</dt><dd>− {currency.format(voucherDiscount)}</dd></div>}<div className="grand-total"><dt>Khách cần trả</dt><dd>{currency.format(total)}</dd></div><div><dt>Đã thanh toán</dt><dd className="paid">{currency.format(paid)}</dd></div><div className="remaining"><dt>{isInstallment ? 'Banking dự kiến' : 'Còn phải thu'}</dt><dd>{currency.format(outstanding)}</dd></div></dl>
            {paid > total && <div className="inline-note danger">Số tiền nhận đang vượt tổng hóa đơn.</div>}
            {isInstallment && outstanding > 0 && <div className="installment-summary"><Clock3 size={17} /><span><strong>Khoản banking tự động</strong><small>{paymentDueDate ? `Lên lịch: ${formatVietnameseDate(paymentDueDate)}` : 'Chưa chọn ngày dự kiến'}</small></span></div>}
            {invoiceType === 'Repair' && invoiceId && !pickupReady && onOverview && <button type="button" className="secondary-button status-link" disabled={progressBusy || createMutation.isPending} onClick={showProgress}>
              {allHandedOver ? 'Xem thanh toán' : 'Xem phiếu và thanh toán'}
            </button>}
            {notesOnly && <small>Chỉ được sửa ghi chú</small>}
            {adjusting && saved && saved.paidAmount > total && <div className="form-alert" role="status">
              Thu dư {currency.format(saved.paidAmount-total)} · Chưa hoàn tiền
            </div>}
            <div inert={locked} className="invoice-note-card invoice-notes-compact">
            <div className="invoice-notes-grid">
              {invoiceType === 'Repair' ? repairNoteField :
                <label className="invoice-notes-field"><span>Nội dung hiển thị nội bộ</span><textarea value={posted ? notes : notes || suggestedNotes} onChange={(event) => setNotes(!posted && event.target.value === suggestedNotes ? '' : event.target.value)} placeholder="Nội dung dành cho nhân viên" rows={2} /></label>}
              <label className="invoice-notes-field print-notes-field"><span>Ghi chú trên phiếu in</span><textarea value={printNotes} onChange={(event) => setPrintNotes(event.target.value)} placeholder="Thông tin cần hiển thị khi in bill" rows={2} maxLength={2000} /></label>
            </div>
            </div>
          </div>
          {!posted && !invoiceId && invoiceType==='Repair' && paymentSection}
          {invoiceId && saved?.repairWorkflowEnabled && savedPayment(true)}
        </aside>
        <main className="sales-editor-main">
          {invoiceType === 'Sale' && invoiceQuery.data && !notesOnly && onDelete &&
            ['Draft', 'Confirmed', 'AwaitingDelivery'].includes(invoiceQuery.data.salesOrderStatus ?? '') &&
            (!invoiceQuery.data.archiveOnDelete || administrator) && <section className="sales-section repair-stop">
            <button type="button" className="invoice-action-toggle" aria-expanded={actionsOpen} disabled={deleting}
              onClick={toggleActions}><Trash2 size={16} /> {invoiceQuery.data.archiveOnDelete ? 'Hủy và lưu trữ hóa đơn' : 'Xóa hóa đơn'}</button>
            {actionsOpen && <div className="invoice-action-body">
              <p>Hóa đơn {invoiceQuery.data.number} · {invoiceQuery.data.customerName} · <b>{currency.format(invoiceQuery.data.totalAmount)}</b></p>
              {deleteError && <div className="form-alert" role="alert">{deleteError}</div>}
              {invoiceQuery.data.payments.length || invoiceQuery.data.paidAmount > 0
                ? <p>Đã có giao dịch hoặc lịch thanh toán. Mở Giao hàng & thanh toán để kiểm tra nghiệp vụ trả hàng.</p>
                : <button type="button" className="secondary-button danger" disabled={deleting}
                    onClick={() => onDelete(invoiceQuery.data!)}>{invoiceQuery.data.archiveOnDelete ? 'Hủy và lưu trữ phiếu nhập nhầm' : 'Xóa hóa đơn nhập nhầm'}</button>}
            </div>}
          </section>}

          {invoiceType === 'Repair' && <section className="sales-section repair-intake-card">
            <div className="repair-section-toolbar" inert={reviewing || repairLocked}>
              <div className="sales-section-title"><span><Wrench size={19} /></span><div><h3>THÔNG TIN MÁY SỬA CHỮA</h3></div></div>
              <button type="button" className="secondary-button" disabled={repairLocked || progressBusy || createMutation.isPending} onClick={() => setRepairDevices((current) => [...current, newRepairDevice()])}><Plus size={17} /> Thêm máy</button>
            </div>
            {invoiceId && invoiceQuery.data && !notesOnly && <SalesInvoiceDetailsDialog invoiceId={invoiceId}
              onDelete={notesOnly ? undefined : onDelete} deleteError={deleteError}
              inline={{ actionsOpen, toggle: toggleActions, deleting, beforeChange: () => !dirty.current && !createMutation.isPending, busy: setProgressBusy }}
              onClose={onClose} onChanged={() => {
                editToken.current=client.getQueryData<SalesInvoiceDetails>(['sales-invoice',invoiceId])?.concurrencyToken
                void client.invalidateQueries({ queryKey: ['sales-invoices'] })
                void client.invalidateQueries({ queryKey: ['sales-summary'] })
                void client.invalidateQueries({ queryKey: ['customer-history'] })
                void client.invalidateQueries({ queryKey: ['customers'] })
              }} />}
            <div className="repair-device-list" inert={reviewing || fieldsLocked}>
              {repairDevices.map((device, index) => {
                const delivered = !!device.id && deliveredIds.has(device.id)
                return <article className="repair-device-card" key={device.key}>
                <header><div><span className="repair-device-number">Máy {index + 1}</span><strong>{device.deviceModel.trim() || 'Chưa nhập model'}</strong>{delivered && <small>Đã trả máy</small>}</div>{!device.id && repairDevices.length > 1 && <button type="button" className="icon-button danger" onClick={() => setRepairDevices((current) => current.filter((item) => item.key !== device.key))} aria-label={`Xóa máy ${index + 1}`}><Trash2 size={17} /></button>}</header>
                <fieldset disabled={!adjusting && (delivered || repairLocked)} inert={!adjusting && delivered} style={{ display: 'contents' }}>
                <div className="sales-form-grid repair-device-fields">
                  <label><span>Model máy *</span><input value={device.deviceModel} onChange={(event) => updateRepairDevice(device.key, { deviceModel: event.target.value })} placeholder="Ví dụ: Dell Latitude 7420" autoComplete="off" required /></label>
                  <label><span>Phụ kiện nhận kèm</span><input value={device.accessories} onChange={(event) => updateRepairDevice(device.key, { accessories: event.target.value })} placeholder="Sạc, túi, chuột…" /></label>
                  <label><span>Tình trạng</span><input value={device.deviceCondition} onChange={(event) => updateRepairDevice(device.key, { deviceCondition: event.target.value })} placeholder="Có thể để trống" /></label>
                  {historyCustomerId && !device.id && <RepairModelHistory key={historyCustomerId} customerId={historyCustomerId} history={repairHistory}
                    model={device.deviceModel} onSelect={deviceModel => updateRepairDevice(device.key, { deviceModel })} />}
                  <label className="repair-customer-request"><span>Yêu cầu sửa chữa</span><input value={device.customerRequest} onChange={(event) => updateRepairDevice(device.key, { customerRequest: event.target.value })} placeholder="Ví dụ: Máy không lên nguồn, cần kiểm tra và báo giá" /></label>
                </div>
                <div className="repair-service-types">
                  <span>Loại dịch vụ dự kiến</span>
                  <div>{serviceTypesQuery.data?.filter((item) => item.isActive).map((item) => <label className={device.services.some((service) => service.serviceTypeId === item.id) ? 'is-selected' : ''} key={item.id}><input type="checkbox" checked={device.services.some((service) => service.serviceTypeId === item.id)} onChange={() => toggleRepairServiceType(device.key, item.id)} /><span>{item.name}</span></label>)}</div>
                  {!serviceTypesQuery.isLoading && device.services.length === 0 && <small>Có thể chọn sau khi kỹ thuật viên chẩn đoán và báo giá.</small>}
                </div>
                </fieldset>
                <fieldset disabled={!adjusting && (delivered || repairLocked)} style={{ display: 'contents' }}>
                {device.services.length > 0 && <div className="repair-service-prices">
                  <div className="repair-service-prices-head"><span>Dịch vụ đã chọn</span><span>Ghi chú</span><span>Bảo hành</span><span>Giá dịch vụ</span></div>
                  {device.services.map((service) => {
                    const serviceType = serviceTypesQuery.data?.find((item) => item.id === service.serviceTypeId)
                    const serviceName = serviceType?.name ?? 'Dịch vụ'
                    return <div className="repair-service-price-row" key={service.serviceTypeId}><strong>{serviceName}</strong><input value={service.notes} onChange={(event) => updateRepairServiceNotes(device.key, service.serviceTypeId, event.target.value)} placeholder="Ví dụ: LCD 15.6 inch, loa trong…" aria-label={`Ghi chú ${serviceName}`} /><select value={service.warrantyPeriod} onChange={(event) => updateRepairServiceWarranty(device.key, service.serviceTypeId, event.target.value)} aria-label={`Bảo hành ${serviceName}`}>{withCurrentOption(warrantyOptions, service.warrantyPeriod).map((warranty) => <option key={warranty}>{warranty}</option>)}</select><MoneyInput ariaLabel={`Giá dịch vụ ${serviceName}`} value={service.amount} onChange={(value) => updateRepairServiceAmount(device.key, service.serviceTypeId, value)} /></div>
                  })}
                  <div className="repair-service-total"><span>Tổng chi phí máy {index + 1}</span><strong>{currency.format(device.services.reduce((sum, service) => sum + service.amount, 0))}</strong></div>
                </div>}
                </fieldset>
              </article>
              })}
            </div>
          </section>}

          {productSection}

          {discountSection}

        </main>

      </div>
    </form>
  </div>
  {!posted && invoiceType==='Sale' && <dialog ref={checkout} className="sale-checkout" aria-label="Thanh toán hóa đơn"
    onCancel={e=>{if(createMutation.isPending)e.preventDefault()}}
    onClose={()=>{pendingPrintMode.current=undefined;setValidationError('');createMutation.reset()}}>
    <div style={{display:'flex',justifyContent:'space-between',padding:'18px 22px',background:'#f6f8fb'}}><strong>Khách cần trả</strong><strong style={{color:'#c31c29'}}>{currency.format(total)}</strong></div>
    {paymentSection}
    {(validationError||createMutation.isError)&&<div role="alert" className="form-alert">{validationError||createMutation.error?.message}</div>}
    <footer>
      <button type="button" className="secondary-button" disabled={createMutation.isPending} onClick={()=>checkout.current?.close()}>Quay lại</button>
      <button type="button" className="primary-button" disabled={createMutation.isPending} onClick={()=>editorForm.current?.requestSubmit()}>
        {createMutation.isPending?'Đang lưu…':checkoutPrint?'Xác nhận lưu và in':'Xác nhận lưu'}
      </button>
    </footer>
  </dialog>}
  {revision&&saved&&<AdminRevision invoice={saved} close={()=>showRevision(false)}
    pickup={pickupReady ? () => { showRevision(false); pickupFromEditor() } : undefined}
    cancelRepair={invoiceType === 'Repair' && actionAvailable && !deliveredIds.size ? () => { showRevision(false); setActionsOpen(true) } : undefined}
    saleWorkflow={onOverview ? () => { showRevision(false); showProgress() } : undefined}
    done={updated=>{
    hydratedInvoiceId.current=null
    dirty.current=false
    client.setQueryData(['sales-invoice',updated.id],updated)
    void client.invalidateQueries()
    showRevision(false)
    setSavedMessage('Đã điều chỉnh '+updated.number)
  }}/>}
  {showPrintChooser && <div className="modal-backdrop save-print-backdrop" role="dialog" aria-modal="true" aria-label="Chọn loại phiếu in" onMouseDown={() => setShowPrintChooser(false)}>
    <section className="modal-card save-print-dialog" onMouseDown={(event) => event.stopPropagation()}>
      <span className="eyebrow accent">LƯU VÀ IN PHIẾU</span>
      <h3>Chọn loại máy in</h3>
      <p>Hệ thống sẽ lưu phiếu trước, sau đó mở hộp thoại in để chọn đúng máy in.</p>
      <StoreChoices choose={saveAndPrint} repair={invoiceType === 'Repair'}/>
      <div className="save-print-options">
        <button type="button" onClick={() => saveAndPrint('a4')}><Printer size={24} /><span><strong>In A4</strong><small>Máy in văn phòng · Khổ A4</small></span></button>
        <button type="button" onClick={() => saveAndPrint('bill')}><ReceiptText size={24} /><span><strong>In bill</strong><small>Máy in nhiệt · Khổ 80mm</small></span></button>
      </div>
    </section>
  </div>}
  {showCustomerEditor && <CustomerEditorDialog source={invoiceType==='Sale'?'sale':'repair'} documentId={invoiceId} customerId={customerId} initialValues={{ fullName: customerName, phone: customerPhone, email: customerEmail, address: customerAddress, notes: customerNotes }} onClose={() => setShowCustomerEditor(false)} onSaved={customerSaved} />}
  </>
}

function VietnameseDateInput({ value, onChange, required, ariaLabel }: { value: string; onChange: (value: string) => void; required?: boolean; ariaLabel: string }) {
  const [draft, setDraft] = useState(() => formatVietnameseDate(value))

  function updateDraft(next: string) {
    setDraft(next)
    if (!next.trim()) {
      onChange('')
      return
    }
    const parsed = parseVietnameseDate(next, value)
    if (parsed) onChange(parsed)
  }

  function normalizeDraft() {
    if (!draft.trim()) {
      onChange('')
      return
    }
    const parsed = parseVietnameseDate(draft, value)
    setDraft(parsed ? formatVietnameseDate(parsed) : formatVietnameseDate(value))
  }

  function selectFromCalendar(next: string) {
    const merged = mergeDateWithExistingTime(next, value)
    setDraft(formatVietnameseDate(merged))
    onChange(merged)
  }

  return <div className="vietnamese-datetime-input">
    <input
      type="text"
      inputMode="numeric"
      aria-label={ariaLabel}
      title="Định dạng: ngày/tháng/năm"
      placeholder="dd/MM/yyyy"
      value={draft}
      required={required}
      onChange={(event) => updateDraft(event.target.value)}
      onBlur={normalizeDraft}
    />
    <span className="datetime-picker-control" title="Chọn ngày từ lịch">
      <CalendarDays size={18} />
      <input
        className="datetime-native-picker"
        type="date"
        value={datePartFromLocalDateTime(value)}
        onChange={(event) => selectFromCalendar(event.target.value)}
        onClick={(event) => {
          try { event.currentTarget.showPicker() } catch { /* Browser fallback: native click still opens the control. */ }
        }}
        aria-label={`Chọn ${ariaLabel.toLowerCase()} từ lịch`}
      />
    </span>
  </div>
}

function detectProductServiceTypeCode(name: string, categoryName?: string) {
  const normalized = `${categoryName ?? ''} ${name}`.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/gi, 'd').toUpperCase()
  if (/\b(LAPTOP|NOTEBOOK|MAY TINH XACH TAY)\b/.test(normalized)) return 'LAPTOP'
  if (/\b(PC|DESKTOP|MAY TINH DE BAN|FULL BO)\b/.test(normalized)) return 'PC'
  return ''
}

function isAutomaticSaleNote(value: string | undefined, lines: SalesInvoiceDetails['lines']) {
  if (!value?.trim()) return true
  const productNames = lines.map((line) => line.productName.trim()).filter(Boolean)
  if (productNames.length === 0) return false
  const generatedSummary = productNames.join(' + ')
  const legacyNames = productNames.slice(0, 2)
  const legacySummary = `${legacyNames.join(' + ')}${productNames.length > 2 ? ` + ${productNames.length - 2} sản phẩm khác` : ''}`
  return value.trim() === generatedSummary || value.trim() === legacySummary || value.trim() === productNames[0]
}

function normalizePhone(value: string) {
  return localPhone(value)
}

function normalizeProcessingStatus(status?: RepairStatus): RepairStatus {
  return status ?? 'Received'
}

function withCurrentOption(options: string[], current: string) {
  return current && !options.includes(current) ? [current, ...options] : options
}

function calculateDiscount(type: Promotion['discountType'], value: number, maximum: number | undefined, subtotal: number) {
  const discount = type === 'Percentage' ? subtotal * value / 100 : value
  return Math.max(0, Math.min(subtotal, maximum ? Math.min(discount, maximum) : discount))
}

function discountText(value: number, type: Promotion['discountType']) {
  return type === 'Percentage' ? `${value}%` : currency.format(value)
}

function toDateTimeLocal(date: Date) {
  const offset = date.getTimezoneOffset()
  return new Date(date.getTime() - offset * 60_000).toISOString().slice(0, 16)
}

function formatVietnameseDate(value: string) {
  if (!value) return ''
  const match = value.match(/^(\d{4})-(\d{2})-(\d{2})/)
  if (!match) return ''
  return `${match[3]}/${match[2]}/${match[1]}`
}

function parseVietnameseDate(value: string, existingValue: string) {
  const match = value.trim().match(/^(\d{1,2})\/(\d{1,2})\/(\d{4})$/)
  if (!match) return null
  const [, dayText, monthText, yearText] = match
  const day = Number(dayText)
  const month = Number(monthText)
  const year = Number(yearText)
  const date = new Date(year, month - 1, day)
  if (date.getFullYear() !== year || date.getMonth() !== month - 1 || date.getDate() !== day) return null
  return mergeDateWithExistingTime(`${year}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`, existingValue)
}

function datePartFromLocalDateTime(value: string) {
  return value.match(/^(\d{4}-\d{2}-\d{2})/)?.[1] ?? ''
}

function isPastLocalBusinessDate(value: string) {
  const selectedDate = datePartFromLocalDateTime(value)
  const today = datePartFromLocalDateTime(pickupNow())
  return Boolean(selectedDate && selectedDate < today)
}

function mergeDateWithExistingTime(date: string, existingValue: string) {
  if (!date) return ''
  const time = existingValue.match(/T(\d{2}:\d{2})/)?.[1] ?? '00:00'
  return `${date}T${time}`
}

function addDaysToLocalDateTime(value: string, days: number) {
  const date = value ? new Date(value) : new Date()
  date.setDate(date.getDate() + days)
  return toDateTimeLocal(date)
}

function fromDateTimeLocal(value: string) {
  return value ? new Date(value).toISOString() : null
}

function CustomerOrders({ customerId }: { customerId: string }) {
  const [offset, setOffset] = useState(0)
  const [selected, select] = useState('')
  const history = useQuery({
    queryKey: ['customer-history', customerId, offset],
    queryFn: () => api.get<CustomerLookup>(`/api/customers/${customerId}/history?offset=${offset}`),
  })
  const detail = useQuery({
    queryKey: ['sales-invoice', selected],
    queryFn: () => api.get<SalesInvoiceDetails>(`/api/sales/${selected}`),
    enabled: Boolean(selected),
  })
  const orders = history.data?.invoices ?? []
  const invoice = detail.data
  function move(next: number) { select(''); setOffset(next) }
  return <section className="purchase-log" aria-label="Đơn đã mua">
    {history.isLoading && <p>Đang tải đơn…</p>}
    {history.error && <p role="alert">{history.error.message}</p>}
    {history.data && !orders.length && <p>{offset ? 'Đã hết đơn' : 'Khách chưa có đơn'}</p>}
    {orders.map(order => <div key={order.id}>
      <button type="button" aria-expanded={selected === order.id} onClick={() => select(selected === order.id ? '' : order.id)}>
        <strong>{order.number}</strong><span>{new Date(order.invoiceDateUtc).toLocaleDateString('vi-VN')} · {order.type === 'Sale' ? 'Bán hàng' : 'Sửa chữa'}</span>
        <b>{currency.format(order.totalAmount)}</b>
      </button>
      {selected === order.id && <div className="purchase-lines">
        {detail.isLoading && 'Đang tải chi tiết…'}
        {detail.error && <p role="alert">{detail.error.message}</p>}
        {invoice && <>
          {invoice.lines.map(line => <p key={line.id}><span>{line.productName} × {line.quantity}</span><b>{currency.format(line.lineTotal)}</b></p>)}
          {invoice.repairs?.map(item => <p key={item.id}>{item.deviceModel} · {item.services?.map(service => service.name).join(', ')}</p>)}
          {invoice.discounts.map(d => <p key={d.id}>{d.name}<span>{currency.format(-d.amount)}</span></p>)}
          <p>Đã thu <span className="vnd-value">{currency.format(invoice.paidAmount)}</span> · Còn lại <span className="vnd-value">{currency.format(invoice.outstandingAmount)}</span></p>
        </>}
      </div>}
    </div>)}
    {offset > 0 && <button type="button" className="secondary-button" onClick={() => move(offset - 30)}>Trang trước</button>}
    {orders.length === 30 && <button type="button" className="secondary-button" onClick={() => move(offset + 30)}>Trang sau</button>}
  </section>
}
