# M03 · Library and search: senior QA report

| | |
|---|---|
| Module | M03 (`prompts/M03-library-and-search.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Keycloak 26, ClamAV, SeaweedFS, OpenSearch 2), 6 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright), k6 |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. QA found and fixed 5 Major and 6 Minor issues (§4). Deferred scope (OCR/Office text extraction, attachment-page load figure) is listed in §6 with its reason. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration incl. a throwaway OpenSearch); `dotnet build -warnaserror` clean | **389 / 389 passed** (190 of them new in M03, counting theory cases) |
| Frontend Vitest: permissions 38, ui 35, web 25, api-client 5, operator 1 | **104 / 104 passed** |
| Typecheck and ESLint (incl. `epms/no-role-checks`, `epms/no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 1419 keys, EN = AR (every Arabic plural form keeps `{{count}}`) |
| Playwright + axe against the dev stack | **68 / 68 passed** (16 of them new in `e2e/lib.spec.ts`) |
| k6 `deploy/k6/lib.js` (10,000 documents / 100,000 clauses in tenant `test-b`, 50 VUs) | search p95 **63.6 ms** (< 2 s), library p95 **83.5 ms** (< 500 ms), 0 % errors, 4413/4413 checks (`k6-lib.txt`) |

M03 backend tests:
- **Unit** (`Epms.Modules.Lib.Tests`):
  - visibility rule truth table (90 cases: status × classification × assignment × scope);
  - status transitions (owning-module requests only);
  - relation rules (self-relation, supersedes cycle, parent type);
  - Arabic normalizer (diacritics, alef/ya/ta-marbuta, tatweel);
  - import issue rules (errors vs. warnings, localized messages);
  - search query parsing (ID detection, quoted phrases).
- **Integration** (`LibTests`, 14, real Postgres + OpenSearch):
  - the nour seed matches the mockup and every persona's scope;
  - no `doc.view_published` → 403;
  - restricted POL-FN-0009 is invisible without assignment in list, search, facets, relations, detail (404), content and attachments;
  - confidential reads are audited, internal reads only counted;
  - create allocates a code, only never-approved drafts can be deleted (BR-13), the code is never reused;
  - relations validate and show inverse labels; adding a relation is not a view;
  - one visibility rule compiles identically to SQL, the search filter and memory;
  - **search golden set: 40 queries (20 EN, 20 AR), recall@3 = 40/40** (target ≥ 90 %);
  - document import: errors and warnings, drafts created, rerun unchanged; commit without dry run refused;
  - favourites and saved views are personal.

## 2. Demo script walk-through (prompt §10)

Screenshots are in `qa/M03/screens/` and can be reproduced with `node qa/M03/capture.mjs [step]`. Restricted-read audit evidence is in `qa/M03/api-demo.txt`.

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Sara: Library opens on "Applicable to me"; Information Security tile; "All I can access" | Pass. The tile filters and its count updates with the scope. | `01`–`03` |
| 2 | ⌘K `POL-IT` suggests IT policies; search `email` → §3.3 highlighted → click scrolls to the clause | Pass. Suggestions group under the pages; the clause is flashed and focused (`#c3.3`). | `04`–`06` |
| 3 | Arabic UI, search `امن المعلومات` | Pass. `امن` matches `أمن`, highlights render in RTL, the "Arabic normalization on" chip is shown. | `07`, `08` |
| 4 | Compliance officer outside the assignment searches "Delegation of Authority"; direct URL; assigned reader; audit | Pass. Omar (u06, see D-M03-1): 0 hits, URL shows "Document not found" (API 404). Reem (assigned) opens it; `doc.read` with classification `restricted` is in the audit; `audit/verify` → `ok`. | `09`–`11`, `api-demo.txt` |
| 5 | Reem: Documents status tiles, filter "Under revision", translation and attestation columns | Pass | `12`, `13` |
| 6 | Bulk import: dry run → report 128 / 9 / 5 → import → 137 drafts with new codes | Pass. The level filter, error report download and "Import 137 documents" are shown; the drafts appear in Documents. | `14`–`18` |
| 7 | POL-IS-0001 › Related: add "supports STD-IS-0004"; inverse label on the other document | Pass. STD-IS-0004 shows "Supported by POL-IS-0001". | `19`–`21` |

Also checked: document page in dark mode (`22`) and the Library at 375 px as stacked cards (`23`).

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 library scope (incl. external user, 403 without permission) | Seed/persona integration test; 403 test; library E2E (scope + tile); nav rule unit test |
| US-02 browse and filter (URL holds filters, reset, badge) | Library E2E; search facets E2E (URL round-trip) |
| US-03 bilingual search (clause hit, ta-marbuta, `امن`/`أمن`, stemmer) | Golden set (40/40); Arabic normalizer unit tests; search E2E (deep link, facets); k6 p95 |
| US-04 restricted and confidential | Restricted integration test (every surface); confidential audit test; restricted E2E; `restricted_needs_assignment` test |
| US-05 identity and metadata | Create/delete integration test (code, 422 with EN/AR messages); missing-metadata warning in Documents |
| US-06 relations and hierarchy | Relation integration + unit tests (self, cycle, invalid parent); document page E2E (inverse labels) |
| US-07 workspace (tiles, auditor without New/Import, author scope) | Seed test (Draft 2 … Archived 1 on a fresh seed); documents E2E; author-scope E2E |
| US-08 bulk import (dry run, report, commit, idempotent rerun, no dry run → 409, rejected file) | Import integration tests; bulk import E2E; demo step 6 |
| US-09 deletion (BR-13) | Create/delete integration test (`409 cannot_delete_approved`, `Lib.DocumentDeleted`); documents E2E confirm dialog |
| US-10 personal shortcuts | Favourites/saved views integration test; library E2E (favourite, save and re-apply a view); recent list |
| US-11 retired | Library E2E (hidden from "Applicable to me"); document page E2E (retired banner) |
| Cross-cutting RTL / a11y / isolation | axe on 5 screens × EN/AR × light/dark; `Highlighted` unit tests (Arabic, no HTML injection); M00 cross-tenant sweep incl. `/lib` and the per-tenant index |
| SDC-14 filter in the query | One visibility rule compiled to SQL and the OpenSearch filter (never post-filtered); compile-equivalence test |
| SDC-19 search < 2 s | k6 at 10k documents (p95 63.6 ms) |
| SDC-23 permissions only | All endpoints check `doc.*` keys; `no-role-checks` lint and architecture test |
| SDC-24 importable | `lib.documents` importer on the kernel pipeline with template, dry run, error file (with Level), commit, rerun |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Functional | Adding a relation re-read the target through the detail path, so it counted a view and wrote a `doc.read` audit for confidential targets. | The relation result is built directly; no view or read audit. | `Adding_a_relation_does_not_count_as_a_view` |
| QA-02 | Major | Functional | Attachments were listed but couldn't be downloaded (seed rows had no stored file). | Seeded attachments are real scanned files; new visibility-checked `GET /documents/{code}/attachments/{fileId}` (404 for another document's file). | `Content_and_attachments_follow_document_visibility`; document page E2E |
| QA-03 | Major | Data | Nearly every seeded document showed "required details missing" because the required `risk_rating` custom field was empty. | The seed sets `risk_rating` from the classification; only the two real drafts are flagged. | API probe; Documents screen |
| QA-04 | Major | Accessibility | axe colour-contrast failure on the clause label in search results. | Uses the `--success-ink` token. | axe EN/AR × light/dark |
| QA-05 | Major | Functional | ⌘K fetched document suggestions but never showed them (cmdk hides a group mounted after the first render). | The suggestions group is force-mounted. | ⌘K E2E; demo `04` |
| QA-06 | Minor | Localisation | Translation status "missing" and the master language were shown untranslated in Arabic. | `lib.tr.missing`, `lib.lang.*` keys. | Visual AR; parity |
| QA-07 | Minor | Localisation | Arabic dual plural forms dropped the number. | Every form keeps `{{count}}`; the parity check now enforces it. | i18n parity |
| QA-08 | Minor | UI | Related cards on the document page squeezed the title to "Infor…" and wrapped the code onto four lines. | Title on its own line; code, status and relation chip on a second wrapping line; the code never breaks. | Demo `21` |
| QA-09 | Minor | Test | The favourite E2E assumed POL-HR-0008, which is under revision and invisible to an employee. | The test uses POL-IS-0001 and toggles from either state. | E2E |
| QA-10 | Minor | Test | Import E2E/demo rows failed `missing_effective_date`. | The fixture has an Effective date column. | Bulk import E2E |
| QA-11 | Minor | Load test | k6 errors came from users without `doc.view_published` (u08/u09) and the external user (no hits by design). | The user pool is the readers u01–u07. | `k6-lib.txt` |

