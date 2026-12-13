# B02.01 — legacy migration integrity (first slice)

B01 exact main `28a6d9c19293b89f65c6dfefce9b7e84bef77dc4` passed Windows Core 49104191330 and Windows Release 49104191331: 2,885 tests each, zero failed/skipped, 56 package smokes, four independent artifacts and SHA256SUMS verified in CI. No field qualification inferred.

Audit: DatabaseStore enables SQLite foreign_keys, but that does not retroactively validate existing legacy rows. A v1 or v42 file containing an orphan inserted by an earlier writer with foreign keys disabled can reach the migration commit. Run PRAGMA foreign_key_check after the migration steps, inside the same immediate transaction before commit, on existing legacy files only. Fail closed without automatic repair, deletion or disclosure of row data. Current-schema opens and new database creation retain their existing path; no added recurring full-table scan. No schema version bump, dependencies, production UI or router change.

Two synthetic regression cases create a legacy orphan, assert migration refusal, unchanged version, rolled-back DDL, and preserved data, then explicitly repair the synthetic parent and verify a successful upgrade with integrity and FK checks. Existing full migration matrix remains. Expected test count 2,887; hosted CI NOT RUN at preparation time.

Reference benefit: prior pinned NajimCard VoucherStore.cs atomic migration and Hadramout core/db.py explicit local failure feedback (see REFERENCE-TRACEABILITY.md); reuse the project's DatabaseBackup.ValidateConnection foreign key validation principle at the migration boundary. No copied upstream code. UI-ID N/A. This slice does not constitute full B02.01 or physical acceptance.
