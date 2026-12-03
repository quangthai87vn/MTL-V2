# P0.3 Required Reconciliation Evidence

Snapshot date: 02/12/2026. Source database was read only; all migration work was executed on `mtl_v2_rehearsal`.

## Verified source inventory

- 8,065 active legacy sales-payment rows, net stored amount 41,854,270,400 VND.
- 1 active legacy purchase-payment row, amount 1,130,000 VND.
- 8,063 positive actual-payment candidates totaling 41,862,700,400 VND.
- No scheduled legacy payment rows.
- All legacy rows use method `Cash`; none has `PaymentAccountId`.
- Four active bank accounts exist, but no cash account exists.

## Management-directed zero opening approved

The user directed that every account open at `0 VND` on `01/12/2026 00:00 Asia/Ho_Chi_Minh`. This is recorded as a management opening policy under `USER-DIRECTIVE-ALL-ACCOUNTS-ZERO-20261201`; it is not represented as a bank-statement or cash-count reconciliation.

| Account | ID | Proposed code | Opening balance | Evidence/reference |
|---|---|---|---:|---|
| BÙI QUANG THÁI – BIDV | `bd709d36-94ae-43e2-990d-5ca836ce9033` | `BANK-BIDV-BUI-QUANG-THAI` | 0 VND | Management directive |
| HKD MY THO LAPTOP – TECHCOMBANK | `eda0e2f2-f744-424c-a672-f0078095a2e6` | `BANK-TECHCOMBANK-MTL` | 0 VND | Management directive |
| LÝ THỊ THIÊN CHINH – MBBANK | `46427c05-f2f6-4ee8-9d50-d9a9f0db0cf9` | `BANK-MBBANK-LY-THIEN-CHINH` | 0 VND | Management directive |
| ĐỖ NGỌC THUÝ – BIDV | `6446fabf-9526-41c6-bd2c-dbe3d38f8893` | `BANK-BIDV-DO-NGOC-THUY` | 0 VND | Management directive |
| Proposed QUỸ TIỀN MẶT | `4711e102-38e9-46bd-8fc7-c1a1446420d1` | `CASH-MAIN` | 0 VND | Management directive |

The rehearsal boundary is now `01/12/2026 00:00:00 Asia/Ho_Chi_Minh`. This is not a production cutover authorization.

## Cash mapping approved

The user approved creating `CASH-MAIN` and mapping legacy method `Cash` to it for:

- 8,062 positive sales receipts totaling 41,861,570,400 VND.
- 1 purchase disbursement totaling 1,130,000 VND.

The manifest records this under `USER-APPROVAL-CASH-MAPPING-20261202`. The tool will persist one immutable audit decision for every migrated legacy row. This approval does not establish any opening balance.

## Three negative legacy rows

These rows are not treated as valid cash receipts. Confirm whether each row is a data error to exclude or an actual refund/outflow that must be migrated through a refund/adjustment rule.

| Legacy payment ID | Invoice | Amount | Effective date | Decision/evidence |
|---|---|---:|---|---|
| `a1ac075c-1bee-4425-a38f-5941d753fcc9` | `OLD-000937` | -500,000 VND | 29/08/2019 | Approved exclusion |
| `a473f1b9-39c8-4ae7-a216-6d373e063f9e` | `MTL202406195205` | -4,500,000 VND | 19/06/2024 | Approved exclusion |
| `4cbc8726-e87c-431b-92a4-a24f4a4253f5` | `MTL202411055756` | -2,300,000 VND | 05/11/2024 | Approved exclusion |

Read-only inspection found that all three source invoices also have negative totals. `MTL202406195205` contains a return note, while `MTL202411055756` references a trade-in. The user approved excluding all three from canonical cash backfill because they predate cutover and lack sufficient proof of cash movement, while retaining the source rows for later investigation.

All required rehearsal decisions are now complete. The final isolated-copy report is `docs/reconciliation/P03_ZERO_BLOCKER_RECONCILIATION_REPORT.md`.
