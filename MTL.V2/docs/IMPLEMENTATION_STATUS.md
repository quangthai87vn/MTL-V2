# MTL.V2 Business and Financial Upgrade – Implementation Status

## Current phase

### 07/12/2026 – Hóa đơn, báo cáo và Marketing AI

- Hóa đơn hiển thị thông tin khách, máy và loại dịch vụ, trạng thái, ngày sửa xong và nhận máy. Có thể tra cứu hóa đơn từ báo cáo.
- Báo cáo gồm Tổng quan, Bán hàng, Sửa chữa, Tài chính, Kho hàng, Nhân viên, Khách hàng, Đối soát. Phân biệt doanh thu theo bàn giao với tiền thu thực tế. Lãi gộp chỉ tính trên phần xác định được giá vốn. Kiểm quỹ chưa lưu biên bản. Tài chính và Đối soát giới hạn cho Administrator.
- Marketing lưu chiến dịch, lịch ngày/tuần/tháng, ý tưởng, kịch bản và bài đăng. Có nhập JSON chống trùng và nhật ký. Máy thử có Ollama và Video Studio. Xem [kế hoạch và hướng dẫn](KE-HOACH-MARKETING-AI.md).
- Chưa tự động đăng mạng xã hội hoặc quy doanh thu về chiến dịch. Video chờ người duyệt, kể cả khi đạt kiểm tra kỹ thuật.

### 06/12/2026 – Sales and repair release scope

- The shared desktop editor uses a 20/80 layout. Customer lookup accepts digits. Purchase history opens within the editor. Repair notes group services by device, for example “Dịch vụ vệ sinh + thay phím cho Dell 5620”.
- Direct sales and repairs use three collection choices. A partial receipt on delivery is a partial payment. Before delivery the intermediate option records a deposit. For installment sales select the provider, receiving bank account and due date. Expected proceeds remain separate from cash received.
- Print the whole ticket from the list or editor header on A4 or 80 mm paper. Use the repair timeline for progress notes and handover.
- For a declined repair, use the stop workflow, review any fee and refund, then record handover. Preserve financial history. A zero-value gift can coexist with a monetary promotion.
- No new schema migration. Deploy matching API and Web images by commit after backup. Verify health and both editors. For rollback, pin both images to the previous compatible SHA and review any intervening transactions.

P1 core workflow rollout – Sales, repair, payment collection and receivable UI are deployed on production on top of the Financial Core contract. Both additive P1 migrations, immutable application images and post-deployment UI/API checks completed successfully on 05/12/2026.

## Authorization

| Work item | Status |
|---|---|
| Read-only repository analysis | Completed |
| Independent architecture review | Completed with conditional approval |
| Revision 2 design documentation | Completed in P0.1 |
| AGENTS.md guidance | Completed in P0.1 |
| Implementation plan | Completed in P0.1 |
| P0.2-A consistency review and canonical contracts | Completed and approved 01/12/2026 |
| P0.2-A Application foundation and invariant tests | Completed and approved; feature flag remains off |
| P0.2-B Domain/Persistence | Completed and approved |
| P0.2-C Financial Services | Completed and approved |
| P0.3 reconciliation/cutover | Completed through production Financial Core writer cutover and controlled smoke tests |
| P1 sales/repair/payment/receivable core workflow | Completed and deployed to production on 05/12/2026 |
| Database migration creation | Approved; additive draft created and reviewed |
| Database migration execution | P0 Financial Core foundation and additive P1 sales/repair migrations are present on production |
| Production application deployment | API/Web/Recovery Agent run immutable P1 merge SHA `b31e0980f631258205e02be70860345ca2498ee1` |

## Approved architecture decisions

- Keep the modular monolith and current stack.
- Do not rebuild the system.
- Use one centralized Payment Service.
- Use explicit allocation tables with real foreign keys.
- Extend PaymentAccount into Financial Account.
- Use an operational financial subledger.
- Do not implement a full General Ledger/Chart of Accounts in the current scope.
- Include RevenueEvents in P0 design.
- Add an Application Service Layer.
- Keep SalesInvoice and RepairOrder.
- Process payment, allocation and ledger atomically.
- Never directly edit/delete posted financial transactions.
- Do not infer legacy financial facts.
- Use additive migrations and backward compatibility.

## Approved P0.2-B business-policy package

The user approved the Independent Software Architect's recommended package on 01/12/2026:

- Sales management revenue at delivery.
- Repair management revenue at device delivery.
- Repair completion KPI at completed_at.
- Cashflow at actual receipt/disbursement date.
- Deposits increase cash but not revenue.
- Support prepayment, partial payment, pay later and multiple payments.
- Delivery with debt requires permission, due date and audit reason.
- Excess customer funds become customer credit and are allocated manually, not automatically.
- Partial refunds may occur multiple times within refundable balance.
- Sales stock posts at delivery.
- Reservations reduce available-to-sell only.
- Scheduled payments do not affect PaidAmount or ledger.
- Trade-in inventory admission requires approved purchase and physical receipt.
- Finance-provider withheld fee is tracked separately as an expense and does not reduce management revenue or create fake cashflow.
- Payment repair detail is attribution below the sales allocation and is not counted as a second settlement.
- CompanyId is the P0.2 tenant boundary; BranchId is deferred.
- Refund, reversal, credit note, write-off and period reopen require permission/reason/approval as applicable.
- Actual opening balances and cutover dates are deferred to P0.3 reconciliation and must not be inferred.

