# MTL.V2 Business and Financial Upgrade – Implementation Plan

## Status

This plan is gated by explicit checkpoints.

- P0.1 documentation and design: completed.
- P0.2-A Foundation and Test-first: completed and explicitly approved on 01/12/2026.
- P0.2-B Domain/Persistence: completed and approved.
- P0.2-C Financial Services: completed and approved.
- P0.3-A/B/C migration, rehearsal, production backfill and zero-blocker reconciliation: completed.
- P0.3-D Financial Core writer integration: deployed to production under Legacy mode at immutable SHA `e5bf55d6585ce0fb978e7adc109bb659edb3d61f` on 05/12/2026.
- P0.3-E final incremental reconciliation: completed on 05/12/2026 with zero blockers, zero account differences and a verified fresh backup.
- P0.3-F Financial Core writer cutover: completed on 05/12/2026 with `FinancialCoreOnly/FinancialCore`, approved role grants, zero-net controlled smoke tests and a compatible Recovery release.
- P1 sales/repair/payment/receivable core workflow: deployed to production on 05/12/2026 at immutable SHA `b31e0980f631258205e02be70860345ca2498ee1`; additive migrations, backup verification, API/UI smoke tests and Financial Core invariants passed.
- Next checkpoint: implement the explicitly deferred return/refund, quote-version, repair-parts and partial-device-delivery extensions.

## Objectives

1. Establish one auditable Payment Service.
2. Separate document value, business status, revenue, payment and cash movement.
3. Add explicit allocations and an operational financial subledger.
4. Preserve backward compatibility and existing data.
5. Support sales, repair, purchase, trade-in and debt workflows without duplicate financial logic.
6. Migrate only verified history into operational balances.

## Scope strategy

### MVP

- Financial Account extension of PaymentAccount.
- Payment, sales allocation, purchase allocation and trade-in allocation.
- Payment schedule separate from actual payment.
- Ledger entries and internal transfer.
- RevenueEvents.
- Idempotency and concurrency controls.
- Sales deposit/partial/pay-later/delivery.
- Repair completion, pickup and per-device delivery.
- Basic receivables/payables.
- Daily cash period protection.
- Opening balance and cutover rules.
- Reversal and partial refund.
- Migration reconciliation and legacy data quality.
- TC01–TC36.

### Deferred extension

- Full General Ledger and Chart of Accounts.
- Tax/e-invoice accounting integration.
- Automated bank statement matching.
- Advanced cash forecasting.
- Multi-currency accounting.
- Automated write-off approval workflows beyond the MVP.
- Object storage migration for all historical CCCD images.
- Microservices or event streaming.

## Phase P0.1 – Design and documentation

Deliverables:

- docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS_V2.md.
- AGENTS.md.
- docs/IMPLEMENTATION_PLAN.md.
- docs/IMPLEMENTATION_STATUS.md.
- Detailed ERD.
- API contracts.
- Financial invariants.
- State transition matrices.
- Migration/cutover design.
- Test cases TC01–TC36.
- Remaining decision list.

Exit criteria:

- Independent architect concerns are represented.
- No unresolved contradiction between invariants, ERD and API contracts.
- User confirms remaining business decisions.
- Explicit approval to start P0.2.

## Phase P0.2 – Financial Core

### P0.2-A – Foundation and Test-first

Checkpoint completed and approved; see `docs/IMPLEMENTATION_STATUS.md`.

- Canonical contracts and consistency review.
- Application Service Layer project foundation.
- Transaction/locking interfaces.
- Financial invariant calculations and tests.
- Default-off feature flag.
- Permission and error-code contracts.
- Isolated PostgreSQL test infrastructure.

No entity, persistence, service implementation, controller, migration or writer cutover is included.

### P0.2-B – Domain and Persistence

Implemented after explicit P0.2-A approval and stopped at the P0.2-B checkpoint:

