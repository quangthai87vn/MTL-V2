# MTL.V2 – Phân tích hệ thống và phương án nâng cấp nghiệp vụ – Revision 2

> Tài liệu phân tích chỉ đọc đã tích hợp kết quả Independent Software Architect review và phê duyệt có điều kiện.
>
> Phạm vi: bán hàng, sửa chữa, thanh toán, công nợ, doanh thu, nguồn tiền, dòng tiền, tồn kho, báo cáo, phân quyền, migration và dữ liệu lịch sử.
>
> Trạng thái: Phê duyệt thiết kế có điều kiện cho P0.1. Chưa cho phép P0.2, chưa cho phép tạo/chạy database migration và chưa cho phép triển khai production.

| Thuộc tính | Giá trị |
|---|---|
| Phiên bản | Revision 2 |
| Ngày cập nhật | 01/12/2026 – Asia/Ho_Chi_Minh |
| Phạm vi được phép | Chốt thiết kế và tài liệu P0.1 |
| Financial Core P0.2 | Chưa được phép triển khai |
| Database/production | Không thay đổi trong giai đoạn này |
| Tài liệu gốc | docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS.md |

Revision 2 giữ nguyên toàn bộ bằng chứng source code, AS-IS, Gap Analysis, phương án TO-BE, migration, roadmap và quyết định còn mở của tài liệu gốc; đồng thời bổ sung các điều kiện của vòng review độc lập tại **Phần II** cuối tài liệu. Khi Phần I và Phần II khác nhau, Phần II là quyết định thiết kế mới hơn.

## 0. Mục đích và kết luận điều hành

MTL.V2 là hệ thống đang phát triển và vận hành, không phải dự án xây dựng mới. Kiến trúc modular monolith hiện tại phù hợp để tiếp tục phát triển; không cần đổi tech stack hoặc xây lại hệ thống.

Tuy nhiên, chưa nên mở rộng Dashboard tài chính hoặc xem số liệu hiện tại là sổ quỹ chuẩn trước khi giải quyết các sai lệch P0:

- Thanh toán dự kiến của trả góp đang được cộng vào PaidAmount, khiến hóa đơn có thể trở thành Paid dù tiền chưa thực nhận.
- Hóa đơn bán trực tiếp bắt buộc thanh toán đủ 100%, chưa hỗ trợ đúng nghiệp vụ đặt cọc, thanh toán một phần, bán chịu hoặc thanh toán sau.
- Xuất kho xảy ra ngay khi tạo hóa đơn, chưa gắn với sự kiện bàn giao hàng.
- Sửa hóa đơn xóa mềm và tạo lại các bản ghi thanh toán, chi tiết và xuất kho cũ.
- Có thể xóa mềm hóa đơn đã thanh toán mà chưa bắt buộc hoàn tiền hoặc đảo giao dịch.
- SalesPayment và PurchasePayment là hai hệ thống thanh toán tách biệt; Thu hàng chưa nối với dòng tiền.
- Chưa có Financial Ledger nên chưa thể xác định số dư quỹ tiền mặt và ngân hàng một cách có thể đối soát.
- Công cụ migration APP.MTL trước đây suy diễn toàn bộ tiền là tiền mặt tại ngày hóa đơn. Dữ liệu này không được đưa thẳng vào ledger mới nếu chưa xác minh.
- Báo cáo doanh thu hiện dựa trên ngày lập phiếu. Một số Dashboard còn có thể cộng cả khoản thanh toán dự kiến.

Định hướng khuyến nghị:

1. Giữ modular monolith, PostgreSQL, ASP.NET Core, React và các API đang dùng.
2. Bổ sung Payment Service dùng chung, Payment Allocation và Financial Ledger.
3. Tách trạng thái nghiệp vụ, trạng thái thanh toán, doanh thu, tồn kho và dòng tiền.
4. Áp dụng migration bổ sung, dual-read/feature flag và đối soát; không reset database.
5. Chỉ nâng cấp Dashboard tài chính sau khi payment và ledger trở thành nguồn dữ liệu chuẩn.

### Mức ưu tiên

- P0: Tính chính xác tài chính, bất biến giao dịch và toàn vẹn dữ liệu.
- P1: Hoàn thiện nghiệp vụ bán hàng, sửa chữa, công nợ, Thu hàng và nhập hàng.
- P2: Dashboard, báo cáo, in phiếu và trải nghiệm người dùng.
- P3: Tối ưu vận hành, tự động hóa và mở rộng.

---

## 1. Phạm vi khảo sát và căn cứ source code

Phân tích được thực hiện trên repository:

- MTL.V2: hệ thống mới.
- APP.MTL: hệ thống cũ dùng để đối chiếu dữ liệu và nghiệp vụ lịch sử.

Các thành phần đã khảo sát:

- Kiến trúc solution và project references.
- Domain entities và enums.
- AppDbContext, relationships, indexes, query filters và migrations.
- API controllers.
- React routes, pages, dialogs, print template và design system.
- Sản phẩm, tồn kho và serial.
- Hóa đơn bán hàng, sửa chữa, nhập hàng và Thu hàng.
- Thanh toán, tài khoản ngân hàng, báo cáo và Dashboard.
- CRM khách hàng.
- Identity, roles, permissions và audit logs.
- WooCommerce REST integration và webhook.
- Công cụ migration APP.MTL sang MTL.V2.
- Tài liệu hiện có.
- Bộ test hiện tại.

Các file căn cứ chính:

- docs/ARCHITECTURE.md
- docs/DATA_MODEL.md
- docs/MIGRATION_FROM_V1.md
- docs/ROADMAP.md
- src/MTL.Domain/Sales/SalesInvoice.cs
- src/MTL.Domain/Purchasing/PurchaseInvoice.cs
- src/MTL.Domain/Inventory/StockMovement.cs
- src/MTL.Domain/Crm/Customer.cs
- src/MTL.Domain/TradeIns/TradeInReceipt.cs
- src/MTL.Domain/Identity/Permissions.cs
- src/MTL.Infrastructure/Persistence/AppDbContext.cs
- src/MTL.Infrastructure/Persistence/DatabaseInitializer.cs
- src/MTL.Api/Controllers/SalesController.cs
- src/MTL.Api/Controllers/PurchasesController.cs
- src/MTL.Api/Controllers/TradeInsController.cs
- src/MTL.Api/Controllers/CustomersController.cs
- src/MTL.Api/Controllers/ReportsController.cs
- src/MTL.Api/Controllers/DashboardController.cs
- src/MTL.Web/src/components/SalesInvoiceDialog.tsx
- src/MTL.Web/src/components/SalesInvoiceDetailsDialog.tsx
- src/MTL.Web/src/pages/SalesPage.tsx
- src/MTL.Web/src/pages/CustomersPage.tsx
- tools/MTL.LegacyMigration/MigrationRunner.cs

Giới hạn của giai đoạn phân tích:

- Không truy vấn dữ liệu production.
- Không chạy migration production.
- Không ghi lại dữ liệu lịch sử.
- Không thay đổi source code nghiệp vụ.
- Không xác nhận số dư thực tế của quỹ/ngân hàng.
- Chất lượng dữ liệu production vẫn cần một dry-run và báo cáo đối soát riêng sau khi phương án được phê duyệt.

---

## 2. Kiến trúc hệ thống hiện tại

MTL.V2 dùng kiến trúc modular monolith gồm bốn khối chính:

- MTL.Domain: entity, enum và domain model.
- MTL.Infrastructure: EF Core, PostgreSQL, Identity, migration, WooCommerce và persistence.
- MTL.Api: HTTP API và phần lớn logic nghiệp vụ.
- MTL.Web: React SPA.

Sơ đồ tổng quan:

~~~mermaid
flowchart TD
    B[Browser] --> W[React Admin Portal]
    W --> A[ASP.NET Core API]
    A --> ID[Identity và Permissions]
    A --> C[Catalog và WooCommerce]
    A --> S[Sales và Repair]
    A --> P[Purchasing]
    A --> CRM[CRM]
    A --> T[Trade-in]
    A --> R[Reports và Dashboard]
    A --> DB[(PostgreSQL)]
    C <--> WC[WooCommerce]
~~~

### Điểm mạnh

- Kiến trúc đơn giản, phù hợp quy mô hiện tại.
- Domain entities được tách khỏi API.
- Có multi-company bằng CompanyId và global query filters.
- Có audit fields và soft delete.
- Có permission-based authorization.
- Có transaction cho nhiều luồng tạo/cập nhật chứng từ.
- WooCommerce webhook có HMAC và idempotency.
- Có legacy key để chạy migration lặp lại không nhân đôi.
- Kiểu tiền tệ dùng decimal với precision 18,2.

### Hạn chế kiến trúc

- API controller trực tiếp thao tác AppDbContext và chứa nghiệp vụ phức tạp.
- Chưa có Application Service cho payment, ledger, inventory posting và document lifecycle.
- SalesController đang đồng thời xử lý bán hàng, sửa chữa, thanh toán, trả góp, khuyến mãi, voucher, danh mục dịch vụ và tài khoản ngân hàng.
- Chưa có boundary rõ giữa order lifecycle, payment lifecycle, revenue recognition và inventory fulfillment.
- Backend Inventory đã có nhưng frontend /inventory vẫn là placeholder.
- Chưa có module tài chính, sổ quỹ, công nợ hoặc Financial Ledger riêng.

### Định hướng kiến trúc

Tiếp tục modular monolith. Có thể bổ sung project MTL.Application hoặc một lớp Application Services tương đương với các service:

- SalesOrderService.
- RepairWorkflowService.
- PaymentService.
- PaymentAllocationService.
- FinancialPostingService.
- InventoryFulfillmentService.
- RevenueRecognitionService.
- ReceivableService.
- ReconciliationService.

Controller chỉ nên nhận request, kiểm tra authorization, gọi application service và trả response.

---

## 3. Tech stack đã xác minh

| Thành phần | Công nghệ |
|---|---|
| Backend | ASP.NET Core 10 / .NET 10 |
| ORM | Entity Framework Core 10 |
| Database | PostgreSQL 18 |
| PostgreSQL provider | Npgsql Entity Framework Core 10.0.3 |
| Authentication | ASP.NET Core Identity |
| Session | Cookie HttpOnly |
| Authorization | Permission-based policies |
| Frontend | React 19.3.1 |
| Ngôn ngữ frontend | TypeScript 6 |
| Build frontend | Vite 8 |
| Data fetching | TanStack Query 5 |
| Routing | React Router 7 |
| Icon | Lucide React |
| Testing | xUnit |
| Deployment | Docker Compose, API và Nginx/Web container |
| Integration | WooCommerce REST API và webhook |
| Legacy source | APP.MTL, SQL Server |

### Bảo mật hiện có

- Cookie đăng nhập HttpOnly, SameSite Strict và Secure theo môi trường.
- Antiforgery/CSRF.
- API mặc định yêu cầu đăng nhập.
- Permission được đăng ký thành authorization policy.
- Company ID lấy từ server-side current user, không tin company ID từ client.
- WooCommerce credentials được bảo vệ bằng ASP.NET Data Protection.
- WooCommerce webhook kiểm tra HMAC SHA-256.
- Password tối thiểu 12 ký tự.
- Lockout sau nhiều lần đăng nhập sai.

---

## 4. Các module liên quan và hiện trạng

| Module | Chức năng hiện có | Đánh giá |
|---|---|---|
| Identity/Permission | User, role, permission động, login, đổi mật khẩu | Tốt; thiếu permission tài chính chi tiết |
| Catalog | Product, variant, category, images, price, cost | Có thể giữ |
| WooCommerce | Pull/push sản phẩm, webhook, sync job, recovery | Có idempotency và concurrency handling tốt |
| Inventory | Product.StockQuantity, StockMovement, serial | Backend có; còn hai nguồn số liệu và UI chưa hoàn chỉnh |
| CRM | CRUD khách hàng, lịch sử hóa đơn, phân trang, bộ lọc | Khá đầy đủ |
| Sales | Hóa đơn, dòng hàng, giảm giá, voucher, trả góp | Có nhưng trộn trạng thái phiếu và thanh toán |
| Repair | SalesInvoice loại Repair, nhiều thiết bị và dịch vụ | Thiếu workflow, timestamp và technician |
| Payment | SalesPayment và PurchasePayment | Phân mảnh, chưa đủ tính chất giao dịch tài chính |
| Purchasing | Nhà cung cấp, hóa đơn nhập, nhập kho, payment | Có nhưng payment riêng |
| Trade-in | Phiếu Thu hàng, ảnh CCCD, nhiều dòng sản phẩm | Có nghiệp vụ; chưa tích hợp chi tiền/ledger |
| Reports | Revenue report và payment source | Chưa phải báo cáo tài chính hoàn chỉnh |
| Dashboard | Sản phẩm, khách hàng, doanh thu tháng | Chưa dựa trên revenue/ledger chuẩn |
| Audit | AuditLog tự động từ SaveChanges | Có nền; thiếu lý do, correlation và request metadata |
| Migration | Dry-run APP.MTL sang MTL.V2 | Có idempotency; quy tắc tài chính cũ không phù hợp |
| Printing | A4, bill nhiệt, tem sản phẩm | Có; chưa có QR/barcode mở chứng từ |

### CRM khách hàng

Các chức năng yêu cầu gần đây đã có trong source:

- CRUD khách hàng.
- Mặc định khách hàng mới nhất.
- Phân trang.
- Lọc theo doanh thu, phát sinh giao dịch, thông tin liên hệ, ngày mua gần nhất và nhân viên cập nhật.
- Click dòng để mở Edit.
- Xem lịch sử hóa đơn và mở chi tiết hóa đơn.

Không cần xây lại CRM. Tuy nhiên, TotalSpent và LastPurchaseAtUtc cần chuyển sang projection/cache được tính từ revenue hợp lệ sau nâng cấp.

### Thu hàng

Đã có:

- Khách hàng, số điện thoại, địa chỉ, CCCD.
- Ảnh CCCD hai mặt.
- Thử đọc QR bằng BarcodeDetector của trình duyệt.
- Nhập tay khi trình duyệt không nhận QR.
- Nhiều dòng sản phẩm, số lượng, đơn giá và tổng tiền.
- CRUD phiếu và phân trang.

Còn thiếu:

- Trạng thái đã chi tiền/chưa chi tiền độc lập với trạng thái phiếu.
- Tài khoản chi tiền.
- Payment/Ledger.
- Công nợ phải trả cho người bán nếu chưa thanh toán.
- Chính sách bảo mật và retention ảnh CCCD.

---

## 5. Domain model và database hiện tại

### SalesInvoice

SalesInvoice đang dùng chung cho bán hàng và sửa chữa thông qua SalesInvoiceType:

- Sale.
- Repair.

Các trường chính:

- Customer snapshot.
- InvoiceDateUtc.
- ExpectedReturnAtUtc.
- InvoiceStatus.
- RepairStatus.
- Subtotal, discount, tax, total và paid amount.
- Trả góp và ngày dự kiến thanh toán.
- Lines, discounts, payments, repairs và service tags.
- LegacySource và LegacyId.

InvoiceStatus hiện gồm:

- Draft.
- Confirmed.
- PartiallyPaid.
- Paid.
- Cancelled.
- Refunded.

Enum này đang trộn:

- Trạng thái chứng từ.
- Trạng thái thanh toán.
- Trạng thái hoàn tiền.

### RepairOrder

RepairOrder có:

- DeviceModel.
- SerialNumber.
- Accessories.
- DeviceCondition.
- CustomerRequest.
- TechnicianAssessment.
- EstimatedCost.
- ExpectedReturnAtUtc.
- Status.
- Notes.
- Dịch vụ theo từng máy.

Thiếu:

- Người tiếp nhận.
- Kỹ thuật viên phụ trách.
- Thời điểm tiếp nhận.
- Thời điểm khách duyệt báo giá.
- Thời điểm bắt đầu sửa.
- Thời điểm sửa xong.
- Thời điểm bàn giao.
- Lịch sử trạng thái.
- Lịch sử báo giá.
- Lý do hủy hoặc không sửa được.

### SalesPayment

SalesPayment hiện có:

- SalesInvoiceId.
- PaymentMethod.
- PaymentAccountId.
- Amount.
- PaidAtUtc.
- IsScheduled.
- Reference.
- Notes.

Thiếu các thuộc tính tài chính quan trọng:

- Mã giao dịch/phiếu thu.
- CustomerId trực tiếp.
- Loại nguồn tiền.
- Trạng thái Draft/Posted/Reversed/Refunded.
- EnteredAtUtc và PostedAtUtc.
- Người xác nhận.
- Idempotency key.
- Reversal link.
- Bank transaction reference chuẩn.
- Allocation nhiều chứng từ.
- Unallocated amount.
- Concurrency token.

