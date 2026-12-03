# MTL.V2 Financial Core – Canonical Contracts

> Trạng thái: nguồn chuẩn kỹ thuật cho Financial Core; P0.2-A/P0.2-B đã được duyệt và P0.2-C Financial Services đã dừng tại checkpoint review ngày 02/12/2026.
>
> Phạm vi: chuẩn hóa các điểm chưa nhất quán giữa Phần I và Phần II của Revision 2. Tài liệu này ưu tiên cho code P0.2 khi có khác biệt về enum, công thức, API hoặc transaction semantics. Chính sách kinh doanh còn chờ chủ doanh nghiệp xác nhận vẫn được đánh dấu rõ và không được ngầm xem là đã phê duyệt production.

## 1. Phạm vi và bất biến

- Payment, allocation, ledger, revenue, document status và stock movement là các khái niệm độc lập.
- Payment/Ledger chỉ biểu diễn tiền thực; PaymentSchedule, DocumentOffset, CreditNote và WriteOff không tạo cashflow.
- Mọi financial write phải atomic, idempotent, cùng CompanyId và kiểm tra kỳ tài chính.
- Bản ghi Posted không được sửa/xóa; sửa sai bằng transaction đảo có liên kết.
- Tiền dùng `decimal`/PostgreSQL `numeric`, không dùng floating point.
- P0.2-A/P0.2-B không thay đổi writer hiện tại và feature flag mặc định tắt.

## 2. Payment lifecycle chuẩn

### PaymentStatus

| Giá trị | Ý nghĩa |
|---|---|
| Draft | Chưa ghi sổ; có thể hủy theo quy tắc draft |
| Posted | Đã ghi sổ, chưa hoàn hoặc mới hoàn 0 |
| PartiallyRefunded | Khoản thu gốc đã được hoàn một phần |
| Refunded | Khoản thu gốc đã được hoàn hết refundable balance |
| Reversed | Giao dịch gốc đã bị đảo toàn phần do ghi nhận sai |
| Failed | Không post thành công; không có ledger effect |

`PaymentStatus` là lifecycle của tiền thực, không biểu diễn mức phân bổ. Mức phân bổ là projection riêng:

- Unallocated.
- PartiallyAllocated.
- FullyAllocated.

Một Payment có thể đồng thời `Posted` và `PartiallyAllocated`. `PartiallyRefunded`/`Refunded` chỉ áp dụng cho khoản thu gốc; outbound refund Payment có status `Posted` và kind `Refund`.

### PaymentKind và direction

- PaymentKind: Receipt, Disbursement, Refund, Reversal.
- Direction: Inbound hoặc Outbound.
- Refund của khoản thu là outbound Payment.
- Reversal có direction đối nghịch giao dịch gốc và `ReversalOfPaymentId` duy nhất.

## 3. Allocation và effective date

Các bảng có FK cụ thể:

- PaymentSalesAllocation.
- PaymentPurchaseAllocation.
- PaymentTradeInAllocation.

Repair vẫn thanh toán nghĩa vụ cấp SalesInvoice. `PaymentRepairAllocationDetail` chỉ là attribution detail dưới PaymentSalesAllocation; không được cộng lần hai vào AllocatedAmount.

Mỗi allocation có:

- CompanyId.
- PaymentId.
- DocumentId có FK cụ thể.
- Amount.
- EffectiveAtUtc.
- EnteredAtUtc.
- PostedAtUtc.
- ReversalOfAllocationId nullable.

### Quy tắc thời gian báo cáo

- Cashflow theo `FinancialLedgerEntry.EffectiveAtUtc`, bắt nguồn từ ngày tiền thực nhận/chi.
- Settlement/debt report theo `Allocation.EffectiveAtUtc`.
- Audit theo `EnteredAtUtc` và `PostedAtUtc`.
- Phân bổ một khoản tiền cũ vào ngày sau không được viết lại cashflow ngày cũ.
- Backdate allocation/payment vào kỳ đã khóa bị chặn nếu chưa reopen có quyền.
- Reversal có EffectiveAt riêng; báo cáo historical as-of giữ giao dịch gốc đến trước ngày reversal.

## 4. Công thức chuẩn

Tất cả tổng chỉ lấy bản ghi Posted hợp lệ và dùng amount dương; dấu do loại/direction quyết định.

~~~text
ActiveAllocatedAmount(payment)
  = SUM(allocation.Amount)
  - SUM(allocation-reversal.Amount)

RefundFromUnallocated(payment)
  = SUM(refund.Amount được áp dụng trực tiếp vào unallocated/customer credit)

UnallocatedAmount(payment)
  = MAX(0,
      Payment.Amount
      - ActiveAllocatedAmount
      - RefundFromUnallocated
      - InvalidatedAmount)

