# M05 · Version control: senior QA report

| | |
|---|---|
| Module | M05 (`prompts/M05-version-control.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, `apps/collab`, Compose Postgres, Valkey, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), freshly migrated and seeded, 7 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. This pass found and fixed 3 Major and 6 Minor issues (§4). Demo step 6 (publish v4.0) depends on M08/M09 and is covered by an integration test (§6). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **559 / 559 passed**. New: `Epms.Modules.Versions.Tests` (numbering, transition table, text and word diff with Arabic normalisation, clause aligner including 300 clauses, hash canonicalisation) and `VerTests` (10 integration tests) |
| Frontend Vitest: permissions 38, ui 35, editor 39, web 37, collab 6, api-client 5, operator 1 | **161 / 161 passed** (web adds version numbering preview and helper tests) |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 1776 keys, EN = AR (Arabic plural forms for the change-marker legend) |
| Playwright + axe against the dev stack | **104 / 104 passed**. M05 `ver.spec.ts` has 12 tests: axe EN/AR × light/dark with no horizontal scroll, timeline, A/B picking and swap, redline/side, EN/ع, changes only, restore refusal, VER-06 employee, auditor, locked change info, 404, live change markers |
| Visual goldens | 8 / 8 match. The two PDF goldens were re-captured on a clean seed (QA-08) |
| Performance | 50-version timeline asserted < 300 ms p90 in `VerTests`; the 300-clause aligner asserted < 800 ms in `DiffTests`. `qa/M05/perf.mjs` on the dev stack: timeline p95 22.7 ms, live compare EN p95 27.5 ms and AR p95 26.5 ms, cached compare p95 21.8 ms, published content p95 24.0 ms (`perf.txt`) |

## 2. Demo script walk-through (prompt §10)

Screens in `qa/M05/screens` (script `qa/M05/capture.mjs`).

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Noura: POL-IT-0012 › Versions shows v1.0 archived, v2.0 and v3.0 superseded, v3.1 published and v4.0 in review, with class chips and summaries | Pass. Document tab and full history screen. | `01`, `02` |
| 2 | A = v3.1, B = v4.0: MFA change, 2 h → 1 h, new AI clause 3.5, summary chips | Pass. Shows +1 added and 2 modified. "Changes only" keeps the section heading. The "What changed" note is labelled "AI draft · confirmed by author". | `03`, `04` |
| 3 | ع for the Arabic redline, then Side by side with aligned rows | Pass. Rows are aligned by stable key; the added 3.5 has an empty cell on the A side. Also checked: Arabic UI in dark mode, and the phone layout with A/B tabs and no sideways scroll. | `05`–`09` |
| 4 | psql as the application role: updating v3.1's summary raises an error; hash on the lock tooltip | Pass. `ERROR: immutable_version: version … is published, its content and record can't change`. The tooltip reads "Immutable — SHA-256 70b52ca3…" and copies the full hash. | `psql-immutability.txt`, `10` |
| 5 | Restore v3.0 after the v4.0 workflow, or on a second document: the editor opens with the old content and the same keys | Pass, on the second document STD-IS-0004 (v2.2 superseded → v2.3 published, D-M05-4). The restored draft keeps keys `c1-1`, `c2-1`, … and the header reads "1 clause changed since v2.3". The history lists the new draft. | `11`–`15` |
| 6 | Publish v4.0: v3.1 becomes superseded and the document page shows v4.0 | Not in the UI yet: publishing belongs to M08/M09. Covered by `VerTests.A_version_goes_from_draft_to_published…`, which checks submit, approve and publish, the supersede in the same transaction, and the document version label. | integration test |
| + | VER-06: an employee sees only the published version | Pass | `16` |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 major/minor and automatic numbering (first version 1.0, minor refused first, resubmit with a class change) | `NumberingTests`; lifecycle integration test; the change-info panel previews the next number (web unit test, E2E 2.0 / 1.7) |
| US-02 mandatory summary, author, editors | Submit checks (`change_class_required`, `change_summary_required` in the master language, `what_changed_unconfirmed`); editors recorded on submit (integration) |
| US-03 published versions immutable, verifiable hash | DB guard tests as `epms_app` (row, content tables, delete, truncate); hash on submit, checked on approve and publish; nightly `ver.hash-verify` drift test; demo step 4 |
| US-04 compare any two versions EN/AR, redline and side by side | `DiffTests` (aligner, word diff, Arabic normalisation); compare integration test (EN/AR, `different_documents` 422, invisible 404, cache for frozen pairs); E2E; demo 2–3 |
| US-05 restore as a new draft | Restore integration test (keys copied, `restoredFromVersionId`, 403 for a non-owner author, 409 with an open revision); E2E refusal; demo step 5 |
| US-06 VER-06 visibility | Integration test including the `prior_versions_visible` toggle; employee and auditor E2E |
| US-07 AI "What changed" provenance and confirmation | Integration (AI-sourced unconfirmed blocks submit); UI label; confirm checkbox in the panel |
| Concurrency | Two concurrent publishes: exactly one passes (`already_published_concurrently`) |
| Accessibility | `<del>`/`<ins>` with screen-reader prefixes; A/B picks are buttons with `aria-pressed` and labels "Use v3.1 as A"; side by side is a role table; axe EN/AR × light/dark |
| SDC-23 permissions only, no physical CSS, no literal UI text | Lint rules and the architecture test |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | UI | The selected A/B pick was invisible: the pressed style used `--ink`, which doesn't exist, so the text took the surface colour on no background. | Pressed picks use `--text` / `--surface` like the segmented control. | E2E asserts a filled background that differs from the text; `02`, `03` |
| QA-02 | Major | UI | The change-information panel had no inner padding, and its option cards overflowed the side column (the grid's minimum width was 600 px). | Panel padding; two cards side by side. | `14` |
| QA-03 | Major | Functional | The editor's change markers never refreshed after a save: they waited for a prop that only changes on reload. | The editor fires `epms:draft-saved`; the markers re-compare after the collab store debounce (D-M05-6). | E2E "clauses changed since the base version get a marker after a save" |
| QA-04 | Minor | i18n | The legend read "1 clauses changed". | Plural forms in EN and the six Arabic forms. | Browser check; parity |
| QA-05 | Minor | UI | The editor side tab "Change information" was cut off in the tab bar. | Shorter tab label "Change info" / "معلومات التغيير"; the panel keeps the full title. | `14` |
| QA-06 | Minor | Functional | A draft that only removed clauses showed no change legend. | Removed clauses count in the legend (they have nothing to mark in the draft). | `13`, `14` |
| QA-07 | Minor | UI | The timeline card icon was wrapped in two tiles and sat off-centre. | `CardHeader` gets the bare icon; the compare tile uses the same size. | `04` |
| QA-08 | Minor | Test | The M04 PDF goldens had been captured while a logo was uploaded by hand. On a clean seed (and in CI) the Arabic one failed (1568 pixels: the missing logo). | Goldens re-captured on the clean seed, which has no logo. | Visual suite 8 / 8 |
| QA-09 | Minor | Functional | Saving change info without an AI interaction id reset an existing AI confirmation even when the text didn't change. | The confirmation clears only when the text changes or a different AI id is given. | Code review; lifecycle integration test still green |

## 5. Non-functional review

- **Security:** frozen versions are guarded in the database, not only in the API. `epms_app` has no TRUNCATE. Every version endpoint answers 404 for what the caller can't see, so no existence leak. Restore checks edit rights before visibility only for holders of `doc.edit`. Hash mismatches are logged as errors and audited.
- **Audit:** `ver.change_info.set`, `ver.version.submitted` (with the hash), `ver.version.restored` and `ver.hash_mismatch`. Seeded history goes through the same transitions.
- **Performance:** see §1. Frozen pairs are cached in `ver.diff_cache`; pairs with a version in review are computed live.
- **RTL:** compare text carries `dir` and `lang` per chosen language, independent of the UI language. Mirrored layout checked in AR light and dark.
- **Responsive:** 375 px: the A/B pickers become two selects, side by side becomes A/B tabs, and the page doesn't scroll sideways (E2E).

## 6. Deferred or out of scope

| ID | Item | Reason / owner |
|---|---|---|
| O1 | Publishing v4.0 from the UI (demo step 6) | Workflow and publishing screens are M08/M09; `IVersionLifecycle` is ready and tested. |
| O2 | AI generation of "What changed" | M22. M05 stores the AI origin and the author's confirmation. |
| O3 | Restoring POL-IT-0012 v3.0 in the demo | Refused while v4.0 is in review (by design, 409 `draft_exists`); shown on STD-IS-0004 instead. |
| O4 | E2E shares the demo tenant | STD-IS-0002 and GDL-IS-0003 gain drafts on the first run; tests accept both states. Lifecycle integration tests use "test-b". |