## Design additions required by independent review

- Daily cash closing and financial period protection.
- PaymentTradeInAllocation.
- Old-for-new settlement/offset without fake cash.
- Finance-provider receivable and fee handling.
- Multi-device repair lifecycle and partial delivery.
- Repair-parts inventory rules.
- Opening balance and account-specific cutover.
- Legacy payment/debt classification.
- Database-level multi-company protection.
- Refund, reversal, credit note, return and write-off separation.
- Specific PostgreSQL concurrency and lock-order strategy.
- Idempotency payload fingerprint.
- Single financial write path after cutover.
- TC21–TC36.

## Repository changes in P0.1

Documentation only:

- docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS.md.
- docs/MTL_V2_BUSINESS_UPGRADE_ANALYSIS_V2.md.
- AGENTS.md.
- docs/IMPLEMENTATION_PLAN.md.
- docs/IMPLEMENTATION_STATUS.md.

At the P0.1 checkpoint no source code, entity, API behavior, migration or database change was authorized. P0.2-A and P0.2-B were later completed and approved. On 02/12/2026 the user explicitly authorized P0.2-C Financial Services while keeping migration creation/execution, writer cutover and production deployment outside scope.

## Remaining/deferred user decisions

- Branch model and future BranchId boundary.
- Concrete role assignments and approval thresholds for delivery with debt, refund, credit note, write-off and period reopen.
- Reservation expiry.
- CCCD image retention and access.
- Cancellation/return/refund policy for delivered sales and already-paid documents.
- Whether repair quotation versioning, repair-part stock consumption and per-device partial delivery enter the next P1 extension or a later release.

## P0.2-A checkpoint

Completed:

- Created `docs/FINANCIAL_CORE_CONTRACTS.md` as the canonical P0.2 contract.
- Normalized payment/refund/reversal statuses, formulas, routes, DTO rules, party foreign keys, period locking, idempotency lifecycle, finance-provider settlement and historical effective dates.
- Added `MTL.Application` with Financial Core options, error codes, transaction/lock interfaces and pure invariant calculations.
- Added `MTL.Application.Tests` with invariant and feature-flag tests.
- Added granular financial permission constants.
- Bound the `FinancialCore` options section in the API; default remains `Enabled: false`.
- Added PostgreSQL test safety infrastructure, an isolated PostgreSQL 18 compose file and a connectivity smoke test.
- Updated the API Dockerfile for the new project reference.
- Did not add entities, persistence configuration, services, controllers, migrations or a new financial writer.

Actual verification:

- Host `dotnet build`: blocked because only .NET SDK 9.0.x is installed while `global.json` requires 10.0.100.
- Dockerized .NET 10 build: passed, 0 warnings and 0 errors.
- Dockerized solution tests: 24 passed, 1 skipped. The skipped test was the PostgreSQL connectivity test when no connection variable was supplied.
- PostgreSQL 18 connectivity smoke test with the isolated test container: 1 passed.
- API Docker image build/publish check: passed; the temporary verification image was removed afterward.
- Frontend production build: passed.
- Frontend lint: passed with one pre-existing warning in `EmployeesPage.tsx`.
- `dotnet format --verify-no-changes` scoped to P0.2-A files: passed.
- Full-solution format verification: blocked by pre-existing whitespace/import and migration encoding findings in unrelated files; they were not modified in this checkpoint.

Known test limitation:

- Several pre-existing infrastructure tests return early when `MTL_TEST_CONNECTION_STRING` is absent and are therefore reported as passed without exercising PostgreSQL. New Financial Core PostgreSQL tests must use `PostgresFact`/the explicit test environment and must not silently return.
- P0.2-B now adds database-shape and constraint tests. Financial concurrency, allocation, refund, period-close and atomic rollback tests still require the P0.2-C service transaction boundaries.

Remaining blockers/decisions:

- Opening balances and CutoverAt values are not supplied and remain intentionally deferred.
- The separate P0.2-C approval was granted on 02/12/2026 and the result is recorded below.
- No EF migration may be created or run without separate approval.

## P0.2-B checkpoint

Completed:

- Extended the existing `PaymentAccount` as the Financial Account source with account type, currency, optional opening/cutover metadata and optimistic concurrency.
- Added domain foundations for Payment, explicit sales/purchase/trade-in allocations, repair allocation attribution, schedules and refunds.
- Added FinancialLedgerEntry, InternalTransfer, RevenueEvent, FinancialPeriod, DailyCashClosing and IdempotencyRequest.
- Added CreditNote, WriteOff, DocumentOffset, FinanceReceivable and FinanceDisbursement foundations required by the canonical contracts.
- Added EF Core configuration for `numeric(18,2)` money, enum storage, indexes, unique constraints, check constraints and concurrency tokens.
- Added composite foreign keys carrying CompanyId so financial relationships cannot cross tenants at database level.
- Added same-invoice constraints for repair attribution and RevenueEvent-to-RepairOrder relationships.
- Added PostgreSQL tests for physical schema creation, cross-company rejection, duplicate idempotency rejection and positive payment amounts.
- Preserved the existing writer and kept `FinancialCore.Enabled` defaulted to false.
- Did not create or execute an EF migration and did not change production data.