NetDocumentObligation(document)
  = GrossObligation
  - ActiveCreditNotes
  - ActiveWriteOffs

NetSettlement(document)
  = ActivePaymentAllocations
  + ActiveDocumentOffsets

OutstandingAmount(document)
  = MAX(0, NetDocumentObligation - NetSettlement)

DocumentOverpayment(document)
  = MAX(0, NetSettlement - NetDocumentObligation)

CustomerCredit(customer)
  = UnallocatedInboundPayments
  + DocumentOverpaymentsReleasedToCredit
  - CreditAppliedToDocuments
  - RefundsPaidFromCredit

RefundableBalance(originalPayment)
  = EligibleReceivedAmount
  - PostedRefundAmount
  - ReversedAmount

AccountBalance(account, T)
  = OpeningBalanceAtLedgerStart
  + SUM(PostedLedgerEntry.SignedAmount trong LedgerStartAt..T)
~~~

### Điều kiện bổ sung

- Tổng allocation không vượt allocatable balance.
- Refund của phần đã phân bổ phải chỉ rõ nguồn: document overpayment/customer credit hoặc settlement adjustment hợp lệ.
- Không vừa đảo allocation vừa tạo customer credit hai lần cho cùng giá trị.
- PaidAmount cũ chỉ là compatibility projection, không là nguồn chuẩn.

## 5. Refund, Reversal, CreditNote, WriteOff và Offset

### Refund

- Là outbound Payment thực tế.
- `PaymentRefund` liên kết `OriginalPaymentId` và `RefundPaymentId` bằng FK cùng CompanyId.
- Có Amount, EffectiveAtUtc, reason, approver và optional CreditNoteId.
- Partial refund nhiều lần được phép trong refundable balance.

### Reversal

- Là Payment đối nghịch có `ReversalOfPaymentId` one-to-one.
- Tạo ledger entry đối nghịch và allocation reversal tương ứng trong cùng transaction.
- Bản gốc vẫn tồn tại; trạng thái projection của bản gốc thành Reversed khi đảo toàn phần.
- Báo cáo net cộng signed original và signed reversal. Không vừa loại bản gốc khỏi tổng vừa trừ reversal lần nữa.

### CreditNote

- Giảm nghĩa vụ chứng từ, không mặc định có cashflow.
- Có CompanyId, Document FK cụ thể, Amount, EffectiveAtUtc, status, reason, approval và ReversalOfCreditNoteId.

### WriteOff

- Giảm receivable/payable theo quyền và phê duyệt, không có cashflow.
- Có CompanyId, Document FK cụ thể, Amount, EffectiveAtUtc, reason và approver.

### DocumentOffset

- Settlement không tiền mặt, ví dụ thu cũ đổi mới.
- Có FK cụ thể đến SalesInvoice và TradeInReceipt, Amount, EffectiveAtUtc, status và ReversalOfOffsetId.
- Không tạo Payment hoặc FinancialLedgerEntry.

## 6. Payment Party referential integrity

Không dùng duy nhất `PartyType + PartyId` không có FK. Payment có các nullable FK:

- CustomerId.
- SupplierId.
- FinanceProviderId.
- ExternalPartyId nếu sau này có bảng counterparty chung.

`PartyKind` phải phù hợp và database CHECK bảo đảm đúng một party FK được chọn khi nghiệp vụ yêu cầu. Trade-in seller dùng CustomerId. Mọi FK dùng cặp `(CompanyId, PartyId)` để chặn liên kết chéo công ty.

InternalTransfer không dùng party; nó liên kết hai FinancialAccount cùng CompanyId.

## 7. Finance-provider settlement

Các giá trị chuẩn:

~~~text
GrossSettlement = NetCashReceived + WithheldFee
OutstandingProviderReceivable
  = ApprovedGrossAmount - SUM(PostedGrossSettlements) - ActiveAdjustments
~~~

- `FinanceDisbursement.GrossAmount`: nghĩa vụ đơn vị tài chính đã thanh toán.
- `FinanceDisbursement.WithheldFeeAmount`: phí bị giữ lại.
- `FinanceDisbursement.NetCashAmount`: số tiền thật vào tài khoản.
- Payment inbound và Ledger chỉ ghi `NetCashAmount`.
- Gross settlement giảm FinanceReceivable theo `GrossAmount`.
- Phí được báo cáo riêng; không tạo cash inflow giả.
- Mỗi settlement có PaymentId của net cash, effective/entered/posted dates và bank reference.

Cách phân loại phí vào chi phí quản trị hay giảm doanh thu vẫn cần chủ doanh nghiệp xác nhận; schema không hard-code chính sách này.

## 8. Financial period protection

Mọi posting/closing dùng cùng lock protocol:

