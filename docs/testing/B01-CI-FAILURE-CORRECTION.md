# B01 — exact-head CI failure correction

Initial source head: `d52b9b8eaf710a13b72a8607e556620a71a9ee13`. Windows Core run 49094772897 and Windows Release run 49094772937 failed. Core reported 2,882 passed, 3 failed, 0 skipped (2,885 total). Core stack traces identify two independent root causes:
- CommercialAccountingStore.RequireVoucherExistsAndConfirmed binds the same $vid parameter twice. Both the accounting and reporting tests reach this path. Keep exactly one binding and preserve voucher-existence and historical-confirmation gates, transaction and role checks.
- PppoeObservationMigrationRetainsBareReceiptAndDoesNotInventObservation hard-codes schema 42, but DatabaseStore.OpenExisting upgrades to the current schema (43). Require the current version and validate the migrated database, retaining the original receipt, absent observation and subsequent observation checks.

Regression coverage: strengthen accounting rejection assertions to distinguish absent from unconfirmed vouchers and prove no financial rows are written on rejection. Existing successful sale, print, refund, report and immutability assertions remain. Migration test additionally validates integrity and required tables.

Reference traceability: the prior pinned NajimCard VoucherStore.cs migration/atomicity decision and Pikro internal/sales/ledger_test.go plus PHPNuxBill voucher/controller separation are retained from REFERENCE-TRACEABILITY.md. No new upstream code, dependency, UI change, production router operation or authorization. The historical confirmation gate is not proof of current activation or a permit for operational sales/printing. UI-ID: N/A.

New head: Windows Core / Windows Release / four separate packages / SHA256SUMS / physical qualification NOT RUN at time of writing. Require both complete workflows, verified raw digests and exact main checks. No test removed, skipped or weakened; no CI or field gate changes.