Technical decisions:

- Existing `PaymentAccount` is reused; no duplicate financial-account catalog was introduced.
- Repair payments settle the SalesInvoice. `PaymentRepairAllocationDetail` only attributes part of that allocation to a RepairOrder and carries SalesInvoiceId to enforce the same invoice.
- Every new financial aggregate has the existing soft-delete/audit fields for compatibility, while immutable Posted behavior remains a P0.2-C service responsibility.
- OpeningBalance/LedgerStartAt/CutoverAt remain nullable until P0.3 reconciliation.
- Database check constraints protect structural invariants; allocation/refund balance formulas and lock ordering remain service-level work in P0.2-C.

Actual verification:

- Dockerized .NET 10 solution build: passed, 0 warnings and 0 errors.
- Dockerized full solution tests without a PostgreSQL connection: 27 passed, 2 explicitly skipped (the connectivity smoke test and the financial PostgreSQL test).
- Financial EF model tests without PostgreSQL: 3 passed; the PostgreSQL test was explicitly skipped because no test connection was supplied.
- Financial PostgreSQL 18 constraint suite against the disposable tmpfs database: 4 passed, 0 skipped.
- `dotnet format --verify-no-changes` scoped to the P0.2-B code/test files: passed.
- API Docker image build/publish check with the P0.2-B domain/persistence model: passed; the temporary image was removed.
- The PostgreSQL container and volumes were removed after the test.
- No migration file was generated or changed.

Not run/not yet applicable:

- Payment/allocation/ledger service tests were deferred from P0.2-B and are now covered by the P0.2-C checkpoint below.
- Migration dry-run, rollback rehearsal and legacy reconciliation require separate P0.3/migration approval.
- Production deployment and production database checks were not run.

Risks assigned to P0.2-C and disposition:

- Posted mutation/delete risk is addressed by the persistence immutability guard and PostgreSQL tests.
- Aggregate allocation/refund limits are rechecked under transaction locks and covered by sequential/concurrent tests.
- Period/account consistency is enforced by advisory and row locks plus close/reopen tests.
- Existing SalesPayment/PurchasePayment writers intentionally remain active; switching them still requires P0.3/cutover approval.

## P0.2-C checkpoint

Completed:

- Added application contracts for posting payments, later allocations, refunds, reversals, internal transfers, revenue events and financial-period close/reopen operations.
- Added one transaction boundary that validates the default-off feature flag and authenticated tenant/actor, stores payload fingerprints, serializes commands by idempotency key and replays committed responses safely.
- Added PostgreSQL advisory/row lock ordering for periods, financial accounts, payments, business documents and inventory resources.
- Added centralized Payment, Allocation and Ledger posting services with atomic document-balance checks.
- Added partial-refund and full-reversal services; corrections create linked counter-transactions instead of mutating monetary facts.
- Added balanced internal transfers, revenue recognition/adjustment/reversal and account/company period protection with daily cash closing.
- Added a persistence guard that blocks direct edit/delete of Posted financial records while allowing only approved lifecycle projections used by refund/reversal services.
- Registered Financial Services in dependency injection without adding controllers, switching the existing writer or enabling `FinancialCore` by default.
- Preserved `FinancialCore.Enabled: false`, the current legacy writers and all P0.3 opening/cutover fields as unverified/null.
- Did not create or execute an EF migration and did not change production data.

PostgreSQL verification:

- Financial PostgreSQL suite: 16 passed, 0 failed, 0 skipped.
- Service scenarios cover atomic payment/allocation/ledger posting, committed-request replay, fingerprint conflict, grouped over-allocation rollback, direct Posted mutation/delete rejection, partial/full refund, concurrent refund, full reversal, later allocation without a second cash entry, balanced transfer/reversal, revenue recognition/reversal without cashflow, closed-period rejection/reopen, concurrent collection and scheduled-payment isolation.
- Schema scenarios continue to cover exact money precision, tenant-scoped foreign keys, same-invoice repair attribution, idempotency uniqueness, cross-company rejection and positive-amount constraints.
- Dockerized .NET 10 solution build: passed with 0 warnings and 0 errors.
- API Docker image build/publish verification for the P0.2-C service graph: passed; no container was deployed.
- Full solution tests without an external PostgreSQL connection: 27 passed and 14 explicitly skipped; the skipped tests are the isolated PostgreSQL connectivity/financial tests and are executed separately above.
- Scoped `dotnet format --verify-no-changes`: passed.

Safety boundaries retained:

- No Financial Core API/controller or adapter has been exposed to the current sales/repair writers.
- No legacy writer has been switched, disabled or dual-written.
- No migration, historical backfill, opening balance, cutover date or production deployment was created or executed.
- Replay-after-commit is covered as the unknown-response recovery path; destructive network-fault injection remains a later resilience test.

