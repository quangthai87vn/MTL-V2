# MTL.V2 Agent Guidance

## Purpose

This repository contains a live, incrementally developed internal ERP/POS system. It is not a greenfield project.

Before changing sales, repair, purchasing, trade-in, payment, inventory, reporting, customer, or financial behavior, read:

- docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS_V2.md
- docs/FINANCIAL_CORE_CONTRACTS.md
- docs/IMPLEMENTATION_PLAN.md
- docs/IMPLEMENTATION_STATUS.md
- docs/business/SALES_WORKFLOW.md when available
- docs/business/REPAIR_WORKFLOW.md when available
- docs/business/PAYMENT_RULES.md when available
- docs/business/FINANCIAL_LEDGER.md when available
- docs/testing/BUSINESS_TEST_CASES.md when available

If these documents disagree with the current source, stop and report the conflict. Do not silently choose a financial interpretation.

For P0.2 Financial Core enum, formula, API, transaction and effective-date contracts, `docs/FINANCIAL_CORE_CONTRACTS.md` is canonical. Business policies still marked pending or deferred in that document must not be hard-coded before user confirmation.

## Current authorization gate

- P0.1 documentation and design work is complete.
- P0.2-A Foundation and Test-first was explicitly approved by the user on 01/12/2026.
- P0.2-B Domain/Persistence was approved and P0.2-C Financial Services was explicitly authorized on 02/12/2026.
- P0.2-C is implemented and approved on `codex/p02a-financial-foundation`.
- P0.3-A reconciliation/cutover source foundation is implemented under the approval dated 02/12/2026.
- On 02/12/2026 the user separately approved an additive EF migration draft, migration/backfill rehearsal on an isolated production-data copy, evidence-based account opening balances/cutover timestamps and generation of the final zero-blocker reconciliation report.
- Keep the FinancialCore feature flag disabled by default outside the isolated rehearsal environment and do not switch the production writer.
- On 03/12/2026 the user authorized committing and publishing the approved P0.2/P0.3 foundation plus the default-locked Recovery Center to GitHub `main` for a production application update.
- On 03/12/2026 the user separately approved the production additive migration and evidence-gated P0.3 backfill. Execution must use the approved manifest, a fresh verified backup, a zero-blocker dry-run and the exact source fingerprint inside a Serializable transaction.
- Production writer cutover remains unauthorized and requires a new explicit approval after the production reconciliation report independently reaches zero blockers.
- Do not combine the approved migration/backfill with a Financial Core writer switch. The Recovery Agent must remain compatible with the current database and no non-P03 canonical writer record may exist before backfill.

See docs/IMPLEMENTATION_STATUS.md for the current gate.

## Architecture constraints

- Keep the modular monolith.
- Keep ASP.NET Core, EF Core, PostgreSQL, React, TypeScript and Docker Compose.
- Do not rebuild the system or introduce microservices for this upgrade.
- Add an MTL.Application project or an equivalent Application Service Layer that respects the existing project dependency direction.
- Keep SalesInvoice and RepairOrder unless an approved design explicitly changes them.
- Reuse and extend PaymentAccount as the Financial Account source; do not create a duplicate bank-account catalog.
- Use an operational financial subledger. Do not introduce a full General Ledger or Chart of Accounts unless separately approved.
- Prefer additive migrations, feature flags, adapters and backward-compatible API changes.

## Financial invariants

These rules are mandatory:

1. Order value, business status, revenue, payment allocation and cash movement are separate concepts.
2. Creating an invoice, repair receipt, trade-in receipt or purchase invoice does not by itself create a payment.
3. Completing a repair or printing a bill does not create a payment, ledger entry or delivery event.
4. Scheduled or expected payments are not actual payments and must not increase PaidAmount, allocated amount or account balance.
5. Posted financial transactions are immutable. Correct them with reversal, refund, credit note, write-off or approved adjustment as appropriate.
6. Payment, allocations and ledger posting must commit atomically.
7. Payment status is derived from valid posted allocations and refunds. It is not a freely editable field.
8. Total valid allocations must not exceed the allocatable payment balance.
9. Total refunds must not exceed the refundable balance.
10. A transfer creates one decrease entry and one increase entry in the same transaction group and does not create revenue.
11. Revenue is not derived from cash receipt date.
12. Sales inventory is posted when delivery occurs, not merely when the invoice is created.
13. A reservation reduces available-to-sell, not physical stock.
14. Printing or reprinting never changes revenue, payment, debt, stock or ledger state.
15. Legacy financial data must not be treated as verified merely because it was previously backfilled as cash.
16. Legacy unverified data must not automatically become new receivables.
17. Opening balance and pre-cutover history must never be counted twice.
18. Every financial relationship must remain inside one CompanyId. Enforce this in application logic and database constraints where feasible.
19. Do not link records across companies even if EF query filters would hide the mismatch.
20. Do not use floating-point types for money.

## Definitions

- Payment amount: the immutable gross amount of a posted receipt or disbursement.
- Allocated amount: sum of valid, non-reversed allocations.
- Unallocated amount: payment amount minus allocated and otherwise consumed balance.
- Refunded amount: sum of valid posted refunds.
- Outstanding amount: valid document obligation minus valid allocations, offsets and credit notes, adjusted for reversals.
- Customer credit: verified customer funds not currently allocated to an obligation.
- Supplier payable: verified obligation to a supplier not yet settled.
- Opening balance: approved account balance at LedgerStartAt or CutoverAt.
- Account balance: opening balance plus posted ledger entries included by the cutover rule.
- Actual inflow/outflow: posted ledger entries by effective transaction date.
- Revenue amount: sum of valid revenue events, independent of payment timing.

