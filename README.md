# Hadramout-MikroTik2 — حضرموت مايكروتيك

**B01 bootstrap only — not an application build or an approved release.**

This initial commit establishes the base branch for importing the complete source snapshot through a pull request. No application source has been imported yet.

- Approved development checklist: [Issue #1](https://github.com/salehbinamrat/Hadramout-MikroTik2/issues/1).
- Source: `Hadramout-MikroTik2-Preimport-2026-12-13.zip`.
- Archive SHA-256: `b1339c01f0489f9ae947c1e1cf68a02bd8d9b73c82cb890dc6fe88fc55127c96`.
- Import branch: `b01/source-import`.
- Merge gate: exact-head Windows Core and Windows Release; tests before x86/x64 Portable and Installer; four independently verified packages and SHA256SUMS. No merge on failure or missing evidence.
- The original repository is not modified. No production router tests authorized.

Application source, project documentation and workflows must replace this bootstrap README in the import PR. B01 remains open until the source is imported and all checks pass.