## P0.3-A reconciliation/cutover source checkpoint

Authorization:

- On 02/12/2026 the user approved P0.3 reconciliation/cutover.
- No separate permission was given to create/run an EF migration, backfill real data, set real opening balances, deploy or enable the production writer. Those operations remain excluded.

Completed:

- Added safe read/write modes: `LegacyOnly`, `DualCompare`, `FinancialCoreOnly` and `Legacy`/`FinancialCore` writer selection.
- Added startup validation that rejects dual/core modes while disabled, rejects Core-only reads with the legacy writer and rejects a Core writer without cutover timestamp plus approval reference.
- Added dual-read services for sales invoices, purchase invoices and financial accounts. `DualCompare` keeps legacy as the selected value while exposing Core totals and discrepancies.
- Added account-balance cutover rules: explicit opening balance plus only `Posted + Verified` non-opening ledger entries from LedgerStartAt/CutoverAt.
- Added detection of a duplicated opening balance represented both on `PaymentAccount` and by an OpeningBalance ledger entry.
- Added a read-only reconciliation report with account readiness, legacy candidate summary, schedule parity, review rows and explicit cutover blockers.
- Classified legacy rows as Verified, Scheduled, NeedsReview or Invalid. Scheduled rows never become cash; rows without a valid Financial Account remain excluded from operational balances.
- Added read-only endpoints under `/api/financial-reconciliation`, protected by `finance.read` and `finance.cutover.manage`.
- Added a legacy writer guard to Sales and Purchases create/payment/update/delete paths. Defaults continue current behavior; after configured cutover or Core writer selection, the old mutation path returns HTTP 409.
- Kept `FinancialCore.Enabled=false`, `ReadMode=LegacyOnly` and `WriteMode=Legacy` as code defaults.
- Added `docs/P03_RECONCILIATION_CUTOVER_RUNBOOK.md`.

Verification:

- Dockerized .NET 10 solution build: passed, 0 warnings and 0 errors.
- Unit/non-PostgreSQL suite: 31 passed, 0 failed.
- Financial PostgreSQL regression suite: 22 passed, 0 failed, including the two new P0.3 tests.
- Scoped `dotnet format` completed for all P0.3 source and test files.
- API Docker image build/publish verification passed; the temporary image was removed and nothing was deployed.
- New PostgreSQL coverage proves scheduled rows are excluded from actual receipts, `Unverified` ledger entries are excluded from balance, dual-read parity is calculated, NeedsReview rows block cutover and duplicated opening balances are detected without being added twice.
- The PostgreSQL test was run in the isolated `mtl-p03` Docker network/database; no application or production container was modified.
- No file under `Persistence/Migrations` was created or changed.

P0.3 gates recorded at the P0.3-A checkpoint (resolved in P0.3-B unless noted):

- Additive migration review and isolated-copy execution: completed.
- Dry-run and idempotent backfill on the isolated production-data copy: completed.
- Per-account OpeningBalance, LedgerStartAt/CutoverAt and references: completed under documented management zero-opening directive.
- NeedsReview/Invalid resolution and explicit exclusion list: completed.
- Final zero-blocker rehearsal report: completed.
- Actual production migration/backfill: separately approved and completed in P0.3-C; writer switch still requires separate approval.

## Next gate

Historical P0.3-A gate: separate approval was required before enabling the Financial Core writer. That gate was resolved in P0.3-F on 05/12/2026 after a new frozen incremental pass; production must now retain the Financial Core writer and must not return to Legacy mode.

## P0.3-C production backfill checkpoint

Completed on 03/12/2026:

- Production source was pinned to commit `d1bbb18fd9c2422ff8b3c69bde2d64b7e400bfd2`; CI run `47068608476` passed.
- Latest production migration remained `20261202051944_AddFinancialCoreFoundation`.
- Production dry-run used immutable `AsOfUtc=2026-12-03T08:36:35Z` and fingerprint `BBDB956B673E545DE76CF31125680A97A0E1AEF727915875779E37E09FFBE715`.
- Dry-run classified 8,095 verified rows totaling 42,015,630,400 VND, three approved exclusions totaling -7,300,000 VND, zero NeedsReview, zero Invalid and zero plan blockers.
- A fresh PostgreSQL backup was created immediately before apply. The apply ran in a Serializable transaction while API/Web writes were frozen.
- First apply inserted 8,095 Payments, 8,095 allocations, 8,095 FinancialLedgerEntries and 8,098 LegacyFinancialDecisions.
- Idempotent reapply inserted zero additional rows in every backfill table.
- Final reconciliation reached zero blockers and `IsCutoverReady=true`; all seven financial accounts have approved zero opening balances at 01/12/2026.
- Recovery Agent remains healthy and compatible, reports zero non-P03 Financial Core writer records, and remains execution-locked by default.
- Runtime mode remains `ReadMode=DualCompare`, `WriteMode=Legacy`. No writer cutover was performed.
- Detailed evidence is recorded in `docs/reconciliation/P03_PRODUCTION_RECONCILIATION_REPORT.md`.

