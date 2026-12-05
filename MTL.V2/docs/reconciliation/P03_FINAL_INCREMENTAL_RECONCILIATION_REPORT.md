# P0.3 Final Incremental Production Reconciliation Report

## Kết luận

Incremental backfill và reconciliation cuối trước writer cutover đã hoàn tất trên production ngày 05/12/2026. API được đóng băng trong toàn bộ dry-run/apply/verify window. Lần apply có `BlockerCount=0`, `IsCutoverReady=true`; lần dry-run hậu kiểm có `StaleP03RecordsDetected=0`, `BlockerCount=0`, `IsCutoverReady=true`. Financial Core writer chưa được bật.

## Release và phạm vi

| Thuộc tính | Giá trị |
|---|---|
| Database | `mtl_v2` |
| Application release | `e5bf55d6585ce0fb978e7adc109bb659edb3d61f` |
| Immutable image tag | `sha-e5bf55d6585ce0fb978e7adc109bb659edb3d61f` |
| CI run | `47471346874` – passed |
| Migration mới nhất | `20261202051944_AddFinancialCoreFoundation` |
| Batch | `P03-PRODUCTION-20261201-ZERO-OPENING-001` |
| Cutover opening balance | `01/12/2026 00:00 Asia/Ho_Chi_Minh` |
| Incremental `AsOfUtc` | `2026-12-05T07:45:18Z` |
| Dry-run/apply source fingerprint | `0CAC5DE0E43CE3C8E24BABDCA5AD14F1397C731413C24961152BC40581EE2756` |
| Runtime read mode | `LegacyOnly` |
| Runtime write mode | `Legacy` |

## Kết quả phân loại nguồn

| Nhóm | Số dòng | Giá trị |
|---|---:|---:|
| Verified | 8.104 | 42.041.660.400 VNĐ |
| Scheduled | 0 | 0 VNĐ |
| Approved exclusions | 3 | -7.300.000 VNĐ |
| NeedsReview | 0 | 0 VNĐ |
| Invalid | 0 | 0 VNĐ |

Dry-run phát hiện sáu graph P03 đã lỗi thời do nguồn legacy được chỉnh sửa sau snapshot P0.3-C. Đây là trường hợp incremental được thiết kế hỗ trợ: nguồn không có blocker hoặc dòng chưa phân loại, nhưng reconciliation trước apply chưa thể ready cho đến khi graph cũ được retire và graph hiện hành được backfill.

## Apply và hậu kiểm idempotency

Apply được chấp nhận chỉ với đúng fingerprint của dry-run và chạy trong transaction Serializable:

- `PaymentsInserted=15`
- `AllocationsInserted=15`
- `LedgerEntriesInserted=15`
- `DecisionsInserted=15`
- `StaleP03RecordsDetected=6`
- `PaymentsRetired=6`
- `AllocationsRetired=6`
- `LedgerEntriesRetired=6`
- `DecisionsRetired=6`
- `BlockerCount=0`
- `IsCutoverReady=true`

Các graph cũ được soft-delete và ghi audit, không xóa dữ liệu lịch sử. Dry-run hậu kiểm cùng `AsOfUtc` trả về `StaleP03RecordsDetected=0`, zero blockers và `IsCutoverReady=true`.

## Đối soát tài khoản

| Tài khoản | Legacy | Financial Core | Chênh lệch | Ready |
|---|---:|---:|---:|---|
| BÙI QUANG THÁI | 0 VNĐ | 0 VNĐ | 0 VNĐ | Có |
| HKD MY THO LAPTOP | 0 VNĐ | 0 VNĐ | 0 VNĐ | Có |
| HỒ THỊ NGUYỆT | 0 VNĐ | 0 VNĐ | 0 VNĐ | Có |
| LÝ THỊ THIÊN CHINH | 0 VNĐ | 0 VNĐ | 0 VNĐ | Có |
| MTL TECHNOLOGY | 12.290.000 VNĐ | 12.290.000 VNĐ | 0 VNĐ | Có |
| QUỸ TIỀN MẶT | 36.280.000 VNĐ | 36.280.000 VNĐ | 0 VNĐ | Có |
| ĐỖ NGỌC THUÝ | 0 VNĐ | 0 VNĐ | 0 VNĐ | Có |

Mọi tài khoản giữ opening balance 0 tại mốc 01/12/2026 theo quyết định quản lý đã phê duyệt; không có opening-balance double-count risk hoặc issue đối soát.

## Backup và recovery

- Backup ngay trước apply: `backups/postgres/mtl-v2-20261205-074542.dump`.
- Kích thước: 130.705.182 bytes.
- SHA-256: `07bfc7ecb6fdbbf5a897e3949f1b711c2b6b59b9477107afcaa760d62a8f2d11`.
- Recovery Agent: healthy, execution-locked, migration compatible, `canonicalWriterRecordCount=0`, không có blocker.
- API trở lại healthy trên đúng immutable image SHA; Web smoke test passed.

## Gate còn lại

Kết quả này đủ điều kiện kỹ thuật để xin phê duyệt writer cutover nhưng không tự bật writer. Trước thao tác đó cần:

1. Phê duyệt riêng việc chuyển production sang `WriteMode=FinancialCore` và read mode tương ứng.
2. Chỉ cấp `finance.payments.post` cho đúng roles/users đã được duyệt.
3. Tạo backup ngay trước switch và xác nhận lại không có legacy write mới sau `AsOfUtc`; nếu có, phải chạy thêm incremental pass.
4. Restart API/Web và chạy controlled sale, repair, purchase cùng idempotency replay smoke tests.
5. Sau giao dịch canonical writer đầu tiên, không được rollback về writer Legacy không tương thích.
