# P0.3 Zero-Blocker Reconciliation Report

Report date: 02/12/2026 (Asia/Ho_Chi_Minh)
Batch: `P03-REHEARSAL-20261201-ZERO-OPENING-001`
Database: isolated copy `mtl_v2_rehearsal`
Result: **REHEARSAL CUTOVER-READY — 0 BLOCKERS**

## 1. Approved reconciliation policy

- Financial cutover boundary: `01/12/2026 00:00 Asia/Ho_Chi_Minh`.
- All four bank accounts and `CASH-MAIN` open at `0 VND` under management directive `USER-DIRECTIVE-ALL-ACCOUNTS-ZERO-20261201`.
- The zero opening is a management opening policy, not an independently verified bank-statement or cash-count balance.
- Legacy `SalesPayment/Cash` and `PurchasePayment/Cash` are mapped to `CASH-MAIN` for historical backfill.
- Three negative pre-cutover SalesPayment rows are excluded from canonical cash backfill under `USER-APPROVAL-EXCLUDE-PRECUTOVER-NEGATIVES-20261202`.
- The negative source rows remain unchanged and auditable in the legacy tables.

## 2. Source snapshot

| Dataset | Rows | Amount |
|---|---:|---:|
| Active legacy SalesPayment | 8,065 | 41,854,270,400 VND net |
| Active legacy PurchasePayment | 1 | 1,130,000 VND |
| Positive actual-payment candidates | 8,063 | 41,862,700,400 VND |
| Scheduled candidates | 0 | 0 VND |
| Approved exclusions | 3 | -7,300,000 VND |

The production/source database remained read-only and still reports migration `20261130023759_MoveRepairWarrantyToServices` with the same counts and totals.

## 3. Migration rehearsal

- Additive migration: `20261202051944_AddFinancialCoreFoundation`.
- Adds 19 tables, 8 columns and 74 indexes.
- The Up path contains no `DROP`, destructive `ALTER COLUMN` or `RENAME` operation.
- Down/Up rehearsal preserved all legacy counts and totals.
- EF reports no pending model changes.
- Rehearsal backup SHA-256: `03FB7ED6B9BB97ED8E0995A4C554B58E329B180FACB9565B0B439C707FB129B4`.
- Migration SQL SHA-256: `544AA851D5C7644DC46F425205478719C11DD9E2D4A6E9867039DDAFDBA0284C`.

## 4. Final dry-run

| Classification | Rows | Amount |
|---|---:|---:|
| Verified | 8,063 | 41,862,700,400 VND |
| Scheduled | 0 | 0 VND |
| Excluded | 3 | -7,300,000 VND |
| NeedsReview | 0 | 0 VND |
| Invalid | 0 | 0 VND |

- Plan blockers: 0.
- No data was written by dry-run.
- Artifact: `artifacts/reconciliation/P03_REHEARSAL_DRY_RUN_FINAL.json`.
- SHA-256: `153AC7F56631B0B592ADFF5C83B13D06011F294A1372DD8FBB712A0D8F781387`.

## 5. First isolated-copy apply

| Canonical data | Inserted rows |
|---|---:|
| Payments | 8,063 |
| Sales/Purchase allocations | 8,063 |
| FinancialLedgerEntries | 8,063 |
| PaymentSchedules | 0 |
| LegacyFinancialDecisions | 8,066 |

Decision details:

- `MapToFinancialAccount`: 8,063.
- `Exclude`: 3.
- Duplicate decision groups: 0.

Canonical totals:

- Receipt Payments: 8,062 rows / 41,861,570,400 VND.
- Disbursement Payments: 1 row / 1,130,000 VND.
- Posted and Verified ledger rows: 8,063.
- Ledger net: 41,860,440,400 VND.
- Distinct Payment numbers: 8,063 of 8,063.

Artifact: `artifacts/reconciliation/P03_REHEARSAL_APPLY.json`.
SHA-256: `747E178A7874C46E79FF1D537131038C9B6460A962E0D8AC688DE2A38A538327`.

## 6. Idempotent reapply

The same approved manifest was applied a second time:

| Canonical data | Additional rows |
|---|---:|
| Payments | 0 |
| Allocations | 0 |
| FinancialLedgerEntries | 0 |
| PaymentSchedules | 0 |
| LegacyFinancialDecisions | 0 |

- Plan blockers: 0.
- Reconciliation blockers: 0.
- `IsCutoverReady`: true.
- Artifact: `artifacts/reconciliation/P03_REHEARSAL_REAPPLY.json`.
- SHA-256: `DD9A134A9BCF7143165ADD441CF0F7D6D18B1F530E2A07DAE1999AA6A3CF9FE9`.

## 7. Account reconciliation

| Financial Account | Opening | Legacy movement from cutover | Core movement from cutover | Difference | Ready |
|---|---:|---:|---:|---:|---|
| BÙI QUANG THÁI – BIDV | 0 | 0 | 0 | 0 | Yes |
| HKD MY THO LAPTOP – TECHCOMBANK | 0 | 0 | 0 | 0 | Yes |
| LÝ THỊ THIÊN CHINH – MBBANK | 0 | 0 | 0 | 0 | Yes |
| ĐỖ NGỌC THUÝ – BIDV | 0 | 0 | 0 | 0 | Yes |
| QUỸ TIỀN MẶT – CASH-MAIN | 0 | 0 | 0 | 0 | Yes |

All imported transactions predate the approved cutover boundary, so they preserve historical document/payment traceability but do not change operational account balances beginning at cutover.

## 8. Verification

- Full solution with isolated PostgreSQL: 49 passed, 0 failed, 0 skipped.
- Financial PostgreSQL subset: 24 passed, 0 failed, 0 skipped.
- Build: 0 warnings, 0 errors.
- Manifest JSON is valid.
- The production application, API and PostgreSQL containers remained healthy and untouched.

## 9. Gate decision

P0.3 rehearsal/backfill is approved as technically cutover-ready on the isolated copy. This report does **not** authorize:

- running the additive migration on production;
- running the backfill against production;
- enabling `FinancialCoreOnly` reads;
- selecting the Financial Core writer;
- deploying the production cutover configuration.

The next valid gate is a separate production migration/backfill approval. After production migration/backfill, generate a production reconciliation report and require the same zero-blocker result before requesting a separate writer-switch approval.
