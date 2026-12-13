# Hadramout-MikroTik2 pre-import hardening — 2026-12-13

Source: Hadramout-MikroTik-Integrated-Hardening-2026-12-13.zip. Target repository: salehbinamrat/Hadramout-MikroTik2. No remote write, build or merge performed. The target is not in the connector installation's selected repositories; the local runtime also lacks network access to GitHub. No existing upstream history or data replaced.

## Changes
- P36/P40: MultiRouterMonitorScheduler now uses bounded Parallel.ForEachAsync workers instead of creating one Task.Run per target. Overlapping cycles on the same scheduler are refused, and the single-cycle guard is reset after success, cancellation or failure. Output order is preserved. The topology graph no longer exposes its mutable link list. This does not wire the currently disconnected monitor UI or establish real-device qualification.
- P41/P43: new local operator creation validates trimmed username (maximum 128 UTF-16 code units, no embedded control characters) and password length (8–1024 UTF-16 code units) before password derivation or SQLite writes. Existing authentication lengths are unchanged to avoid locking out legacy accounts. Password-derived buffers are cleared even when opening the transaction fails; malformed credential blob types fail closed. No new database migration, dependency, or credential format.
- Regression tests added for overlap, cancellation, failed probes, target ordering, read-only graph links, and invalid administrator input with subsequent valid first-run setup.

## Reference traceability
Used the existing pinned evidence in docs/references/REFERENCE-TRACEABILITY.md: NajimCard's bounded local input and isolated protected storage, and the Tik4Net comparison on concurrency/deadline control. Applied these principles independently; no new upstream source retrieval, code copying, visual redesign, or claim of parity. Fresh upstream feature audit and physical qualification remain required by the project. Approved UI v1.1 unchanged.

## Evidence and limitations
Static source checks and archive verification only for this change set; C# compiler/.NET 11 SDK not available. All added xUnit tests, Windows Core, Windows Release, four independently verified packages and SHA-256 release manifest are NOT RUN / NOT BUILT. No router/production access. Existing field gates remain intact. No CI workflow changes, no duration benchmark claim. No release approval.
