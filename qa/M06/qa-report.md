# M06 · Bilingual content: senior QA report

| | |
|---|---|
| Module | M06 (`prompts/M06-bilingual-content.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, `apps/collab`, Compose Postgres, Valkey, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), freshly migrated and seeded, 7 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. This pass found and fixed 2 Major and 5 Minor issues (§4). Demo step 7 (publish) depends on M09 and is covered by the gate's integration test (§2). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **601 / 601 passed**. New: `Epms.Modules.Loc.Tests` (38: status truth table, hash normalisation with NFC, tatweel and whitespace, master sync incl. moves, whitespace, add, remove, return, change back and AI pending, resolve, publication gate per rule, reader resolution matrix) and `LocTests` (4 integration tests: seeded flags and lock, statuses and gate, reader language, the full start → flag → resolve → BR-19 → lock flow, debounced sync and copy to a new version) |
| Frontend Vitest | web **42 / 42** (adds the grid filter, Alt+arrow navigation and row action rules); other packages unchanged and green |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 1851 keys, EN = AR (Arabic plural forms for "n clauses out of date" and the chip) |
| Playwright + axe against the dev stack | **115 / 115 passed**. M06 `loc.spec.ts` has 11 tests: grid and banner B axe-clean EN/AR × light/dark with no horizontal scroll; read-only v4.0 grid with exactly 3.2, 3.4 and 3.5 flagged, the mini redline and the filters; auditor read-only and employee refused; banner B with "Updated in English — view" and the disabled Arabic pill; the full start → translate → mark current → master edit (whitespace doesn't flag) → confirm, update, remove → BR-19 → current flow; Arabic UI column swap with per-column direction; Alt+↓/↑; phone layout with the master toggle |
| Visual goldens | 8 / 8 match (the editor header gains the translation button; the chip is hidden below 1280 px, QA-02) |

## 2. Demo script walk-through (prompt §10)

Screens in `qa/M06/screens` (script `qa/M06/capture.mjs`). POL-IT-0012 v4.0 is in review since M05 (D-M05-4), so its flags are shown read-only (`00`) and the interactive steps 1–4 run on a new draft of POL-HR-0008, whose published Arabic lags on two clauses (D-M06-1).

| # | Step | Result | Evidence |
|---|---|---|---|
| 0 | POL-IT-0012 v4.0: rows 3.2 and 3.4 "Master changed" with a mini redline, 3.5 "New clause", "3 clauses out of date", lock banner | Pass (read-only: in review) | `00` |
| 1 | Editor header chip "AR: 2 out of date", then **Translation** | Pass | `01` |
| 2 | Grid: EN master left, AR right; flagged rows with mini redlines; BR-19 banner; Mark current disabled with a tooltip | Pass. The Flagged filter keeps the two rows. | `02`, `03` |
| 3 | Edit Arabic 2.3 → Mark updated; confirm 3.1 unchanged; 100 %; mark current; the Documents list shows "Current" | Pass. Mark updated stays disabled until the text changes. Toast "Arabic translation marked current". | `04`–`06` |
| 4 | Edit one master clause: the grid flags exactly that clause | Pass. 3.1 "12 → 6 months" is the only flag, with the redline. | `07` |
| 5 | Arabic UI: columns swap sides, each text keeps its direction | Pass. Also dark mode and the phone layout. | `08`–`10` |
| 6 | Sara (Arabic): PRC-IS-0007 banner B with "Updated in English — view"; STD-IT-0011 English master with the "English only" notice | Pass. STD-IT-0011 is in review, so Sara can't open it (D-M06-6); notice A is shown to Omar (compliance) with Arabic as his preference. The Arabic pill is disabled. | `11`–`13` |
| 7 | Publish a POL with an outdated Arabic translation: blocked; an STD: allowed with a banner | Publishing is M09. `ILocalizationGate` is covered by `LocTests` (POL-IT-0012 v4.0 blocked on `ar`; PRC-IS-0007 allowed with a banner) and the gate unit tests. | integration test |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 start a translation (same keys, empty text, all untranslated, in progress; 409 on a locked version, 422 for the master language) | `LocTests` flow (`master_language`, `translation_exists`, `version_locked`); E2E start from the empty state |
| US-02 side-by-side grid aligned by stable key; Arabic UI swaps columns; per-column direction | One grid of rows keyed by stable key, so both sides scroll together; E2E column swap and `dir`; demo `08` |
| US-03 precise flagging (exact set, moves and whitespace never flag, removed clauses, mini redline = M05 diff) | `MasterSyncTests`; `LocTests` seeded set and the double-space edit; E2E whitespace edit and removed clause; the redline reuses M05's `WordDiff` and token renderer |
| US-04 resolve flags (mark updated with audit, confirm unchanged, 422 without an edit) | `LocTests` (`no_change_since_flag`, `clause_untranslated`, `resolution=confirmed`, `loc.clause.updated` audit); E2E disabled button |
| US-05 BR-19 (409 `flags_outstanding` with the open keys; current turns the Documents column green; toast) | `LocTests`; E2E; demo `05`, `06`. The open keys come in the RFC 9457 `errors` object, `{ "c3-5": ["untranslated"] }` (D-M06-7) |
| US-06 publication rule per type, not-required languages never block | `PublishGateTests`; `LocTests` gate checks |
| US-07 reader language (preferred Arabic, banner B with per-clause links, disabled pill and notice A, resolver = page) | `ReaderLanguageTests`; `LocTests` reader checks; E2E; demo `11`–`13`. The page renders what the endpoint returns, so they can't disagree |
| US-08 AI slot hidden while the M22 flag is off | AI buttons render only with the flag on (`aiOn`); none in any screenshot |
| Permissions (SDC-23) | The grid uses the version's edit and review rights; auditor E2E; 403 for employees (integration and E2E) |
| Accessibility | Row state as text (never colour only); rows are labelled groups; mark current tooltip; axe EN/AR × light/dark on the grid and the document page |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | A11y | "Updated in English — view" used the warning yellow on white: colour contrast failed (axe serious). | The link uses `--warning-ink` (AA). | E2E axe EN light/dark |
| QA-02 | Major | UI | At 1024 px the editor header squeezed: with the translation chip the title was cut off and the meta wrapped (visual golden failed). | The chip hides below 1280 px; the Translation button stays. | Visual goldens 8 / 8 |
| QA-03 | Minor | UI | Grid text boxes were 92 px tall for one-line headings and cut long clauses off on phones. | Headings get a single line; clauses size to their content (`field-sizing: content`, max 320 px). | `02`, `10` |
| QA-04 | Minor | Test | The reader E2E depended on Sara's saved preference, which other tests toggle (the language switch saves it). | The test sets the seed value first; the IAM sign-in test restores Arabic, not English. | Full E2E run |
| QA-05 | Minor | Functional | Orphan sync jobs for a deleted draft threw in the job runner (seen as 6 failing integration tests during development). | `LocSyncJob` ends quietly when the version is gone. | Backend suite |
| QA-06 | Minor | Seed | Template-built Arabic variants had their own keys, so PRC-IT-0014 showed "In progress". | Template-built languages share the master's stable keys. | `06` (Access Management Procedure: Current) |
| QA-07 | Minor | Functional | Retired and archived documents showed "Missing". | Their status uses the last version. | Documents list |

## 5. Non-functional review

- **Security:** every grid endpoint checks visibility first (404 for what the caller can't see), then edit or review rights (403). Mutations need an open draft (409 `version_locked`). The reader endpoint checks the document's visibility before resolving. No role names: rights come from `IVersionAccess` (SDC-23).
- **Concurrency:** grid edits go clause by clause through `IClauseEditor` (D-M06-2), so two translators on different clauses don't overwrite each other; mark current accepts `If-Match` (412 on a stale ETag, integration test). Sync retries on a unique-key race; the Lib status push runs outside the retry.
- **Audit:** `loc.translation.started`, `loc.clause.updated`, `loc.clause.confirmed`, `loc.clause.removed`, `loc.translation.marked_current`. Events: `Loc.TranslationStarted`, `Loc.ClausesFlagged` (one per batch), `Loc.TranslationStatusChanged`.
- **Performance:** sync is idempotent by hash and runs on read; a burst of master saves syncs once per 10-second window (integration test). Six grid reads of POL-IT-0012 v4.0 (sync included) on the dev stack took 28–48 ms.
- **RTL and i18n:** each cell carries its own `dir` and `lang`, independent of the UI language; Almarai for Arabic text; no literal UI strings; Arabic plurals in all six forms.
- **Responsive:** below `lg` the grid stacks the two sides per row with a "Hide master text" toggle; no sideways scroll at 390 px (E2E).

## 6. Decisions recorded

D-M06-1 … D-M06-8 in `PROGRESS.md` (demo on a draft, clause-level REST editing, sync on events and on read, empty master clauses, Documents column status, missing-translation seed, the BR-19 error shape, and the reader preference).

## 7. Deferred or out of scope

| ID | Item | Reason / owner |
|---|---|---|
| O1 | Publish wizard blocking error and banners after publish (demo step 7) | M09. `ILocalizationGate` is ready and tested. |
| O2 | AI translation and "Translate all flagged" | M22/M14. The slot and the `ai_pending` state exist; buttons stay hidden while the flag is off. |
| O3 | Adding a language to a document from the editor | Languages are document metadata (M03 PATCH, `languages[]`). A new document lists only its master until then, so the grid offers no start. |
| O4 | Editor side tab "Change info" still cut off at 1440 px with all tabs | Pre-existing (M05), cosmetic: the last tab shows "Cha…" when every side tab is present. |
| O5 | E2E shares the demo tenant | The translation flow uses its own draft and deletes it; the seeded documents are only read. |