## P0.3-B additive migration and rehearsal checkpoint

Completed on 02/12/2026:

- Generated additive migration `20261202051944_AddFinancialCoreFoundation` with 19 new tables, Financial Account metadata, same-company foreign keys, indexes and constraints.
- Added `LegacyFinancialDecisions` to persist mapping/exclusion decisions with batch, reason, evidence and approval timestamp.
- Generated an idempotent SQL migration artifact; its Up script has no `DROP` statement.
- Restored a 108.9 MB read-only source dump into isolated PostgreSQL database `mtl_v2_rehearsal` and applied the migration there only.
- Rehearsed migration Down then Up. Before/after legacy totals stayed at 8,065 sales rows / 41,854,270,400 VND and 1 purchase row / 1,130,000 VND.
- Added `tools/MTL.FinancialRehearsal`, which refuses non-test/non-rehearsal database names and requires an explicit isolated-copy confirmation for apply.
- Added deterministic Payment, Allocation, Ledger, Period, Schedule and decision identifiers so retrying one approved batch is idempotent.
- Dry-run classified 8,063 positive candidates totaling 41,862,700,400 VND and three negative rows totaling -7,300,000 VND; no unmapped candidate remains in the proposed plan.
- PostgreSQL integration coverage proves audited mapping/exclusion can produce a zero-blocker report and proves an applied backfill is idempotent.
- Full solution verification against a clean isolated PostgreSQL database passed: 49 tests, 0 failed, 0 skipped; build passed with 0 warnings and 0 errors.
- Hardened PostgreSQL test isolation so all database-dependent test classes run serially and initialize their own test schema/company state.
- Published the conditional rehearsal result in `docs/reconciliation/P03_REHEARSAL_REPORT.md`.
- Confirmed the safety gate by attempting apply with the incomplete real-data manifest: the tool rejected 15 blockers and left all new payment/allocation/ledger/decision tables empty.
- Recorded user approval for the rehearsal boundary, `CASH-MAIN` creation and legacy Sales/Purchase Cash mappings. The follow-up dry-run has 13 remaining evidence blockers, all limited to five opening-balance packages and three negative-row decisions.
- Recorded the later management directive to open all five accounts at 0 VND on 01/12/2026. The next dry-run has only three blockers, corresponding exactly to the three negative legacy rows; no financial rows were written.
- Recorded explicit approval to exclude the three pre-cutover negative rows while preserving legacy source data.
- Final dry-run reached zero plan blockers. First isolated-copy apply inserted 8,063 Payments, 8,063 allocations, 8,063 ledger entries and 8,066 audited decisions.
- Idempotent reapply inserted zero additional rows; final reconciliation has zero blockers and `IsCutoverReady=true`.
- Published `docs/reconciliation/P03_ZERO_BLOCKER_RECONCILIATION_REPORT.md`. Production migration/backfill was later approved on 03/12/2026; writer cutover still requires a separate approval.

Evidence gate outcome:

- Management approved a zero opening for all five accounts at 01/12/2026; this is explicitly documented as policy rather than independent balance verification.
- Cash mapping and all three negative-row exclusions have traceable approval references.
- Isolated-copy apply and idempotent reapply completed with zero blockers; production was unchanged at this historical P0.3-B checkpoint. Production execution is documented separately in P0.3-C.

## P0.3-D Financial Core writer integration checkpoint

Completed locally on 04/12/2026 and review-hardened on 05/12/2026:

- Added a single `IFinancialDocumentPaymentGateway` adapter for Sales and Purchases. When `WriteMode=FinancialCore`, document payments are posted only through Payment Service and atomically create Payment, Allocation, Ledger and idempotency records; no `SalesPayment` or `PurchasePayment` row is written.
- The gateway also owns a transaction when it is called directly with multiple payment drafts, so a later invalid payment rolls back the entire batch instead of leaving an earlier partial receipt or disbursement.
- Extended the Financial command executor to participate in an existing document transaction. Invoice, payment, allocation, ledger and idempotency state now commit or roll back together.
- Kept the Legacy path intact while `WriteMode=Legacy`; no dual-write behavior was introduced.
- Added canonical read projections for sales lists/details/summary/search/filtering, purchase lists/details/summary/filtering and the revenue report.
- Kept pending installment schedules separate from actual settlement and cashflow. Reports expose scheduled values without adding them to collected cash or ledger balance.
- Added an independent `POST /api/purchases/{id}/payments` flow and UI action so later supplier payments do not rebuild a posted purchase invoice.
- Added browser-generated `Idempotency-Key` headers to mutating Web requests. Replaying the same canonical payment request returns the committed result and does not create a second Payment, Allocation or Ledger entry.
- Protected the canonical cash account from the banking catalog. Cash accounts are excluded from bank selectors, cannot be used for bank-transfer postings and cannot be edited/deleted through the legacy banking endpoints.
- Posted canonical payments make document financial history immutable. Existing invoices with posted core settlements reject rebuild/delete; later collection/disbursement must use the dedicated payment operation and future corrections must use refund/reversal/adjustment services.
- Added document-level idempotency for Sales and Purchases create/update commands. A retry with the same key and payload replays the committed document; a changed payload with the same key is rejected.
- Stopped planned/in-progress repair intake from creating fake cash. Repair payment is posted only when the repair is returned, while paid repair records still permit operational status/date/note updates without rebuilding financial rows.
- Allowed prepaid purchases to transition from InProgress to Processed without recreating settlement rows, while preserving the immutable financial shape and protected inventory rules.
- Required an audit reason for every actual backdated payment and exposed the reason in Sales, purchase-invoice and later supplier-payment forms.
- Preserved historical account names after account soft deletion, prevented deleting accounts referenced by canonical rows, and made reversal movements appear on their actual historical dates without changing the original receipt date.
- Added a row lock and guarded balance update to the Legacy supplier-payment path so concurrent requests cannot overpay while the production writer still remains Legacy.
- Included `payments.post` in newly seeded Sales and Warehouse roles. Existing production roles are never changed at startup; an administrator must explicitly grant the permission during the cutover checklist so a later revocation is not silently undone.
- Unified create/update idempotency scopes so replaying an older operational request cannot overwrite a newer status or note. Repair returns now post only the additional receipt, preserve earlier deposits, and store the actual receipt date independently from the invoice date.
- Locked prepaid purchase processing at the database row level, applied corrected receiving quantities/serials before the first inventory posting, and rejected later receiving edits so concurrent requests cannot post stock twice.
- Did not create or change a migration, did not change production configuration and did not switch the production writer.