PaidAmount may remain temporarily for backward compatibility, but it must not be an independent source of truth.

## Required financial classification

Keep these dimensions separate:

- Business source: Sale, Repair, Purchase, TradeIn, Other.
- Payment purpose: Deposit, ImmediatePayment, DebtCollection, Refund, Other.
- Payment method: Cash, BankTransfer, Other.
- Financial account: the actual cash drawer, bank account, wallet or other account holding money.

Reports may attribute one payment across multiple business sources through allocations, but total cashflow must count the payment only once.

## Workflow rules

### Sales

- Support draft, confirmation, awaiting delivery, delivery, cancellation and return.
- Delivery posts inventory and management revenue according to the approved policy.
- Deposits may increase cash before delivery but do not create revenue.
- Delivery with debt requires permission, due date and audit reason.

### Repair

- A repair invoice may contain multiple RepairOrder records.
- Track status, technician, completion and delivery per device.
- Delivering one device must not mark all devices delivered.
- Support partial delivery, per-device bill, per-device revenue event and appropriate payment allocation.
- Repair completion records KPI value at completed_at; management revenue is recognized at device delivery under the conditionally approved policy.

### Trade-in

- Creating a receipt does not create a disbursement.
- Support inspect, approve purchase, pay now, pay later, multiple payments, payable, inventory admission, cancellation and reversal.
- Use explicit PaymentTradeInAllocation or an equally referential design.

### Trade-in offset

- Old-for-new settlement is not fake cash.
- Record the sales obligation, trade-in payable/value and an explicit settlement/offset.
- Cashflow contains only the actual cash difference.

### Installment finance provider

- Separate customer deposit, finance-provider receivable, expected disbursement, actual disbursement, fee and withheld amount.
- Scheduled disbursement is not payment.
- Support partial disbursement and reconciliation.

### Inventory

- Reservation may be product-level or serial-level.
- Release reservation on cancellation.
- Repair parts leave inventory when actually used.
- Return unused repair parts.
- Snapshot cost at the valid posting event.
- Do not create duplicate stock movements.
- Reconcile StockQuantity with StockMovement.

## Concurrency and idempotency

- Financial commands require an idempotency key.
- Persist a request payload fingerprint with the key.
- Reusing a key with a different payload must fail.
- Acquire locks in a deterministic order: Company/financial period, financial accounts by ID, payments by ID, documents by ID, inventory products/serials by ID.
- Recheck balances and outstanding amounts inside the transaction.
- Retry only safe transient failures. A retry must reuse the same idempotency key.
- Add optimistic concurrency tokens to mutable aggregates.
- Test concurrent payment, allocation, refund and reservation against PostgreSQL, not only EF InMemory.

## Migration and cutover

- Use one new financial write path after cutover.
- Dual-read is allowed during migration.
- `FinancialCore.ReadMode` transitions only in this order: `LegacyOnly` -> `DualCompare` -> `FinancialCoreOnly`.
- `FinancialCore.WriteMode` remains `Legacy` until reconciliation is approved, then changes once to `FinancialCore`; never use dual-write for posted money.
- A Financial Core writer requires an explicit cutover timestamp and reconciliation approval reference. Unsafe option combinations must fail application startup.
- Legacy sales and purchase mutation endpoints must return a conflict after cutover instead of writing, deleting or rebuilding legacy payment rows.
- A reconciliation report is read-only. Generating or printing it must not create Payment, Allocation, LedgerEntry, Schedule or opening-balance data.
- Legacy scheduled rows are candidates for `PaymentSchedule`, never Payment or LedgerEntry.
- Legacy rows missing a valid financial account are `NeedsReview` and excluded from operational balances until explicitly verified.
- Do not continue or restore the old financial write path after Financial Core has accepted posted transactions.
- Roll back application versions only if they can read and preserve all new posted transactions.
- Use additive schema changes and migration batch IDs.
- Define LedgerStartAt or CutoverAt for every Financial Account.
- If opening balance is used at cutover, pre-cutover history is informational and excluded from operational balance.
- Never fabricate an opening balance.
- A management-directed opening policy must be labeled as such and must not be described as independently verified bank or cash evidence. P0.3 uses an approved 0 VND opening policy at 01/12/2026 on the isolated rehearsal copy.
- Never reset or delete the production database.

## Audit and security

- Financial backdate, refund, reversal, credit note, write-off, period reopen and adjustment require reason and permission.
- Preserve original transactions.
- Audit actor, approver, effective time, entered time, posted time, correlation ID and request fingerprint.
- Do not expose or log CCCD images or identifiers unnecessarily.
- Respect data retention and access rules for identity images.

## Testing gates

- TC01 through TC36 in docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS_V2.md are mandatory acceptance scenarios.
- Add PostgreSQL integration tests for financial constraints and concurrency.
- Add migration dry-run and reconciliation reports before production migration approval.
- A cutover-readiness report must have no blockers, no account discrepancy above tolerance, no opening-balance double-count risk and no unverified legacy row affecting operational totals.
- Do not declare financial work complete based only on UI behavior or unit tests.

## Repository safety

- Preserve unrelated user changes.
- Do not reset the database.
- Do not delete migration history.
- Do not overwrite WooCommerce integration data.
- Do not hard-code bank accounts, account balances or production identifiers.
- Do not run production deployment or migration commands unless explicitly requested and approved.
