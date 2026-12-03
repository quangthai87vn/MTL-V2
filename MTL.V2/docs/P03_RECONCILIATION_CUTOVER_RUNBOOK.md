# P0.3 Reconciliation and Cutover Runbook

## 1. Scope and current state

This runbook controls the transition from legacy `SalesPayment`/`PurchasePayment` reads and writes to the centralized Financial Core.

Current P0.3-B rehearsal checkpoint is safe by default:

- `FinancialCore.Enabled=false`.
- `ReadMode=LegacyOnly`.
- `WriteMode=Legacy`.
- Additive migration `20261202051944_AddFinancialCoreFoundation` has been created and applied only to an isolated restored database copy.
- Migration down/up rehearsal preserved all legacy payment counts and totals.
- The idempotent `tools/MTL.FinancialRehearsal` utility and an evidence-gated manifest are available.
- Management approved all five accounts opening at 0 VND on 01/12/2026; this is documented as an opening policy, not independent bank/cash verification.
- Backfill and idempotent reapply completed on the isolated copy with `IsCutoverReady=true` and zero blockers.
- The read-only reconciliation endpoints exist, but Core/dual reads require the approved additive schema to be present.

## 2. Runtime modes

| Stage | Enabled | ReadMode | WriteMode | Purpose |
|---|---:|---|---|---|
| Baseline | false | LegacyOnly | Legacy | Current production behavior |
| Rehearsal | true | DualCompare | Legacy | Compare values; legacy remains selected |
| Approved cutover | true | FinancialCoreOnly | FinancialCore | One canonical writer and reader |

Unsafe combinations fail startup. `FinancialCoreOnly + Legacy writer` is forbidden. Selecting the Financial Core writer requires both `CutoverEffectiveAtUtc` and `ReconciliationApprovalReference`.

There is no financial dual-write mode.

## 3. Legacy classification rules

| Classification | Rule | Backfill effect |
|---|---|---|
| Verified | Positive amount and valid Financial Account | Eligible after approval |
| Scheduled | Legacy `IsScheduled=true` | Create PaymentSchedule only; no cash/ledger |
| NeedsReview | Missing or invalid Financial Account | Excluded until verified |
| Invalid | Non-positive amount or structurally invalid | Excluded |

Unverified historical evidence must never be converted into a verified operational balance by assumption.

## 4. Dry-run sequence

1. Take and verify a database backup.
2. Restore to an isolated rehearsal database.
3. Build and review the additive migration; do not alter or delete legacy tables.
4. Apply the migration only to the rehearsal copy.
5. Configure `Enabled=true`, `ReadMode=DualCompare`, `WriteMode=Legacy` on the rehearsal instance.
6. Generate `GET /api/financial-reconciliation/report?asOfUtc=<UTC timestamp>` with `finance.cutover.manage` permission.
7. Export and review candidate counts, account issues and all review rows.
8. Assign approved OpeningBalance, LedgerStartAt/CutoverAt and ReconciliationReference per Financial Account.
9. Backfill only Verified actual transactions using an idempotent migration batch ID.
10. Convert Scheduled candidates to PaymentSchedule without Payment or LedgerEntry.
11. Regenerate the report until `IsCutoverReady=true` and no blocker remains.
12. Exercise TC01-TC36 and the mandatory five-day aggregate scenario.
13. Rehearse application rollback while preserving every new Posted transaction.
14. Record approver, report hash/reference, totals and cutover timestamp.

## 5. Read-only endpoints

- `GET /api/financial-reconciliation/report` — full cutover readiness report; requires `finance.cutover.manage`.
- `GET /api/financial-reconciliation/sales/{id}` — legacy/Core document comparison.
- `GET /api/financial-reconciliation/purchases/{id}` — legacy/Core document comparison.
- `GET /api/financial-reconciliation/accounts/{id}` — account movement/balance comparison.

Generating these reports has no financial side effects.

## 6. Required zero-blocker conditions

- Every active Financial Account has an approved opening balance, start/cutover boundary and reconciliation reference.
- No account has both a property OpeningBalance and an OpeningBalance ledger entry representing the same balance.
- No account discrepancy exceeds `ReconciliationTolerance`.
- No NeedsReview or Invalid legacy row is allowed to affect operational totals.
- Legacy scheduled count/amount matches PaymentSchedule count/amount and is absent from actual cash totals.
- Core ledger contains only valid Posted entries for operational balance.
- Final totals and exception/exclusion list are approved and traceable.

## 7. Cutover behavior

At or after `CutoverEffectiveAtUtc`, or immediately after `WriteMode=FinancialCore`:

- Legacy sales/purchase payment mutation paths return HTTP 409.
- Legacy controllers cannot delete or rebuild payment rows.
- Posted Financial Core rows are immutable; corrections use refund, reversal, credit note, write-off or adjustment as appropriate.
- Do not restore an application version that can write legacy money or cannot preserve new Posted transactions.

## 8. Rollback boundaries

Application rollback is permitted only to a version that can read and preserve the additive schema and all new Posted records. Database rollback must not drop Financial Core tables or delete posted facts after the new writer has accepted its first transaction.

Before the first Core write, a rehearsal can return to `LegacyOnly/Legacy` after capturing the report and cleaning only the isolated rehearsal database. This rule does not authorize any production rollback or destructive command.

## 9. Explicit approvals still required

- Production additive migration and evidence-gated backfill were approved on 03/12/2026. Apply still requires a fresh backup, a zero-blocker dry-run and the exact source fingerprint.
- Production zero-blocker reconciliation report after that backfill.
- Actual writer switch.
- Production deployment of any writer-switch configuration.