Verification:

- .NET solution build: passed with 0 warnings and 0 errors.
- Web production build: passed. Vite reported only the existing non-blocking chunk-size advisory.
- Web lint: 0 errors; one pre-existing `EmployeesPage.tsx` hook-dependency warning remains outside this change.
- Full solution tests against isolated PostgreSQL `mtl_v2_gateway_test`: 64 passed, 0 failed, 0 skipped (3 Domain, 7 Application and 54 Infrastructure).
- PostgreSQL integration coverage proves document/payment/ledger atomicity, document and payment replay, backdate-reason enforcement, no cash at repair intake, incremental repair collection on the actual receipt date, paid-repair operational updates, prepaid-purchase receiving fields, concurrent single inventory posting, concurrent Legacy supplier-payment protection, historical soft-deleted account reads, historical reversal reporting, canonical purchase debt reads, canonical sales search/report reads and separation of pending schedules from actual cash.
- Scoped `dotnet format --verify-no-changes` passed for every modified .NET source/test file.

Production gate still required:

1. Completed 05/12/2026: merge, publish and deploy the reviewed release under Legacy mode; API/Web/Recovery smoke tests passed and no canonical writer transaction was created.
2. Completed 05/12/2026: freeze legacy writes, run the final incremental backfill through immutable `AsOfUtc=2026-12-05T07:45:18Z`, and repeat the read-only reconciliation.
3. Completed 05/12/2026: zero blockers, zero unclassified rows, account/document parity, a fresh backup and recovery compatibility were verified.
4. Completed 05/12/2026: granted `finance.payments.post` to Administrator and Manager and configured `Enabled=true`, `ReadMode=FinancialCoreOnly`, `WriteMode=FinancialCore`.
5. Completed 05/12/2026: restarted API/Web and passed controlled sale, repair, purchase and replay smoke tests.
6. Enforced after first Core transaction: any code rollback must preserve Financial Core reads/writes and must not reactivate a legacy writer.

## P0.3-E final incremental reconciliation checkpoint

Completed on production on 05/12/2026 without enabling the Financial Core writer:

- Deployed immutable API/Web/Recovery images from merge SHA `e5bf55d6585ce0fb978e7adc109bb659edb3d61f`; main CI run `47471346874` passed.
- Kept Financial Core environment overrides absent, so runtime remains at the safe defaults `ReadMode=LegacyOnly` and `WriteMode=Legacy`.
- Froze API writes, selected immutable `AsOfUtc=2026-12-05T07:45:18Z`, and ran a production dry-run with source fingerprint `0CAC5DE0E43CE3C8E24BABDCA5AD14F1397C731413C24961152BC40581EE2756`.
- The dry-run classified 8,104 verified rows totaling 42,041,660,400 VND, three approved exclusions totaling -7,300,000 VND, zero NeedsReview, zero Invalid and zero plan blockers.
- Applied the exact approved fingerprint inside a Serializable transaction. Fifteen Payment/Allocation/Ledger/Decision graphs were inserted and six superseded P03 graphs were soft-retired with audit evidence.
- Repeated the read-only run after apply: stale P03 graphs were zero, blockers were zero and `IsCutoverReady=true`.
- All seven accounts have `Difference=0`, no issue and `IsReady=true`; MTL TECHNOLOGY reconciles at 12,290,000 VND and QUỸ TIỀN MẶT at 36,280,000 VND.
- Created the immediate pre-apply backup `backups/postgres/mtl-v2-20261205-074542.dump` (130,705,182 bytes; SHA-256 `07bfc7ecb6fdbbf5a897e3949f1b711c2b6b59b9477107afcaa760d62a8f2d11`).
- API and Web returned healthy after the maintenance window on the immutable release image. Recovery Agent remains execution-locked, reports migration `20261202051944_AddFinancialCoreFoundation`, zero non-P03 canonical writer records and no blocker.
- Detailed evidence is recorded in `docs/reconciliation/P03_FINAL_INCREMENTAL_RECONCILIATION_REPORT.md`.