1. Add Financial Account fields.
2. Add Payment and allocation entities.
3. Add PaymentSchedule.
4. Add FinancialLedgerEntry and InternalTransfer.
5. Add RevenueEvent.
6. Add FinancialPeriod/DailyCashClosing foundations.
7. Add idempotency request storage and payload fingerprint.
8. Add concurrency tokens and database constraints.
9. Add PostgreSQL persistence/constraint tests.
10. Add CreditNote, WriteOff, DocumentOffset and finance-provider receivable/disbursement foundations required by the canonical contracts.

No EF migration may be created or run without separate approval.

### P0.2-C – Financial Services

Implemented after explicit approval on 02/12/2026 and stopped at the P0.2-C checkpoint. See `docs/IMPLEMENTATION_STATUS.md` for the verified scope and remaining gates.

Planned work:

1. Build PaymentService and PaymentAllocationService.
2. Build FinancialPostingService and RevenueRecognitionService.
3. Build refund/reversal, period protection and internal transfer services.
4. Implement idempotency and PostgreSQL lock ordering.
5. Add concurrency, atomic rollback and unknown-outcome tests.

Exit criteria:

- Payment, allocation and ledger are atomic.
- Posted financial records cannot be edited/deleted.
- Concurrent collection/refund tests pass.
- Scheduled payments never affect balances.
- Cross-company links are blocked.
- TC01, TC04, TC05, TC12–TC18, TC24, TC25, TC29–TC31 and TC36 pass.

## Phase P0.3 – Cutover protection and reconciliation

Status on 05/12/2026: additive migration, isolated rehearsal, production backfill, final frozen reconciliation and the approved production writer cutover are complete. Production uses `ReadMode=FinancialCoreOnly` and `WriteMode=FinancialCore`.

Completed in P0.3-A:

- Add legacy data quality classifications.
- Build dry-run migration and reconciliation reports.
- Implement dual-read.
- Block old financial writes.
- Validate unsafe read/write/cutover configuration at startup.
- Detect opening-balance double-count risk and exclude `Unverified` ledger rows from operational balances.

Completed after P0.3-A:

- Created/reviewed the additive EF migration and rehearsed it on a production-data copy.
- Approved zero OpeningBalance and 01/12/2026 ledger/cutover baseline for every financial account.
- Backfilled only verified transactions, persisted approved exclusions and proved idempotent reapply.
- Applied the additive migration/backfill on production with a fresh backup and reached zero blockers.
- Implemented and locally verified the single Financial Core writer adapter without enabling it in production.
- Deployed the reviewed writer-integration release under Legacy mode and passed API/Web/Recovery smoke tests.
- Froze Legacy writes and completed the final incremental backfill/reconciliation through `2026-12-05T07:45:18Z` with zero blockers, zero stale graphs after apply and zero account differences.

Completed cutover controls:

- The production writer switch and Administrator/Manager `finance.payments.post` grants were explicitly approved.
- Production is configured as `Enabled=true`, `ReadMode=FinancialCoreOnly`, `WriteMode=FinancialCore`.
- Controlled sale, repair, purchase and replay smoke tests passed.
- An incompatible Legacy writer must never be reactivated after the first canonical writer transaction.

Exit criteria:

- No opening balance double count.
- Legacy unverified rows do not alter operational balance or create new debt.
- New posted transactions survive application rollback.
- Reconciliation totals are approved.

Operational procedure: `docs/P03_RECONCILIATION_CUTOVER_RUNBOOK.md`.

## Phase P1.1 – Sales workflow

Core checkpoint implemented locally on 05/12/2026:

- Draft, Confirmed, Awaiting Delivery, Delivered, Cancelled, Returned.
- Deposit, partial payment, pay later and customer credit.
- Product/serial reservation.
- Delivery inventory posting.
- Revenue at delivery.
- Debt collection.
- Safe cancellation before delivery when no receipt/revenue exists, including reservation and pending-schedule release.

Deferred extension:

- Delivered return, credit note and refund separation.
- Old-for-new settlement.

## Phase P1.2 – Repair workflow