## 5. Non-functional review

- **Security:**
  - Invisible documents are indistinguishable from missing ones: list, search, facets, suggestions, relations, detail, content and attachments all answer as if the document doesn't exist (404 / not counted).
  - The visibility filter is part of the SQL and OpenSearch query (SDC-14), never applied afterwards; the same rule is tested against both engines.
  - Restricted and confidential reads are audited with the classification; the audit chain verifies after the demo (`checked: 506`).
  - Search highlights are rendered by splitting on `<mark>` and decoding text; no HTML is ever injected (XSS unit test).
  - Attachments download through signed, short-lived URLs after a visibility check; the ZIP in bulk import is malware-scanned.
  - Per-tenant search index; the cross-tenant sweep covers `/lib`.
- **Performance:** k6 at 10,000 documents (100,000 clauses), 50 VUs: search p95 63.6 ms, library p95 83.5 ms. Lists are cursor-paged; search and suggestions are debounced (250 / 200 ms); pages are code-split.
- **Accessibility:** axe 0 serious/critical on Library, Search, Document, Documents and Bulk import in EN/AR × light/dark. Favourite toggle uses `aria-pressed`; tables have header scopes; result links announce title and clause; category tiles are pressed buttons.
- **Localisation:** 1419 keys at parity; Arabic RTL in Almarai; codes, IDs and URLs stay LTR; Arabic normalization chip explains matches; server messages are bilingual.
- **Responsive:** Library and document page at 375 px use stacked cards with no horizontal page scroll (E2E).
- **Maintainability:** the document page is a frame with a slot registry (`registerDocumentPanel`, README) for M04–M22 panels; the visibility rule lives once and compiles to each engine; bulk import reuses the kernel pipeline.

## 6. Open items (none Blocker, Critical or Major)

| ID | Item | Why | Where |
|---|---|---|---|
| O1 | Word/PDF text extraction and OCR of scanned attachments (US-03 "approved software" OCR case) | Tika/Tesseract are not installed (disk constraint, D-M03-3). Plain-text attachments are indexed and searchable with snippets. | When disk allows; at the latest M23 hardening |
| O2 | k6 figure "100,000 attachment pages" | The load dataset indexes 100,000 clause texts (10 per document) rather than attachment pages, because extraction (O1) is deferred. The index shape and query path are the same. | Rerun with O1 |
| O3 | Summary & FAQ and Versions tabs; acknowledgment column; SharePoint/Drive import sources | Owned by later modules (M11, M05, M10, M20); the frame, columns and disabled source cards are in place. | Those modules |
| O4 | Demo tenant carries E2E leftovers (Documents shows Draft 4 instead of 2 before the import step; 137 imported drafts after the demo) | Same as M02 O2: E2E and demo share `nour`. A fresh seed gives the mockup counts (seed integration test). | M23 hardening (dedicated E2E tenant) |
| O5 | Semgrep runs only in CI | Not installed locally; the matching architecture tests run locally. | CI |
