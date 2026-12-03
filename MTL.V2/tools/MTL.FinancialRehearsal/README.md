# MTL Financial Rehearsal Tool

This tool plans and applies the P0.3 legacy financial backfill only on an isolated PostgreSQL database copy.

Safety controls:

- `MTL_REHEARSAL_CONNECTION_STRING` must target a database whose name contains `rehearsal` or `test`.
- Applying changes requires both `--apply` and `--confirm-isolated-copy`.
- The database must already contain the additive `AddFinancialCoreFoundation` migration.
- A manifest with missing opening balances, evidence, mappings or exclusion decisions cannot be applied.
- Payment, allocation, ledger, period and decision identifiers are deterministic, so a repeated approved manifest is idempotent.

Dry-run:

```powershell
$env:MTL_REHEARSAL_CONNECTION_STRING='Host=localhost;Port=55434;Database=mtl_v2_rehearsal;Username=...;Password=...'
dotnet run --project tools/MTL.FinancialRehearsal -- `
  --manifest docs/reconciliation/P03_REHEARSAL_MANIFEST.json `
  --report artifacts/reconciliation/P03_REHEARSAL_DRY_RUN.json
```

Apply to the isolated copy after every blocker has been resolved:

```powershell
dotnet run --project tools/MTL.FinancialRehearsal -- `
  --manifest docs/reconciliation/P03_REHEARSAL_MANIFEST.json `
  --report artifacts/reconciliation/P03_REHEARSAL_APPLY.json `
  --apply --confirm-isolated-copy
```

The generated report contains the planned classifications, inserted row counts and the canonical reconciliation report. It does not authorize production migration or writer cutover.

## Production backfill gate

Production remains blocked unless all of these controls pass:

- the database name exactly matches `--expected-database` and is not a rehearsal/test name;
- the latest migration is exactly `20261202051944_AddFinancialCoreFoundation`;
- no Financial Core writer record exists outside correlations beginning with `P03:`;
- the production approval reference exactly matches the approved manifest;
- a read-only dry-run completes with zero blockers;
- apply receives the exact `SourceFingerprint` produced by that dry-run;
- the source is re-read inside a Serializable transaction protected by a PostgreSQL advisory lock;
- a new non-empty PostgreSQL dump is created immediately before apply.

Run only from the production checkout after stopping financial data entry and choosing one immutable `AS_OF_UTC` value. Reuse that value unchanged for both commands:

```sh
./scripts/run-production-financial-backfill.sh dry-run 2026-12-03T07:00:00Z
./scripts/run-production-financial-backfill.sh apply 2026-12-03T07:00:00Z <SOURCE_FINGERPRINT>
```

The second command is intentionally rejected if any source row, approved decision, account resolution or relevant timestamp differs from the dry-run. Production writer cutover remains a separate approval after the generated reconciliation report reaches zero blockers.
