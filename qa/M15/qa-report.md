# M15 · Frameworks and mapping: senior QA report

| | |
|---|---|
| Module | M15 (`prompts/M15-frameworks-and-mapping.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Hocuspocus, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, Gotenberg) |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **1,056 / 1,056 passed** |
| New backend tests: `Epms.Modules.Cmp.Tests` (unit, 32) | • coverage: full / partial / none, published-only (a draft mapping doesn't count, approved-unpublished is pending), inactive frameworks excluded, equivalence on/off, one hop only, the best equivalent wins (a later Full beats an earlier Partial), a control's own mapping always wins; • import rules: duplicates within the file, codes vs the target framework (update mode), missing Arabic allowed with a warning, bad codes, bracketed codes such as `AC-2(1)`; • OSCAL parser (groups → domains, labels, nested controls, broken file); • change log added / changed / removed |
| New backend tests: `CmpTests` (19 integration tests) | permission matrix (manage / own documents / view / none); seeded frameworks match the mockup; framework, domain and control CRUD with audit and derived short codes; owners map only their own documents and coverage follows; clause mapping on the working version, including a clause that is new in the version under review; a manual mapping settles the identical AI suggestion; equivalence (self or same framework → 400, duplicate → 409, one hop); CSV import (columns not mapped 409, row errors block, clean save); OSCAL new version supersedes the old one with the change log and `Cmp.FrameworkImported`; a non-OSCAL file is refused at start; suggestions decided once by a human; **Accept all ≥ n%** maps only documents the caller may map and lists the skipped ones; deactivate keeps mappings and reactivate restores the same numbers; `ai.mapping` off → `403 feature_disabled`; evidence pack PDF + CSV audited; publication events recompute and redelivery changes nothing; tenant isolation |
| Frontend Vitest | **apps/web 99 passed** (new `cmp.test.ts`: colour helpers, heat hue bands, AA contrast of every heat value 0–100 against its ink, percentages) |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 3,679 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **245 / 245 passed** on a fresh seed, after the last changes (13 new in `cmp.spec`: seeded readiness; add a framework, domain and English-only control, then deactivate with confirmation; CSV wizard with blocking row errors; heat cell → framework filtered by domain; gaps, cross-framework and accepting an AI suggestion; the Auditor reads everything and changes nothing, CSV evidence download; the Employee has no frameworks or coverage; an owner maps a clause of her draft and removes it; axe on frameworks, coverage and control pages EN/AR × light/dark; phone layout) |
| Load | **Pass** (§5): worst read p95 215 ms over 3,198 controls and 6,101 mappings; 1,000-row imports validate in ≤ 61 ms and save in ≤ 275 ms. A 5,000-row import validates in 98 ms and saves in 1.6 s; reads at 5,150 controls and 10,098 mappings stay under 360 ms p95. |

## 2. Demo script walk-through (prompt §10)

`node qa/M15/capture.mjs` on a fresh seed; 20 screenshots in `qa/M15/screens`, each reviewed. Substitutes are listed in PROGRESS.md (D-M15-3, D-M15-11).

| Step | Screens | Result |
|---|---|---|
| 1. Compliance (Omar, D-M15-11) › Frameworks: four sample cards with rings, gaps and domain bars; QMS inactive and greyed | `01` | ok after fix #6 |
| 2. Import framework: XLSX `cloud_controls_v2.xlsx` (48 rows) into CCS in update mode; columns suggested automatically; validate **45 valid · 2 duplicates (will update) · 1 missing Arabic**; save: "48 controls saved in 6 domains" | `02`–`04` | ok after fix #11 |
| 3. CSCF › Version change log: CSC-5-1 Added, CSC-2-2 Changed (scope widened), CSC-2-9 Removed, each with its impacted documents | `05` | ok |
| 4. Coverage › Heatmap; the "Third-party" cell (50%) opens CSCF filtered to that domain (6 controls); Gaps; a control with no document shows the empty state with both actions | `06`–`09` | ok after fixes #7, #8, #12 |
| 5. Noura in the editor of POL-IT-0012 › Mapping › **Map a clause** §3.5 → CSC-1-4 Partial; the panel shows the mapping; CSC-1-4 goes from 1 to 2 documents | `10`, `11` | ok after fixes #1, #2 |
| 6. Compliance › Coverage › AI suggestions: four seed suggestions (92, 88, 76, 64%); the 92% one is already Mapped by Noura's step; **Accept all ≥ 85%** maps CSC-3-1; 76% and 64% stay new | `12`, `13` | ok after fix #2 |
| 7. Cross-framework equivalences; the Auditor (Lina) opens CSC-1-4 and downloads the control evidence pack (PDF); no add buttons, switches disabled | `14`–`16` | ok |
| Arabic dark heatmap and framework; coverage and control at 375 px | `17`–`20` | ok after fix #13 |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| M15-US-01 Create | `CmpTests` CRUD (409 `control_code_exists`, 403 for owner and auditor, audit); E2E add framework + English-only control with the "No Arabic" chip |
| M15-US-02 Import | Unit import rules + OSCAL parser; `CmpTests` CSV and OSCAL pipelines (scan, columns, validate, save, report linked, `framework.imported`); E2E CSV wizard with blocking row errors; demo `02`–`04`. The EICAR rejection is the kernel upload scan (covered by the kernel pipeline tests); the wizard shows the upload error state |
| M15-US-03 Activate / deactivate | `CmpTests` deactivate → out of the heatmap, mappings kept, reactivate → identical numbers; E2E deactivate with confirmation; demo `01`, `16` |
| M15-US-04 Map | `CmpTests` owner scope (403 `not_document_owner`), clause keys, working version, audit; unit: a draft-only mapping doesn't count; E2E owner maps a clause of her draft and removes it; employee has no Mapping tab; demo `10`, `11` |
| M15-US-05 Equivalence | Unit equivalence on/off and best equivalent; `CmpTests` 400 / 409 and coverage lent one hop; demo `14` |
| M15-US-06 Coverage | `CmpTests` seeded numbers (CSCF Governance 92%, 11/12); gaps both ways; E2E heat cell → filtered framework; auditor sees the same numbers read-only; demo `06`–`08` |
| M15-US-07 New version | `CmpTests` OSCAL v2 supersedes v1 with added 3 / changed 2 / removed 1 and impacted documents; demo `05` |
| M15-US-08 Control evidence | `CmpTests` PDF + CSV audited, employee 403; E2E auditor CSV download; demo `09`, `15`, `20` |
| M15-US-09 AI suggestions | `CmpTests` decided once, `ai.mapping` off → 403, bulk accept with owner skips; E2E accept one; demo `12`, `13` |
| M15-US-10 GRC refs | `CmpTests` refs stored verbatim, https only, at most ten; shown as tags on the control page |
| Cross-cutting RTL / 375 px | axe EN/AR × light/dark; E2E phone layout; demo `17`–`20` |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | The editor's **Map a clause** on POL-IT-0012 failed with "The document has no such clause in its current version": the server looked for clauses in the draft, then the published version, while the editor shows the version under review (v4.0, where §3.5 is new) | Mapping, the mapping importer and the seed all resolve the same working version (draft, in review or approved, else published) (D-M15-8) | `CmpTests` clause-under-review test; demo `10`, `11` |
| 2 | Major | After Noura mapped §3.5 → CSC-1-4 by hand, the identical AI suggestion stayed open and could be "accepted" again; the seeded suggestions also pointed at clause keys of the wrong version (one at a clause that doesn't exist) | A manual mapping settles the matching open suggestion as accepted; seed suggestions resolve their clause on the working version and the STD-IS-0002 one cites §1.1, which exists | `CmpTests` manual-mapping test; demo `12`, `13` |
| 3 | Major | Coverage via equivalence kept the first equivalent's level even when a later equivalent was Full | The best equivalent wins; a control's own mapping always wins | Unit `CoverageCalculatorTests` |
| 4 | Major | Control codes were unique case-sensitively (`ccs-1-1` beside `CCS-1-1`) | Case-insensitive uniqueness for domain and control codes | `CmpTests` CRUD |
| 5 | Major | OSCAL controls with brackets (`AC-2(1)`) failed the code rule, so the version change log came back empty | The code rule allows brackets | Unit import rules; `CmpTests` OSCAL |
| 6 | Major | axe: the inactive framework card at 70% opacity failed contrast | The colour bar and icons are greyed, text keeps full contrast | axe EN/AR × light/dark; demo `01` |
| 7 | Major | axe: white text on mid-range heat cells (60–85%) failed 4.5:1, and the cell's aria-label didn't contain its visible text | Opaque AA-safe tints with navy text, white only from 85% (D-M15-7); the name is the visible text with a screen-reader prefix | Unit contrast loop; axe; demo `06`, `17` |
| 8 | Major | axe: the 80%-opacity count under each heat percentage failed contrast | Solid colour at a smaller size | axe; demo `06` |
| 9 | Minor | Adding a framework without a short code whose derived code was taken failed with `framework_exists`, a dead end in the dialog | The derived code is made unique (CCS2, CCS3, …) (D-M15-9) | `CmpTests` CRUD |
| 10 | Minor | A whole-document clause label showed a dangling "·" | The label shows only `§n` when the clause has no text | Demo `11` |
| 11 | Minor | The missing-Arabic tile on the import report used the neutral tone | Warning tone (allowed, but worth a look) | Demo `03` |
| 12 | Minor | The order of equivalences on the heatmap and the control page changed between loads | Ordered by creation time, then id | Demo `14` |
| 13 | Minor | At 375 px the heatmap clipped domain names ("Governan…") and the control page squeezed "Mapped documents" beside its button | Heat rows scroll sideways with a minimum cell width (as the prompt asks); card header actions wrap under the title when the title would get narrower than 9rem (shared `CardHeader`, no change at desktop widths) | Demo `19`, `20`; desktop headers checked at 1024 px |
| 14 | Minor | The demo counted mapped cards and accepted rows before the list had refreshed | The capture waits for the list | Demo |

## 5. Non-functional

| Area | Result |
|---|---|
| Performance (load) | `node qa/M15/load.mjs`: three CSV frameworks of 1,000 controls in 10 domains each through the real wizard API (upload → scan → columns → validate → save): validate 14–61 ms, save 227–275 ms. Then 6,101 mappings in the tenant (8 frameworks, 3,198 controls), 600 reads at 20 in flight shared by Compliance and the Auditor: frameworks p95 143 ms, heatmap 152, gaps 163, summary 193, a framework's controls 159, control search 158, a control page 215, a document's mappings 168. Worst p95 **215 ms** (target 500). A second run imports one CSV framework of **5,000 rows** (validate 98 ms, save 1.6 s; budget 30 s) and reads with 5,150 controls and 10,098 mappings: worst p95 **358 ms** (a control page; heatmap 267, gaps 259, summary 295). |
| Security | Permissions only (SDC-23): `cmp.manage_mapping` scopes all / own documents / view; owners can't map or bulk-accept on documents they don't own (skipped and listed); the Auditor's reads are read-only and evidence downloads are audited; RLS on every `cmp` table; tenant isolation tested; uploads go through the kernel scan; GRC refs accept https links only. |
| Data safety | Deactivating never deletes mappings; mapped controls are retired, not deleted; a new version supersedes the old one (kept for the record) and copies mappings and equivalences by code; publication events recompute idempotently (redelivery changes nothing). |
| AI governance (BR-20) | Nothing is mapped without a human: suggestions are accepted or dismissed by a person (decided once, audited); `ai.mapping` off hides the section and refuses the endpoints. |
| i18n / RTL | All text through i18n (3,679 keys, parity ok); controls hold EN and AR titles and texts, with a "No Arabic" chip; codes stay LTR; the radar and heatmap mirror in RTL. |
| Accessibility | axe clean on frameworks, coverage (all sections) and control pages, EN/AR × light/dark; heat cells meet 4.5:1 at every value (unit-tested). |
| No regulatory text | Seed frameworks are marked "(sample)" and controls carry placeholder text; a banner on the Frameworks page says the organisation adds its own frameworks (OI-05). |
| Integration contracts | `IMappingSuggestionSink` (for M22) and `IControlEvidenceProvider` / `ICoverageQuery` (for M17/M18) documented in `backend/src/Modules/Epms.Modules.Cmp/Contracts/README.md`. |

## 6. Open items (not blocking)

- Controls are not in global search yet (D-M15-12); they arrive with the search work in M19.
- The prompt's performance line asks for coverage over 5,000 documents; the dev tenant has about 20 published documents, so the load ran with up to 10,098 mappings over those documents instead. Coverage is computed in memory from the mapping rows per request, so its cost grows with mappings more than with documents.
- The framework readiness tile on the compliance dashboard (RP) reads `ICoverageQuery` when M17 lands.
- Product-owner sign-off on the screens against `frameworks.html`, `framework.html`, `framework-import.html`, `coverage.html`, `control.html` and the editor Mapping tab.