### PurchasePayment

PurchasePayment là bảng riêng và không dùng chung SalesPayment. Đây là dấu hiệu payment bị phân mảnh theo module.

### PaymentAccount

PaymentAccount đang thiên về tài khoản ngân hàng:

- Name.
- BankName.
- AccountNumber.
- AccountHolder.
- IsActive.
- DisplayOrder.

Thiếu:

- Account code.
- Account type Cash/Bank/E-wallet.
- Currency.
- Opening balance metadata.
- Balance as-of date.
- Reconciliation metadata.
- Branch.
- Ledger relationship.

### StockMovement

StockMovement có:

- ProductId.
- Movement type.
- Quantity.
- Unit cost.
- ReferenceType dạng chuỗi.
- ReferenceId nullable.
- OccurredAtUtc.

Rủi ro:

- ReferenceType/ReferenceId không có referential integrity đầy đủ.
- Product.StockQuantity vẫn được cập nhật trực tiếp song song với movement ledger.
- Sale movement được tạo lúc lập hóa đơn, không phải lúc giao hàng.

### Customer

Customer lưu TotalSpent và LastPurchaseAtUtc. Đây là dữ liệu tổng hợp có thể lệch khỏi chứng từ nếu cập nhật, hủy, migration hoặc sửa payment không đồng bộ.

### AuditLog

AppDbContext tự động audit Added, Modified và SoftDeleted. Các field nhạy cảm như CitizenId và ImageDataUrl được loại khỏi ChangesJson.

Hạn chế:

- Audit entry chưa gắn reason.
- Chưa gắn correlation/request ID.
- Chưa điền IP và UserAgent từ request vào audit entry.
- Audit entity thay đổi chưa thay thế được financial event log bất biến.

---

## 6. ERD hiện tại

