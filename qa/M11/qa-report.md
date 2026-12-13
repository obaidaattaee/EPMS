# M11 · Training & quizzes: senior QA report

| | |
|---|---|
| Module | M11 (`prompts/M11-training-and-quizzes.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, collab server, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 13 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). The 2,000-submission burst is above its latency target for the same reason as M08's R-M08-1 and is recorded as open risk R-M11-1 (§5); spread over a minute, the same 2,000 submissions meet it with a wide margin. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **869 / 869 passed** in a full run after the importers were added. |
| New backend tests: `Epms.Modules.Trn.Tests` (12 unit tests) | • scoring: single and true/false are one point for the correct option; multiple choice needs exactly the correct set; rounding half away from zero; unanswered counts as wrong;<br>• attempts left counts grants and never goes negative;<br>• completeness: one answer per served question, one option for single choice;<br>• question validation (each rule) and settings validation (pass mark, attempts, bank size);<br>• readiness: an unaccepted AI draft, or no accepted question, keeps a quiz from being ready;<br>• the author's order is kept without randomise; randomise shuffles questions and options reproducibly per seed;<br>• a bank draw serves the fixed questions plus distinct bank questions;<br>• highlights round-trip through bullets. |
| New backend tests: `TrnTests` (7 integration tests) | • the seed: both quizzes, the learning aids (one promoted FAQ) and the LMS link; the locked v3.1 quiz points at the newer editable draft;<br>• the builder: validation per question, true/false fixed at two options, `quiz_locked` after publish, AI drafts accepted (with `accepted_by`/`accepted_at` and audit) or discarded, 403 without edit rights;<br>• `missing_translation:ar` on a bilingual document; copy-forward never copies attempts;<br>• the runner end to end: no open request is 403, a preview doesn't count, the panel asks for the quiz and `quiz_not_passed` blocks acknowledging; the start response contains no "correct" anywhere; reload reuses the attempt; `answers_incomplete`; 75 % with one attempt left and no review; idempotent replay; a submitted attempt is immutable in the database; the final failure (`final`, `no_attempts_left`, owner notified once); statistics; the extra attempt (reason required, audited, a manager can't grant it, `attempts_remaining`); the pass with the review, `quiz_already_passed`; acknowledging on that version only;<br>• LMS completions need the client scope and are idempotent by external reference;<br>• learning aids need both languages; AI drafts stay hidden until accepted;<br>• importers (SDC-24): questions and LMS completions dry-run with row errors, commit, rerun unchanged; an employee can't use the question importer. |
| Changed backend tests | `PubTests`: the quiz is made ready before the happy-path publish with the quiz required (D-M11-9). `AdmTests`/`LibTests`: seed checks ignore documents created by other tests (D-M11-11). |
| Frontend Vitest | **205 passed**: `apps/web` 81 (new `trn.test.ts`, 5: blank questions, retyping to true/false, marking the correct option, the save payload, error mapping), `packages/ui` 36, `packages/editor` 39, `packages/permissions` 38, `packages/api-client` 5, `apps/collab` 6. |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 2,954 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **184 tests.**<br>• Full run on a fresh seed: 183 passed. The failure was `ntf.spec` "signed bounce" (M07): its setup added at most 20 bounces, too few to pass 2 % of the ~6,250 e-mails a full suite now sends. The cap is now 300 (setup only, the banner assertion is unchanged), and it passes.<br>• After the last fixes, `trn` + `att` + `pub` + `aut` on a fresh seed: 37 passed and one builder test failed on a reload race in the test (§4 #9). After the fix, `trn` + `aut` passed **27 / 27**, and `trn` repeated twice passed **22 / 22**.<br>• New `trn.spec.ts` (11 tests): the builder (new draft, validation per question, ready on save, settings persist, preview); AI drafts on the next version and the locked published quiz with "open draft"; an employee can't open the builder; the knowledge check (fail with an attempt left, retry, pass, acknowledge; the owner's statistics: 2 attempts, pass rate 100 %, average 75 %, most-missed "lost device"); the Summary & FAQ tab in EN and for Arabic readers; phone without horizontal scroll; axe for EN/AR × light/dark on the builder and the document page. |
| Load | **Pass with an open risk** (§5): spread over 60 s, submit p95 24 ms; all at once, p95 11.3 s (R-M11-1). Scoring is exact in both. |

## 2. Demo script walk-through (prompt §10)

Screens are in `qa/M11/screens/`, captured by `node qa/M11/capture.mjs` on a fresh seed.

| Step | Screens | Result |
|---|---|---|
| 1. Noura opens the v4.0 quiz: two seeded questions plus two AI drafts (violet bar, "AI draft"); she accepts one and discards one | `01`, `02` | ok. "Generate with AI" is shown disabled until the AI assistant lands (D-M11-6) |
| 2. A true/false question on §3.6 with Arabic (ع toggle); pass mark 80 %, 2 attempts, randomise; Save; Preview | `03`–`05` | ok: "Quiz saved and ready"; the preview says it doesn't count and shows the review |
| 3. Learning panel: summary, highlights and 2 FAQs in EN/AR | `06` | ok, after fix #5 (§4) |
| 4. v4.0 is approved and published to Finance with the quiz required; Sara fails (75 %, one attempt left), retries, passes (100 %) and acknowledges | `07`–`12` | ok. The wizard's Attestation step shows the knowledge-check row (4 questions · 80 % · 2 attempts) with the toggle on and the Edit quiz link. The seeded v4.0 is in review with an outdated Arabic translation and an unaccepted AI clause (M05/M06 seed), so the capture first cancels that review, brings the translation up to date, accepts the clause and resubmits, all by API (D-M11-15). Sara's profile language is Arabic, so she switches the reading toggle to EN for this walk-through |
| — Summary & FAQ tab after acknowledging | `13` | ok |
| 5. Noura: the quiz is locked once published; Statistics: 2 attempts, pass rate 100 %, average 88 %, most missed "Where may you store Confidential files?" (50 %) | `14`, `15` | ok: (75 + 100) / 2 = 87.5 → 88 % |
| 6. Arabic + dark: builder, runner, Summary & FAQ; phone builder | `16`–`19` | ok: mirrored layout, Arabic text RTL, English question text kept LTR in the builder; on a phone a long question is cut off inside its single-line field (open item, Minor) |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 Builder | Unit question validation; `TrnTests` builder (no correct option, true/false fixed, `missing_translation:ar`, 403, `quiz_locked`); E2E builder; demo `01`–`04` |
| US-02 Pass mark and attempts | `TrnTests` 75 % twice → `final`, owner notified, acknowledge blocked; extra attempt with reason and audit; demo `10`, `11` |
| US-03 Randomise and bank | Unit randomise (reproducible per seed, author order without it), bank draw distinct, `bank_too_small` in settings validation |
| US-04 Runner | `TrnTests` Arabic text served to an Arabic reader, `answers_incomplete`, no "correct" in the start response, idempotent submit; E2E runner (Submit disabled until all are answered); demo `09`, `17`. Submit p95 24 ms at 33/s (§5) |
| US-05 Version binding | `TrnTests` the pass counts on that version only; Att's `IQuizGate` asks per version |
| US-06 AI drafts | Unit readiness; `TrnTests` accept (`accepted_by`, `accepted_at`, audit) and discard; drafts never served (preview leaves them out); E2E; demo `01`, `02` |
| US-07 Learning aids | `TrnTests` both languages required, unaccepted AI drafts hidden; E2E Summary & FAQ tab EN and Arabic; demo `06`, `13`, `18` |
| US-08 Promoted FAQ | `TrnTests` seed: the promoted FAQ is flagged `promoted` (the M12 caller arrives with M12) |
| US-09 LMS | `TrnTests` scope required (403), completion recorded, repeat by external reference ignored; importer `trn.lms_completions` |
| US-10 Statistics | `TrnTests` statistics and who may grant; E2E statistics; demo `15`. Access per D-M11-2 |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | The locked published quiz offered no "open draft" link when the next version was in review: only drafts counted as newer editable versions | Any editable status (draft, in review, approved; D-M11-1) newer than the locked version | `TrnTests` seed, E2E |
| 2 | Major | The Summary & FAQ tab laid out its English headings right-to-left when the reading language was Arabic | `dir`/`lang` applied to the content elements only; the container carries `data-lang` (D-M11-10) | Browser, E2E, demo `18` |
| 3 | Major | Importing questions failed at commit with "unauthenticated": the commit job has no signed-in user | Edit rights are checked for every version in the file when the dry run and the commit are requested (`IImportAuthorizer`); the job writes through a trusted path that records the importing user when there is one (D-M11-12) | `TrnTests` importers |
| 4 | Major | A row naming an unknown document, user or LMS link would fail the whole import at commit | Such rows are row errors in the dry run (`IImportBatchRules`): `document_not_found`, `quiz_locked`, `user_not_found`, `lms_link_not_found` | `TrnTests` importers |
| 5 | Major | The learning panel was read-only once the version left draft (in review), although the API accepts the save; an API error left the panel on a loading skeleton forever | The panel follows the server: a 403 shows the forbidden state, anything else is editable (learning aids stay editable after draft, D-M11-13); errors are checked before the loading state | Demo `06`, E2E |
| 6 | Minor | Lint: the literal "ع" on the Arabic toggle | `trn.b.arGlyph` key | ESLint |
| 7 | Minor | Test isolation: `TrnTests` documents shifted the next IT code and the library count expected by `AdmTests`/`LibTests`; `PubTests` published with the quiz required before a quiz existed | OPS department and a "Test · " title filter (D-M11-11); `PubTests` readies the quiz first | Backend full run |
| 8 | Minor | `ntf.spec` bounce banner: the setup cap of 20 bounces was too low for a full suite's e-mail volume | Cap 300 with a 180 s test timeout; the banner assertion is unchanged | `ntf.spec` |
| 9 | Minor | `trn.spec` builder test reloaded before the save had finished (Save is also disabled while the request is in flight) | The test waits for the save response | `trn.spec` ×2, `trn` + `aut` |
| 10 | Minor | The design kit had no samples of the new learning components | "Learning" section with the quiz questions and learning content, text from i18n | Typecheck, browser |

## 5. Load

`node qa/M11/load.mjs 2000 [spreadSeconds]` on the dev stack (Windows, Docker Desktop). 2,000 synthetic people in the LOAD unit get a new policy with a 5-question quiz, published with the quiz required. Half answer correctly, half pick a wrong option on every question.

| Check | Target | Result |
|---|---|---|
| Publish to 2,000 → requests, notifications drained | measured | 2,000 requests; background drained in 6–187 s (the 187 s run followed the burst run's queue) |
| 2,000 attempt starts sent at the same instant | measured | p50 5.1–6.5 s, p95 8.2–10.6 s |
| 2,000 submissions spread over 60 s (33/s, open loop) | p95 < 500 ms | p50 18 ms, **p95 24 ms** |
| 2,000 submissions sent at the same instant (burst) | p95 < 500 ms | p50 6.1 s, **p95 11.3 s**: above target, open risk R-M11-1 |
| Scoring under load (both runs) | exact | 1,000 / 1,000 correct → passed with 100; 1,000 / 1,000 wrong → failed with 0 and one attempt left; 2,000 attempts stored; nobody with two |
| Statistics over 2,000 attempts | measured | pass rate 50 % in 34–40 ms |

Each submission writes an audit record, and the audit chain is one serialized chain per tenant (D-M08-16). A burst therefore queues on that chain at about 180 submissions per second. A single submission is ~20 ms. This is the cause of M08's R-M08-1, and its remedy (chain lanes) belongs to the NFR hardening pass. Synthetic users and their rows are removed at the end.

## 6. Non-functional checks

| Area | Check | Result |
|---|---|---|
| Security | Builder needs edit rights on the document (403), statistics and grants per D-M11-2, LMS completions need `trn.completions.write`, importers check their permission and every version's edit rights; no role names (lint); RLS on every `trn` table | ok |
| Integrity | Answers are scored on the server; the start response never carries correct flags; correct answers are shown only after a pass or in a preview; submitted attempts are immutable (trigger); one open attempt per person and version (advisory lock); submit idempotent; a pass counts for its version only | ok |
| Reliability | `Pub.VersionPublished` freezes the quiz; importer reruns are unchanged; LMS completions are idempotent by external reference | ok |
| Performance | §5 | ok with R-M11-1 |
| Accessibility | axe clean on the builder and the document page with the Summary & FAQ tab, EN/AR × light/dark (`trn.spec`); the publish wizard keeps its M09 axe checks; the pass-mark slider announces "90 percent" | ok |
| i18n / RTL | No literal strings; logical CSS only; Almarai in Arabic; quiz text follows the reading language, interface text the interface language; codes and § references isolated LTR | ok |
| Responsive | 375 px builder without horizontal scroll (E2E) | ok, with the long-question open item |

## 7. Open items

- R-M11-1: 2,000 submissions in the same instant give p95 11.3 s on the dev box, because the per-tenant audit chain is serialized (same cause as R-M08-1). Spread over a minute, p95 is 24 ms. The remedy (audit chain lanes) belongs to the NFR hardening pass (M20/M23).
- "Generate questions with AI" waits for the AI assistant (M14/M22, D-M11-6); LTI 1.3 launches wait for integrations (M20, D-M11-7).
- Promoting an answered question to the FAQ is a contract (`IFaqWriter`); its caller arrives with M12.
- Minor: on a phone, a long question text is cut off inside its single-line field in the builder (it scrolls inside the field). A growing text area would read better.
- Seed: v4.0 of POL-IT-0012 is seeded in review with an outdated Arabic translation and an unaccepted AI clause (M05/M06/M08 demos), while M11 §11 expects a draft. The capture handles it by API (D-M11-15).
- Carried over: `att.spec` and `trn.spec` expect a fresh seed (D-M10-12).