## P0.3-F Financial Core production writer cutover

Completed on production on 05/12/2026 after explicit approval:

- Merged recovery compatibility fix at `c934e44b0f2858aaed2912ac57e683cf032e756b`; main CI run `47497926355` passed and published immutable images.
- Deployed the new Recovery Agent while API/Web still used Legacy mode. Preflight reported migration `20261202051944_AddFinancialCoreFoundation`, writer count zero, no blocker and target safe release `c269bea7d967d2c75b29618ca4eb8da6a58b1ce2`.
- Froze API writes and selected `CutoverEffectiveAtUtc=2026-12-05T08:16:29Z`.
- Final dry-run fingerprint `2B6087CDF7F66FED29534B7744D43426AEBA487B66BD56793ED0337F1AAC23ED` classified 8,104 verified rows totaling 42,041,660,400 VND, three approved exclusions totaling -7,300,000 VND, zero NeedsReview, zero Invalid, zero stale graph and zero blocker; `IsCutoverReady=true`.
- Created immediate pre-switch backup `backups/postgres/mtl-v2-20261205-081751.dump` (130,721,458 bytes; SHA-256 `9452ce00225c273c2b599fd6d0c7f642f0ece45dc263657e443a46989379071c`).
- Granted exactly one `finance.payments.post` role claim to each of Administrator and Manager.
- Atomically configured `Enabled=true`, `ReadMode=FinancialCoreOnly`, `WriteMode=FinancialCore`, approval reference `USER-APPROVAL-FINANCIAL-CORE-WRITER-20261205` and tolerance `0.01`; pre-cutover environment backup is `.env.pre-financial-core-20261205T082841Z`.
- API/Web started healthy on immutable image `c269bea7d967d2c75b29618ca4eb8da6a58b1ce2`; Recovery Agent remained healthy, execution-locked and compatible on image `c934e44b0f2858aaed2912ac57e683cf032e756b`.
- Controlled smoke sale `HD20261205-001` (`d96a0cfc-c0e5-4967-89e0-5c63a90393be`) and purchase `PN20261205-001` (`ccd487a1-28b4-4fe0-a90e-5fe5192982c4`) each posted exactly one 1 VND allocation and replayed to the original resource with the same idempotency key.
- The two Core payments produced two Posted ledger entries with net cash movement `0.00` VND. Legacy `SalesPayments` and `PurchasePayments` remained zero for both smoke documents.
- Repair smoke `781f7286-d6ee-42c3-bb4f-45696d9c17a7` created no financial allocation and was soft-deleted after verification. The temporary seed-admin password-change bypass was restored.
- Recovery preflight after the first Core writes reports seven canonical writer records, `compatible=true`, no blocker and a safe target that preserves Financial Core data.
- Detailed evidence is recorded in `docs/reconciliation/P03_FINANCIAL_CORE_WRITER_CUTOVER_REPORT.md`.

## P1 sales, repair, payment and receivable core checkpoint

Implemented and deployed on 05/12/2026:

- Added independent sales states `Draft`, `Confirmed`, `AwaitingDelivery`, `Delivered`, `Cancelled` and `Returned`; delivery is the only operation that posts sales stock and management revenue.
- Added product/serial reservations that reduce available-to-sell without changing physical stock, with idempotent confirm, reserve and delivery operations.
- Added full payment, deposit, partial payment and pay-later modes. Actual receipts post through Financial Core; business status, settlement, inventory and revenue remain independent.
- Enforced delivery-with-debt permission, due date and approval reason. Delivery without payment creates no cash or ledger entry.
- Added a per-device repair workflow from `Received` through diagnosis, quotation/customer approval, repair, completion/awaiting pickup and delivery.
- Repair completion records `CompletedAtUtc` but creates no receipt, ledger or revenue event. Repair delivery records `DeliveredAtUtc`, optionally collects payment and recognizes repair revenue exactly once.
- Repair intake now accepts a device before a service/price is known, stores the customer's request, and keeps per-service warranty including `Không BH`.
- Added operational timelines and optimistic concurrency tokens for sales and repair workflows.
- Added Financial Core payment history, later debt collection, overpayment protection and idempotent replay in the document detail UI.
- Added receivable filters for all outstanding, overdue, upcoming and no-due documents plus a quick `Thu tiền / xem công nợ` action.
- Added an idempotent cancellation workflow for unpaid, undelivered sales and repair documents. It releases product/serial reservations, removes pending payment schedules, restores voucher usage and records the cancellation timeline; documents with receipts, delivery, inventory posting or revenue remain blocked pending controlled refund/return handling.
- Hardened generic editing: a delivered/revenue-recognized sale cannot be rebuilt through the normal editor, and a repair intake without a preselected service can still be edited safely.
- Updated the dashboard to read canonical `RevenueEvents`; actual collection reports read Financial Core payment allocations and keep schedules separate from cash.
- Updated the recovery/rehearsal schema allowlist so the already-reviewed P0 foundation and both P1 additive schemas are accepted while unknown later migrations remain blocked.