1. Resolve FinancialPeriod theo CompanyId, scope/account và business date.
2. `SELECT ... FOR UPDATE` FinancialPeriod trước FinancialAccount/Payment/Document.
3. Recheck trạng thái Open bên trong transaction.
4. Posting chỉ tiếp tục khi Open.
5. Closing lấy cùng khóa, chờ posting đang chạy hoàn tất rồi tính số dư và chuyển Closed.

Nếu period row chưa tồn tại, tạo dưới unique key và transaction/advisory lock theo CompanyId + scope + date. Unique constraint là lớp bảo vệ cuối.

Concurrent close và post không được cùng commit theo thứ tự làm phát sinh entry sau khi kỳ Closed.

## 9. Idempotency lifecycle

Unique key: `(CompanyId, Scope, IdempotencyKey)`.

PayloadFingerprint là SHA-256 của canonical JSON đã chuẩn hóa field order, decimal, timestamp và bỏ field không ảnh hưởng nghiệp vụ.

### Transaction protocol

1. Bắt đầu database transaction.
2. Insert IdempotencyRequest trạng thái Processing.
3. Nếu unique conflict, chờ transaction đầu kết thúc rồi đọc row đã commit.
4. Cùng fingerprint + Succeeded: trả response đã lưu.
5. Khác fingerprint: trả 409 `idempotency_key_reused_with_different_payload`.
6. Thực hiện locks, validate, posting.
7. Lưu ResourceId, response tối thiểu và trạng thái Succeeded.
8. Commit một lần cho idempotency row và toàn bộ business write.

Processing row không được commit riêng trước business transaction. Nếu process crash trước commit, database rollback cả row và business writes. Nếu client mất kết nối sau commit, retry sẽ đọc Succeeded. Unknown outcome được giải quyết bằng GET theo key hoặc retry cùng key, không tạo key mới.

FailedFinal có thể lưu trong transaction riêng chỉ cho lỗi xác định và không có business write; transient error không được cache thành thành công.

## 10. Canonical API routes và DTO

Phần II được chọn làm chuẩn:

- `POST /api/payments`.
- `GET /api/payments/{paymentId}`.
- `POST /api/payments/{paymentId}/allocations`.
- `POST /api/payments/{paymentId}/refunds`.
- `POST /api/payments/{paymentId}/reverse`.
- `POST /api/financial-transfers`.
- `GET /api/financial-accounts/{accountId}/ledger`.
- `POST /api/financial-accounts/{accountId}/daily-closings`.
- `POST /api/financial-periods/{periodId}/reopen`.

Endpoint cũ nếu có được giữ bằng adapter, không duy trì financial writer thứ hai.

### Money và time DTO

- Money trong JSON chấp nhận chuỗi decimal chuẩn, ví dụ `"3000000.00"`; C# bind về decimal qua converter/DTO parser được kiểm thử.
- Timestamp là ISO-8601 UTC.
- CompanyId không nhận từ client; lấy từ authenticated context.
- Financial command yêu cầu header `Idempotency-Key`.
- Response có resource ID, trạng thái, totals tính lại và correlation ID.

### Error codes chuẩn

- `financial_core_disabled` – 409/503 tùy endpoint khi feature flag tắt.
- `financial_validation_failed` – 400.
- `financial_permission_denied` – 403.
- `financial_period_closed` – 409.
- `financial_concurrency_conflict` – 409.
- `financial_allocation_exceeds_available` – 409.
- `financial_refund_exceeds_refundable` – 409.
- `financial_cross_company_reference` – 409.
- `idempotency_key_required` – 400.
- `idempotency_key_reused_with_different_payload` – 409.
- `financial_resource_state_invalid` – 422.

## 11. Transaction boundary và lock order

Một application command là một transaction boundary. Thứ tự lock:

1. FinancialPeriod.
2. FinancialAccount theo ID tăng dần.
3. Payment theo ID tăng dần.
4. Document theo loại và ID tăng dần.
5. Product/ProductSerial/Reservation theo ID tăng dần.

Sau khi khóa phải đọc lại period state, balances, outstanding, refundable và stock availability.

Retry chỉ áp dụng PostgreSQL `40001`/`40P01`, dùng lại idempotency key và không retry validation/permission/closed period.

## 12. Feature flag

Configuration section:

~~~json
{
  "FinancialCore": {
    "Enabled": false,
    "ReadMode": "LegacyOnly",
    "WriteMode": "Legacy",
    "CutoverEffectiveAtUtc": null,
    "ReconciliationApprovalReference": null,
    "ReconciliationTolerance": 0.01
  }
}
~~~

Mặc định `false` ở mọi môi trường. P0.2-A chỉ bind options; không route writer hiện tại sang Financial Core. Việc bật ở development/test phải explicit. Production không được bật trong P0.2.

