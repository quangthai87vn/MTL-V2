# P0.3 Production Reconciliation Report

## Kết luận

Production additive migration và canonical financial backfill đã hoàn tất ngày 03/12/2026. Lần apply chính và lần chạy lại kiểm tra idempotency đều có `BlockerCount=0`, `IsCutoverReady=true`. Financial Core writer chưa được bật và vẫn cần phê duyệt riêng.

## Phạm vi và bằng chứng

| Thuộc tính | Giá trị |
|---|---|
| Database | `mtl_v2` |
| Source commit | `d1bbb18fd9c2422ff8b3c69bde2d64b7e400bfd2` |
| CI run | `47068608476` – passed |
| Migration mới nhất | `20261202051944_AddFinancialCoreFoundation` |
| Batch | `P03-PRODUCTION-20261201-ZERO-OPENING-001` |
| Cutover opening balance | `01/12/2026 00:00 Asia/Ho_Chi_Minh` |
| Snapshot `AsOfUtc` | `2026-12-03T08:36:35Z` |
| Source fingerprint | `BBDB956B673E545DE76CF31125680A97A0E1AEF727915875779E37E09FFBE715` |
| Read mode sau apply | `DualCompare` |
| Write mode sau apply | `Legacy` |

## Kết quả phân loại

| Nhóm | Số dòng | Giá trị |
|---|---:|---:|
| Verified | 8.095 | 42.015.630.400 VNĐ |
| Scheduled | 0 | 0 VNĐ |
| Approved exclusions | 3 | -7.300.000 VNĐ |
| NeedsReview | 0 | 0 VNĐ |
| Invalid | 0 | 0 VNĐ |

Ba khoản âm trước cutover chỉ bị loại khỏi canonical backfill theo phê duyệt; dữ liệu legacy gốc được giữ nguyên.

## Apply và idempotency

Lần apply chính:

- `PaymentsInserted=8095`
- `AllocationsInserted=8095`
- `SchedulesInserted=0`
- `LedgerEntriesInserted=8095`
- `DecisionsInserted=8098`
- `BlockerCount=0`
- `IsCutoverReady=true`

Lần chạy lại cùng batch và fingerprint:

- `PaymentsInserted=0`
- `AllocationsInserted=0`
- `SchedulesInserted=0`
- `LedgerEntriesInserted=0`
- `DecisionsInserted=0`
- `BlockerCount=0`
- `IsCutoverReady=true`

Database hậu kiểm có 8.095 Payments, 8.095 allocations (8.094 bán hàng và 1 mua hàng), 8.095 FinancialLedgerEntries và 8.098 LegacyFinancialDecisions. Không có Payment nào ngoài correlation `P03:%`.

## Đối soát tài khoản

Bảy tài khoản tài chính đều có:

- `OpeningBalance=0`
- `LedgerStartAtUtc=2026-11-30T17:00:00Z`
- `CutoverAtUtc=2026-11-30T17:00:00Z`
- `ReconciliationReference=MGMT-ZERO-OPENING-20261201`
- `Difference=0`
- `IsReady=true`
- không có issue đối soát.

Hai tài khoản có chuyển động sau cutover và đã cân bằng tuyệt đối giữa legacy và canonical:

| Tài khoản | Legacy | Financial Core | Chênh lệch |
|---|---:|---:|---:|
| MTL TECHNOLOGY | 12.290.000 VNĐ | 12.290.000 VNĐ | 0 VNĐ |
| QUỸ TIỀN MẶT | 10.250.000 VNĐ | 10.250.000 VNĐ | 0 VNĐ |

Các tài khoản còn lại có chuyển động 0 VNĐ trong khoảng đối soát và chênh lệch 0 VNĐ.

## Backup và khả năng phục hồi

Backup ngay trước apply chính:

- File: `backups/postgres/mtl-v2-20261203-084704.dump`
- Kích thước: 122.236.045 bytes
- SHA-256: `17036c831b739ac3e035bbda778d323fdab87eb2412748305bee824215707702`

Backup trước lần kiểm tra idempotency:

- File: `backups/postgres/mtl-v2-20261203-084902.dump`
- Kích thước: 130.639.718 bytes
- SHA-256: `ebe8cb4424d40358691db8c6a11dc5ec0a8e9875ad3f200e60cc53aed1b3fa8c`

Recovery Agent hậu kiểm:

- `agentHealthy=true`
- additive migration nằm trong phạm vi release an toàn đã kiểm thử
- `canonicalWriterRecordCount=0` vì dữ liệu P03 backfill không được tính là giao dịch writer mới
- không có blocker phục hồi
- Recovery Agent vẫn khóa thao tác thật theo mặc định.

## Trạng thái sau thực hiện

- PostgreSQL, API, Web và Recovery Agent đều healthy.
- Không chạy Financial Core writer cutover.
- Không tạo RevenueEvent, Refund, CreditNote, WriteOff, DocumentOffset, FinanceReceivable, FinanceDisbursement hoặc InternalTransfer trong backfill này.
- Legacy writer tiếp tục là nguồn ghi vận hành.

## Gate còn lại

`IsCutoverReady=true` chỉ xác nhận snapshot P0.3-C đã đối soát, không tự cấp quyền bật writer. Trước writer cutover trong tương lai phải:

1. Có phê duyệt riêng.
2. Đóng băng legacy writes.
3. Chạy incremental backfill/reconciliation cho dữ liệu phát sinh sau `2026-12-03T08:36:35Z`.
4. Xác nhận lại zero blockers và difference bằng 0.
5. Chuyển writer theo transaction/configuration được kiểm soát, có health check và rollback plan.
