# M02 · Organization and configuration: senior QA report

| | |
|---|---|
| Module | M02 (`prompts/M02-organization-and-configuration.md`) |
| Build | branch `build`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Keycloak 26, ClamAV, SeaweedFS), 6 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. QA found and fixed 7 Major and 6 Minor issues (§4). One DoD item needs the product owner and is listed in §6. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration); `dotnet build -warnaserror` clean | **199 / 199 passed** (60 of them new in M02) |
| Frontend Vitest: permissions 38, ui 35, web 18, api-client 5, operator 1 | **97 / 97 passed** |
| Typecheck and ESLint (incl. `epms/no-role-checks`, `epms/no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 1181 keys, EN = AR (plurals in all six Arabic forms) |
| Playwright + axe against the dev stack | **52 / 52 passed** (15 of them new in `e2e/adm.spec.ts`) |

M02 backend tests:
- **Unit** (`Epms.Modules.Adm.Tests`, 45): ID pattern parser and validator; working-day arithmetic table; Hijri and Gregorian display; contrast check; YAML diff; reminder-step and metadata-value validation (EN/AR messages); org-tree and logo rules; rollback summary.
- **Integration** (`AdmTests`, 14):
  - 50 parallel ID allocations get 50 distinct, contiguous codes, and a rolled-back allocation is never reused.
  - Snapshot and audit commit or roll back together.
  - Rollback creates a new version, restores the previous one and publishes the change.
  - In-use guards and cycle rejection on the org tree.
  - RLS hides every `adm` table across tenants.
  - Permission split between org (`config.org`) and document setup (`config.documents`).
  - The four contracts (`IDocumentTypeCatalogue`, `IMetadataSchema`, `ITenantCalendar`, `IReminderPolicy`) answer as documented.
  - Org-unit and group importers: dry run, commit, idempotent re-run, cycle and unknown-parent rows.
  - Import history shows only the importers the user may run.
  - Metadata labels are unique.
  - The nour seed matches the demo data.
- **Architecture:** `No_numeric_day_offsets_in_scheduler_code` (SDC-08), alongside the existing boundary and role-name rules.

## 2. Demo script walk-through (prompt §10)

Screenshots are in `qa/M02/screens/` and can be reproduced with `node qa/M02/capture.mjs [step]`. The audit evidence is in `qa/M02/api-demo.txt`.

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Nasser: browse the tree, Finance with head, people and members; add "Treasury"; add location "Khobar" | Pass. KPIs update (12 → 13 departments, 4 → 5 locations). | `01`–`05` |
| 2 | Branding: upload a logo, pick a colour, live app and PDF preview, Arabic font Almarai, save | Pass. A colour below 4.5:1 is refused with the ratio shown. The seeded brand colour was restored after the demo. | `06`–`08` |
| 3 | Reem: create `SOP` with `SOP-{DEPT}-{####}`; preview `SOP-IT-0001` | Pass | `09`–`11` |
| 4 | Metadata: "Regulatory reference" required for POL/STD; "Risk rating" select with Arabic options; labels in Arabic | Pass. Both fields come from the seed (metadata.html fl1/fl3, decision D-M02-2), so the demo opens them instead of creating them. Arabic labels shown. | `12`–`15` |
| 5 | Reminders: attestation escalation → +5 days; Friday non-working; add a holiday; preview sentence | Pass | `16`–`18` |
| 6 | Nasser: config history diff `- 7` / `+ 5`, roll back, v15 created | Pass. v14 → rollback → v15, toast "Saved as v15". The diff is LTR inside the Arabic page. | `19`–`22` |
| 7 | Import center: Org units template, dry run then commit, history row | Pass. 2 created, 0 errors, tree depth shown, history row "Done". | `23`–`27` |
| 8 | Audit table and `audit/verify` | Pass. `{"ok":true,"checked":284}` | `api-demo.txt` |

Also checked: org page at 375 px (`28`), reminders and document types in Arabic (`29`, `30`).

## 3. Acceptance criteria coverage

| Area | Covered by |
|---|---|
| Org units, locations, titles, groups (static + dynamic) | Org E2E (create, move to root, delete; code validation); cycle/in-use tests; group importer test |
| Document types and IDs (never reused) | Doc-types E2E (live preview, missing-number error); 50-parallel allocation test; pattern unit tests |
| Metadata, categories, tags, classifications | Metadata unit tests; axe on all four tabs; duplicate-label test |
| Calendar and reminders (SDC-08) | Working-day table; preview endpoint; reminders E2E; `IReminderPolicy` / `ITenantCalendar` contract tests; SDC-08 Semgrep rule (`.semgrep/sdc-08-day-offsets.yml`, run in CI) and its architecture-test twin |
| Branding | Contrast unit test and API test (AA, allow-listed fonts); branding E2E (contrast refusal) |
| Config history and rollback | Rollback integration test; E2E edit → history → rollback; diff announced as code (role region, screen-reader added/removed labels) |
| SDC-23 permissions only | Permission-split test; nav visibility is permission rules only; `no-role-checks` lint and architecture test |
| SDC-24 importable | Org units, locations, job titles, groups and taxonomy importers registered, with template, dry run, commit and re-run |
| Accessibility | axe (0 serious or critical) on all 7 screens plus the metadata tabs and org sections, EN/AR × light/dark; keyboard "Move to…"; swatches have names |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Functional | `GET /kernel/imports` (import history) returned 500: the `string[]` of allowed importers was expanded into `params object[]`, so `ANY($1)` received a single string. | Pass the array as one parameter. | New integration test `Import_history_lists_jobs_…`; history visible in demo `27` |
| QA-02 | Major | Accessibility | axe colour-contrast failure on Branding: the faint PDF watermark was measured as text, and white text on the "Dark theme" sample chip was too faint. | The watermark is a decorative SVG (aria-hidden). The chip picks white or dark text by contrast. | axe EN/AR × light/dark |
| QA-03 | Major | Accessibility | Working-day buttons: the accessible name ("Sunday") didn't contain the visible text ("Sun"), which fails WCAG 2.5.3. | The visible text is the name; the full day is a tooltip. | axe |
| QA-04 | Major | Accessibility | Import center template buttons had the same name mismatch ("Download the Users template" vs. visible "Download template"). | The label starts with the visible text: "Download template: Users". | axe |
| QA-05 | Major | Spec (mockup) | Showing Config history and Import center to anyone with `config.documents` added an Organization group to the Policy Admin menu, which is not in the mockup. | Reverted: both stay with `config.org` / `users.import`, matching the mockup and the demo (history is shown as Nasser). | nav unit test + shell E2E |
| QA-06 | Major | DoD | The SDC-08 Semgrep rule (no day offsets written as numbers in scheduler code) was missing. | `.semgrep/sdc-08-day-offsets.yml` added to the CI Semgrep step, plus an architecture test that applies the same rule locally. Its self-check caught a Windows path bug in the first version. | Architecture tests 7/7 |
| QA-07 | Major | Data integrity | A second metadata field could have the same label as an existing one; found when the demo created a duplicate "Regulatory reference". | Labels are unique, case-insensitive (`409 name_taken`, bilingual message). The duplicate was removed. | `A_metadata_field_label_is_unique_…` |
| QA-08 | Minor | Functional | Rolling back a rollback nested summaries ("Rolled back to v25: Rolled back to v23: …"). | The summary names only the original change. | `RollbackSummaryTests` (EN/AR) |
| QA-09 | Minor | Localisation | An Arabic comma appeared in English lists. | `Intl.ListFormat` in the UI language. | Visual EN/AR |
| QA-10 | Minor | Localisation | Icon pickers announced raw icon names ("shield-check"). | Translated names (`adm.icn.*`). | axe / review |
| QA-11 | Minor | UI | Org head name was cut off in the stats row; the reminder card repeated the action text. | Wider head column; short step text on cards. | Visual |
| QA-12 | Minor | Validation | The client accepted unit codes the server rejects. | Client regex = server (`^[A-Z0-9]{2,10}$`). | Org E2E validation test |
| QA-13 | Minor | Test | Demo-tenant history was full of rows from earlier E2E runs, so the demo's v14/v15 numbering was off. | Cleaned up before the demo. The E2E tests no longer depend on fixed version numbers. | Demo `19`–`21` |

## 5. Non-functional review

- **Security:**
  - Every endpoint checks permissions, never role names: org/branding/config history need `config.org`; document setup needs `config.documents`.
  - Optimistic concurrency on every edit: no If-Match → 428, stale → 412.
  - Logos go through the scanned-upload pipeline (ClamAV) and only PNG/SVG under 1 MB is accepted.
  - RLS covers every `adm` table (cross-tenant sweep).
  - The audit chain verifies after the demo.
- **Accessibility:**
  - axe shows 0 serious or critical issues on all screens in EN/AR × light/dark.
  - Colour swatches are named radios.
  - The diff is a labelled region, and added/removed lines have screen-reader prefixes.
  - Units can be re-parented by keyboard through the "Move to…" dialog.
  - Working-day toggles use `aria-pressed`, and the ID preview is announced through aria-live.
- **Localisation:**
  - 1181 keys at parity, with Arabic plural forms. No hard-coded UI text.
  - Arabic is RTL in Almarai. Diffs, codes and ID patterns stay LTR.
  - Dates use Gregorian with Latin digits; the Hijri date comes from the server.
  - Server messages are bilingual.
- **Responsive:** No horizontal page scroll at 375 px on org, branding, config history or the import center (E2E). Section menus stack into pills.
- **Performance:**
  - Lists are cursor-paged (config history, import history last 100).
  - The ID preview and the reminder preview are debounced.
  - Org stats come from one query.
  - Screens are code-split per page.
- **Reliability:** ID allocation is transactional and never reuses a number (50-parallel test). Config snapshot and audit share one transaction. Import commits run as background jobs.
- **Maintainability:**
  - The four contracts have contract tests for M03/M08/M10 to reuse.
  - Importers plug into the kernel pipeline.
  - All time defaults come from `IReminderPolicy` / `ITenantCalendar`, enforced by SDC-08.

## 6. Open items (none Blocker, Critical or Major)

| ID | Item | Why | Where |
|---|---|---|---|
| O1 | DoD: the working-day test table must be reviewed and signed off by the product owner | It needs the owner. The table is `WorkingCalendarTests` in `backend/tests/Epms.Modules.Adm.Tests/RulesTests.cs`. | Owner review |
| O2 | E2E and demo runs share the `nour` demo tenant, so test data piles up there ("Aaa E2E …" users from M01, config versions from M02) | Tests clean up what they can (deleted units). A dedicated E2E tenant would keep the demo clean. | Planned for M23 hardening (or earlier if it gets in the way) |
| O3 | Demo step 7: downloading the (empty) error file was not captured | The import had no errors, so there is no error file to download. Error-file downloads are covered by the M01 user import (`16b`). | — |