Quy tắc P0.3:

- Thứ tự read mode: `LegacyOnly` -> `DualCompare` -> `FinancialCoreOnly`.
- `DualCompare` vẫn trả giá trị legacy cho nghiệp vụ hiện tại, đồng thời tính chênh lệch với Financial Core.
- `FinancialCoreOnly` chỉ hợp lệ khi writer đã là `FinancialCore`.
- Chọn writer `FinancialCore` bắt buộc có `CutoverEffectiveAtUtc` và `ReconciliationApprovalReference`; cấu hình thiếu phải làm ứng dụng fail startup.
- Khi đến thời điểm cutover hoặc writer đã chuyển sang Financial Core, controller cũ không được ghi/xóa/rebuild `SalesPayment` hay `PurchasePayment`; phải trả conflict.
- Không dual-write tiền. Cutover writer chỉ thực hiện sau khi migration/backfill dry-run, đối soát và rollback rehearsal được phê duyệt.

### Đối soát và phân loại legacy

- `Verified`: amount dương, có ngày hiệu lực và Financial Account hợp lệ; được phép đưa vào kế hoạch backfill.
- `Scheduled`: chỉ chuyển sang `PaymentSchedule`, không tham gia PaidAmount, ledger hoặc số dư.
- `NeedsReview`: thiếu/không khớp Financial Account; không được làm thay đổi số dư vận hành hoặc tự tạo công nợ.
- `Invalid`: amount không hợp lệ; bị loại khỏi backfill.
- Operational account balance chỉ dùng `OpeningBalance` được duyệt và ledger `Posted + Verified` từ `LedgerStartAt/CutoverAt`.
- Nếu vừa có `PaymentAccount.OpeningBalance` vừa có ledger entry loại `OpeningBalance`, report phải chặn cutover vì nguy cơ cộng hai lần.
- Endpoint read-only P0.3: `GET /api/financial-reconciliation/report`, `sales/{id}`, `purchases/{id}`, `accounts/{id}`.
- Runbook chuẩn: `docs/P03_RECONCILIATION_CUTOVER_RUNBOOK.md`.

## 13. Quyết định đã xác nhận và nội dung còn hoãn

Ngày 01/12/2026, người dùng duyệt P0.2-A và cho phép P0.2-B theo gói khuyến nghị của Independent Software Architect. Các quyết định sau là chuẩn cho thiết kế P0.2-B và các service tương ứng khi P0.2-C được phê duyệt riêng:

- Doanh thu quản trị bán hàng ghi nhận khi bàn giao hàng.
- Doanh thu quản trị sửa chữa ghi nhận theo từng thiết bị khi bàn giao; `completed_at` chỉ ghi nhận giá trị hoàn thành/KPI, không tự tạo doanh thu hoặc tiền.
- Giao hàng/trả máy còn nợ yêu cầu permission, due date và audit reason.
- Customer credit không tự động phân bổ sang chứng từ khác; phải có thao tác/phê duyệt rõ ràng.
- Hàng Trade-in chỉ được nhập kho vận hành sau khi đã duyệt thu mua và đã nhận hàng vật lý.
- Phí bị giữ lại bởi finance provider được theo dõi riêng như chi phí tài chính/vận hành, không làm giảm doanh thu quản trị và không tạo cashflow giả.
- `PaymentRepairAllocationDetail` chỉ phân bổ thông tin cho từng thiết bị bên dưới `PaymentSalesAllocation`; không được cộng lần hai vào tổng đã phân bổ.
- `CompanyId` là tenant boundary bắt buộc trong P0.2; `BranchId` được hoãn tới thiết kế đa chi nhánh sau này.
- Refund, reversal, credit note và write-off phải có permission, reason, actor/approver phù hợp; không sửa/xóa trực tiếp bản ghi Posted.
- OpeningBalance, LedgerStartAt và CutoverAt chỉ được điền trong P0.3 sau khi có số liệu đối soát được phê duyệt; P0.2-B chỉ chuẩn bị schema nullable và không suy diễn dữ liệu.

Các nội dung vẫn hoãn, không được hard-code trong P0.2-B:

- Giá trị OpeningBalance/LedgerStartAt/CutoverAt thực tế cho từng tài khoản.
- Ma trận vai trò và ngưỡng phê duyệt cụ thể cho refund/credit note/write-off/reopen period.
- Reservation expiry.
- Chính sách lưu trữ và quyền truy cập ảnh CCCD.
- Cấu trúc `BranchId`/đa chi nhánh.

P0.2-B chỉ bổ sung domain/persistence foundation. Mọi posting behavior, lock protocol và writer cutover vẫn thuộc checkpoint sau.