~~~mermaid
erDiagram
    COMPANY ||--o{ CUSTOMER : owns
    COMPANY ||--o{ SALES_INVOICE : owns
    COMPANY ||--o{ PRODUCT : owns

    CUSTOMER ||--o{ SALES_INVOICE : places
    SALES_INVOICE ||--o{ SALES_INVOICE_LINE : contains
    SALES_INVOICE ||--o{ SALES_DISCOUNT_LINE : discounts
    SALES_INVOICE ||--o{ SALES_PAYMENT : receives
    SALES_INVOICE ||--o{ REPAIR_ORDER : includes

    REPAIR_ORDER ||--o{ REPAIR_ORDER_SERVICE_TYPE : has
    SERVICE_TYPE ||--o{ REPAIR_ORDER_SERVICE_TYPE : classifies

    PAYMENT_ACCOUNT ||--o{ SALES_PAYMENT : receives
    PAYMENT_ACCOUNT ||--o{ PURCHASE_PAYMENT : pays_from

    SUPPLIER ||--o{ PURCHASE_INVOICE : supplies
    PURCHASE_INVOICE ||--o{ PURCHASE_INVOICE_LINE : contains
    PURCHASE_INVOICE ||--o{ PURCHASE_PAYMENT : pays

    PRODUCT ||--o{ SALES_INVOICE_LINE : sold_as
    PRODUCT ||--o{ PURCHASE_INVOICE_LINE : bought_as
    PRODUCT ||--o{ STOCK_MOVEMENT : moves
    PRODUCT ||--o{ PRODUCT_SERIAL : tracks

    CUSTOMER ||--o{ TRADE_IN_RECEIPT : sells_to_store
    TRADE_IN_RECEIPT ||--o{ TRADE_IN_RECEIPT_LINE : contains

    COMPANY ||--o{ AUDIT_LOG : records
~~~

### Nguồn dữ liệu trùng lặp hoặc có nguy cơ trùng lặp

- SalesInvoice.PaidAmount và tổng SalesPayments.
- Customer.TotalSpent và tổng hóa đơn đã xử lý.
- Product.StockQuantity và tổng StockMovements.
- RepairStatus ở SalesInvoice và RepairOrder.
- Service tags ở SalesInvoiceServiceType và RepairOrderServiceType.
- Payment logic ở SalesPayment và PurchasePayment.
- Installment scheduled amount được lưu dưới dạng SalesPayment dù chưa phải payment.

---

## 7. Luồng nghiệp vụ hiện tại – AS-IS

~~~mermaid
flowchart TD
    A[Nhân viên tạo hoặc sửa hóa đơn] --> B[SalesInvoiceDialog]
    B --> C[SalesController]

    C --> D{Loại phiếu}
    D -->|Bán hàng| E[Tạo SalesInvoice và Lines]
    D -->|Sửa chữa| F[Tạo SalesInvoice và RepairOrder]

    E --> G[Trừ Product.StockQuantity ngay]
    G --> H[Tạo StockMovement loại Sale]
    F --> I[RepairStatus bị chuẩn hóa]

    E --> J[Tạo SalesPayment]
    F --> J

    J --> K{Thanh toán}
    K -->|Bán trực tiếp| L[Bắt buộc đủ 100 phần trăm]
    K -->|Trả góp| M[Tạo khoản tiền mặt thực nhận]
    M --> N[Tạo payment IsScheduled]
    N --> O[Cộng tiền dự kiến vào PaidAmount]

    L --> P[Resolve InvoiceStatus]
    O --> P

    P --> Q{RepairStatus bằng Returned?}
    Q -->|Có| R[Cộng Customer.TotalSpent]
    Q -->|Không| S[Chưa tính tổng mua]

    R --> T[Reports]
    S --> T
    T --> U[Doanh thu theo InvoiceDateUtc]
    T --> V[Tiền thực thu theo PaidAtUtc]
~~~

### Tạo hóa đơn

Khi tạo hóa đơn:

- Tạo hoặc cập nhật Customer.
- Tạo SalesInvoice.
- Với Sale, kiểm tra tồn và trừ kho ngay.
- Tạo StockMovement loại Sale tại InvoiceDateUtc.
- Tạo các SalesPayment.
- Với bán trực tiếp, bắt buộc PaidAmount bằng TotalAmount.
- Với trả góp, bắt buộc có tiền trả trước.
- Phần còn lại được tạo thành SalesPayment IsScheduled.
- Scheduled amount được cộng tiếp vào PaidAmount.
- InvoiceStatus được tính từ PaidAmount.

### Sửa hóa đơn

Khi sửa:

- Hoàn lại tồn cho các dòng cũ.
- Xóa mềm StockMovement cũ.
- Xóa mềm lines, discounts, payments, service links và repair orders cũ.
- SaveChanges.
- Reload và tạo lại graph mới.

Điều này phù hợp với form CRUD đơn giản nhưng không phù hợp khi payment hoặc stock movement đã trở thành chứng từ tài chính/kho bất biến.

### Xóa hóa đơn

API cho phép xóa mềm hóa đơn và các payment/movement liên quan mà chưa bắt buộc:

- Hoàn tiền.
- Reverse payment.
- Reverse ledger.
- Kiểm tra chứng từ đã giao.
- Phê duyệt quản lý.

### Thu thêm tiền

Endpoint thu thêm tiền:

- Kiểm tra số tiền không vượt Outstanding.
- Tạo SalesPayment.
- Tăng PaidAmount.

Nhưng:

- Không có idempotency.
- Không có explicit transaction.
- Không lock invoice.
- Không có concurrency token.
- Không hỗ trợ hóa đơn trả góp vì scheduled payment đã được phân bổ sẵn.

### Báo cáo

Revenue report:

- Doanh thu dựa trên SalesInvoice có RepairStatus Returned.
- Lọc ngày theo InvoiceDateUtc.
- Tiền thực thu dùng SalesPayment không scheduled và PaidAtUtc.
- Scheduled payment được hiển thị riêng.

Sales summary lại cộng SalesPayments theo PaidAtUtc nhưng không loại IsScheduled, gây nguy cơ lệch với Reports.

Dashboard tháng dùng mốc UTC đầu tháng thay vì biên ngày theo Asia/Ho_Chi_Minh.

---

## 8. Gap Analysis

| Nhóm yêu cầu | Hiện có | Khoảng trống hoặc sai lệch | Ưu tiên |
|---|---|---|---|
| Tách trạng thái nghiệp vụ và thanh toán | InvoiceStatus có PartiallyPaid/Paid | Trạng thái phiếu và tiền đang trộn | P0 |
| Thanh toán nhiều lần | Có endpoint add payment | Không dùng cho trả góp; thiếu concurrency/idempotency | P0 |
| Một payment phân bổ nhiều hóa đơn | Không có | Cần Payment và Allocation | P0 |
| Số dư tài khoản | Chỉ có PaymentAccount | Không có ledger/opening balance/transfer/reconciliation | P0 |
| Đặt cọc | Đang mô phỏng bằng trả góp | Không phân biệt cọc với doanh thu hoặc settlement | P0 |
| Hoàn tiền và đảo giao dịch | Có enum Refunded | Chưa có workflow reversal/refund | P0 |
| Xuất kho khi giao hàng | Trừ kho khi tạo hóa đơn | Cần tách confirm/reserve/deliver | P0 |
| Sửa chứng từ đã thanh toán | Xóa và tạo lại payment/movement | Mất bất biến và truy xuất | P0 |
| Chống double-click/retry | Woo có idempotency | Payment chưa có idempotency key | P0 |
| Bán chịu/thanh toán sau | Không hỗ trợ trực tiếp | Cần receivable và due date | P1 |
| Trạng thái sửa chữa | Có bảy trạng thái | Bị normalize thành InProgress/Returned/Cancelled | P1 |
| Ngày hoàn tất/bàn giao | Chưa có | Cần completed_at và delivered_at | P1 |
| Kỹ thuật viên | Chưa có FK | Cần technician và permission | P1 |
| Báo giá/lịch sử báo giá | Chỉ assessment/estimated cost | Thiếu version/history/approval | P1 |
| Thu tiền và trả máy | Chưa có command nguyên tử | Cần thao tác kết hợp | P1 |
| Thu hàng và chi tiền | Có tổng giá trị phiếu | Chưa có Payment/Ledger | P1 |
| Công nợ và aging | Total trừ PaidAmount | Chưa phân loại công nợ và quá hạn | P1 |
| Payment nhiều phương thức | Có Cash/BankTransfer và mixed UI | Chưa có account cho Cash và ledger | P1 |
| Transfer nội bộ | Không có | Cần hai ledger entries đối ứng | P1 |
| Đối soát | Không có | Cần cash/bank reconciliation | P1 |
| QR/barcode chứng từ | Có CCCD QR và tem | Chưa có QR mở phiếu sửa chữa | P2 |
| Drill-down Dashboard | Có danh sách giới hạn | Chưa truy xuất đủ transaction cấu thành | P2 |
| Inventory frontend | Placeholder | Cần giao diện stock ledger/serial/reservation | P2 |
| Dự báo/automation | Chưa có | Sau khi dữ liệu chuẩn | P3 |

---

## 9. Sai lệch nghiệp vụ và rủi ro dữ liệu

### P0 – Tiền dự kiến bị coi là đã nhận

Payment trả góp IsScheduled vẫn được cộng vào PaidAmount. Sau đó ResolveStatus có thể đặt hóa đơn thành Paid.

Hậu quả:

- Công nợ bằng 0 dù chưa nhận tiền.
- Dashboard có thể ghi nhận nguồn tiền dự kiến.
- Nhân viên không thể thu thêm tiền bằng endpoint add payment cho hóa đơn trả góp.
- Báo cáo và danh sách có thể cho số khác nhau.

### P0 – Chỉnh sửa làm mất lịch sử thanh toán

Sửa hóa đơn xóa mềm payment cũ và tạo payment mới.

Hậu quả:

- ID giao dịch thay đổi.
- Người tạo payment gốc không còn là nguồn chuẩn.
- Không thể đối chiếu sao kê.
- Audit chỉ cho thấy soft delete/create, không thể hiện nghiệp vụ reversal.
- Khó chống sửa ngược dữ liệu đã khóa sổ.

### P0 – Xóa chứng từ đã có tiền

API delete chưa có guard đối với:

- Hóa đơn đã thu tiền.
- Hóa đơn đã giao.
- Hóa đơn đã xuất kho.
- Hóa đơn đã ghi nhận doanh thu.

Soft delete không tương đương reversal tài chính.

### P0 – Thanh toán đồng thời

Hai nhân viên có thể cùng đọc cùng một Outstanding và cùng thu tiền trước khi request còn lại commit.

Cần:

- Unique IdempotencyKey.
- Database transaction.
- Row lock hoặc optimistic concurrency.
- Recheck outstanding trong transaction.
- Unique posting/reversal constraints.

### P0 – Hai hệ thống payment

- SalesPayment cho bán hàng và sửa chữa.
- PurchasePayment cho nhập hàng.
- Trade-in chưa có payment.

Điều này làm:

- Không có Payment Service tập trung.
- Khó báo cáo dòng tiền chung.
- Khó phân bổ một payment cho nhiều chứng từ.
- Khó dùng chung reversal, backdate, permission và audit.

### P0 – Không có tài khoản tiền mặt

Payment tiền mặt không gắn PaymentAccount nên không thể tính:

- Số dư quỹ.
- Chốt ca.
- Chuyển quỹ sang ngân hàng.
- Đối soát tiền mặt.

### P0 – Dữ liệu lịch sử bị suy diễn

Legacy migration đang tạo payment tiền mặt tại InvoiceDateUtc cho hóa đơn được coi là đã xử lý.

Điều này không chứng minh:

- Ngày thực nhận tiền.
- Tài khoản thực nhận.
- Phương thức thực tế.
- Có thực sự thu đủ hay không.

Không được post các bản ghi này vào ledger mới khi chưa xác minh.

### P1 – Trạng thái sửa chữa mất ngữ nghĩa

Enum có Received, Diagnosing, Quoted, InProgress, ReadyForReturn, Returned và Cancelled, nhưng normalize chỉ giữ InProgress, Returned hoặc Cancelled.

Không thể phân biệt:

- Chờ kiểm tra.
- Chờ khách duyệt.
- Đang sửa.
- Chờ linh kiện.
- Sửa xong.
- Chờ khách nhận.

### P1 – Các mốc ngày bị nhập chung

Hiện có InvoiceDateUtc và ExpectedReturnAtUtc nhưng chưa có đầy đủ:

- received_at.
- quoted_at.
- approved_at.
- repair_started_at.
- completed_at.
- delivered_at.
- revenue_date.
- posted_at.

### P1 – Kho có hai nguồn dữ liệu

Hệ thống vừa cập nhật Product.StockQuantity vừa ghi StockMovement.

Rủi ro:

- Migration hoặc bug chỉ cập nhật một bên.
- Manual data correction gây lệch.
- Không có automated reconciliation.

### P1 – ReferenceType không có FK

StockMovement dùng ReferenceType dạng chuỗi và ReferenceId nullable. Có thể phát sinh movement mồ côi hoặc sai loại chứng từ.

### P1 – Dữ liệu tổng hợp bị drift

- Customer.TotalSpent.
- Customer.LastPurchaseAtUtc.
- SalesInvoice.PaidAmount.
- Product.StockQuantity.

Các trường này nên là projection/cache có job đối soát, không phải nguồn chuẩn độc lập.

### P1 – Tài liệu không còn khớp code

DATA_MODEL.md mô tả:

- Một bảng Payments chung.
- Hóa đơn phát hành không xóa.
- Tồn kho được suy ra từ stock ledger.
- Số điện thoại khách hàng unique theo công ty.

Source hiện tại chưa bảo đảm hoàn toàn các nguyên tắc này.

### P2 – Audit và dữ liệu nhạy cảm

- AuditLog có IpAddress và UserAgent nhưng AppDbContext chưa điền.
- Chưa lưu reason/correlation ID.
- Ảnh CCCD được lưu Data URL trong PostgreSQL.
- Cần retention, encryption, permission và object storage trong giai đoạn sau.

---

## 10. Nguyên tắc nghiệp vụ TO-BE

Hệ thống phải tách riêng năm lớp dữ liệu:

1. Giá trị đơn hàng hoặc dịch vụ.
2. Trạng thái thực hiện nghiệp vụ.
3. Doanh thu được ghi nhận.
4. Thanh toán và phân bổ thanh toán.
5. Dòng tiền và số dư tài khoản.

### Nguồn dữ liệu chuẩn

| Khái niệm | Nguồn chuẩn đề xuất |
|---|---|
| Giá trị hóa đơn | Invoice lines, discounts và tax |
| Trạng thái bán hàng | Sales business status/history |
| Trạng thái sửa chữa | Repair status/history |
| Tiền đã thanh toán | Posted payment allocations |
| Tiền chưa phân bổ | Payment amount trừ allocations |
| Công nợ | Invoice value trừ valid allocations/refunds |
| Dòng tiền | Posted financial ledger entries |
| Số dư tài khoản | Opening balance cộng ledger |
| Doanh thu | Revenue events |
| Tồn kho | Posted stock movements; StockQuantity chỉ là projection/cache |

### Bất biến

- Tạo hóa đơn không tự tạo tiền.
- Hoàn tất sửa chữa không tự tạo tiền.
- In bill không tự tạo tiền.
- Bàn giao không đồng nghĩa đã thanh toán.
- Payment scheduled không phải payment thực.
- Payment status không cho sửa tay.
- Payment posted không bị xóa.
- Refund/reversal phải tạo giao dịch đối ứng.
- Tổng allocation không vượt payment hợp lệ.
- Không thu vượt số còn phải thu nếu chưa có nghiệp vụ customer credit được cho phép.
- Một request idempotency không được tạo nhiều giao dịch.
- Chuyển tiền nội bộ không làm tăng doanh thu hoặc tổng tiền.
- Mọi thao tác payment/allocation/ledger phải atomic.

---

## 11. Luồng nghiệp vụ đề xuất – TO-BE

~~~mermaid
flowchart TD
    subgraph Sales["Bán hàng"]
        S1[Tạo Draft] --> S2[Xác nhận đơn]
        S2 --> S3{Đã giao hàng?}
        S3 -->|Chưa| S4[Awaiting Delivery hoặc Reservation]
        S3 -->|Có| S5[Delivered]
        S5 --> S6[Xuất kho]
        S5 --> S7[Ghi Revenue Event]
    end

    subgraph Repair["Sửa chữa"]
        R1[Received] --> R2[Diagnosing]
        R2 --> R3[Quoted]
        R3 --> R4[Awaiting Customer Approval]
        R4 --> R5[Repairing hoặc Awaiting Parts]
        R5 --> R6[Repair Completed]
        R6 --> R7[Awaiting Pickup]
        R7 --> R8[Delivered]
    end

    subgraph Payments["Payment Service dùng chung"]
        P1[Nhận yêu cầu thanh toán] --> P2[Kiểm tra permission và idempotency]
        P2 --> P3[Lock chứng từ hoặc concurrency check]
        P3 --> P4[Tạo Payment Posted]
        P4 --> P5[Tạo Payment Allocations]
        P5 --> P6[Tạo Ledger Entry]
        P6 --> P7[Tính Payment Status]
    end

    S1 -. đặt cọc hoặc trả trước .-> P1
    S5 -. thu phần còn lại .-> P1
    R1 -. nhận cọc nếu có .-> P1
    R6 -. không tự thu tiền .-> R7
    R7 -. thu tiền và trả máy .-> P1
    P7 --> R8

    S7 --> REP[Revenue Reports]
    P6 --> CASH[Cashflow và số dư tài khoản]
    P5 --> AR[Công nợ và aging]
~~~

### Bán hàng thanh toán ngay

Trong một application transaction:

1. Xác nhận đơn.
2. Xác nhận bàn giao.
3. Xuất kho.
4. Ghi nhận revenue nếu đủ điều kiện.
5. Tạo payment thực nhận.
6. Allocation payment vào hóa đơn.
7. Tạo ledger entry vào tài khoản.
8. Tính payment status Paid.

### Đặt cọc trước, giao hàng sau

Ngày nhận cọc:

- Tạo/confirm order.
- Tạo payment loại Deposit.
- Tăng tài khoản tiền.
- Allocation vào order nhưng chưa revenue.
- Có thể reservation hàng.

Ngày giao:

- Xác nhận delivery.
- Xuất kho.
- Revenue event.
- Tạo payment phần còn lại.
- Không tạo lại khoản cọc.
- Payment status Paid.

### Giao hàng còn công nợ

- Delivery và revenue vẫn được ghi nhận.
- Payment chỉ phản ánh số đã thực nhận.
- Receivable bằng phần còn lại.
- Có due date và aging.
- Thu thêm nhiều lần.

### Sửa chữa

- Received: lưu thiết bị, serial, phụ kiện, tình trạng.
- Diagnosing: kết quả kiểm tra.
- Quoted: báo giá versioned.
- Approval: khách duyệt hoặc từ chối.
- Repairing/Awaiting Parts.
- Repair Completed: lưu completed_at, cho phép in bill, không tạo payment.
- Awaiting Pickup.
- Delivered: lưu delivered_at; có thể kết hợp thu tiền.

### Thu tiền và trả máy

Một command nguyên tử:

1. Kiểm tra phiếu đủ điều kiện bàn giao.
2. Kiểm tra permission nếu còn công nợ.
3. Tạo payment và allocation nếu có.
4. Ghi ledger.
5. Lưu delivered_at.
6. Chuyển repair status Delivered.
7. Không thay đổi completed_at.

---

## 12. Payment Service tập trung

### Payment

Các thuộc tính đề xuất:

- Id.
- CompanyId.
- PaymentNumber.
- CustomerId hoặc SupplierId tùy direction.
- Direction: Inbound/Outbound.
- BusinessPurpose: Sale, Repair, Deposit, DebtCollection, TradeIn, Purchase, Refund, Other.
- Method: Cash, BankTransfer và các phương thức mở rộng.
- FinancialAccountId.
- Amount.
- Currency.
- PaidAtUtc.
- EnteredAtUtc.
- PostedAtUtc.
- CreatedByUserId.
- ConfirmedByUserId.
- BankReference.
- ExternalReference.
- IdempotencyKey.
- Status: Draft, Posted, Reversed, Refunded hoặc Failed.
- ReversalOfPaymentId.
- Notes.
- Reason.
- ConcurrencyToken.
- DataQualityStatus.

### Allocation

Để giữ referential integrity, khuyến nghị dùng các bảng link rõ ràng:

- PaymentSalesAllocations.
- PaymentPurchaseAllocations.

SalesInvoice đã chứa cả Sale và Repair nên một payment có thể phân bổ đồng thời vào hóa đơn bán và phiếu sửa chữa mà không cần polymorphic foreign key.

Ví dụ:

- Payment: 15.850.000 vào Vietcombank.
- Allocation 1: 15.000.000 vào hóa đơn bán laptop.
- Allocation 2: 850.000 vào phiếu sửa chữa.
- Ledger tăng Vietcombank một lần 15.850.000.

### Idempotency và concurrency

- Unique index CompanyId + IdempotencyKey.
- Recheck outstanding trong transaction.
- Optimistic concurrency token trên invoice.
- Có thể dùng SELECT FOR UPDATE cho posting quan trọng.
- Allocation total không vượt payment amount.
- Payment amount phải dương; refund/reversal dùng direction hoặc entry type rõ ràng thay vì amount âm không kiểm soát.
- Unique constraint ngăn nhiều reversal cho cùng payment nếu không có partial refund policy.

### Scheduled payment

Tách thành PaymentSchedules:

- ExpectedAmount.
- ExpectedAtUtc.
- ExpectedAccountId.
- Status: Pending, Received, Cancelled, Overdue.
- Khi tiền thực nhận mới tạo Payment.
- Schedule không tăng PaidAmount và không tạo ledger.

---

## 13. Financial Ledger và nguồn tiền

### Financial Account

Mở rộng PaymentAccount hiện tại thay vì tạo một danh mục ngân hàng trùng lặp.

Thuộc tính:

- Code.
- Name.
- AccountType: Cash, Bank, EWallet, Other.
- BankName.
- AccountNumber.
- AccountHolder.
- Currency.
- OpeningBalance.
- OpeningBalanceAtUtc.
- BranchId nếu có.
- IsActive.
- DisplayOrder.

### FinancialLedgerEntry

Thuộc tính:

- Id.
- CompanyId.
- FinancialAccountId.
- TransactionGroupId.
- EntryType.
- SignedAmount hoặc Debit/Credit.
- PostedAtUtc.
- EffectiveAtUtc.
- PaymentId nullable.
- TransferId nullable.
- AdjustmentId nullable.
- SourceType và source FK an toàn.
- ReversalOfEntryId.
- CreatedBy/ConfirmedBy.
- Reason và notes.
- DataQualityStatus.

### Nghiệp vụ ledger

- Thu bán hàng.
- Thu sửa chữa.
- Nhận cọc.
- Thu công nợ.
- Thu khác.
- Chi nhập hàng.
- Chi Thu hàng.
- Chi linh kiện.
- Chi vận hành.
- Hoàn tiền.
- Chuyển tiền nội bộ.
- Điều chỉnh được phê duyệt.

### Chuyển tiền nội bộ

Ví dụ chuyển 10 triệu từ quỹ tiền mặt sang Vietcombank:

- Entry giảm quỹ tiền mặt 10 triệu.
- Entry tăng Vietcombank 10 triệu.
- Cùng TransactionGroupId.
- Tổng tài sản tiền không đổi.
- Không tạo revenue.

### Số dư

Số dư tài khoản:

OpeningBalance + tổng Posted Ledger Entries đến thời điểm yêu cầu.

Không cho người dùng sửa trực tiếp balance.

---

## 14. Revenue Recognition và công nợ

### Revenue Event

Đề xuất thêm RevenueEvents:

- SalesInvoiceId.
- EventType: Recognition, Adjustment, Reversal.
- Amount.
- RevenueDateUtc.
- RecognizedBy.
- Reason.
- ReversalOfEventId.

Lợi ích:

- Không phụ thuộc InvoiceDateUtc.
- Trả hàng có thể reverse doanh thu.
- Giữ lịch sử điều chỉnh.
- Báo cáo doanh thu độc lập với tiền thực thu.

### Công nợ

Receivable không nhất thiết cần một bảng số dư riêng nếu có thể tính từ:

- Giá trị chứng từ hợp lệ.
- Posted allocations.
- Refund/reversal.
- Credit note.

Có thể tạo projection/materialized view cho hiệu năng.

Phân loại:

- Đơn chưa giao còn phải thanh toán.
- Tiền cọc đang giữ.
- Máy sửa xong chờ nhận chưa thu tiền.
- Công nợ bán hàng đã giao.
- Công nợ sửa chữa đã bàn giao.
- Công nợ quá hạn.
- Supplier payable.

Các nhóm phải loại trừ lẫn nhau để không cộng trùng.

---

## 15. ERD đề xuất

~~~mermaid
erDiagram
    COMPANY ||--o{ CUSTOMER : owns
    CUSTOMER ||--o{ SALES_INVOICE : places

    SALES_INVOICE ||--o{ SALES_INVOICE_LINE : contains
    SALES_INVOICE ||--o{ SALES_STATUS_HISTORY : tracks
    SALES_INVOICE ||--o{ REVENUE_EVENT : recognizes
    SALES_INVOICE ||--o{ REPAIR_ORDER : includes
    SALES_INVOICE ||--o{ PAYMENT_SCHEDULE : expects

    REPAIR_ORDER ||--o{ REPAIR_STATUS_HISTORY : tracks
    REPAIR_ORDER ||--o{ REPAIR_QUOTE_VERSION : quotes
    REPAIR_ORDER ||--o{ REPAIR_ORDER_SERVICE_TYPE : services

    CUSTOMER ||--o{ PAYMENT : pays_or_receives
    FINANCIAL_ACCOUNT ||--o{ PAYMENT : uses
    PAYMENT ||--o{ PAYMENT_SALES_ALLOCATION : allocates
    SALES_INVOICE ||--o{ PAYMENT_SALES_ALLOCATION : settled_by

    PAYMENT ||--o{ PAYMENT_PURCHASE_ALLOCATION : allocates
    PURCHASE_INVOICE ||--o{ PAYMENT_PURCHASE_ALLOCATION : settled_by

    PAYMENT ||--o{ FINANCIAL_LEDGER_ENTRY : posts
    FINANCIAL_ACCOUNT ||--o{ FINANCIAL_LEDGER_ENTRY : owns

    INTERNAL_TRANSFER ||--|{ FINANCIAL_LEDGER_ENTRY : creates
    PAYMENT ||--o| PAYMENT : reverses

    PRODUCT ||--o{ INVENTORY_RESERVATION : reserves
    SALES_INVOICE ||--o{ INVENTORY_RESERVATION : requires
    PRODUCT ||--o{ STOCK_MOVEMENT : moves

    CUSTOMER ||--o{ TRADE_IN_RECEIPT : sells_to_store
    TRADE_IN_RECEIPT ||--o{ TRADE_IN_RECEIPT_LINE : contains
~~~

---

## 16. Database table cần giữ, sửa hoặc bổ sung

### Giữ và tái sử dụng

- Companies và Identity tables.
- Customers.
- Products, ProductVariants, ProductSerials.
- SalesInvoices, SalesInvoiceLines.
- SalesDiscountLines.
- RepairOrders.
- RepairOrderServiceTypes và ServiceTypes.
- PurchaseInvoices, PurchaseInvoiceLines và Suppliers.
- TradeInReceipts, TradeInReceiptLines.
- StockMovements.
- WooCommerce connection, links và sync jobs.
- AuditLogs.

### Sửa bằng migration bổ sung

| Bảng | Thay đổi |
|---|---|
| SalesInvoices | Thêm business status, delivered_at, revenue status/date, due date, concurrency token |
| RepairOrders | Thêm technician, received/approved/started/completed/delivered timestamps, quote status |
| PaymentAccounts | Mở rộng thành Financial Account, thêm loại Cash/Bank và opening balance metadata |
| StockMovements | Thêm posting status, reversal reference và liên kết chứng từ an toàn hơn |
| AuditLogs | Thêm correlation ID, reason, IP, user-agent và approval metadata |
| Customers | Xem TotalSpent là cache; bổ sung đối soát từ revenue |
| SalesPayments | Đóng băng cho tương thích; ngừng dùng làm nguồn chuẩn sau cutover |
| PurchasePayments | Tương tự; chuyển dần sang payment tập trung |

### Bổ sung

- Payments.
- PaymentSalesAllocations.
- PaymentPurchaseAllocations.
- PaymentSchedules.
- FinancialLedgerEntries.
- InternalTransfers.
- RevenueEvents.
- SalesStatusHistories.
- RepairStatusHistories.
- RepairQuoteVersions.
- FinancialReconciliations.
- LegacyFinancialVerifications hoặc data-quality columns.
- InventoryReservations nếu có nghiệp vụ giữ hàng.

Không tạo payment riêng cho sửa chữa vì Repair hiện được biểu diễn bằng SalesInvoice loại Repair.

---

## 17. API cần giữ, sửa hoặc bổ sung

### Giữ tương thích

- GET/POST/PUT/DELETE /api/sales.
- GET /api/sales/{id}.
- /api/customers.
- /api/purchases.
- /api/trade-ins.
- /api/reports.
- API payment accounts, service types, promotion và voucher.

### Sửa hành vi

- POST /api/sales: cho phép chưa thanh toán, đặt cọc, thanh toán một phần hoặc thanh toán sau.
- PUT /api/sales/{id}: không thay thế payment đã posted.
- DELETE /api/sales/{id}: chỉ dùng cho draft chưa phát sinh kho/tiền/revenue.
- POST /api/sales/{id}/payments: giữ route tương thích nhưng gọi Payment Service.
- POST/PUT /api/purchases: chuyển payment sang Payment Service.
- POST/PUT /api/trade-ins: chỉ tạo chi tiền khi xác nhận thực chi.

### API bổ sung

~~~text
POST /api/payments
GET  /api/payments/{id}
POST /api/payments/{id}/allocate
POST /api/payments/{id}/reverse
POST /api/payments/{id}/refund

POST /api/sales/{id}/confirm
POST /api/sales/{id}/deliver
POST /api/sales/{id}/cancel
POST /api/sales/{id}/return

POST /api/repairs/{id}/diagnose
POST /api/repairs/{id}/quote
POST /api/repairs/{id}/approve
POST /api/repairs/{id}/start
POST /api/repairs/{id}/complete
POST /api/repairs/{id}/handover
POST /api/repairs/{id}/collect-and-handover

GET  /api/financial-accounts
GET  /api/ledger
POST /api/ledger/transfers
POST /api/ledger/adjustments
POST /api/reconciliations

GET  /api/receivables
GET  /api/receivables/aging
~~~

POST /api/payments phải yêu cầu Idempotency-Key hoặc request ID duy nhất trong phạm vi công ty.

### Backward compatibility

- Giữ DTO cũ trong thời gian chuyển tiếp.
- Adapter DTO cũ sang application command mới.
- Giữ route cũ cho frontend hiện hành.
- Không xóa cột/bảng payment cũ trong migration đầu tiên.
- Version API nếu thay đổi contract không thể tương thích.

---

## 18. UI/UX cần nâng cấp

### Bán hàng

Hỗ trợ rõ bốn lựa chọn:

- Thanh toán toàn bộ.
- Thanh toán một phần.
- Nhận đặt cọc.
- Thanh toán sau.

Hiển thị:

- Tổng hóa đơn.
- Đã phân bổ.
- Tiền nhận lần này.
- Còn phải thu.
- Phương thức.
- Tài khoản.
- Ngày thực nhận.
- Hạn thanh toán.
- Trạng thái giao hàng.
- Trạng thái thanh toán.

Nút thao tác:

- Lưu draft.
- Xác nhận đơn.
- Nhận cọc.
- Hoàn tất bán hàng và thu tiền.
- Xác nhận giao hàng.
- Thu thêm công nợ.
- Hủy/đổi/trả theo quyền.

### Sửa chữa

- Timeline trạng thái.
- Người tiếp nhận.
- Kỹ thuật viên.
- Kết quả kiểm tra.
- Báo giá và lịch sử báo giá.
- Trạng thái khách duyệt.
- Linh kiện sử dụng.
- Hoàn tất sửa chữa.
- In bill dán máy.
- Thu tiền.
- Trả máy.
- Thu tiền và trả máy.

Khi bấm Hoàn tất sửa chữa:

- Không bắt buộc nhập payment.
- Không tự động chuyển Delivered.
- Không tự ghi ledger.

### Chi tiết chứng từ

- Business status.
- Payment status.
- Revenue status.
- Timeline.
- Tổng giá trị.
- Đã thanh toán/phân bổ.
- Còn phải thu.
- Payment history.
- Ledger links.
- Ngày lập, hoàn tất, bàn giao và thanh toán.
- Reversal/refund history.
- Audit trail.

### Danh sách

Bộ lọc:

- Business status.
- Payment status.
- Loại nghiệp vụ.
- Đặt cọc.
- Chưa giao.
- Chờ nhận máy.
- Quá hạn.
- Account.
- Payment method.
- Customer.
- Nhân viên.
- Technician.
- Khoảng ngày.

### Báo cáo

- Click số liệu tổng hợp để xem transaction cấu thành.
- Mở được chứng từ gốc.
- Phân biệt actual và scheduled.
- Không hiển thị số dư từ aggregate không đối soát.

### In phiếu

Hệ thống hiện đã có A4/bill và bảo hành từng dịch vụ. Cần thêm:

- Ngày tiếp nhận.
- Ngày sửa xong.
- Ngày bàn giao nếu đã giao.
- Đã thanh toán.
- Còn phải thu.
- Cảnh báo chưa thanh toán.
- QR/barcode mở phiếu.

In lại không được tạo payment, revenue hoặc ledger entry.

---

## 19. Phân quyền đề xuất

Hiện quyền sales.manage đang bao gồm tạo, sửa, xóa và thu tiền; phạm vi quá rộng.

### Permission mới

- payments.read.
- payments.create.
- payments.post.
- payments.refund.
- payments.reverse.
- payments.backdate.
- sales.confirm.
- sales.deliver.
- sales.cancel.
- sales.return.
- repairs.receive.
- repairs.diagnose.
- repairs.quote.
- repairs.approve.
- repairs.complete.
- repairs.deliver.
- financial.accounts.read.
- financial.accounts.manage.
- ledger.read.
- ledger.transfer.
- ledger.adjust.
- ledger.reconcile.
- receivables.read.
- receivables.manage.
- reports.financial.

### Ma trận vai trò

| Nghiệp vụ | Sales | Technician | Cashier | Warehouse | Manager | Admin |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| Tạo draft bán hàng | Có |  |  |  | Có | Có |
| Xác nhận đơn | Có |  |  |  | Có | Có |
| Bàn giao/xuất kho |  |  |  | Có | Có | Có |
| Tiếp nhận sửa chữa | Có | Có |  |  | Có | Có |
| Kiểm tra/báo giá |  | Có |  |  | Có | Có |
| Hoàn tất sửa chữa |  | Có |  |  | Có | Có |
| Thu tiền |  |  | Có |  | Có | Có |
| Thu tiền và trả máy | Giới hạn |  | Có |  | Có | Có |
| Trả máy còn nợ |  |  |  |  | Có | Có |
| Hoàn tiền |  |  | Giới hạn |  | Có | Có |
| Đảo giao dịch |  |  |  |  | Có | Có |
| Backdate |  |  |  |  | Có | Có |
| Quản lý tài khoản |  |  |  |  | Có | Có |
| Transfer/adjustment |  |  |  |  | Có | Có |
| Đối soát |  |  | Có |  | Có | Có |
| Xem audit tài chính |  |  |  |  | Có | Có |

Role vẫn có thể cấu hình động. Các vai trò trên là profile mặc định, không phải hard-code nghiệp vụ vào role name.

---

## 20. Phương án migration và rollback

### Bước 1 – Chuẩn bị

1. Backup PostgreSQL.
2. Backup Data Protection keys.
3. Backup cấu hình WooCommerce.
4. Xuất schema và migration history.
5. Chạy báo cáo đối soát read-only:
   - Số hóa đơn.
   - Tổng giá trị hóa đơn.
   - Tổng PaidAmount.
   - Tổng SalesPayments actual.
   - Tổng scheduled payments.
   - PurchasePayments.
   - Trade-in đã hoàn tất.
   - StockQuantity so với StockMovements.
6. Chốt quyết định nghiệp vụ.
7. Không chạy production migration.

### Bước 2 – Additive migration

- Tạo bảng mới.
- Thêm cột nullable.
- Không drop/rename cột cũ.
- Seed Financial Account theo cấu hình được phê duyệt.
- Thêm indexes và constraints.
- Không tự backfill ledger cho dữ liệu chưa xác minh.

### Bước 3 – Backfill có phân loại

- SalesPayment actual đã xác minh sang Payment Posted.
- Tạo PaymentSalesAllocation.
- Tạo ledger nếu account/date đã xác minh.
- IsScheduled sang PaymentSchedule.
- PurchasePayment đã xác minh sang Payment và PaymentPurchaseAllocation.
- Legacy data gắn DataQualityStatus.

### Bước 4 – Dual-read/feature flag

- API đọc dữ liệu mới nếu đã migrated.
- Fallback dữ liệu cũ cho chứng từ chưa migrated.
- So sánh số liệu cũ và mới.
- Ghi dữ liệu mới qua Payment Service.

### Bước 5 – Cutover

- Đóng write path cũ.
- Reconcile.
- Bật reports mới.
- Theo dõi sai lệch.
- Chỉ sau một kỳ ổn định mới deprecate code cũ.

### Rollback

- Rollback ứng dụng bằng feature flag/read path cũ.
- Không xóa bảng mới.
- Không chạy Down migration phá dữ liệu tài chính.
- Mỗi batch migration có MigrationBatchId.
- Nếu ledger đã post, đảo bằng reversal entry.
- Restore database chỉ dùng cho sự cố trước cutover hoặc khi toàn hệ thống dừng ghi.

---

## 21. Xử lý dữ liệu lịch sử

Công cụ legacy migration hiện có:

- Dry-run mặc định.
- Chỉ ghi khi có --apply.
- LegacySource/LegacyId unique.
- Transaction và rollback.
- Báo cáo JSON.
- Kiểm tra collision số hóa đơn.

### Vấn đề

Công cụ hiện tạo SalesPayment tiền mặt tại InvoiceDateUtc cho hóa đơn APP.MTL đã xử lý.

Quy tắc này từng được dùng để đối soát tổng nguồn tiền, nhưng xung đột với yêu cầu mới:

- Không suy diễn ngày thanh toán.
- Không suy diễn phương thức.
- Không suy diễn tài khoản.

### Phân nhóm

| Nhóm | Cách xử lý |
|---|---|
| V2 payment có ngày/tài khoản rõ ràng | Migrate Posted và tạo ledger |
| Scheduled payment | Migrate sang PaymentSchedule |
| APP.MTL có bằng chứng cash/bank | Verified và migrate |
| APP.MTL chỉ được suy diễn cash/invoice date | UnverifiedLegacy, không ledger |
| Không xác định account | Hàng đợi đối soát |
| Hóa đơn âm | Phân loại return/refund trước khi post |
| Payment lớn hơn invoice | Customer credit hoặc lỗi cần xử lý |
| Số điện thoại trùng | Không tự gộp |
| Stock lệch movement | Báo cáo, không tự điều chỉnh |

### Công cụ đối soát đề xuất

Cho phép người có quyền bổ sung:

- Ngày thực nhận.
- Phương thức.
- Tài khoản.
- Bank/reference code.
- Chứng cứ.
- Người xác minh.
- Lý do.

Mọi xác minh phải audit.

---

## 22. Kế hoạch kiểm thử

Bộ test hiện tại có 16 Fact tests, chủ yếu tập trung:

- Permissions.
- Customer CRUD/filter.
- Product update.
- Promotion.
- Customer selection.
- Trade-in update.
- WooCommerce idempotency/recovery.

Chưa có test đáng kể cho:

- Payment posting.
- Allocation.
- Ledger.
- Concurrency.
- Refund/reversal.
- Sales lifecycle.
- Repair workflow.
- Revenue recognition.
- Receivables.

### Test cases bắt buộc

| TC | Kịch bản | Assertion chính |
|---|---|---|
| TC01 | Bán laptop, thanh toán đủ | Một payment, một ledger receipt, debt 0 |
| TC02 | Cọc 01/12, giao và thu còn lại 04/12 | Không ghi trùng khoản cọc |
| TC03 | Đã giao, thanh toán một phần | Revenue đủ, actual cash đúng, receivable đúng |
| TC04 | Một hóa đơn thanh toán nhiều lần | Mỗi payment giữ PaidAt riêng |
| TC05 | Tiền mặt và chuyển khoản | Đúng hai financial accounts |
| TC06 | Tiếp nhận sửa chữa chưa thanh toán | Không payment/ledger |
| TC07 | Sửa xong và in bill | Không tăng tiền |
| TC08 | Nhận máy hai ngày sau và thanh toán | Payment/ledger theo ngày nhận |
| TC09 | Trả tiền trước chưa nhận hàng | Tiền tăng, revenue chưa tăng |
| TC10 | Trả máy còn nợ | Chỉ role có permission |
| TC11 | Hủy đơn có cọc | Refund/reversal đầy đủ |
| TC12 | Một payment cho bán và sửa | Ledger tăng một lần |
| TC13 | Transfer Cash sang Bank | Hai entries, tổng tiền không đổi |
| TC14 | Backdate | Permission, reason và audit |
| TC15 | Hai nhân viên cùng thu | Chỉ một posting hợp lệ |
| TC16 | Retry cùng request | Idempotency trả cùng kết quả |
| TC17 | In lại nhiều lần | Database tài chính không đổi |
| TC18 | Đảo giao dịch | Giữ bản gốc và entry đối ứng |
| TC19 | Cuối ngày/tháng | Đúng timezone Asia/Ho_Chi_Minh |
| TC20 | Legacy thiếu dữ liệu | Không tự post ledger |

### Kịch bản đối soát tổng hợp

- 01/12: bán laptop A, thu đủ 15.000.000.
- 01/12: nhận cọc laptop B 3.000.000.
- 01/12: tiếp nhận máy sửa chữa.
- 02/12: báo giá.
- 03/12: hoàn tất sửa chữa 850.000, in bill.
- 04/12: giao laptop B, thu 12.000.000 còn lại.
- 05/12: trả máy sửa chữa, thu 850.000.

Kết quả:

- 01/12: 18.000.000.
- 02/12: 0.
- 03/12: 0.
- 04/12: 12.000.000.
- 05/12: 850.000.
- Tổng: 30.850.000.

Không ghi tiền sửa chữa ngày in bill. Không ghi lại tiền cọc ngày giao hàng.

### Loại test

- Domain tests cho state transition và invariant.
- Application service tests.
- PostgreSQL integration tests cho transaction/locking/unique constraints.
- API contract tests.
- Frontend component tests.
- E2E tests cho workflow chính.
- Migration dry-run verification.
- Reconciliation snapshot tests.

Không nên dùng duy nhất EF InMemory cho concurrency và transaction tests.

---

## 23. Báo cáo và Dashboard TO-BE

### Bán hàng

- Order value theo order date.
- Revenue theo revenue date.
- Actual collection theo paid_at/posted_at.
- Deposit balance.
- Awaiting delivery.
- Delivered but unpaid.
- Product quantity sold.
- Gross profit theo cost snapshot hợp lệ.

### Sửa chữa

- Received.
- Diagnosing.
- Repairing.
- Awaiting Parts.
- Completed.
- Awaiting Pickup.
- Delivered.
- Completed service value.
- Completed but unpaid.
- Actual repair collection.
- Technician productivity.
- Device aging tại cửa hàng.

### Tài chính

- Actual inflow.
- Actual outflow.
- Net cashflow.
- Sales receipts.
- Repair receipts.
- Deposits.
- Debt collection.
- Refunds.
- Balance by account.
- Transfer history.
- Reconciliation variance.

### Công nợ

- Chưa giao nhưng còn phải trả.
- Cọc đang giữ.
- Sửa xong chờ nhận.
- Đã giao còn nợ.
- Đã trả máy còn nợ.
- Quá hạn.
- Supplier payable.

### Bộ lọc

- Khoảng thời gian.
- Business type.
- Financial account.
- Payment method.
- Customer.
- Employee.
- Technician.
- Branch.
- Payment status.
- Revenue status.

Mọi chỉ số tổng hợp quan trọng nên click được để xem danh sách giao dịch cấu thành.

---

## 24. Roadmap triển khai

### P0.1 – Chốt thiết kế và tài liệu

- Phê duyệt các quyết định nghiệp vụ.
- Chốt ERD.
- Chốt API contracts.
- Viết invariants.
- Viết test specification TC01–TC20.
- Cập nhật tài liệu và AGENTS.md.

### P0.2 – Payment và Ledger

- Additive migrations.
- Financial Account.
- Payment Service.
- Allocations.
- Ledger.
- Idempotency.
- Concurrency.
- Reversal/refund.
- Transfer.

### P0.3 – Bảo vệ chứng từ

- Không sửa/xóa posted payment.
- Không xóa hóa đơn đã phát sinh kho/tiền/revenue.
- Tách scheduled payment.
- PaidAmount thành projection/cache.
- Reconciliation jobs.

### P1.1 – Sales workflow

- Draft/Confirmed/Awaiting Delivery/Delivered/Cancelled/Returned.
- Deposit.
- Partial payment.
- Pay later.
- Reservation.
- Delivery stock posting.
- Receivable collection.

### P1.2 – Repair workflow

- Received đến Delivered.
- Technician.
- Quote versions.
- Customer approval.
- Completed và Awaiting Pickup.
- Collect-and-handover.

### P1.3 – Purchasing và Trade-in

- Purchase payment qua Payment Service.
- Supplier payable.
- Trade-in cash outflow.
- Trade-in payable nếu cần.

### P2 – Dashboard và UX

- Revenue report.
- Cashflow.
- Account balance.
- Receivable aging.
- Repair KPI.
- Drill-down.
- QR/barcode.
- Inventory UI.

### P3 – Tối ưu

- Object storage cho CCCD.
- Bank statement import.
- Closing period.
- Outbox/background workers.
- Anomaly alerts.
- Cashflow forecast.

---

## 25. Danh sách file dự kiến bị ảnh hưởng

### Domain

- src/MTL.Domain/Sales/SalesInvoice.cs
- src/MTL.Domain/Purchasing/PurchaseInvoice.cs
- src/MTL.Domain/Inventory/StockMovement.cs
- src/MTL.Domain/Crm/Customer.cs
- src/MTL.Domain/TradeIns/TradeInReceipt.cs
- src/MTL.Domain/Identity/Permissions.cs
- Các entity mới trong Domain/Payments và Domain/Finance.

### Infrastructure

- src/MTL.Infrastructure/Persistence/AppDbContext.cs
- src/MTL.Infrastructure/Persistence/DatabaseInitializer.cs
- src/MTL.Infrastructure/Persistence/Migrations/*
- Payment/ledger repositories hoặc persistence services.

### Application/API

- src/MTL.Api/Controllers/SalesController.cs
- src/MTL.Api/Controllers/PurchasesController.cs
- src/MTL.Api/Controllers/TradeInsController.cs
- src/MTL.Api/Controllers/ReportsController.cs
- src/MTL.Api/Controllers/DashboardController.cs
- PaymentsController mới.
- LedgerController mới.
- ReceivablesController mới.
- RepairsController hoặc repair application endpoints.
- MTL.Application project nếu phương án này được duyệt.

### Frontend

- src/MTL.Web/src/components/SalesInvoiceDialog.tsx
- src/MTL.Web/src/components/SalesInvoiceDetailsDialog.tsx
- src/MTL.Web/src/pages/SalesPage.tsx
- src/MTL.Web/src/pages/ReportsPage.tsx
- src/MTL.Web/src/pages/PurchasesPage.tsx
- src/MTL.Web/src/components/TradeInDialog.tsx
- src/MTL.Web/src/App.tsx
- src/MTL.Web/src/components/AppShell.tsx
- src/MTL.Web/src/styles.css
- API types.
- Các trang Finance, Ledger, Receivables và Inventory mới.

### Migration tool

- tools/MTL.LegacyMigration/MigrationRunner.cs
- tools/MTL.LegacyMigration/LegacyModels.cs
- Migration report schema.

### Tests

- tests/MTL.Domain.Tests.
- tests/MTL.Infrastructure.Tests.
- Application/integration test project mới nếu cần.

---

## 26. Tài liệu dự kiến cập nhật

Ưu tiên cập nhật tài liệu có sẵn:

- docs/ARCHITECTURE.md.
- docs/DATA_MODEL.md.
- docs/MIGRATION_FROM_V1.md.
- docs/ROADMAP.md.

Bổ sung:

- docs/business/SALES_WORKFLOW.md.
- docs/business/REPAIR_WORKFLOW.md.
- docs/business/PAYMENT_RULES.md.
- docs/business/FINANCIAL_LEDGER.md.
- docs/architecture/DATABASE_DESIGN.md.
- docs/architecture/INTEGRATION_PLAN.md.
- docs/testing/BUSINESS_TEST_CASES.md.
- docs/IMPLEMENTATION_PLAN.md.
- docs/IMPLEMENTATION_STATUS.md.

Repository chưa có AGENTS.md. Khi được phê duyệt, nên tạo AGENTS.md với:

- Các bất biến P0.
- Liên kết tài liệu nghiệp vụ.
- Quy tắc không xóa posted financial transactions.
- Quy tắc migration và dữ liệu lịch sử.
- Quy tắc test bắt buộc.
- Quy tắc không tự chạy production migration.

---

## 27. Những quyết định cần người dùng xác nhận

### 1. Ngày ghi nhận doanh thu bán hàng

Khuyến nghị: delivered_at, không dùng ngày lập phiếu hoặc ngày thu tiền.

### 2. Ngày ghi nhận doanh thu sửa chữa

Khuyến nghị:

- completed_at dùng KPI giá trị sửa chữa hoàn thành.
- delivered_at dùng doanh thu kế toán, nếu chính sách kế toán không yêu cầu khác.

Cần xác nhận.

### 3. Bản chất tiền cọc

Khuyến nghị: tăng tiền nhưng là khoản khách trả trước; chưa phải doanh thu cho đến khi giao hàng hoặc đủ điều kiện.

### 4. Thanh toán trước nhưng chưa giao

Khuyến nghị: Payment Posted, ledger tăng, revenue chưa tăng.

### 5. Giao hàng hoặc trả máy còn nợ

Khuyến nghị: chỉ role có permission riêng, bắt buộc due date và audit reason.

### 6. Tiền chưa phân bổ

Khuyến nghị: giữ thành customer credit; không tự phân bổ vào chứng từ khác.

### 7. Số dư đầu kỳ

Cần cung cấp số dư và ngày chốt của:

- Quỹ tiền mặt.
- Vietcombank.
- MB Bank.
- Các tài khoản khác.

### 8. Dữ liệu APP.MTL đã suy diễn tiền mặt

Khuyến nghị: UnverifiedLegacy, không post ledger tự động.

### 9. Hóa đơn âm và đổi trả cũ

Cần xác nhận cách phân loại:

- Return.
- Refund.
- Adjustment.
- Credit note.

### 10. Sửa hóa đơn sau giao hàng

Khuyến nghị: không sửa trực tiếp giá trị đã recognized; dùng adjustment/return document.

### 11. Closing period

Khuyến nghị: Manager chốt ngày/tháng. Giao dịch quá khứ sau chốt cần permission và lý do.

### 12. Company và branch

Cần xác nhận Company hiện là doanh nghiệp hay từng chi nhánh để thiết kế account, warehouse và reports.

### 13. Mức độ kế toán

Khuyến nghị giai đoạn này:

- Operational financial subledger cho quỹ và ngân hàng.
- Chưa triển khai đầy đủ General Ledger/chart of accounts nếu chưa có nhu cầu tích hợp kế toán.

### 14. Quy tắc xuất kho

Khuyến nghị:

- Xuất kho khi Delivered.
- Đặt cọc chỉ tạo reservation.
- Reservation giảm available-to-sell nhưng không giảm physical stock.

### 15. Thu hàng

Cần xác nhận:

- Khi nào được xem là đã chi tiền.
- Có cho phép công nợ với người bán hay không.
- Hàng thu vào có tự nhập tồn không hay cần bước kiểm tra/duyệt.

### 16. Ảnh CCCD

Cần xác nhận:

- Thời gian lưu.
- Ai được xem.
- Có cần mã hóa riêng.
- Khi nào được xóa.
- Có chuyển object storage hay không.

### 17. Ngưỡng phê duyệt

Cần xác định:

- Mức giảm giá.
- Hoàn tiền.
- Điều chỉnh ledger.
- Giao hàng còn nợ.
- Backdate.
- Write-off công nợ.

### 18. Partial refund

Cần xác nhận có cho phép hoàn tiền một phần nhiều lần hay chỉ một reversal/refund hoàn chỉnh.

---

## 28. Đề xuất phê duyệt

Trước khi bắt đầu triển khai, đề nghị Independent Software Architect review các điểm:

1. Có đồng ý dùng Payment + explicit Allocation làm nguồn chuẩn hay không.
2. Có đồng ý mở rộng PaymentAccount thành FinancialAccount hay cần bảng mới.
3. Mức độ ledger: signed subledger hay double-entry journal đầy đủ.
4. Revenue Event có cần ngay trong P0 hay chỉ thêm revenue_date/status.
5. Cách bảo đảm referential integrity cho allocations.
6. Chiến lược concurrency trên PostgreSQL.
7. Dual-read/dual-write có cần thiết hay có thể cutover theo batch.
8. Cách phân loại và xử lý dữ liệu LegacyUnverified.
9. Có nên tách MTL.Application thành project riêng.
10. Ranh giới SalesInvoice và RepairOrder có phù hợp dài hạn.
11. Chính sách không sửa/xóa chứng từ đã post.
12. Khả năng đối soát số dư và rollback.

Thứ tự phê duyệt khuyến nghị:

1. Chốt các quyết định nghiệp vụ tại mục 27.
2. Chấp thuận ERD Payment/Allocation/Ledger.
3. Chấp thuận invariants và permission matrix.
4. Viết chi tiết test specification.
5. Chuẩn bị additive migrations và dry-run report.
6. Review migration trước khi chạy development.
7. Rehearsal trên bản sao database.
8. Chỉ triển khai production sau backup, đối soát và phê duyệt riêng.

---

## 29. Tiêu chí không được vi phạm khi triển khai

- Không reset database.
- Không xóa dữ liệu hiện tại.
- Không tự ý đổi tech stack.
- Không tạo module payment trùng lặp.
- Không phá API đang sử dụng nếu chưa có adapter/versioning.
- Không làm mất dữ liệu WooCommerce.
- Không ghi đè thay đổi chưa commit.
- Không backfill tài chính dựa trên suy đoán.
- Không chạy migration production khi chưa phê duyệt.
- Không sửa/xóa posted payment.
- Không để in bill tạo side effect tài chính.
- Không để scheduled payment làm tăng số dư.
- Không ghi nhận doanh thu chỉ vì đã thu tiền.
- Không xuất kho chỉ vì đã tạo hóa đơn.
- Không cộng trùng cọc, thu công nợ và doanh thu.
- Không cho phép request retry tạo giao dịch trùng.

---

## 30. Kết luận

MTL.V2 đã có nền tảng kỹ thuật đủ tốt để nâng cấp theo hướng ERP/POS nội bộ mà không cần xây lại:

- Modular monolith phù hợp.
- PostgreSQL, EF Core và Identity đáp ứng yêu cầu.
- Multi-company, audit và WooCommerce integration đã có nền.
- CRM, Sales UI, Repair detail, Trade-in và print đã được triển khai đáng kể.

Vấn đề trọng tâm không nằm ở giao diện mà nằm ở mô hình nghiệp vụ tài chính:

- Payment chưa tập trung.
- Scheduled amount bị xem như actual.
- Không có allocation nhiều chứng từ.
- Không có financial ledger.
- Trạng thái nghiệp vụ và thanh toán bị trộn.
- Kho và doanh thu chưa gắn đúng sự kiện.
- Dữ liệu legacy từng được suy diễn tài chính.

Do đó, bước tiếp theo nên là review và phê duyệt kiến trúc Payment/Allocation/Ledger cùng các quyết định nghiệp vụ. Sau đó mới triển khai P0 bằng migration bổ sung và test-first, trước khi nâng cấp Dashboard và báo cáo.

---

# PHẦN II – BỔ SUNG SAU INDEPENDENT ARCHITECT REVIEW

## 31. Quyết định kiến trúc đã được chấp thuận

Các quyết định sau là baseline bắt buộc cho các vòng triển khai tiếp theo:

1. Giữ modular monolith và stack ASP.NET Core, EF Core, PostgreSQL, React, TypeScript, Docker Compose.
2. Không xây dựng lại hệ thống và không tách microservice trong phạm vi nâng cấp này.
3. Dùng một Payment Service tập trung cho bán hàng, sửa chữa, nhập hàng, Thu hàng, công nợ và hoàn tiền.
4. Dùng các bảng allocation có foreign key rõ ràng; không dùng một cặp ReferenceType/ReferenceId mơ hồ làm nguồn chuẩn tài chính.
5. Mở rộng PaymentAccount thành FinancialAccount; không tạo danh mục tài khoản ngân hàng thứ hai.
6. Xây Operational Financial Subledger để quản lý tiền thực và số dư; chưa xây General Ledger/Chart of Accounts đầy đủ.
7. Bổ sung RevenueEvent ngay từ thiết kế P0 để tách doanh thu khỏi payment và cashflow.
8. Bổ sung MTL.Application hoặc lớp Application Service tương đương, phù hợp chiều phụ thuộc project hiện tại.
9. Giữ SalesInvoice và RepairOrder; chỉ mở rộng lifecycle, timestamps và quan hệ.
10. Payment, allocation, ledger và chuyển trạng thái nghiệp vụ liên quan phải atomic trong cùng database transaction.
11. Giao dịch đã Posted là bất biến; sửa sai bằng reversal/refund/credit note/write-off phù hợp.
12. Không suy diễn các sự kiện tài chính lịch sử khi không có bằng chứng.
13. Dùng additive migration, feature flag, adapter và backward compatibility.
14. Sau cutover chỉ có một financial write path; dual-read chỉ là cơ chế chuyển tiếp.

## 32. Chính sách nghiệp vụ được chấp thuận có điều kiện

Các chính sách dưới đây được dùng để hoàn thiện thiết kế nhưng vẫn cần chủ doanh nghiệp xác nhận trước production:

- Doanh thu quản trị bán hàng ghi nhận khi hàng được bàn giao.
- Doanh thu quản trị sửa chữa ghi nhận theo từng thiết bị khi thiết bị được bàn giao.
- Giá trị sửa chữa hoàn thành và KPI kỹ thuật viên ghi nhận theo completed_at, không đồng nghĩa doanh thu hay tiền thu.
- Cashflow ghi nhận theo EffectiveAt/PaidAt của giao dịch tiền thực đã Posted.
- Tiền cọc làm tăng số dư tài khoản nhưng không tự tạo doanh thu.
- Hỗ trợ trả trước, trả sau, thanh toán một phần, nhiều lần và nhiều tài khoản.
- Bàn giao còn nợ cần permission, due date và audit reason.
- Tiền khách trả dư trở thành customer credit; không tự phân bổ sang chứng từ khác.
- Cho phép partial refund nhiều lần trong giới hạn refundable balance.
- Xuất kho bán hàng tại thời điểm bàn giao.
- Reservation làm giảm available-to-sell nhưng không giảm physical stock.
- Sản phẩm quản lý serial có thể giữ đúng serial.
- Tạo phiếu, hoàn tất sửa chữa, in hoặc in lại không tự tạo Payment/Ledger/RevenueEvent.
- PaymentSchedule hoặc khoản giải ngân dự kiến không phải tiền thực.

Chính sách doanh thu quản trị không thay thế quy định kế toán, thuế hoặc hóa đơn điện tử theo pháp luật.

## 33. Phân loại tài chính bắt buộc

Bốn chiều dữ liệu sau phải độc lập:

| Chiều | Giá trị tham khảo | Ý nghĩa |
|---|---|---|
| BusinessSource | Sale, Repair, Purchase, TradeIn, Other | Nghiệp vụ phát sinh nghĩa vụ |
| PaymentPurpose | Deposit, ImmediatePayment, DebtCollection, Refund, Other | Mục đích lần thu/chi |
| PaymentMethod | Cash, BankTransfer, Other | Cách chuyển tiền |
| FinancialAccount | Quỹ tiền mặt, ngân hàng, ví, tài khoản khác | Nơi thực tế giữ tiền |

Một Payment có thể được phân bổ cho cả Sale và Repair. Báo cáo cashflow chỉ đếm Payment/Ledger đúng một lần; báo cáo nguồn nghiệp vụ phân bổ theo allocation và tổng các phần không được vượt Amount của Payment.

## 34. Financial invariants và công thức chuẩn

### 34.1 Định nghĩa

- **PaymentAmount**: số tiền gộp bất biến của một lần thu hoặc chi thực tế đã Posted.
- **AllocatedAmount**: tổng allocation hợp lệ, chưa bị đảo của Payment.
- **UnallocatedAmount**: phần Payment còn chưa gắn nghĩa vụ; với tiền khách trả dư đây là customer credit.
- **RefundedAmount**: tổng refund đã Posted, chưa bị đảo, liên kết đến khoản thu gốc.
- **OutstandingAmount**: nghĩa vụ còn phải thanh toán của chứng từ.
- **CustomerCredit**: tiền khách đã thực trả, đã Posted nhưng chưa được phân bổ hoặc đã được giải phóng hợp lệ khỏi chứng từ.
- **SupplierPayable**: nghĩa vụ đã xác minh đối với nhà cung cấp chưa được thanh toán/bù trừ.
- **TradeInPayable**: nghĩa vụ đã xác nhận đối với người bán hàng thu vào chưa được chi/bù trừ.
- **OpeningBalance**: số dư được phê duyệt tại LedgerStartAt/CutoverAt của từng FinancialAccount.
- **AccountBalance**: OpeningBalance cộng tổng ledger entry hợp lệ trong phạm vi tính số dư.
- **ActualInflow/ActualOutflow**: tổng ledger thu/chi đã Posted theo ngày hiệu lực.
- **RevenueAmount**: tổng RevenueEvent Recognition/Adjustment trừ Reversal, độc lập thời điểm thanh toán.

### 34.2 Công thức

~~~text
AllocatedAmount(payment)
  = SUM(active allocations của payment)

UnallocatedAmount(payment)
  = PaymentAmount
  - AllocatedAmount
  - RefundFromUnallocatedAmount
  - InvalidatedOrReversedAmount

CustomerCredit(customer)
  = SUM(UnallocatedAmount của inbound payment hợp lệ của customer)

OutstandingAmount(document)
  = ValidDocumentObligation
  - ActivePaymentAllocations
  - ActiveNonCashOffsets
  - ActiveCreditNotes
  + ReversedSettlements

RefundableBalance(originalPayment)
  = EligibleReceivedAmount
  - PostedRefundAmount
  - InvalidatedOrReversedAmount

AccountBalance(account, T)
  = OpeningBalanceAtLedgerStart
  + SUM(PostedLedgerEntry.SignedAmount trong phạm vi LedgerStartAt..T)

RevenueAmount(period)
  = SUM(Recognition + Adjustment - Reversal RevenueEvents trong kỳ)
~~~

Refund của phần đã allocation phải đồng thời đảo/điều chỉnh settlement tương ứng; refund từ customer credit tiêu thụ phần unallocated. Không được vừa khôi phục unallocated vừa ghi refund cho cùng một giá trị.

### 34.3 Bất biến bắt buộc

1. Document value, business status, payment status, revenue, stock movement và cashflow là các khái niệm độc lập.
2. PaymentAmount phải dương; Direction quyết định thu hay chi.
3. Payment đã Posted không được sửa Amount, PaidAt, Account hoặc CompanyId.
4. Tổng allocation hợp lệ không vượt allocatable balance.
5. Tổng refund hợp lệ không vượt refundable balance.
6. PaymentSchedule không tham gia PaidAmount, allocation, ledger hoặc account balance.
7. PaymentStatus được tính từ giao dịch/phân bổ hợp lệ, không cho sửa tự do.
8. PaidAmount cũ chỉ là compatibility projection, không là source of truth.
9. Internal transfer tạo hai ledger entry đối ứng cùng TransactionGroupId; tổng tiền toàn hệ thống không tăng và không tạo revenue.
10. OpeningBalance không được cộng cùng lịch sử trước cutover đã được nó đại diện.
11. Dữ liệu legacy chưa xác minh không tác động operational balance và không tự tạo công nợ mới.
12. Mọi financial relation phải cùng CompanyId.
13. In hoặc in lại không có side effect tài chính, doanh thu, công nợ hoặc tồn kho.
14. Tiền dùng decimal/numeric theo precision hiện có; cấm floating point.
15. Mọi command tài chính phải idempotent và kiểm tra lại invariant bên trong transaction.

## 35. Kiến trúc TO-BE đã hoàn thiện

~~~mermaid
flowchart LR
    UI[React UI] --> API[API Controller]
    API --> APP[Application Service Layer]
    APP --> IDEM[Idempotency Service]
    APP --> PAY[Payment Service]
    APP --> DOC[Sales/Repair/Purchase/TradeIn Workflow]
    APP --> INV[Inventory Fulfillment]
    APP --> REV[Revenue Recognition]
    PAY --> ALLOC[Allocation Service]
    PAY --> POST[Financial Posting Service]
    ALLOC --> DB[(PostgreSQL)]
    POST --> DB
    DOC --> DB
    INV --> DB
    REV --> DB
    DB --> PROJ[Read Models/Reports]
~~~

Controller chỉ nhận request, authorization, model validation và gọi application service. Một business command tạo Payment, Allocation, Ledger, Revenue/Stock/Status event liên quan trong một transaction duy nhất hoặc không tạo gì.

## 36. ERD TO-BE hoàn chỉnh

~~~mermaid
erDiagram
    COMPANY ||--o{ FINANCIAL_ACCOUNT : owns
    COMPANY ||--o{ PAYMENT : owns
    COMPANY ||--o{ SALES_INVOICE : owns
    COMPANY ||--o{ PURCHASE_INVOICE : owns
    COMPANY ||--o{ TRADE_IN_RECEIPT : owns
    COMPANY ||--o{ FINANCIAL_PERIOD : owns

    CUSTOMER ||--o{ SALES_INVOICE : places
    CUSTOMER ||--o{ PAYMENT : party
    SUPPLIER ||--o{ PURCHASE_INVOICE : supplies

    SALES_INVOICE ||--o{ SALES_INVOICE_LINE : contains
    SALES_INVOICE ||--o{ SALES_STATUS_HISTORY : tracks
    SALES_INVOICE ||--o{ REPAIR_ORDER : includes
    SALES_INVOICE ||--o{ PAYMENT_SALES_ALLOCATION : settled_by
    SALES_INVOICE ||--o{ PAYMENT_SCHEDULE : expects
    SALES_INVOICE ||--o{ REVENUE_EVENT : recognizes
    SALES_INVOICE ||--o{ DOCUMENT_OFFSET : sale_side

    REPAIR_ORDER ||--o{ REPAIR_STATUS_HISTORY : tracks
    REPAIR_ORDER ||--o{ REPAIR_QUOTE_VERSION : quotes
    REPAIR_ORDER ||--o{ REPAIR_ORDER_SERVICE_TYPE : services
    REPAIR_ORDER ||--o{ REPAIR_PART_USAGE : consumes
    REPAIR_ORDER ||--o{ REVENUE_EVENT : recognizes_per_device

    PAYMENT ||--o{ PAYMENT_SALES_ALLOCATION : allocates
    PAYMENT ||--o{ PAYMENT_PURCHASE_ALLOCATION : allocates
    PAYMENT ||--o{ PAYMENT_TRADE_IN_ALLOCATION : allocates
    PAYMENT ||--o{ FINANCIAL_LEDGER_ENTRY : posts
    PAYMENT ||--o{ PAYMENT_REFUND : refunded_by
    PAYMENT ||--o| PAYMENT : reverses

    PAYMENT_SALES_ALLOCATION ||--o{ PAYMENT_REPAIR_ALLOCATION_DETAIL : attributes
    REPAIR_ORDER ||--o{ PAYMENT_REPAIR_ALLOCATION_DETAIL : receives_detail

    PURCHASE_INVOICE ||--o{ PAYMENT_PURCHASE_ALLOCATION : settled_by
    TRADE_IN_RECEIPT ||--o{ PAYMENT_TRADE_IN_ALLOCATION : paid_by
    TRADE_IN_RECEIPT ||--o{ DOCUMENT_OFFSET : trade_in_side

    FINANCIAL_ACCOUNT ||--o{ FINANCIAL_LEDGER_ENTRY : has
    FINANCIAL_ACCOUNT ||--o{ DAILY_CASH_CLOSING : closes
    FINANCIAL_PERIOD ||--o{ FINANCIAL_LEDGER_ENTRY : contains
    INTERNAL_TRANSFER ||--|{ FINANCIAL_LEDGER_ENTRY : creates

    FINANCE_PROVIDER ||--o{ FINANCE_RECEIVABLE : owes
    SALES_INVOICE ||--o{ FINANCE_RECEIVABLE : financed_by
    FINANCE_RECEIVABLE ||--o{ FINANCE_DISBURSEMENT : receives
    PAYMENT ||--o{ FINANCE_DISBURSEMENT : records_net_cash

    PRODUCT ||--o{ INVENTORY_RESERVATION : reserves
    PRODUCT_SERIAL ||--o{ INVENTORY_RESERVATION : reserves_serial
    SALES_INVOICE ||--o{ INVENTORY_RESERVATION : requires
    PRODUCT ||--o{ STOCK_MOVEMENT : moves
    REPAIR_PART_USAGE ||--o{ STOCK_MOVEMENT : posts

    IDEMPOTENCY_REQUEST }o--|| COMPANY : scoped_to
~~~

### Quy tắc multi-company ở database

- Entity tài chính/chứng từ có CompanyId bắt buộc.
- Tạo unique key tương đương (CompanyId, Id) ở các principal cần liên kết.
- Allocation, Ledger, RevenueEvent, Offset, Refund dùng composite foreign key chứa CompanyId khi EF/PostgreSQL cho phép.
- CHECK constraint chỉ kiểm tra nội bộ một dòng; quan hệ chéo bảng phải dùng composite FK hoặc trigger được kiểm thử.
- Global query filter chỉ là lớp bảo vệ bổ sung, không phải cơ chế duy nhất.

## 37. Database schema đề xuất

| Nhóm | Table/Entity | Hành động | Mục đích |
|---|---|---|---|
| Tài khoản | PaymentAccount → FinancialAccount | Mở rộng | Quỹ, ngân hàng, ví; opening/cutover |
| Tiền thực | Payment | Thêm | Một lần thu/chi thực tế |
| Phân bổ | PaymentSalesAllocation | Thêm | Payment ↔ SalesInvoice |
| Phân bổ | PaymentPurchaseAllocation | Thêm | Payment ↔ PurchaseInvoice |
| Phân bổ | PaymentTradeInAllocation | Thêm | Payment ↔ TradeInReceipt |
| Phân bổ chi tiết | PaymentRepairAllocationDetail | Thêm | Thuộc tính theo thiết bị, không cộng paid lần hai |
| Dự kiến | PaymentSchedule | Thêm | Khoản dự kiến, không phải tiền thực |
| Sổ tiền | FinancialLedgerEntry | Thêm | Nguồn chuẩn số dư/cashflow |
| Chuyển quỹ | InternalTransfer | Thêm | Hai bút toán đối ứng |
| Doanh thu | RevenueEvent | Thêm | Ghi nhận/điều chỉnh/đảo doanh thu |
| Hoàn/đảo | PaymentRefund | Thêm | Refund thực tế và liên kết gốc |
| Bù trừ | DocumentOffset | Thêm | Thu cũ đổi mới, không tạo cashflow giả |
| Trả góp | FinanceProvider, FinanceReceivable, FinanceDisbursement | Thêm | Theo dõi đơn vị tài chính |
| Công nợ | Receivable/Payable projection | Thêm read model hoặc entity tối thiểu | Aging và đối tượng phải trả |
| Kỳ | FinancialPeriod | Thêm | Open/Closed/Reopened và period protection |
| Chốt quỹ | DailyCashClosing | Thêm | Đối soát số đếm và ledger |
| Idempotency | IdempotencyRequest | Thêm | Key, fingerprint, kết quả |
| Kho | InventoryReservation | Thêm | Giữ product/serial |
| Sửa chữa | RepairStatusHistory, RepairQuoteVersion, RepairPartUsage | Thêm | Workflow và linh kiện |
| Hiện hữu | SalesInvoice, RepairOrder, PurchaseInvoice, TradeInReceipt | Giữ/mở rộng | Không xây lại chứng từ |
| Legacy | SalesPayment, PurchasePayment | Giữ tạm/read-only sau cutover | Adapter và đối soát |

### Trường tối thiểu của các entity tài chính

**FinancialAccount**: CompanyId, Code, AccountType, Name, Currency, OpeningBalance, LedgerStartAtUtc, CutoverAtUtc, BranchId nullable, IsActive, RowVersion.

**Payment**: CompanyId, PaymentNumber, Direction, PartyType/PartyId, BusinessSource, Purpose, Method, FinancialAccountId, Amount, Currency, PaidAtUtc, EnteredAtUtc, PostedAtUtc, Status, BankReference, IdempotencyKey, PayloadFingerprint, ReversalOfPaymentId, CreatedByUserId, ConfirmedByUserId, Reason, DataQualityStatus, RowVersion.

**Allocation**: CompanyId, PaymentId, document foreign key cụ thể, Amount, Purpose, PostedAtUtc, ReversalOfAllocationId, CreatedByUserId, ConfirmedByUserId.

**FinancialLedgerEntry**: CompanyId, FinancialAccountId, TransactionGroupId, SignedAmount, EntryType, EffectiveAtUtc, EnteredAtUtc, PostedAtUtc, PaymentId/TransferId/AdjustmentId, ReversalOfEntryId, FinancialPeriodId, Reason, DataQualityStatus.

**RevenueEvent**: CompanyId, SalesInvoiceId, RepairOrderId nullable, EventType, Amount, RevenueDateUtc, ReversalOfEventId, Reason, CreatedByUserId.

## 38. State transition matrix

### 38.1 Sales

| Hiện tại | Command | Trạng thái sau | Điều kiện | Tác động |
|---|---|---|---|---|
| Draft | Confirm | Confirmed | Khách hàng và dòng hàng hợp lệ | Không tiền/doanh thu |
| Confirmed | Reserve | AwaitingDelivery | Available-to-sell đủ | Reservation, không giảm physical stock |
| Confirmed/AwaitingDelivery | RecordDeposit | Không đổi business state | Payment hợp lệ | Payment + allocation + ledger; chưa revenue |
| Confirmed/AwaitingDelivery | Deliver | Delivered | Có quyền, serial/stock hợp lệ; nếu còn nợ có due date/reason | Stock issue + RevenueEvent; không tự tạo Payment |
| Delivered | CollectDebt | Delivered | Outstanding > 0 | Payment + allocation + ledger |
| Trước Delivered | Cancel | Cancelled | Xử lý deposit/reservation trước | Release reservation; refund/credit riêng |
| Delivered | Return | Returned/PartiallyReturned | Return authorization | Stock return + credit note; refund nếu tiền thực chi |

### 38.2 RepairOrder theo từng thiết bị

| Hiện tại | Command | Trạng thái sau | Timestamp chính | Tác động tài chính |
|---|---|---|---|---|
| Received | StartDiagnosis | Diagnosing | diagnosis_started_at | Không |
| Diagnosing | CreateQuote | Quoted | quoted_at | Không |
| Quoted | RequestApproval | AwaitingCustomerApproval | approval_requested_at | Không |
| AwaitingCustomerApproval | ApproveQuote | Repairing | approved_at, repair_started_at | Có thể reserve parts; không Payment |
| Repairing | WaitForParts | AwaitingParts | updated_at | Không |
| AwaitingParts | ResumeRepair | Repairing | repair_started/resumed | Không |
| Repairing | CompleteRepair | RepairCompleted/AwaitingPickup | completed_at | KPI/value completed; không cash/revenue theo policy hiện tại |
| AwaitingPickup | DeliverDevice | Delivered | delivered_at | RevenueEvent từng thiết bị; Payment chỉ khi command có thu tiền |
| Bất kỳ hợp lệ | MarkUnrepairable | Unrepairable | closed_at | Release parts/reservation; không tự thu/chi |
| Trước Delivered | Cancel | Cancelled | cancelled_at | Reversal/release phù hợp |

Trạng thái SalesInvoice loại Repair là projection từ các RepairOrder; bàn giao một máy không được tự đánh dấu toàn bộ phiếu Delivered.

### 38.3 Payment

| Hiện tại | Command | Sau | Điều kiện |
|---|---|---|---|
| Draft | Post | Posted | Account/kỳ mở; amount và allocation hợp lệ |
| Posted | AllocateMore | Posted | Còn unallocated; khóa payment/documents |
| Posted | RefundPartial | PartiallyRefunded | RefundableBalance đủ; permission/reason |
| Posted/PartiallyRefunded | RefundRemaining | Refunded | Hoàn đúng phần còn lại |
| Posted | Reverse | Reversed | Chỉ sửa giao dịch ghi sai; tạo giao dịch đảo |
| Bất kỳ posted state | Edit/Delete | Không hợp lệ | Bị cấm |

### 38.4 Trade-in

| Hiện tại | Command | Sau | Tác động |
|---|---|---|---|
| Draft | ReceiveForInspection | Inspecting | Không tự chi tiền |
| Inspecting | ApprovePurchase | Approved | Tạo nghĩa vụ TradeInPayable |
| Approved | Pay | PartiallyPaid/Paid | Outbound Payment + TradeInAllocation + Ledger |
| Approved | OffsetSale | PartiallySettled/Settled | DocumentOffset; không Ledger |
| Approved/Settled | AdmitInventory | InStock | StockMovement một lần khi đủ điều kiện |
| Trước InStock | Cancel | Cancelled | Đảo payment/offset đúng quy trình trước |

### 38.5 FinancialPeriod và DailyCashClosing

| Hiện tại | Command | Sau | Quy tắc |
|---|---|---|---|
| Open | Close | Closed | Tính ledger, nhập số đếm, reason nếu lệch, approver theo policy |
| Closed | Post/Backdate | Bị từ chối | Trừ khi reopen có permission và audit |
| Closed | Reopen | Reopened | Reason + permission + approver + history |
| Reopened | CloseAgain | Closed | Đối soát lại toàn bộ |

## 39. Daily Cash Closing và reconciliation

### Phạm vi P0 và P1

- **P0**: period protection, không cho Post/Backdate vào kỳ khóa; lưu lịch sử close/reopen; invariant và permission.
- **P1**: giao diện chốt quỹ cuối ngày, nhập số kiểm đếm, phê duyệt chênh lệch và đối soát ngân hàng cơ bản.

DailyCashClosing lưu:

- FinancialAccountId và business date.
- Opening balance.
- Tổng thu, tổng chi.
- Transfer in, transfer out.
- Ledger closing balance.
- Counted amount.
- Difference = CountedAmount - LedgerClosingBalance.
- Difference reason.
- ClosedBy, ApprovedBy, ClosedAt.
- Reopen history.

Chênh lệch không tự sửa số dư. Nếu được phê duyệt điều chỉnh thì tạo Adjustment riêng, có permission, reason, ledger entry và audit trail.

Phân biệt bắt buộc:

- EffectiveAt/PaidAt: ngày tiền thực phát sinh.
- EnteredAt: thời điểm nhập hệ thống.
- PostedAt: thời điểm xác nhận ghi sổ.
- FinancialPeriod: kỳ cho phép ghi sổ.

Đối soát ngân hàng nhập statement line/reference và trạng thái matched/unmatched; không được xem dòng statement chưa match là Payment đã xác nhận.

## 40. Trade-in, chi tiền và thu cũ đổi mới

### 40.1 Chi tiền Thu hàng

Tạo TradeInReceipt chỉ ghi nhận nghiệp vụ nhận/kiểm tra hàng, không tạo Payment. Khi xác nhận thu mua:

- Xác lập TradeInPayable.
- Cho phép chi ngay, chi sau hoặc nhiều lần.
- Mỗi lần chi tạo outbound Payment, PaymentTradeInAllocation và Ledger trong một transaction.
- Outstanding payable = giá trị thu mua hợp lệ - allocations - offsets - credit adjustments.
- Nhập kho chỉ tại điểm nghiệp vụ được phê duyệt, không nhất thiết trùng thời điểm chi tiền.

### 40.2 Thu cũ đổi mới

Ví dụ:

- Hàng mới: 15.000.000.
- Hàng cũ thu vào: 5.000.000.
- Khách chuyển thêm: 10.000.000.

Kết quả đúng:

- RevenueEvent bán hàng: 15.000.000 tại bàn giao.
- Trade-in acquisition value/payable: 5.000.000.
- Inbound Payment thực tế: 10.000.000.
- DocumentOffset: 5.000.000.
- Actual cashflow: +10.000.000, không tạo một thu 5.000.000 và một chi 5.000.000 giả.

DocumentOffset phải liên kết SalesInvoiceId và TradeInReceiptId, có CompanyId, Amount, EffectiveAt, Status, ReversalOfOffsetId và reason. Đảo bù trừ không đồng nghĩa hoàn tiền; nếu có tiền thực chi thì tạo Refund/Payment riêng.

## 41. Trả góp qua đơn vị tài chính

Phải tách ba đối tượng nghĩa vụ:

1. Khoản khách trả trước cho cửa hàng.
2. Khoản FinanceProvider cam kết giải ngân.
3. Công nợ khách hàng trực tiếp nếu còn.

FinanceReceivable lưu approved amount, expected disbursement, due date, actual disbursed gross, withheld fee và outstanding provider receivable. PaymentSchedule chỉ biểu diễn dự kiến.

Ví dụ đơn vị tài chính phê duyệt 12.000.000, khấu trừ phí 300.000 và chuyển thực 11.700.000:

- FinanceDisbursement gross: 12.000.000.
- Payment/Ledger inbound thực: 11.700.000.
- WithheldFee: 300.000.
- FinanceReceivable được tất toán 12.000.000 khi khoản phí được xác nhận hợp lệ.
- Khoản phí được báo cáo riêng; không tạo cash inflow 300.000 giả.

Hỗ trợ nhiều lần giải ngân. Mỗi lần giải ngân có reference, effective date, net PaymentId và reconciliation status.

## 42. Multi-device Repair Workflow

Một SalesInvoice loại Repair có thể chứa nhiều RepairOrder và mỗi thiết bị có:

- Trạng thái và timeline riêng.
- TechnicianId riêng.
- Quote/service/part/cost riêng.
- completed_at và delivered_at riêng.
- Bill/label riêng.
- RevenueEvent riêng khi bàn giao theo policy có điều kiện.

Quy tắc tổng hợp invoice:

- Tất cả Received/Diagnosing/Repairing → trạng thái phiếu đang xử lý.
- Có ít nhất một AwaitingPickup và chưa máy nào đang sửa → sẵn sàng trả một phần.
- Có một số máy Delivered → PartiallyDelivered.
- Tất cả máy Delivered/Cancelled/Unrepairable → trạng thái đóng phù hợp.
- Không dùng một RepairStatus toàn cục để ghi đè trạng thái từng thiết bị.

Payment vẫn settlement nghĩa vụ cấp invoice. Nếu cần báo cáo theo thiết bị, PaymentRepairAllocationDetail phân bổ thuộc tính dưới PaymentSalesAllocation; tổng detail không vượt allocation và không được cộng lần hai vào PaidAmount/cashflow.

## 43. Inventory, reservation và linh kiện sửa chữa

### Sales reservation

- Reservation theo ProductId hoặc ProductSerialId.
- AvailableToSell = PhysicalStock - ActiveReservedQuantity.
- Reserve không tạo StockMovement và không giảm Product.StockQuantity.
- Delivery tiêu thụ reservation và tạo stock issue một lần.
- Cancel/expire giải phóng reservation.
- Unique constraint ngăn một serial có hai active reservations.

### Repair parts

- Reserve part khi báo giá được duyệt nếu chính sách yêu cầu.
- StockMovement xuất linh kiện tại thời điểm thực tế sử dụng/commit vào sửa chữa.
- Linh kiện chưa dùng được release; linh kiện đã xuất nhưng hoàn lại tạo movement đảo/return có reference.
- RepairPartUsage lưu quantity, unit cost snapshot, used_at, returned_at và stock movement IDs.
- Cấm tạo trùng movement bằng unique business reference/idempotency.

### Đối soát

Product.StockQuantity là cache/projection; StockMovement là lịch sử kiểm toán kho. Cần job/report so sánh số lượng projection với tổng movement và serial state trước cutover.

## 44. Refund, reversal, credit note, return và write-off

| Khái niệm | Thay đổi nghĩa vụ | Có cashflow | Mục đích |
|---|---:|---:|---|
| Refund | Có thể có | Có, outbound | Hoàn tiền thực tế cho khách |
| Reversal | Đảo ghi nhận sai | Tùy giao dịch gốc | Giữ lịch sử, không sửa dòng posted |
| Credit Note | Giảm nghĩa vụ | Không mặc định | Điều chỉnh giá trị chứng từ |
| Return | Thay đổi giao hàng/kho | Không mặc định | Nhận lại hàng, có thể dẫn đến credit/refund |
| Write-off | Giảm công nợ theo phê duyệt | Không | Xử lý khoản không thu được |

Partial refund nhiều lần phải khóa khoản thu gốc, tính lại refundable balance trong transaction và tạo refund Payment/Ledger riêng. Credit note hoặc return không được tự xem là tiền đã hoàn.

## 45. Chiến lược concurrency PostgreSQL

### 45.1 Isolation và khóa

- Mặc định dùng transaction READ COMMITTED kết hợp `SELECT ... FOR UPDATE` trên aggregate tài chính cần bảo vệ.
- Dùng optimistic concurrency token cho aggregate UI có thể chỉnh sửa.
- Với nghiệp vụ closing/cutover đặc biệt có thể dùng SERIALIZABLE hoặc advisory lock theo CompanyId + business date sau khi benchmark.

### 45.2 Lock ordering bắt buộc

Mọi command lấy khóa theo thứ tự cố định:

1. Company/FinancialPeriod liên quan.
2. FinancialAccount theo ID tăng dần.
3. Payment gốc theo ID tăng dần.
4. Chứng từ Sales/Purchase/TradeIn/Repair theo loại và ID tăng dần.
5. Product/ProductSerial/Reservation theo ID tăng dần.

Sau khi khóa phải đọc lại outstanding, refundable, unallocated, account period và stock availability; không tin dữ liệu client.

### 45.3 Các tình huống

- **Hai nhân viên cùng thu một hóa đơn**: khóa invoice trước khi tính outstanding; request thứ hai chỉ được phân bổ phần còn lại hoặc trả 409.
- **Hai nhân viên phân bổ cùng Payment**: khóa Payment; kiểm tra unallocated lại.
- **Một Payment cho nhiều chứng từ**: sắp xếp document IDs trước khi lock để tránh deadlock.
- **Concurrent refund**: khóa original Payment và active refunds/allocations; tính refundable lại.
- **Concurrent reservation**: khóa Product/Serial; unique active serial reservation là lớp bảo vệ cuối.

### 45.4 Retry policy

- Chỉ retry lỗi PostgreSQL transient như serialization failure 40001 hoặc deadlock 40P01.
- Tối đa số lần cấu hình ngắn, ví dụ 3 lần với jitter.
- Retry phải dùng lại cùng idempotency key.
- Không retry validation, permission, closed period, over-allocation hoặc fingerprint conflict.
- Nếu client mất kết nối sau commit, client truy vấn kết quả bằng idempotency key thay vì tạo key mới.

## 46. Idempotency contract

IdempotencyRequest tối thiểu có:

- CompanyId.
- Scope/CommandName.
- IdempotencyKey.
- PayloadFingerprint.
- Status: Processing, Succeeded, FailedRetryable, FailedFinal.
- ResourceType/ResourceId.
- HTTP status và response body tối thiểu.
- CreatedAt/CompletedAt/ExpiresAt.

Unique key: `(CompanyId, Scope, IdempotencyKey)`.

PayloadFingerprint là SHA-256 của canonical JSON sau khi chuẩn hóa thứ tự field, money, timezone và bỏ field không ảnh hưởng nghiệp vụ. Quy tắc:

- Cùng key + cùng fingerprint + đã thành công → trả lại cùng kết quả, không ghi lần hai.
- Cùng key + khác fingerprint → HTTP 409 `idempotency_key_reused_with_different_payload`.
- Key đang Processing → 409/202 theo contract, không chạy command thứ hai.
- Lỗi validation cuối cùng có thể lưu kết quả; transient failure cho phép retry cùng key.

Idempotency bảo vệ double-click, HTTP retry và unknown outcome nhưng không thay thế database constraints/locks.

## 47. API contracts đề xuất

### 47.1 Nguyên tắc chung

- Giữ các endpoint hiện tại trong giai đoạn chuyển tiếp; controller cũ gọi adapter/application service mới.
- CompanyId lấy từ user context, không nhận từ payload thông thường.
- Mọi command tạo/đổi giao dịch tài chính yêu cầu header `Idempotency-Key`.
- Money nhận dạng decimal chính xác; API contract có thể dùng chuỗi decimal để tránh JavaScript floating point.
- Timestamp API dùng ISO-8601 UTC; UI hiển thị Asia/Ho_Chi_Minh.
- Response command trả resource ID, document/payment state, totals được tính lại và correlation ID.
- Error dùng mã ổn định: validation, permission, closed period, concurrency, over-allocation, idempotency conflict.

### 47.2 Tạo và phân bổ Payment

`POST /api/payments`

~~~json
{
  "direction": "Inbound",
  "partyType": "Customer",
  "partyId": "customer-id",
  "businessSource": "Sale",
  "purpose": "Deposit",
  "method": "BankTransfer",
  "financialAccountId": "account-id",
  "amount": "3000000.00",
  "paidAtUtc": "2026-12-01T03:15:00Z",
  "bankReference": "VCB-20261201-001",
  "allocations": [
    {
      "documentType": "SalesInvoice",
      "documentId": "invoice-id",
      "amount": "3000000.00"
    }
  ],
  "notes": "Khách đặt cọc"
}
~~~

`documentType` chỉ dùng để route command đến bảng allocation có foreign key cụ thể; database không lưu relation tài chính bằng chuỗi đa hình.

Response `201 Created`:

~~~json
{
  "paymentId": "payment-id",
  "paymentNumber": "PT20261201-0001",
  "status": "Posted",
  "amount": "3000000.00",
  "allocatedAmount": "3000000.00",
  "unallocatedAmount": "0.00",
  "postedAtUtc": "2026-12-01T03:15:04Z",
  "correlationId": "correlation-id"
}
~~~

Các lỗi chính:

- `400` dữ liệu không hợp lệ.
- `403` thiếu quyền thu/chi/backdate.
- `409` kỳ khóa, over-allocation, version conflict hoặc idempotency conflict.
- `422` trạng thái chứng từ không cho phép allocation.

### 47.3 Phân bổ thêm customer credit

`POST /api/payments/{paymentId}/allocations`

~~~json
{
  "allocations": [
    { "documentType": "SalesInvoice", "documentId": "invoice-a", "amount": "15000000.00" },
    { "documentType": "SalesInvoice", "documentId": "repair-invoice", "amount": "850000.00" }
  ],
  "effectiveAtUtc": "2026-12-05T02:00:00Z"
}
~~~

Command khóa Payment và toàn bộ chứng từ theo thứ tự ID, kiểm tra tổng allocation và commit atomically.

### 47.4 Refund và reversal

`POST /api/payments/{paymentId}/refunds`

~~~json
{
  "amount": "1000000.00",
  "financialAccountId": "cash-account-id",
  "paidAtUtc": "2026-12-06T04:00:00Z",
  "reasonCode": "CUSTOMER_RETURN",
  "reason": "Khách trả một phần hàng",
  "relatedCreditNoteId": "credit-note-id"
}
~~~

`POST /api/payments/{paymentId}/reverse`

~~~json
{
  "effectiveAtUtc": "2026-12-01T05:00:00Z",
  "reasonCode": "WRONG_ACCOUNT",
  "reason": "Ghi nhầm tài khoản nhận tiền"
}
~~~

Refund là tiền thực chi; reversal dùng để đảo ghi nhận sai và luôn giữ bản gốc.

### 47.5 Internal transfer

`POST /api/financial-transfers`

~~~json
{
  "fromAccountId": "cash-account-id",
  "toAccountId": "vcb-account-id",
  "amount": "10000000.00",
  "effectiveAtUtc": "2026-12-01T09:00:00Z",
  "reason": "Nộp tiền mặt vào ngân hàng"
}
~~~

Response chỉ thành công nếu hai ledger entry đối ứng cùng TransactionGroupId được Posted.

### 47.6 Sales workflow

| Endpoint | Mục đích | Side effect được phép |
|---|---|---|
| `POST /api/sales/invoices/{id}/confirm` | Xác nhận đơn | Không tiền/kho/doanh thu |
| `POST /api/sales/invoices/{id}/reserve` | Giữ hàng/serial | Reservation |
| `POST /api/sales/invoices/{id}/deliver` | Bàn giao | Stock issue + RevenueEvent |
| `POST /api/sales/invoices/{id}/deliver-and-collect` | Bàn giao và thu tiền | Delivery + Payment/Allocation/Ledger atomic |
| `POST /api/sales/invoices/{id}/cancel` | Hủy trước giao | Release reservation; xử lý tiền bằng command riêng/compound approved |
| `POST /api/sales/invoices/{id}/returns` | Trả hàng | Return + stock + credit; refund không mặc định |
| `GET /api/sales/invoices/{id}/financial-summary` | Tổng giá trị/đã trả/còn lại | Read-only |

Payload `deliver-and-collect` chứa `deliveryAtUtc`, serials, cho phép nợ/reason/dueDate nếu có quyền, và object Payment tương tự mục 47.2.

### 47.7 Repair workflow

| Endpoint | Mục đích |
|---|---|
| `POST /api/repairs/{repairOrderId}/diagnosis` | Lưu kiểm tra |
| `POST /api/repairs/{repairOrderId}/quotes` | Tạo version báo giá |
| `POST /api/repairs/{repairOrderId}/approve-quote` | Ghi khách duyệt |
| `POST /api/repairs/{repairOrderId}/start` | Bắt đầu sửa |
| `POST /api/repairs/{repairOrderId}/complete` | Ghi completed_at, KPI; không tự thu tiền |
| `POST /api/repairs/{repairOrderId}/deliver` | Bàn giao một thiết bị |
| `POST /api/repairs/{repairOrderId}/deliver-and-collect` | Thu tiền và trả một thiết bị atomic |
| `GET /api/repairs/{repairOrderId}/timeline` | Timeline trạng thái, quote, parts, payment attribution |

### 47.8 Trade-in và offset

| Endpoint | Mục đích |
|---|---|
| `POST /api/trade-ins/{id}/approve` | Xác nhận thu mua/payable |
| `POST /api/trade-ins/{id}/payments` | Chi tiền, tạo outbound Payment + allocation |
| `POST /api/trade-ins/{id}/offsets` | Bù trừ với SalesInvoice, không cashflow |
| `POST /api/trade-ins/{id}/admit-inventory` | Nhập kho khi đủ điều kiện |
| `POST /api/trade-ins/{id}/cancel` | Hủy sau khi xử lý dependencies |

Offset request:

~~~json
{
  "salesInvoiceId": "sales-invoice-id",
  "amount": "5000000.00",
  "effectiveAtUtc": "2026-12-01T04:00:00Z",
  "reason": "Thu cũ đổi mới"
}
~~~

### 47.9 Daily closing

`POST /api/financial-accounts/{accountId}/daily-closings`

~~~json
{
  "businessDate": "2026-12-01",
  "countedAmount": "30850000.00",
  "differenceReason": null,
  "approveNow": false
}
~~~

`POST /api/financial-periods/{periodId}/reopen` yêu cầu reason, permission và có thể yêu cầu người phê duyệt khác người chốt.

### 47.10 Read APIs và truy xuất nguồn gốc

- `GET /api/financial-accounts/{id}/ledger?from=&to=`.
- `GET /api/payments/{id}` gồm allocations, refunds, ledger entries và original/reversal links.
- `GET /api/receivables` và `GET /api/payables` có aging/filter.
- `GET /api/reports/cashflow` theo EffectiveAt và FinancialAccount.
- `GET /api/reports/revenue` theo RevenueEvent.
- `GET /api/reports/payment-attribution` theo allocations nhưng có tổng control không vượt cashflow.
- Từ mọi report row phải mở được Payment và chứng từ gốc nếu user có quyền.

## 48. Migration và cutover strategy

### 48.1 Nguyên tắc

- Không reset database, không xóa dữ liệu và không sửa migration history.
- Schema chỉ additive trước cutover.
- Không dual-write tài chính dài hạn.
- Dual-read được phép để so sánh, nhưng sau cutover chỉ Payment Service mới được ghi.
- Cutover financial write path theo **Company**, tránh một công ty đồng thời dùng hai nguồn chuẩn; LedgerStartAt/CutoverAt vẫn khai báo theo từng FinancialAccount.

### 48.2 Các giai đoạn

1. **Inventory**: chụp backup, schema/version, row counts, totals và hash/control totals.
2. **Additive schema**: tạo bảng/cột/index/constraints ở trạng thái chưa ảnh hưởng luồng cũ.
3. **Shadow read**: xây read model mới và đối chiếu với dữ liệu cũ, không ghi ledger production.
4. **Classification**: gán Verified, Unverified, Scheduled, LegacyInferred, DuplicateCandidate, NeedsReview.
5. **Dry-run**: chạy trên bản sao production; xuất reconciliation report, không tự sửa chênh lệch.
6. **Approval**: chủ doanh nghiệp xác nhận opening balance, CutoverAt và các khoản công nợ đã xác minh.
7. **Cutover window theo Company**: khóa write nghiệp vụ tài chính trong thời gian ngắn; chốt snapshot cuối; chạy batch idempotent; đối soát.
8. **Enable new write path**: deploy application version hiểu schema mới; set company cutover marker; mở write.
9. **Dual-read stabilization**: UI/API đọc projection mới, so sánh số kiểm soát; legacy tables read-only cho tài chính.
10. **Retire adapters**: chỉ sau thời gian ổn định và phê duyệt.

### 48.3 Giao dịch phát sinh trong migration

Không cho phép một khoảng mơ hồ vừa ghi cũ vừa ghi mới. Trong cutover cuối:

- Đóng financial write của Company bằng maintenance/feature gate.
- Hoàn thành request đang chạy và ghi nhận high-water mark.
- Migrate đến high-water mark, đối soát rồi bật writer mới.
- Request đến trong cửa sổ bị từ chối tạm thời với thông báo thử lại, không xếp hàng mù.

### 48.4 Opening balance và account cutover

- Mỗi FinancialAccount có LedgerStartAtUtc/CutoverAtUtc được phê duyệt.
- OpeningBalance là số dư đúng tại thời điểm đó, có nguồn chứng minh và người phê duyệt.
- Transaction trước CutoverAt có thể giữ để tra cứu nhưng bị loại khỏi operational balance nếu đã nằm trong OpeningBalance.
- Transaction sau CutoverAt chỉ vào số dư nếu đã Posted qua Financial Core.
- Không backfill cả lịch sử rồi cộng thêm opening balance cùng phạm vi.

### 48.5 Rollback

- Rollback schema bằng xóa bảng/cột sau khi đã có posted transaction mới là **không hợp lệ**.
- Có thể tắt UI/feature mới và fall-forward sửa lỗi.
- Application rollback chỉ đến phiên bản vẫn đọc, bảo toàn và không bỏ qua transaction mới.
- Không bật lại writer cũ sau khi Financial Core đã nhận giao dịch.
- Migration batch có BatchId, source key và trạng thái để resume/reconcile, không chạy nhân đôi.

### 48.6 Tiêu chí Go/No-Go

Go khi:

- Backup/restore rehearsal thành công.
- Tất cả control totals được duyệt.
- TC migration, concurrency và idempotency pass trên PostgreSQL.
- Opening balances và CutoverAt có phê duyệt.
- Có runbook, rollback-compatible app và người chịu trách nhiệm.

No-Go khi còn chênh lệch không giải thích, legacy classification chưa hoàn tất, writer cũ chưa khóa được hoặc phiên bản rollback không hiểu dữ liệu mới.

## 49. Xử lý dữ liệu legacy và công nợ

Không đồng nhất ba khái niệm:

- `LegacyPaymentState`: trạng thái được hệ thống cũ hiển thị.
- `VerifiedReceivable/Payable`: công nợ có chứng cứ và được duyệt.
- `UnverifiedFinancialData`: dữ liệu thiếu ngày, tài khoản hoặc bằng chứng.

Quy trình:

1. Lập danh sách theo chứng từ, khách hàng, ngày, số tiền và nguồn cũ.
2. Đánh dấu bản ghi migration từng suy diễn cash/payment date.
3. Đối chiếu với sổ quỹ, sao kê, chứng từ giấy và xác nhận người có thẩm quyền.
4. Chỉ bản ghi Verified mới được backfill vào Payment/Ledger hoặc opening balance theo quy tắc không cộng trùng.
5. Unverified được giữ trong bảng/staging hoặc metadata để tra cứu, không tác động số dư vận hành.
6. Hóa đơn lịch sử thiếu payment account không tự biến thành receivable; chỉ tạo công nợ nếu nghĩa vụ còn tồn tại đã được xác minh.
7. Xuất dashboard “cần đối soát” và log mọi quyết định xác minh.

## 50. UI/UX ưu tiên

Giữ design system, component, typography và responsive layout hiện tại. Các luồng chính cần ít thao tác:

- **Bán ngay**: Hoàn tất bán hàng và thu tiền.
- **Đặt cọc**: Lưu đơn + thu cọc; hiển thị còn lại và ngày dự kiến giao.
- **Giao hàng**: giao + thu phần còn lại hoặc giao còn nợ có quyền.
- **Sửa chữa**: tiếp nhận → báo giá → hoàn tất và in bill → quét QR → thu tiền và trả máy.
- **Thu tiền nhiều lần**: lịch sử payment, allocation, account, paidAt, creator/approver.
- **Chốt quỹ**: opening, inflow/outflow, expected close, counted, difference, approval.

Thông tin luôn hiển thị riêng:

- Business status.
- Payment status.
- Tổng giá trị.
- Đã phân bổ hợp lệ.
- Tiền nhận lần này.
- Còn phải thu/trả.
- Ngày lập, hoàn tất, bàn giao và thanh toán.
- Financial account và payment method.

Trường nâng cao chỉ mở khi chọn đặt cọc, trả góp, nhiều tài khoản, backdate, còn nợ, refund hoặc adjustment.

## 51. Ma trận phân quyền bổ sung

| Quyền | Sales | Technician | Cashier | Manager | Admin |
|---|---:|---:|---:|---:|---:|
| Tạo/sửa draft chứng từ | Có | Giới hạn repair | Có | Có | Có |
| Confirm/Reserve | Có | Không | Có | Có | Có |
| Post Payment ngày hiện tại | Theo hạn mức | Không | Có | Có | Có |
| Backdate Payment | Không | Không | Không | Có | Có |
| Giao/Trả máy còn nợ | Không mặc định | Không | Theo quyền | Có | Có |
| Refund/Reversal | Không | Không | Theo hạn mức | Có | Có |
| Credit note/Write-off | Không | Không | Không | Có | Có |
| Close cash day | Không | Không | Có | Có | Có |
| Approve difference/Reopen period | Không | Không | Không | Có | Có |
| Approve opening balance/cutover | Không | Không | Không | Có | Có |
| Xem ảnh CCCD | Theo nghiệp vụ | Không mặc định | Theo nghiệp vụ | Có | Có |

Separation of duties đề xuất: người tạo adjustment/closing không tự phê duyệt nếu vượt ngưỡng. Audit lưu actor, approver, reason, effective/entered/posted time, correlation ID, IP/UserAgent theo chính sách và payload fingerprint.

## 52. Test specification hoàn chỉnh

TC01–TC20 tại Phần I vẫn là bắt buộc. Bổ sung:

| Test | Kịch bản | Kết quả bắt buộc |
|---|---|---|
| TC21 | Thu cũ đổi mới | Chỉ 10M cash trên sale 15M và offset 5M; không thu/chi giả |
| TC22 | Trả góp, đơn vị tài chính giải ngân sau | Scheduled không tăng paid/ledger; actual payment theo ngày giải ngân |
| TC23 | Giải ngân bị khấu trừ phí | Gross receivable, net cash và fee đối soát đúng |
| TC24 | Partial refund nhiều lần | Tổng refund không vượt refundable balance |
| TC25 | Hai request đồng thời refund | Chỉ tổng hợp lệ được commit, request còn lại 409/idempotent result |
| TC26 | Một phiếu repair nhiều thiết bị giao khác ngày | Status/timestamps/revenue theo từng máy; invoice không đóng sớm |
| TC27 | Chốt quỹ có chênh lệch | Lưu difference/reason; không tự sửa ledger |
| TC28 | Backdate vào kỳ khóa | Bị chặn; chỉ sau reopen có permission/audit |
| TC29 | Opening balance | Không cộng trùng lịch sử trước cutover |
| TC30 | Cross-company allocation | Database/application từ chối |
| TC31 | Cùng idempotency key, payload khác | HTTP 409, không ghi dữ liệu mới |
| TC32 | Hủy reservation theo serial | Serial được release đúng một lần, stock không thay đổi |
| TC33 | Rollback application sau payment mới | Chỉ version tương thích được chạy; không mất/bỏ qua transaction |
| TC34 | Bù trừ công nợ | Nghĩa vụ giảm, cashflow không đổi |
| TC35 | Legacy chưa xác minh | Không tạo cash/account balance/receivable mới |
| TC36 | Một Payment phân bổ Sale + Repair | Attribution đúng; tổng cashflow chỉ đếm Payment một lần |

### Kiểm thử kỹ thuật bắt buộc

- PostgreSQL integration test, không chỉ EF InMemory.
- Parallel test cho collect, allocate, refund, reserve và close period.
- Constraint test cho amount, composite CompanyId FK, unique idempotency và serial reservation.
- Property/invariant test cho công thức allocation/refund/outstanding.
- Migration dry-run trên bản sao dữ liệu và reconciliation control totals.
- Print/reprint test chứng minh không có write tài chính/kho/doanh thu.
- API compatibility test cho endpoint cũ qua adapter.
- Timezone/boundary test cuối ngày, cuối tháng và Asia/Ho_Chi_Minh.

### Kịch bản đối soát tổng hợp

Kết quả bắt buộc giữ nguyên:

- 01/12: 18.000.000 tiền thực thu.
- 02/12: 0.
- 03/12: 0 dù hoàn tất repair và in bill.
- 04/12: 12.000.000.
- 05/12: 850.000.
- Tổng: 30.850.000.

Mọi report cashflow, ledger account và payment listing phải đối chiếu được về đúng các Payment cấu thành.

## 53. Phạm vi MVP và phần mở rộng

### MVP – P0/P1 cần thiết

- FinancialAccount mở rộng từ PaymentAccount.
- Payment, PaymentSchedule và ba allocation chính.
- PaymentRepairAllocationDetail nếu triển khai attribution từng thiết bị.
- FinancialLedgerEntry và InternalTransfer.
- RevenueEvent.
- Idempotency, fingerprint, locks, constraints và concurrency token.
- Deposit, partial payment, pay later, multi-payment.
- Sales delivery, reservation và stock posting đúng sự kiện.
- Repair completion/pickup/per-device delivery.
- Trade-in payable/payment/offset và inventory admission.
- Finance-provider receivable/disbursement tối thiểu.
- Refund/reversal/credit note separation.
- FinancialPeriod protection và DailyCashClosing cơ bản.
- Opening balance/cutover/legacy reconciliation.
- TC01–TC36.

### Phần mở rộng, chưa đưa vào MVP

- Full General Ledger và Chart of Accounts.
- Kế toán thuế/hóa đơn điện tử chuyên sâu.
- Tự động import/match sao kê ngân hàng.
- Multi-currency accounting.
- Cashflow forecasting nâng cao.
- Event streaming/microservices.
- Workflow write-off nhiều cấp phức tạp ngoài ngưỡng MVP.
- Di chuyển toàn bộ ảnh CCCD lịch sử sang object storage nếu chưa có quyết định retention.

## 54. Quyết định còn cần người dùng xác nhận

1. Xác nhận doanh thu quản trị bán hàng tại delivered_at.
2. Xác nhận doanh thu quản trị repair theo delivered_at từng thiết bị; completed_at chỉ cho KPI/value completed.
3. Cung cấp OpeningBalance, CutoverAt và bằng chứng cho từng quỹ/tài khoản ngân hàng.
4. Company và branch có phải hai phạm vi độc lập hay hiện tại chỉ một Company với nhiều điểm làm việc?
5. Vai trò nào được bàn giao hàng/máy khi còn nợ; ngưỡng tiền và due date tối đa?
6. Ai được close, approve difference và reopen kỳ; có yêu cầu hai người khác nhau không?
7. Trade-in được nhập kho khi ApprovePurchase, khi nhận hàng hay sau khi settle đủ?
8. Chi phí finance provider là chi phí vận hành, giảm doanh thu quản trị hay chỉ báo cáo riêng?
9. Ngưỡng partial refund/credit note/write-off cần manager approval.
10. Customer credit có được chuyển giữa các hóa đơn tự động hay chỉ sau xác nhận thủ công?
11. Chính sách xóa/retention/mã hóa/quyền xem ảnh CCCD.
12. Xử lý tiền lẻ/rounding và đơn vị tiền tệ ngoài VND nếu có.
13. Thời gian giữ reservation và cơ chế tự hết hạn.
14. Có cần PaymentRepairAllocationDetail trong MVP hay chỉ allocation cấp invoice?
15. Chính sách công nợ nhà cung cấp và TradeInPayable có cần aging/due date ngay ở MVP?

## 55. Roadmap và thứ tự triển khai an toàn

### P0.1 – Chốt thiết kế và tài liệu (được phép)

- Revision 2, ERD, API contracts, invariants, state matrices.
- Migration/cutover, test specification, AGENTS, plan/status.
- Chốt các quyết định mục 54.

### P0.2 – Financial Core (chưa được phép)

1. Viết tests cho invariants/constraints/concurrency trước.
2. Thêm Application Service Layer.
3. Thêm schema additive và feature flags, chưa đổi writer.
4. Xây Payment, Allocation, Ledger, Revenue, Idempotency.
5. Xây reversal/refund và period protection.
6. Chạy PostgreSQL integration tests.

### P0.3 – Reconciliation và cutover

1. Data quality classification.
2. Dry-run migration trên production copy.
3. Xác nhận opening balance/cutover.
4. Dual-read và reconciliation report.
5. Rehearsal backup/restore/cutover.
6. Single new write path theo Company.

### P1

- P1.1 Sales delivery/deposit/debt/reservation/return/old-for-new.
- P1.2 Per-device repair/quote/parts/completion/delivery.
- P1.3 Trade-in, purchasing, finance provider và Daily Closing UI.

### P2/P3

- P2: báo cáo chuẩn, dashboard, drill-down, QR/barcode, UX.
- P3: tự động đối soát, cảnh báo bất thường, forecasting và tối ưu.

Thứ tự an toàn: **phê duyệt quyết định → tests → schema additive → Financial Core sau feature flag → dry-run/đối soát → rehearsal → cutover có write freeze → theo dõi ổn định → tắt legacy writer**.

## 56. Trạng thái phê duyệt và điều kiện chuyển P0.2

Revision 2 chỉ hoàn thành P0.1 về thiết kế và tài liệu. Để bắt đầu P0.2 cần đồng thời:

- Chủ doanh nghiệp xác nhận các chính sách và quyết định trọng yếu.
- Independent Architect chấp thuận ERD, API, invariants, lock/idempotency và cutover.
- Có acceptance criteria TC01–TC36 được duyệt.
- Có ủy quyền rõ ràng để thay đổi source code.

Chưa được phép tạo/run database migration hoặc deploy production cho đến khi có phê duyệt riêng. Tài liệu này không tự cấp quyền triển khai.