Core checkpoint implemented locally on 05/12/2026:

- Per-device workflow.
- Technician per device.
- Customer approval after diagnosis/quotation.
- completed_at KPI.
- Per-device delivery and revenue.
- Collect-and-handover.

Deferred extension:

- Quote version history.
- Repair-part inventory usage.
- Partial device delivery.
- Dedicated per-device print when one invoice contains multiple devices.

## Phase P1.3 – Payment collection and receivables

Core checkpoint implemented locally on 05/12/2026:

- Financial Core payment history and document balances in sale/repair details.
- Deposit and multi-payment collection independently from business status.
- Collect-and-deliver and collect-and-return actions.
- Delivery with debt permission, due date and approval reason.
- Outstanding, overdue, upcoming and no-due filters.
- Quick collection entry from the sales/repair list.
- Idempotency and concurrent over-allocation protection.

Deferred extension:

- Receivable reminder automation and customer statements.
- Partial return/refund allocation and write-off management UI. Full delivered-sale return with credit note and refund is completed in P1.1.
- Receivable aging dashboard drill-down belongs to P2.

## Phase P1.4 – Trade-in, purchasing and daily closing

- Trade-in approval, payable, payments and inventory admission.
- Trade-in allocations.
- Purchase payments through Payment Service.
- Supplier payable.
- Daily cash closing UI.
- Difference reason and approval.
- Period reopen history.
- Basic bank reconciliation.

## Phase P2 – Reporting and UX

- Revenue, actual cashflow, account balance and receivable aging.
- Repair KPI and device aging.
- Drill-down to source documents.
- QR/barcode for repair lookup.
- Inventory and reservation UI.
- Financial account and ledger UI.

## Phase P3 – Optimization

- Automated reconciliation.
- Object storage and retention automation.
- Background workers/outbox.
- Anomaly alerts.
- Cashflow forecasting.

## Safe implementation order

1. Approve decisions and contracts.
2. Add tests for invariants before implementation.
3. Add schema without changing current writes.
4. Implement Financial Core behind feature flags.
5. Run integration tests.
6. Build migration dry-run and reconciliation.
7. Rehearse on a production copy.
8. Enable new writes for a test company or controlled window.
9. Reconcile.
10. Cut over one company at a time if multi-company data requires it.
11. Enable new reports.
12. Retire legacy writes only after the stabilization period.

## Migration operating model

- Single new financial write path after cutover.
- Dual-read during transition.
- No long-term dual-write for financial postings.
- Existing APIs may remain as adapters to the new services.
- New application versions must be backward-readable during rollout.
- An old application version that cannot preserve new posted transactions is not a valid rollback target.

## Required review gates

### Gate A – Business approval

- Revenue dates.
- Debt delivery permissions.
- Opening balances.
- Branch/company model.
- Trade-in inventory admission.
- Finance-provider fee treatment.
- Partial refund policy.
- Period closing/reopening authority.

### Gate B – Architecture approval

- ERD.
- Database constraints.
- Lock ordering.
- Idempotency storage.
- Cutover model.
- Report attribution rules.

### Gate C – Migration approval

- Backup evidence.
- Dry-run report.
- Reconciliation.
- Rollback compatibility.
- Production maintenance plan.

## Required documentation during implementation

- docs/business/SALES_WORKFLOW.md.
- docs/business/REPAIR_WORKFLOW.md.
- docs/business/PAYMENT_RULES.md.
- docs/business/FINANCIAL_LEDGER.md.
- docs/architecture/DATABASE_DESIGN.md.
- docs/architecture/INTEGRATION_PLAN.md.
- docs/testing/BUSINESS_TEST_CASES.md.

## Definition of done

Financial work is done only when:

- The approved invariant tests pass.
- PostgreSQL concurrency tests pass.
- Migration reconciliation passes.
- UI and API show the same financial truth.
- Print operations are side-effect free.
- Audit history is complete.
- No cross-company link is possible.
- Production rollout and rollback procedures are rehearsed.
