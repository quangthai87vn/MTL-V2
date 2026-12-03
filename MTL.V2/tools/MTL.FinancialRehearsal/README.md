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
