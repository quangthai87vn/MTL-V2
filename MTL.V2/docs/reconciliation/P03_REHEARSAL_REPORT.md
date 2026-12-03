# P0.3-B Financial Rehearsal Report

Report date: 02/12/2026 (Asia/Ho_Chi_Minh)
Batch: `P03-REHEARSAL-20261202-001`
Status: **Superseded by zero-blocker final report**

## 1. Safety boundary

- The source database was queried read-only.
- The additive migration, rollback rehearsal and all backfill tests were executed only on isolated databases whose names contain `rehearsal` or `test`.
- No production migration, production backfill, writer switch or deployment was performed.
- `FinancialCore.Enabled=false`, `ReadMode=LegacyOnly` and `WriteMode=Legacy` remain the safe defaults.

## 2. Source snapshot verified

| Dataset | Active rows | Stored amount |
|---|---:|---:|
| Legacy sales payments | 8,065 | 41,854,270,400 VND net |
| Legacy purchase payments | 1 | 1,130,000 VND |
| Positive actual-payment candidates | 8,063 | 41,862,700,400 VND |
| Scheduled-payment candidates | 0 | 0 VND |
| Negative rows requiring an explicit decision | 3 | -7,300,000 VND |

All legacy rows use method `Cash` and have no `PaymentAccountId`. Four bank accounts exist; there is no legacy cash account.

After the rehearsal, the source database still reports migration `20261130023759_MoveRepairWarrantyToServices` and the same legacy row counts and totals above.

Rehearsal backup: 108,921,710 bytes, SHA-256 `03FB7ED6B9BB97ED8E0995A4C554B58E329B180FACB9565B0B439C707FB129B4`.

## 3. Additive migration rehearsal

Migration: `20261202051944_AddFinancialCoreFoundation`

- Adds 19 tables, 8 columns and 74 indexes.
- Adds `LegacyFinancialDecisions` for evidence-backed mapping/exclusion decisions.
- The `Up` method contains no `DROP`, destructive `ALTER COLUMN` or `RENAME` operation.
- Existing accounts receive safe defaults: `AccountType=Bank`, `Currency=VND`, and a generated concurrency token.
- EF reports no pending model changes after the migration.
- A Down/Up rehearsal on the isolated restored copy preserved all legacy payment counts and totals.

Generated SQL: `artifacts/reconciliation/20261202051944_AddFinancialCoreFoundation.sql`.

SQL SHA-256: `544AA851D5C7644DC46F425205478719C11DD9E2D4A6E9867039DDAFDBA0284C`.

## 4. Backfill dry-run

The evidence-gated manifest proposes:

| Classification | Rows | Amount |
|---|---:|---:|
| Verified after approved mapping | 8,063 | 41,862,700,400 VND |
| Scheduled | 0 | 0 VND |
| Proposed exclusions, pending row-level decision | 3 | -7,300,000 VND |
| Needs review after all evidence is supplied | 0 | 0 VND |
| Invalid after all decisions are supplied | 0 | 0 VND |

The real-data dry-run did not write Payments, Allocations, Ledger Entries, Schedules or decisions. Its raw report is `artifacts/reconciliation/P03_REHEARSAL_DRY_RUN.json`.

Dry-run report SHA-256: `1FBD979CBD81F3B8C7B6D080159B92A23DB6DF3E28FE653DF36F6D17AB34D5A5`.

An explicit `--apply --confirm-isolated-copy` attempt with the incomplete manifest was rejected with 15 evidence blockers. A direct database check afterward confirmed zero Payments, Ledger Entries, mapping decisions and sales/purchase allocations were written.

After the user approved the rehearsal boundary, creation of `CASH-MAIN` and both legacy Cash mappings, a second dry-run reduced the plan blockers from 15 to 13. It still wrote no data. Report: `artifacts/reconciliation/P03_REHEARSAL_DRY_RUN_AFTER_APPROVAL.json`, SHA-256 `230F11D96A7250EF520B0363D751444C0A7F56C1DE500B78ABD6EB2F9E102C13`.

The user then directed a management opening balance of `0 VND` for all five accounts at `01/12/2026 00:00 Asia/Ho_Chi_Minh`. The next dry-run reduced blockers from 13 to 3 and still wrote no data. Report: `artifacts/reconciliation/P03_REHEARSAL_DRY_RUN_ZERO_OPENING.json`, SHA-256 `8C1B56794B73BBEA2B01DE5446263F1CDAE1A4ECF1B41C40C38C0A842C7D1CB0`.

## 5. Idempotency and reconciliation verification

- The rehearsal utility creates deterministic IDs for Payment, Allocation, Ledger Entry, Schedule, Period and audit decision records.
- Applying the same approved test manifest twice inserted rows only on the first run.
- PostgreSQL verification proves an evidence-backed Cash mapping plus explicit negative-row exclusion can produce `IsCutoverReady=true` with zero blockers.
- Full solution verification with isolated PostgreSQL: 49 passed, 0 failed, 0 skipped.
- Financial PostgreSQL subset: 24 passed, 0 failed, 0 skipped.
- Build: succeeded with 0 warnings and 0 errors.
- Scoped formatting and `git diff --check`: passed; only existing line-ending notices were reported.

## 6. Open evidence blockers

The actual MTL data cannot yet produce a truthful zero-blocker report because one row-level decision remains unresolved:

1. Approve exclusion of all three pre-cutover negative rows from canonical cash backfill because they have insufficient evidence for a cash outflow/refund. Source data remains unchanged and auditable.

The exact account IDs and negative payment IDs are listed in `docs/reconciliation/P03_REQUIRED_EVIDENCE.md`. The manifest intentionally remains non-applicable until every field is evidence-backed.

## 7. Gate decision

**Do not enable the Financial Core writer.** The isolated-copy rehearsal is now complete with zero blockers; see `docs/reconciliation/P03_ZERO_BLOCKER_RECONCILIATION_REPORT.md`.

After the required evidence is supplied, the next controlled sequence is:

1. Complete and approve `docs/reconciliation/P03_REHEARSAL_MANIFEST.json`.
2. Re-run dry-run and require zero plan blockers.
3. Apply the manifest to the isolated restored copy only.
4. Re-run the manifest to prove zero additional inserts.
5. Export a final report with `IsCutoverReady=true`, zero reconciliation blockers and matched account balances.
6. Obtain a separate approval for production migration/backfill.
7. Obtain a later, separate approval for the production writer switch.
