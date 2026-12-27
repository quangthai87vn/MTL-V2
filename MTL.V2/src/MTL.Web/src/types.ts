export type UserSession = {
  id: string
  companyId: string
  email: string
  fullName: string
  mustChangePassword: boolean
  roles: string[]
  permissions: string[]
}

export type PagedResult<T> = {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export type Product = {
  id: string
  sku: string
  name: string
  slug?: string
  salePrice: number
  regularPrice?: number
  costPrice: number
  stockQuantity: number
  unit?: string
  availableQuantity?: number
  hasSerials?: boolean
  trackInventory: boolean
  availability: 'InStock' | 'OutOfStock' | 'OnBackorder'
  catalogVisibility?: 'Visible' | 'Catalog' | 'Search' | 'Hidden'
  status: 'Draft' | 'Active' | 'Inactive' | 'Discontinued'
  syncState: 'NotLinked' | 'Synced' | 'PendingPush' | 'PendingPull' | 'Conflict' | 'Failed'
  primaryImageUrl?: string
  brand?: string
  categoryName?: string
  categoryNames: string[]
  tags: ProductTag[]
  wooCategoryId?: number
  wooProductId?: number
  wooPermalink?: string
  createdAtUtc: string
  updatedAtUtc: string
  concurrencyToken: string
}

export type ProductDetails = Omit<Product, 'createdAtUtc' | 'updatedAtUtc' | 'categoryNames'> & {
  categoryNames?: string[]
  shortDescription?: string
  description?: string
  unit: string
  wooCategoryIds: number[]
  images: ProductImage[]
  publishedAtUtc?: string
  syncWarning?: string
  syncErrorCode?: string
  syncTraceId?: string
}

export type ProductTag = {
  wooTagId?: number
  name: string
}

export type ProductImage = {
  wooMediaId?: number
  url: string
  thumbnailUrl?: string
  name?: string
  altText?: string
  position: number
}

export type MediaItem = {
  id: number
  url: string
  thumbnailUrl?: string
  title: string
  altText?: string
  mimeType?: string
  width?: number
  height?: number
  createdAt?: string
}

export type MediaPage = {
  items: MediaItem[]
  total: number
  page: number
  pageSize: number
  uploadEnabled: boolean
  source: 'wordpress' | 'postgresql-cache'
}

export type ProductFilterOptions = {
  categories: Array<{
    name: string
    wooCategoryId?: number
    parentWooCategoryId?: number
    depth: number
    path: string
    count: number
  }>
  brands: Array<{ name: string; count: number }>
  tags: Array<{ name: string; count: number }>
}

export type BulkProductResult = {
  traceId?: string
  processed: number
  failed: number
  errors: string[]
}

export type CustomerValues = {
  completed: number
  openCount: number
  openAmount: number
}

export type Customer = {
  sales?: CustomerValues
  repairs?: CustomerValues
  tradeIns?: CustomerValues | null
  id: string
  code: string
  fullName: string
  phone?: string
  email?: string
  address?: string
  citizenId?: string
  totalSpent: number
  lastPurchaseAtUtc?: string
  invoiceCount?: number
  saleCount?: number
  repairCount?: number
  tradeInCount?: number | null
  updatedAtUtc?: string
  updatedByName?: string
}

export type CustomerDetails = Customer & {
  taxCode?: string
  birthday?: string
  notes?: string
}

export type SalesInvoiceType = 'Sale' | 'Repair'
export type InvoiceStatus = 'Draft' | 'Confirmed' | 'PartiallyPaid' | 'Paid' | 'Cancelled' | 'Refunded'
export type SalesOrderStatus = 'Draft' | 'Confirmed' | 'AwaitingDelivery' | 'Delivered' | 'Cancelled' | 'Returned'
export type DocumentPaymentStatus = 'Unpaid' | 'PartiallyPaid' | 'Paid' | 'Refunded'
export type SalesSettlementMode = 'FullPayment' | 'Deposit' | 'PartialPayment' | 'PayLater'
export type PaymentMethod = 'Cash' | 'BankTransfer'
export type DiscountType = 'FixedAmount' | 'Percentage'
export type SalesDiscountSource = 'Promotion' | 'Voucher' | 'Manual'
export type RepairStatus = 'Stopped' | 'Received' | 'Diagnosing' | 'Quoted' | 'AwaitingCustomerApproval' | 'Repairing' | 'AwaitingParts' | 'RepairCompleted' | 'AwaitingPickup' | 'Delivered' | 'InProgress' | 'ReadyForReturn' | 'Returned' | 'Cancelled'

export type SalesSummary = {
  invoiceTotalToday: number
  collectedToday: number
  outstanding: number
  activeRepairs: number
  readyForReturnRepairs: number
}

export type SalesInvoice = {
  id: string
  number: string
  type: SalesInvoiceType
  customerId?: string
  customerName: string
  customerPhone?: string
  invoiceDateUtc: string
  createdByName: string
  status: InvoiceStatus
  salesOrderStatus?: SalesOrderStatus
  paymentStatus: DocumentPaymentStatus
  deliveredAtUtc?: string
  totalAmount: number
  paidAmount: number
  outstandingAmount: number
  receivedAmount: number
  scheduledAmount: number
  isInstallment: boolean
  paymentDueDateUtc?: string
  repairDeviceModel?: string
  expectedReturnAtUtc?: string
  repairStatus?: RepairStatus
  archived?: boolean
  repairWorkflowEnabled?: boolean
  machines?: {model:string;status?:RepairStatus;repairStartedAtUtc?:string;completedAtUtc?:string;deliveredAtUtc?:string}[]
  repairDeviceCount: number
  repairPendingCount: number
  repairReadyCount: number
  repairReturnedCount: number
  serviceTypes: ServiceType[]
  notes?: string
  customerTotalSpent: number
  customerInvoiceCount: number
  updatedAtUtc: string
  updatedByName?: string
  installmentProvider?: string
  paymentSources: SalesPaymentSource[]
}

export type SalesPaymentSource = {
  method: PaymentMethod
  paymentAccountId?: string
  paymentAccountName?: string
  bankName?: string
  accountNumber?: string
  amount: number
  isScheduled: boolean
}

export type SalesFilterOptions = {
  creators: Array<{ id: string; name: string }>
  paymentAccounts: PaymentAccount[]
}

export type RevenueReportGrouping = 'Day' | 'Month' | 'Year'

export type RevenueReportFilterOptions = {
  creators: Array<{ id: string; name: string }>
  paymentAccounts: Array<{
    id: string
    name: string
    bankName: string
    accountNumber: string
    accountHolder: string
    isActive: boolean
  }>
}

export type RevenueReport = {
  from: string
  to: string
  groupBy: RevenueReportGrouping
  generatedAtUtc: string
  summary: {
    invoiceRevenue: number
    collectedAmount: number
    scheduledAmount: number
    outstandingAmount: number
    invoiceCount: number
    averageInvoiceValue: number
    previousInvoiceRevenue: number
    previousCollectedAmount: number
    revenueChangePercent?: number
    collectedChangePercent?: number
  }
  timeline: Array<{
    label: string
    from: string
    to: string
    invoiceRevenue: number
    collectedAmount: number
    cashAmount: number
    bankAmount: number
    scheduledAmount: number
    invoiceCount: number
  }>
  paymentSources: Array<{
    key: 'cash' | 'bank'
    label: string
    amount: number
    transactionCount: number
    share: number
  }>
  banking: Array<{
    paymentAccountId?: string
    name: string
    bankName: string
    accountNumber?: string
    accountHolder?: string
    actualAmount: number
    scheduledAmount: number
    transactionCount: number
    share: number
  }>
  invoices: Array<{
    id: string
    number: string
    type: SalesInvoiceType
    customerName: string
    invoiceDateUtc: string
    totalAmount: number
    collectedAmount: number
    outstandingAmount: number
    paymentSource: string
    createdByName: string
  }>
}

export type SalesInvoiceDetails = SalesInvoice & {
  sourceQuoteId?: string
  saleWizardEnabled?: boolean
  repairWorkflowEnabled: boolean
  taxAmount?: number
  customerEmail?: string
  customerAddress?: string
  printNotes?: string
  subtotal: number
  discountAmount: number
  promotionId?: string
  promotionName?: string
  promotionDiscountAmount: number
  voucherCode?: string
  voucherDiscountAmount: number
  installmentProvider?: string
  installmentReference?: string
  installmentPaymentAccountId?: string
  installmentPaymentAccountName?: string
  company: CompanySettings
  issuer: { id?: string; name: string; email?: string }
  discounts: SalesDiscountLine[]
  lines: SalesInvoiceLine[]
  payments: SalesPayment[]
  confirmedAtUtc?: string
  returnedAtUtc?: string
  inventoryPostedAtUtc?: string
  revenueRecognizedAtUtc?: string
  archiveOnDelete?: boolean
  refundedAmount: number
  deliveryDebtReason?: string
  concurrencyToken: string
  repair?: RepairOrder
  repairs: RepairOrder[]
}

export type SalesDiscountLine = {
  id: string
  source: SalesDiscountSource
  promotionId?: string
  voucherId?: string
  name: string
  code?: string
  amount: number
  notes?: string
}

export type SalesInvoiceLine = {
  reserved?: boolean
  serialNumbers?: string[]
  id: string
  productId?: string
  sku: string
  productName: string
  quantity: number
  unitName: string
  warrantyPeriod: string
  unitPrice: number
  discountAmount: number
  lineTotal: number
  notes?: string
}

export type SalesPayment = {
  bankName?: string
  id: string
  method: PaymentMethod
  paymentAccountId?: string
  paymentAccountName?: string
  amount: number
  paidAtUtc: string
  isScheduled: boolean
  reference?: string
  notes?: string
  isRefund: boolean
}

export type RepairOrder = {
  id: string
  deviceModel: string
  serialNumber?: string
  accessories?: string
  deviceCondition: string
  customerRequest: string
  technicianAssessment?: string
  estimatedCost: number
  expectedReturnAtUtc?: string
  status: RepairStatus
  technicianUserId?: string
  receivedAtUtc: string
  diagnosedAtUtc?: string
  quotedAtUtc?: string
  customerApprovedAtUtc?: string
  repairStartedAtUtc?: string
  completedAtUtc?: string
  deliveredAtUtc?: string
  concurrencyToken: string
  notes?: string
  serviceTypes: ServiceType[]
  services: RepairService[]
  statusHistory: RepairStatusHistory[]
}

export type RepairStatusHistory = {
  actorName?: string
  fromStatus?: RepairStatus
  toStatus: RepairStatus
  changedAtUtc: string
  technicianUserId?: string
  reason?: string
}

export type RepairService = {
  id: string
  name: string
  code: string
  amount: number
  notes?: string
  warrantyPeriod: string
}

export type ServiceType = {
  id: string
  name: string
  code: string
  isActive: boolean
  displayOrder: number
}

export type PaymentAccount = {
  id: string
  name: string
  bankName: string
  accountNumber: string
  accountHolder: string
  isActive: boolean
  displayOrder: number
}

export type PurchaseStatus = 'InProgress' | 'Processed' | 'Cancelled'

export type TradeInStatus = 'InProgress' | 'Completed' | 'Cancelled'

export type TradeInSummary = {
  completedValue: number
  todayValue: number
  inProgressCount: number
  completedCount: number
}

export type TradeInReceipt = {
  id: string
  number: string
  customerId: string
  customerName: string
  customerPhone?: string
  citizenId?: string
  receivedAtUtc: string
  status: TradeInStatus
  totalAmount: number
  lineCount: number
  totalQuantity: number
  productNames: string[]
  createdByName: string
  updatedAtUtc: string
  notes?: string
}

export type TradeInCustomer = {
  id: string
  code: string
  fullName: string
  phone?: string
  address?: string
  citizenId?: string
}

export type TradeInLine = {
  id: string
  category: string
  productName: string
  quantity: number
  unitName: string
  unitPrice: number
  lineTotal: number
  notes?: string
}

export type TradeInDetails = {
  id: string
  number: string
  customer: TradeInCustomer
  receivedAtUtc: string
  status: TradeInStatus
  totalAmount: number
  notes?: string
  citizenIdFrontImageDataUrl?: string
  citizenIdBackImageDataUrl?: string
  createdByName: string
  updatedAtUtc: string
  revision:string
  hasFront:boolean
  hasBack:boolean
  position:{outstanding:number;offset:number;hasHistory:boolean;payments:{id:string;method:string;amount:number;financialAccountName?:string;effectiveAtUtc:string}[]}
  lines: TradeInLine[]
}

export type Supplier = {
  id: string
  code: string
  name: string
  contactName?: string
  phone?: string
  email?: string
  address?: string
  taxCode?: string
  notes?: string
  isActive: boolean
}

export type PurchaseSummary = {
  processedValue: number
  supplierDebt: number
  receivedToday: number
  inProgressCount: number
}

export type PurchaseInvoice = {
  id: string
  number: string
  supplierId: string
  supplierName: string
  supplierTaxCode?: string
  invoiceDateUtc: string
  receivedAtUtc: string
  dueDateUtc?: string
  status: PurchaseStatus
  subtotal: number
  discountAmount: number
  taxAmount: number
  totalAmount: number
  paidAmount: number
  outstandingAmount: number
  supplierInvoiceNumber?: string
  supplierInvoiceSeries?: string
  warehouseReceiptNumber?: string
  inventoryPosted: boolean
  lineCount: number
  receivedQuantity: number
  notes?: string
}

export type PurchaseInvoiceDetails = Omit<PurchaseInvoice, 'supplierId' | 'supplierName' | 'supplierTaxCode' | 'outstandingAmount' | 'lineCount' | 'receivedQuantity'> & {
  supplier: Supplier
  lines: PurchaseInvoiceLine[]
  payments: PurchasePayment[]
}

export type PurchaseInvoiceLine = {
  id: string
  productId?: string
  sku: string
  productName: string
  quantity: number
  receivedQuantity: number
  unitName: string
  unitCost: number
  discountAmount: number
  vatRate?: number
  taxAmount: number
  lineTotal: number
  serialNumbers: string[]
  notes?: string
}

export type PurchasePayment = {
  id: string
  method: PaymentMethod
  paymentAccountId?: string
  paymentAccountName?: string
  amount: number
  paidAtUtc: string
  notes?: string
}

export type InstallmentProvider = {
  id: string
  name: string
  code: string
  isActive: boolean
  displayOrder: number
}

export type Promotion = {
  id: string
  name: string
  description?: string
  discountType: DiscountType
  value: number
  minimumOrderAmount: number
  maximumDiscountAmount?: number
  startsAtUtc?: string
  endsAtUtc?: string
  isActive: boolean
}

export type Voucher = {
  id: string
  code: string
  name: string
  discountType: DiscountType
  value: number
  minimumOrderAmount: number
  maximumDiscountAmount?: number
  startsAtUtc?: string
  endsAtUtc?: string
  usageLimit?: number
  usedCount: number
  isActive: boolean
}

export type VoucherValidation = {
  id: string
  code: string
  name: string
  discountAmount: number
}

export type CustomerLookup = {
  updatedAtUtc?: string
  taxCode?: string
  sales?: CustomerValues
  repairs?: CustomerValues
  id: string
  code: string
  fullName: string
  phone?: string
  email?: string
  address?: string
  citizenId?: string
  notes?: string
  totalSpent: number
  lastPurchaseAtUtc?: string
  invoices: Array<{
    id: string
    number: string
    included?: boolean
    open?: boolean
    type: SalesInvoiceType
    invoiceDateUtc: string
    status: InvoiceStatus
    totalAmount: number
    paidAmount: number
    outstandingAmount: number
  }>
}

export type CustomerFilterOptions = {
  googleContactsClientId?: string | null
  updaters: Array<{ id: string; name: string }>
}

export type Employee = {
  id: string
  fullName: string
  email: string
  phone?: string
  isActive: boolean
  mustChangePassword: boolean
  lockoutEndUtc?: string
  lastLoginAtUtc?: string
  roles: string[]
}

export type EmployeeRole = {
  id: string
  name: string
  permissions: string[]
  isSystem: boolean
  userCount: number
}

export type PermissionItem = {
  key: string
  group: string
  label: string
}

export type CompanySettings = {
  id?: string
  name: string
  code?: string
  taxCode?: string
  address?: string
  phone?: string
  email?: string
  website?: string
  logoDataUrl?: string
}

export type InvoiceSettings = {
  defaultRepairTurnaroundDays: number
}
