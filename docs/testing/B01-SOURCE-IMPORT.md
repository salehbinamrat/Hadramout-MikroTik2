# B01 source import candidate — 2026-12-13

Target: `salehbinamrat/Hadramout-MikroTik2` only. The original repository and its evidence are not modified. Source baseline: `Hadramout-MikroTik2-Preimport-2026-12-13.zip`, SHA-256 `b1339c01f0489f9ae947c1e1cf68a02bd8d9b73c82cb890dc6fe88fc55127c96` (339 files). Historical source evidence is retained and must not be interpreted as verification of the new repository.

## Changes
- Both Windows workflows now explicitly check out the PR head or push SHA, verify HEAD matches, and require the PR base commit to be an ancestor of the checked-out head. Both still trigger independently for pull requests to main and pushes to main. Packaging logic, test requirements, upload stages and dependencies are unchanged. Packaging comment clarifies source revision binding.
- A base-ancestor check at run time does not replace branch protection or a fresh main comparison before merging. Recheck the exact head, current base, both successful runs, four independent artifacts and their checksums before merging. Verify main after merging. No merge on missing or failed checks.
- Reference evidence and approved visual reference remain unchanged. No upstream code imported. Project distribution license remains undecided per LICENSE-REVIEW.md; do not add a license without owner decision.

## Local verification
- Original archive CRC and SHA-256 verified; no suspicious private-key or common token signature found by limited pattern scan (not a comprehensive secret audit). No .env, certificate key or database file paths found.
- All 16 XAML, project, props and solution XML files parsed. YAML structure and test-before-package ordering checked statically. No .NET SDK / PowerShell / Windows runner available locally; all runtime checks and builds remain NOT RUN / NOT BUILT.
- No physical RouterOS tests or access to production. Field gates unchanged.

B01 remains open until the complete candidate is pushed via the import PR and all required Windows evidence is independently verified. The local candidate is not a release.