Production migration and rollout:

- `20261205091803_AddP1SalesWorkflow` adds sales status/timestamps, reservation/history tables and concurrency metadata.
- `20261205093731_AddP1RepairWorkflow` adds repair lifecycle timestamps, technician/concurrency fields and repair status history.
- The idempotent forward SQL from `20261202051944_AddFinancialCoreFoundation` through the P1 repair migration is 359 lines and contains no `DROP`, `TRUNCATE` or `DELETE` statement.
- Pull request `#6` passed GitHub CI and merged as immutable SHA `b31e0980f631258205e02be70860345ca2498ee1`; API, Web and Recovery Agent images were published from that SHA.
- A verified PostgreSQL custom-format backup was created immediately before rollout at `backups/postgres/mtl-v2-20261205-103644.dump` (130,732,475 bytes, SHA-256 `db66eb372a7d13fa6f1d892bbe3573770ffecb311e39746c5d42ace18a45d8b5`). The deployment script created a second pre-switch backup at `backups/postgres/mtl-v2-20261205-103728.dump`.
- Both additive migrations were applied automatically during API startup. PostgreSQL, API, Web and Recovery Agent all passed container health checks.
- Financial Core remained `Enabled=true`, `ReadMode=FinancialCoreOnly`, `WriteMode=FinancialCore`. The canonical ledger count remained `8,117` before and after migration, proving the schema rollout did not invent cash movement.
- Production smoke checks passed through both the LAN endpoint and `https://admin.mtl.vn/api/health`. An authenticated Administrator browser session loaded `/sales`, returned 8,319 invoices and displayed the new independent sales/repair status labels without creating or modifying a document.

Verification:

- .NET solution build: passed with 0 warnings and 0 errors.
- Web production build: passed; only the existing Vite chunk-size advisory remains.
- Web lint: 0 errors; one pre-existing `EmployeesPage.tsx` hook-dependency warning remains outside P1.
- Isolated PostgreSQL 18 suite: 71 total tests passed, 0 failed, 0 skipped (3 Domain, 7 Application, 61 Infrastructure).
- PostgreSQL coverage includes deposit/reservation, delivery/revenue, debt approval, no invented cash, repair completion without money/revenue, idempotent collect-and-return, concurrent collection protection, safe post-delivery editing, repair intake without a preselected service, reservation release on cancellation and blocking cancellation after a deposit.
- The disposable PostgreSQL container, network and volumes were removed after verification.
- GitHub main workflow run `47509929173` passed backend, frontend, legacy application and immutable image publication jobs.

Explicitly deferred from this core checkpoint:

- Old-for-new settlement UI.
- Repair quotation version history.
- Repair-part stock consumption.
- Partial delivery and dedicated printing of one device from a multi-device repair invoice.
- Automated debt reminders, write-off UI and receivable-aging drill-down.

## P1.1 controlled full sale return and refund checkpoint

Completed locally on 05/12/2026; production deployment remains pending user review:

- Added an idempotent full-return operation for delivered sales. It locks the invoice, validates the optimistic concurrency token and rejects duplicate active credit notes.
- Creates one document-linked credit note, reverses every active sales revenue event, restores product quantities and serialized stock, restores voucher/customer aggregates and records the returned business state/timeline atomically.
- Refunds only actual canonical receipts through `IPaymentAdjustmentService`; unpaid sales create no refund, and paid sales can refund to the canonical cash account or one explicitly selected active bank account.
- Net document settlement now deducts active refunds, so a returned invoice reports `Paid=0`, `Outstanding=0` and `PaymentStatus=Refunded` instead of appearing overpaid.
- Financial Core history displays refund entries separately with their actual refund date, account and negative presentation while preserving the original payment records.
- Added an always-available `Xem nghiệp vụ / thanh toán` action. Clicking the table row still opens Edit; the workflow action opens the canonical details panel for payment, debt and controlled return operations.
- Added the `Đã hoàn tiền` sales filter and returned/refunded status presentation.
- No database migration is required; the implementation reuses the existing Credit Note, Payment Refund, revenue reversal, inventory movement and audit foundations.
- Partial return remains deferred until line-level discount, cost, serial and tax allocation rules are approved; this checkpoint intentionally supports full-document return only.

Verification:

- .NET solution build passed with 0 warnings and 0 errors.
- Web production build and lint passed; only the pre-existing `EmployeesPage.tsx` hook-dependency warning and Vite chunk-size advisory remain.
- Isolated PostgreSQL 18 suite: 72 total tests passed, 0 failed, 0 skipped (3 Domain, 7 Application, 62 Infrastructure).
- The new integration test proves idempotent replay, credit-note/refund uniqueness, exact ledger reversal, revenue reversal, stock/serial restoration, customer aggregate rollback and zero outstanding balance.
- Local browser review loaded 8,277 invoices without console errors and verified the return/refund panel on a delivered, fully paid sale without submitting a financial mutation.
