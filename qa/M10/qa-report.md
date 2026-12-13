# M10 · Attestation & campaigns: senior QA report

| | |
|---|---|
| Module | M10 (`prompts/M10-attestation-and-campaigns.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, collab server, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 13 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **846 / 846 passed** in a final full run on a quiet machine.<br>• An earlier run with the Playwright suite and a reseed running in parallel lost one M02 test (`AdmTests.Fifty_parallel_allocations…`) to a connection-open timeout. `AdmTests` then passed 14 / 14 on its own. |
| New backend tests: `Epms.Modules.Att.Tests` (45 unit tests) | • the demo reminder schedule (due 17 Dec → 14, 17, 20, 23 Dec; manager 24 Dec; head 31 Dec);<br>• repeats stop at the first escalation, or run to the last step when there is none;<br>• weekend sends move to Sunday;<br>• the reading-time cap per beat and by wall time;<br>• gate evaluation (scroll, time, attachments, quiz, agreement);<br>• statement rendering and hashing;<br>• minor vs major versions;<br>• campaign due dates, rolling windows and percentages. |
| New backend tests: `AttTests` (11 integration tests) | • the seed;<br>• publish → requests and the server gate: `read_proof_not_met` with what is missing, a 999 s beat capped at 20 s, `agreement_required`, `language_invalid`, `statement_changed`;<br>• the stored evidence row (language, statement, hash, user agent), its audit and outbox event, a second acknowledge giving 409, and app-role UPDATE/DELETE refused by trigger;<br>• history and evidence PDF scoped to the owner;<br>• minor vs major versions;<br>• decline with a reason, the disciplinary case and webhook validation;<br>• the sweep (manager and head escalation once, idempotent);<br>• team scope, notes and 403;<br>• campaigns: mass confirmation, eligibility, an empty launch refused, the funnel equal to database counts, remind, one escalation notification per manager, attach-not-duplicate, 403;<br>• a joiner gets the rolling campaign's published documents with the onboarding window; a leaver's open requests are cancelled (`user_left`) and kept; a retired document cancels open requests (`document_retired`) and leaves completed ones;<br>• exports (scope, CSV with BOM and formula guard, org-wide only with the permission, audit);<br>• offline records (evidence required, no future date, virus-clean, importer listed);<br>• RLS on every `att` table. |
| New backend test: `TenancyTests` (1) | An expired tenant cache entry is refreshed by exactly one of 200 concurrent callers; the other 199 keep the previous answer. |
| Frontend Vitest | **117 passed**: `apps/web` 76, `packages/ui` 36, `packages/api-client` 5.<br>• `att.test.ts`, 4 tests: mm:ss formatting, percentage tones, status tones, and merging a heartbeat answer into the panel without mutating it.<br>• The new `KpiTile` trend tone (an increase in overdue counts is red). |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 2,763 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **173 tests.**<br>• Full run on a fresh seed: 172 passed. The failure was `adm.spec` "org admin screens ar/dark" (M04): the tenant name was still empty while the backend suite and the seed were loading the machine. It passed on rerun.<br>• `adm.spec` + `att.spec` on a fresh seed: **32 / 32**.<br>• New `att.spec.ts` (17 tests): the panel (read to the end, then acknowledge, record kept in history), decline with a reason, My Acknowledgments (ring, tiles, tabs, single evidence, evidence PDF), phone layout, campaigns (cards, detail funnel, insight, departments, escalate), a new campaign (validation, mass confirmation, launch), no campaigns without the permission, My Team (search, remind selected), no team view for an employee, axe for EN/AR × light/dark on all four screens. |
| Load | **Pass** (§5): 25,000 requests in 7 s; heartbeat p95 106 ms at 400 beats/s; team page p95 155 ms. |

## 2. Demo script walk-through (prompt §10)

Screens are in `qa/M10/screens/`, captured by `node qa/M10/capture.mjs [step]` on a fresh seed.

| Step | Screens | Result |
|---|---|---|
| 1. Reem publishes POL-IT-0012 with read-proof to everyone; requests are created; Sara's bell shows the new item | `01` | ok: 2,480 requests; bell entry "Acknowledgment required" |
| 2. Sara opens the document: progress rows locked, scroll to the end, reading time met, Acknowledge modal with the statement, done card | `02`–`05` | ok. The quiz step uses the interim gate (D-M10-2, M11) |
| 3. Arabic content on POL-LG-0004: the statement is in Arabic; history shows the language "العربية" | `06`, `07` | ok |
| 4. My Acknowledgments: ring %, monthly bars, tiles, evidence PDF | `08`, `my-acknowledgments.pdf` | ok: rows sorted by completion date, localised status, page "n / total" footer |
| 5. Khalid (manager, D-M10-1) on My Team: selects 3 overdue people and reminds them with a note | `09`–`11` | ok: toast "Reminders sent to 3 people"; the overdue trend chip is red |
| 6. Reem on Campaigns → Annual Code of Conduct 2026: hero ring, funnel, daily chart, departments, non-completers; Escalate to managers; new campaign with mass confirmation | `12`–`15` | ok: escalation sends one notification per manager (D-M10-8) |
| 7. A request is moved 24 days back (dev sweep, D-M10-3); Mailpit shows the reminder and escalation e-mails | `16` | ok: after the seed-history fix (§4 #3), the first sweep sends only today's milestones |
| 8. Arabic + dark on the four screens; phone | `17`–`22` | ok after fixes 7–10 (§4) |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 Auto-assign | `AttTests` publish → one request per person and version, joiner and leaver handlers; demo `01` |
| US-02 Read-proof | Unit gate and heartbeat caps; `AttTests` `read_proof_not_met` with what is missing and the 20 s cap; E2E panel; demo `02`, `03` |
| US-03 Quiz gate | Unit gate (`quiz_not_passed`); interim `IQuizGate` until M11 (D-M10-2) |
| US-04 Immutable evidence | `AttTests` stored fields, statement hash, 409 on a second acknowledge, UPDATE/DELETE refused by trigger, audit `att.attestation.completed` |
| US-05 Decline | `AttTests` `reason_required`, `Att.Declined`, owner notification; E2E decline |
| US-06 Reminders and escalation | Unit schedule (acceptance example, weekend shift, stop at escalation); `AttTests` sweep idempotency; demo `16` |
| US-07 Campaigns | `AttTests` mass confirmation, funnel equal to database counts, remind, escalate, empty launch refused; E2E campaigns and new campaign; demo `12`–`15` |
| US-08 Joiners | `AttTests` a provisioned Finance joiner gets every published document of the rolling campaign, due no earlier than 14 days out |
| US-09 Minor vs major | Unit and `AttTests`: minor versions move open requests to the new version, major versions cancel and re-ask |
| US-10 Export | `AttTests` CSV (BOM, formula guard), PDF, scopes, 403, audit `att.evidence.exported` |
| US-11 Team | `AttTests` scope (404 outside the reporting line), note length, 403 for employees; E2E My Team; demo `09`–`11` |
| US-12 Offline | `AttTests` evidence required, no future date, clean scan, importer `att.offline` (SDC-24) |
| US-13 Disciplinary link | `AttTests` an HR case opens on decline when the document type has the link; webhook URL must be https; only `config.documents` may change it; the secret is never returned |
| US-14 My history | E2E My Acknowledgments and evidence PDF; demo `08` |
| US-15 Leavers and retired documents | `AttTests` leaver (`user_left`) and retired document (`document_retired`) cancel open requests with the reason and time; row counts unchanged; completed rows stay completed |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Critical | Evidence and export endpoints answered 500: the audit write ran outside a unit of work | Audit records written inside `uow.ExecuteAsync` | AttTests export |
| 2 | Major | "Escalate to managers" sent one notification per person (185 for one manager) and took more than 10 s | One `campaign.escalation` per manager naming their people; bulk update; 2,394 people in 2.4 s | AttTests, E2E |
| 3 | Major | The first sweep after seeding sent 761 reminders and 1,475 escalations: past milestones of seeded requests had no log | The seed writes the past reminder history (`reminder_log`) and the overdue status and escalation level | Sweep after seed: only today's milestones |
| 4 | Major | Heartbeat p95 6.5 s at 400 beats/s: every beat counted the publication's whole audience (25,000 rows) and rebuilt the full panel | `IPublicationReader.AttestationSettingsAsync` (one indexed read); the beat returns only progress and gate state, merged into the panel on the client | Load: p95 106 ms |
| 5 | Major | Under load, requests failed with 500 (pool timeout) when the 30 s tenant cache expired: every request queried the 10-connection resolver pool at once | Single-flight refresh, so the other callers keep the previous answer (unit tested with 200 callers) | Load: 0 failures |
| 6 | Major | A second acknowledge of a completed request answered 200 | 409 `attestation_closed` (D-M10-9) | AttTests |
| 7 | Major | Colour contrast (axe): the amber "due soon" text | `--warning-ink` | axe EN/AR × light/dark |
| 8 | Minor | Arabic chart legends overlapped: the SVG inherited `rtl` and anchored its text backwards | `.chart-box svg { direction: ltr }` (the chart options already mirror axes) | Browser AR, demo `21` |
| 9 | Minor | Arabic "Completion by document" cut off the 100 % labels | Label margin mirrored in RTL | Browser AR, demo `19` |
| 10 | Minor | Campaign date range arrow pointed the wrong way in Arabic | `att.cp.range` per language (`←` in Arabic) | Browser AR |
| 11 | Minor | Team overdue trend "+41" was green | `KpiTile` trend `tone` (increase = bad), used for overdue on My Team and Campaigns | Vitest, demo `09` |
| 12 | Minor | The team cell read "Overdue 1 overdue" | One flag with the count | Demo `09`, `19` |
| 13 | Minor | Evidence PDF rows were unsorted, statuses were raw keys, and the footer touched the page edge | Sorted by completion date, localised statuses, padded "page / total" footer | PDF reviewed |
| 14 | Minor | A launch that assigned nobody created an empty campaign | 422 `campaign_nothing_to_assign` (D-M10-6) | AttTests |
| 15 | Minor | Test isolation: the empty-campaign check used POL-HR-0003, which AutTests puts under revision; ntf.spec's bounce banner was diluted by M10 e-mails | Sara's POL-LG-0004 request is used; the bounce test adds signed bounces until the rate passes 2 % (D-M10-12) | Backend and E2E suites |

## 5. Load

`node qa/M10/load.mjs 25000 2000` on the dev stack (Windows, Docker Desktop):

| Check | Target | Result |
|---|---|---|
| Publish to 25,000 synthetic people → one request each (outbox job, `unnest` inserts) | < 300 s | **25,000 requests in 7.0 s** |
| Background work from that publish (25,000 "assigned" notifications and e-mails) drained | measured | 94 s |
| Heartbeat, open loop: 2,000 readers each beating every 5 s (three times the panel's 15 s rate, so it stands for 6,000 simultaneous readers, 400 beats/s), sent straight to the API | p95 < 200 ms | p50 13 ms, **p95 106 ms**, 0 failures (p95 by beat: 183 / 20 / 25 / 24 / 25 ms) |
| Heartbeat saturation (informational): 200 readers beating back to back | n/a | ≈ 1,000 beats/s |
| My Team for a manager with 1,998 direct and indirect reports | p95 < 1 s | p50 135 ms, **p95 155 ms** |

The heartbeat check runs once the background queue is quiet; while the 25,000 notifications are still being sent, beats queue behind them (first-beat p95 several seconds). That case was measured in M07 (25,000 notifications in 13 s) and is recorded as open item R-M10-1. Synthetic users and their rows are removed at the end.

## 6. Non-functional checks

| Area | Check | Result |
|---|---|---|
| Security | Every endpoint requires `att.attest`, `att.view_status` (scoped), `att.manage_campaigns`, `evidence.export` or `config.documents`; no role names (lint); another person's request or evidence is 404; RLS on every `att` table | ok |
| Integrity | Acknowledgment rows are immutable (trigger) and carry the exact statement and its hash; the server re-checks every gate; reading time is capped per beat and by wall time; one request per person and version | ok |
| Privacy | The webhook secret is never returned (`hasSecret` only); the CSV export guards against formula injection | ok |
| Reliability | Sweep idempotent (reminder log key); assignment, joiner, leaver and version handlers run as outbox jobs; bulk escalation | ok |
| Performance | §5 | ok |
| Accessibility | axe clean on the panel, My Acknowledgments, Campaigns, campaign detail and My Team, EN/AR × light/dark | ok |
| i18n / RTL | No literal strings; logical CSS only; Almarai in Arabic; charts mirrored with readable legends and labels; codes isolated LTR | ok |
| Responsive | 375 px My Acknowledgments and the panel: no horizontal scroll (E2E) | ok |

## 7. Open items

- Quizzes: the gate is interim until M11 (D-M10-2); no seeded publication requires a quiz.
- R-M10-1: right after a publish to 25,000 people, heartbeats wait behind the notification fan-out for about 90 s on the dev box. Production sizing (separate worker nodes for jobs) belongs to M20/M23.
- The HR disciplinary webhook secret sits in the tenant's RLS-protected settings row; moving it to the secrets store is O3 (D-M10-11).
- E2E specs share the demo tenant and expect a fresh seed (D-M10-12): `att.spec` declines and launches, so a second run without a reseed fails on that data.
- Pre-existing: "1 views" in the document header uses no plural form (M03).
- Seed: completions before a campaign started are dated on its first day, so the daily chart opens with a tall first bar.
