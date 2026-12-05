# P0.3 Financial Core Production Writer Cutover Report

## Outcome

Production switched successfully to the canonical Financial Core on 05/12/2026. API and Web are healthy with `Enabled=true`, `ReadMode=FinancialCoreOnly` and `WriteMode=FinancialCore`. Controlled tests proved atomic Core posting, idempotent replay, no legacy payment writes, no accidental repair cash movement and zero net cash effect.

The Legacy financial writer is now permanently retired. Application rollback is allowed only to a release that preserves the current Financial Core configuration, schema and all Posted canonical facts.

## Authorization

The user explicitly approved:

- production Financial Core writer/read switch;
- `finance.payments.post` for Administrator and Manager;
- a fresh database backup and final write freeze;
- API/Web restart;
- controlled production smoke transactions.

Approval reference: `USER-APPROVAL-FINANCIAL-CORE-WRITER-20261205`.

## Immutable releases

| Component | Commit/image |
|---|---|
| API/Web safe Financial Core release | `c269bea7d967d2c75b29618ca4eb8da6a58b1ce2` |
| Recovery Agent compatibility fix | `c934e44b0f2858aaed2912ac57e683cf032e756b` |
| Recovery fix CI | GitHub Actions run `47497926355`, success |
| Recovery safe target | `safe-financial-core-2026-12-05-c269bea` |

Recovery execution remains locked. Its safe target uses immutable registry manifest digests and preserves the active Financial Core database/configuration.

## Frozen reconciliation

| Evidence | Result |
|---|---|
| Cutover AsOf UTC | `2026-12-05T08:16:29Z` |
| Source fingerprint | `2B6087CDF7F66FED29534B7744D43426AEBA487B66BD56793ED0337F1AAC23ED` |
| Verified | 8,104 rows / 42,041,660,400 VND |
| Approved exclusions | 3 rows / -7,300,000 VND |
| NeedsReview / Invalid | 0 / 0 |
| Stale P03 graph | 0 |
| Blockers | 0 |
| Cutover ready | true |

No apply was required in this final frozen pass because the earlier incremental backfill already matched every eligible legacy row.

## Backup

- File: `backups/postgres/mtl-v2-20261205-081751.dump`
- Size: 130,721,458 bytes
- SHA-256: `9452ce00225c273c2b599fd6d0c7f642f0ece45dc263657e443a46989379071c`
- Pre-switch environment copy: `.env.pre-financial-core-20261205T082841Z`

The environment copy is operational evidence, not permission to restore Legacy writer settings after canonical transactions exist.

## Permission and runtime configuration

- Administrator: exactly one `permission=finance.payments.post` role claim.
- Manager: exactly one `permission=finance.payments.post` role claim.
- `FinancialCore__Enabled=true`.
- `FinancialCore__ReadMode=FinancialCoreOnly`.
- `FinancialCore__WriteMode=FinancialCore`.
- `FinancialCore__CutoverEffectiveAtUtc=2026-12-05T08:16:29Z`.
- `FinancialCore__ReconciliationTolerance=0.01`.

API and Web health checks passed after recreation on the immutable safe release.

## Controlled smoke tests

Run ID: `20261205T083241Z`.

| Scenario | Evidence | Result |
|---|---|---|
| Sale + cash receipt | `HD20261205-001`, `d96a0cfc-c0e5-4967-89e0-5c63a90393be` | 1 VND Core payment/allocation; replay returned same document |
| Purchase + cash disbursement | `PN20261205-001`, `ccd487a1-28b4-4fe0-a90e-5fe5192982c4` | 1 VND Core payment/allocation; replay returned same document |
| Repair without payment | `781f7286-d6ee-42c3-bb4f-45696d9c17a7` | zero financial allocation; soft-deleted after verification |

Database proof:

- `SalesPayments` for the smoke sale: 0.
- `PurchasePayments` for the smoke purchase: 0.
- Posted sales allocations: 1 / 1.00 VND.
- Posted purchase allocations: 1 / 1.00 VND.
- Posted Core payments: 2 / 2.00 VND gross.
- Posted ledger entries: 2 / net 0.00 VND.
- Active repair smoke invoice: 0; soft-deleted: 1.
- Repair financial allocations: 0.
- Seed Administrator `MustChangePassword` restored to true after the test.

## Recovery proof after first Core writes

Recovery Agent reports:

- `agentHealthy=true`;
- `executionEnabled=false`;
- `compatible=true`;
- latest migration `20261202051944_AddFinancialCoreFoundation`;
- canonical writer record count 7;
- no blockers;
- latest backup `mtl-v2-20261205-081751.dump`.

This proves the recovery target remains usable after Core transactions exist without reverting database schema, read mode or writer mode.

## Operating rule from this checkpoint

1. All new actual receipts/disbursements must use Financial Core.
2. Do not insert, update or delete legacy payment rows for post-cutover activity.
3. Do not revert to `LegacyOnly/Legacy`.
4. Posted corrections use reversal/refund/credit/write-off flows; never direct deletion.
5. Monitor API health, Recovery compatibility, ledger/account reconciliation and duplicate idempotency attempts during the stabilization period.
