# M12 · Employee portal: senior QA report

| | |
|---|---|
| Module | M12 (`prompts/M12-employee-portal.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS) |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). A burst above about 250 simultaneous feeds degrades to partial feeds on the dev box (R-M12-1, §5). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **903 / 903 passed** |
| New backend tests: `Epms.Modules.Prt.Tests` (22 unit tests) | • stats in priority order, at most four, skipping what the role lacks (employee, manager); • greeting by hour (05, 11, 12, 16, 17, 23, 04); • greeting name: first name, or the full name after a title (EN and AR); • feed sort: overdue first, then due date, no date last; • tabs: All plus only types with rows; • ring percent rounded half away from zero; • question length rules and language detection |
| New backend tests: `PrtTests` (10 integration tests) | • the feed merges every source and Faisal's count equals his rows; • a slow source (2 s, ignores cancellation) and a failing source are left out and named in `partial`, the response stays under a second; • sources receive the caller only; • the hero for Sara, Noura and Reem; • **contract kit** run on every registered `ITaskSource` (type, unique keys, app routes, known status and CTA, nothing for a stranger, cancelled call throws); • ask, answer and promote with visibility (404 for others), 403 for the asker answering, 409 states, the notifications; • a delegate of the owner sees and answers; • Confidential reads audited once per 30 minutes, internal documents never; • "applicable to me" includes assigned documents, external people forced to it; • `prt.owner_question` RLS isolates tenants |
| Frontend Vitest | **apps/web 87 passed** (new `prt.test.ts`, 5: the hero date line in Gregorian • Hijri matches the spec example, each calendar alone, Arabic with Latin digits, no day shift by time zone; `daysUntil`), plus the new page-key test in `nav.test.ts`; other packages unchanged and green |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 3,082 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **201 tests** (17 new in `prt.spec`: Sara's feed and hero, Faisal's mixed feed and table width, the timed acknowledgment, ask the owner end to end, library, 360 px × 4 pages, axe × 8).<br>• First full run on a fresh seed: 199 passed; the 2 failures were fixed (#13, #14).<br>• Second full run on a fresh seed: 199 passed; both earlier failures pass. The 2 failures were the first two `adm.spec` tests straight after the API restart (tenant name not yet loaded, cold start); rerun: `adm.spec` 15 / 15 passed. |
| Load | **Pass with an open risk** (§5): 5,000 sessions over 60 s, `/prt/tasks` p95 15 ms; bursts above about 250 at once degrade to partial feeds (R-M12-1) |

## 2. Demo script walk-through (prompt §10)

`node qa/M12/capture.mjs` on a fresh seed; 20 screenshots in `qa/M12/screens`, each reviewed.

| Step | Screens | Result |
|---|---|---|
| 1. Sara lands on My Tasks: date with Hijri, "Good evening, Sara", 5 to acknowledge / 1 overdue / 7 done this year, ring 58 % (7 of 12); the overdue Acceptable Use Policy first with the green Read | `01` | ok |
| 2. Read → document page, content switched to العربية (interface stays English); the knowledge check passed (by API, D-M12-10); read to the end and 3 minutes of reading; I acknowledge | `02`–`04` | ok: 189 s, of which 180 s is the publication's minimum reading time |
| — Back on My Tasks: row gone, badge 5 → 4, ring 58 % → 67 %, overdue 0 | `05` | ok |
| 3. Ask the owner on §3.3 (clause list in the reading language); Noura's inbox; she answers and promotes with Arabic; Sara sees the answer in My questions; the FAQ entry shows "From a reader's question" | `06`–`10` | ok after fixes #2, #3 |
| 4. Library: Applicable to me 18 < All I can access 23; filter by Information Technology; star a document; My acknowledgment column | `11`–`13` | ok |
| 5. Faisal: approvals and acknowledgments in one feed; Approve tab | `14`, `15` | ok after fix #1 |
| 6. 360 px EN light and AR dark (no horizontal overflow, rows as cards, 44 px buttons); Arabic dark desktop; document page on a phone | `16`–`20` | ok |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01/02 Feed | `PrtTests` feed, partial, caller-only, contract kit; unit sort and tabs; E2E Sara (overdue first, primary CTA, only tabs with rows) and Faisal (mixed feed, Approve tab, CTA to `/approvals/WT-…`) |
| US-03 Hero | Unit stats and greeting; `PrtTests` hero per persona; Vitest date line; E2E greeting, Hijri, stats ≤ 4, ring |
| US-04 Library | `PrtTests` applicable-to-me with assigned documents and the external rule; E2E Applicable < All, my acknowledgment chips; demo `11`–`13` |
| US-05 Document page | Existing M03/M10/M11 tests; E2E overdue flag and quick actions |
| US-06 Language | Existing M06 tests; demo `02` (Arabic content, outdated-translation flag), `10` |
| US-07/08 Ask the owner | `PrtTests` ask/answer/promote/delegate/RLS; E2E end to end with two users; demo `06`–`10` |
| US-09 Responsive | E2E 360 px on `/tasks`, `/library`, `/documents/POL-IT-0012`, `/acknowledgments`; CTA ≥ 44 px; demo `16`, `17`, `20` |
| US-10 Usability | E2E timed (under 2 minutes for a scripted user); human protocol `docs/usability/M12-protocol.md` (not CI-gated, D-M12-9) |
| US-11 Favourites and recent | Existing M03 tests; demo `13`; Recent updates card |
| US-12 Read audit | `PrtTests` once per 30 minutes, internal never |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | Faisal's task table pushed the Review/Read buttons out of the card at 1440 px: a long workflow step name widened the title cell (a `max-width` on a table cell does not cap it) | The width cap sits on the block inside the cell; the Task and Status columns (which repeat the tab, icon and due cell) show from 2xl | Measured at 1024, 1280, 1440, 1536, 1920 px: table = box; E2E asserts it at 1280/1440/1536 |
| 2 | Major | The owner inbox `/documents/questions` was treated as a document page: "Policy Library" highlighted and titled instead of Documents | `/documents/questions` joins `/documents/import` as a Documents page | Vitest page-key test; demo `07` |
| 3 | Major | Promoted questions in the FAQ carried the chip "From the quiz" | Label "From a reader's question" / "من سؤال أحد القرّاء" | Demo `10` |
| 4 | Major | Task sources ignored an already-cancelled call (contract kit) | Each source checks the token first | `PrtTests` contract kit |
| 5 | Major | Question notifications were not checked after the outbox ran (test read before dispatch) | Test dispatches the outbox before asserting | `PrtTests` |
| 6 | Major | Widening `/requests` to `att.attest` put it in the investigator's menu, which the mockup does not show | Rule reverted (D-M12-7); every employee template already has `exc.request` or `vio.report` | `nav.test.ts` mockup menus |
| 7 | Minor | The ask modal listed clauses in English for an Arabic reader; a question typed in English was stored as Arabic | Clause list in the reading language; language read from the text (D-M12-5) | Browser; unit `LanguageOf` |
| 8 | Minor | "(optional)" was shown on the required Arabic FAQ fields | Shown only when Arabic is not required | Browser; demo `08` |
| 9 | Minor | The answer drawer closed after answering (the question leaves the Open list) | The drawer loads its question by id | E2E ask-the-owner |
| 10 | Minor | Library table overflowed inside its card at 1440 px | Owner name from 2xl, narrower title | Browser: 1117 = 1117 |
| 11 | Minor | `/prt/home` 500: a `DateTimeOffset` with +03:00 written to Postgres | Start of year converted to UTC | `PrtTests` hero |
| 12 | Minor | Test: the axe test switched user inside one page (prime applies once) | One test per user | E2E axe × 4 combos |
| 13 | Minor | Full suite: `shell.spec` compared the whole menu text, which now carries the My Tasks count ("My Tasks5") | Compares the labels, and asserts the count is shown | Full E2E |
| 14 | Minor | Full suite: the ask-the-owner E2E promoted a FAQ onto the seeded POL-IT-0012, so `trn.spec` (which counts its seeded FAQs) saw 3 instead of 2 | The E2E publishes its own document and asks there | Full E2E |
| 15 | Minor | Demo: the demo question repeated the seeded question's wording, and the star unstarred a seeded favourite | Distinct wording; star an unstarred document | Demo `09`, `13` |

## 5. Load

`node qa/M12/load.mjs <sessions> <spreadSeconds>`: each session is a real seeded person (2,560 active in Nour) opening My Tasks (`/prt/tasks`, then `/prt/home`). Read-only. Three task sources today (attest, approve, publish); M13, M14 and M16 add theirs.

| Check | Target | Result |
|---|---|---|
| 5,000 sessions over 60 s (open loop, 167 req/s) | p95 < 500 ms | `/prt/tasks` p50 11 ms, **p95 15 ms**, p99 19 ms, 0 errors, 0 partial; `/prt/home` p95 19 ms |
| 100 at the same instant | measured | p95 228 ms, 0 partial |
| 250 at the same instant | measured | p95 489 ms, 0 partial |
| 500 at the same instant | measured | p95 1.1 s, 279 partial, 0 errors |
| 1,000 at the same instant | measured | p95 1.9 s, 884 partial, 0 errors |

Each feed opens one database connection per source (sources run in parallel in their own scopes), and the dev box's app pool is 50 connections. Above about 250 simultaneous feeds, sources wait for a connection beyond their 300 ms limit and are left out: the page shows the rows it has and the "some items couldn't load" note, and nothing fails. Remedy with server sizing (pool, replicas) in M20/M23 (R-M12-1).

## 6. Non-functional checks

| Area | Check | Result |
|---|---|---|
| Security | Questions visible only to the asker, the owner, the owner's delegate of the day and `pub.publish_retire` (404 otherwise); answer and promote rights checked on the server; RLS on `prt.owner_question` with no DELETE grant; no role-name checks | ok |
| Privacy | The FAQ never names the asker; the owner inbox shows the asker only to those allowed | ok |
| Audit | Ask, answer, promote audited; Confidential/Restricted reads audited once per 30 minutes (AUD-01) | ok |
| Reliability | A failing or slow source never breaks the page (`partial`); the badge count follows the feed | ok |
| Performance | §5 | ok with R-M12-1 |
| Accessibility | axe clean on My Tasks, the owner inbox and the answer drawer, EN/AR × light/dark; 44 px touch targets on phones | ok |
| i18n / RTL | No literal strings; logical CSS only; Almarai in Arabic; Hijri (Umm al-Qura) date with Latin digits; codes isolated LTR | ok |
| Responsive | 360 px without horizontal scroll on four portal pages (E2E, demo) | ok |

## 7. Open items

- R-M12-1: bursts above about 250 simultaneous feeds exhaust the dev box's 50-connection pool; feeds come back partial (no errors). Spread over a minute, p95 is 15 ms. Server sizing in M20/M23.
- "Ask the AI assistant" (task card and quick action) waits for the assistant (M22, D-M12-8).
- Review, exception and other task sources arrive with M13, M14 and M16; the contract kit checks them automatically.
- The usability study with real people is a protocol (`docs/usability/M12-protocol.md`), run before release; not CI-gated.
- Minor: the document page ignores `?tab=` in the URL (links open on Content); the toast can cover the drawer footer for a few seconds; Arabic dates in Recent updates use the numeric format while the task table uses the month name.
- Carried over: `att.spec`, `trn.spec` and `prt.spec` expect a fresh seed (D-M10-12).
