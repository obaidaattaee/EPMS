# M16 · Violation reporting: senior QA report

| | |
|---|---|
| Module | M16 (`prompts/M16-violation-reporting.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Hocuspocus, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, Gotenberg) |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). The OWASP ZAP baseline named in the prompt's test plan was not run on this machine (R-M16-1, §6). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **1,110 / 1,110 passed** (after the last changes, including migration `0002`) |
| New backend tests: `Epms.Modules.Vio.Tests` (unit, 20) | key format `VC-XXXX-XXXX` with only unambiguous symbols, ≥ 40 bits and an even spread; typed keys normalised (spaces, dashes, case, look-alikes); Argon2id verifies only the same key and is salted; the HMAC lookup is stable per tenant and differs across tenants; malformed stored hashes never verify; lockout (nothing under 10 failures, then doubling up to a day) and the per-client limit (5 in 15 min); the status machine (allowed, refused, reopen = closed → investigating); reporters see "Closed" without the outcome unless the tenant opts in; anonymous times rounded down to the hour; k-anonymity buckets under 3 merge into "other" and totals are preserved |
| New backend tests: `VioTests` (9 integration tests) | an anonymous report leaves no identity in the case row, audit, outbox, notifications or logs; a named report is listed for its reporter only; validation and permissions (the tenant admin opens settings but not cases, Compliance gets 403 on both); a mis-granted `vio.manage_cases` still sees no cases, and every case read is audited; Postgres RLS returns only team cases; follow-up shows messages (in order, after the hour rounding) but never team notes, with double-submit CSRF and 401 after Leave; closing needs a finding and the reporter sees "Closed"; wrong keys get one generic answer and are rate limited per client (429 after 5); public pages refuse any identity (`400 identity_not_accepted`) and stay anonymous when a foreign cookie is present |
| Architecture | **9 / 9** including the new `Violations_are_never_indexed_for_search` (no `ISearchIndexer` in `vio`, no dependency on `Epms.Kernel.Search`) |
| Permission matrix | `packages/permissions` **49 passed**: every role template checked against `docs/srs-permission-matrix.yaml`, which now holds `vio.report`, `vio.manage_cases`, `vio.assign_cases`, `vio.configure` |
| Frontend Vitest | **apps/web 99 passed** |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 3,865 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **255 / 255 passed** on a fresh seed, after the last changes (10 new in `vio.spec`: anonymous report from a policy, not in Sara's list, key opens it with no sign-in and no third-party hosts; wrong key gets the neutral message; named report in My reports; Majed triages, writes and keeps a private note, the reporter sees the message but never the note; Compliance has no case screens even by URL; axe on cases, case, report form and follow-up EN/AR × light/dark; 375 px layout) |
| Load | **Pass** (§5): 540 lead reads at 20 in flight over 406 cases, worst p95 **125 ms** (target 500); 400 anonymous reports in 11.4 s with no errors; 200 follow-up sessions with no errors. |

## 2. Demo script walk-through (prompt §10)

`node qa/M16/capture.mjs` on a fresh seed; 22 screenshots in `qa/M16/screens` plus `notes.txt` (DB and network checks), each reviewed. Majed (u08, investigator and intake lead) stands in for "Khalid", Omar (u06) for "Lina" (D-M16-9).

| Step | Screens | Result |
|---|---|---|
| 1. Sara on POL-IT-0012 › **Report a concern** › anonymous on › "Acceptable use" › description › Submit; the receipt shows the key `VC-9H5V-WNPE` once, with copy and "We cannot recover this key for you" | `01`–`03` | ok after fix #13 |
| 2. A separate browser context (no sign-in) › `/speak-up/follow-up` › key: status New, no messages. DB: `reporter_id = NULL`, no clear key; audit `case.created` with `actor_type = anonymous`, no actor, no IP. The page loaded from `nour.localhost:5173` only | `04`, `05`, `notes.txt` | ok |
| 3. Majed › Violation cases: KPIs and doughnut include the new case with the Anonymous chip and "Today"; the case shows "Access to this case is logged"; Triage; "Can you share the dates?"; a private note | `06`–`08` | ok after fixes #7, #9, #10, #11, #12 |
| 4. The private window refreshes: stepper at Triage, "Case team: Can you share the dates?"; the reporter replies | `09` | ok |
| 5. Majed sees the reply after his question; Investigating; close as **Substantiated** with a finding; the button now offers **Reopen case**; the reporter sees "Closed" with the thread in order | `10`–`13` | ok after fixes #4, #6 |
| 6. Omar (Compliance) on `/cases`: "Not available for your role", and no Investigations section in his menu. `IViolationStats` (for M17) returns counts by category only, k-bucketed (`notes.txt`); the Analytics chart itself arrives with M17 | `14`, `notes.txt` | ok (chart is M17) |
| 7. Sara › My Requests › Reported concerns lists her two named reports and **not** the anonymous one ("my reports list the key: 0"), with a link to follow up by key | `15` | ok |
| Arabic dark cases and case, Arabic public follow-up, 375 px public page and case, speak-up settings, public report page | `16`–`22` | ok |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| M16-US-01 Report (named or anonymous) from a document or My Requests | `VioTests` anonymous + named; E2E report from the policy, named report in My reports; demo `01`–`03`, `15` |
| M16-US-02 Anonymous follow-up by key | `VioTests` follow-up, CSRF, Leave → 401, wrong keys, rate limit; unit lockout; E2E round-trip across two contexts and the neutral wrong-key message; demo `04`, `05`, `09`, `13`, `18`, `19` |
| M16-US-03 Two-way messages, notes never public | `VioTests` notes never on the public API, message order; E2E investigator workflow; demo `08`–`10` |
| M16-US-04 Evidence | Upload through the kernel scan (pipeline tests); reporter evidence listed on the public page (`18`); team evidence card; downloads audited |
| M16-US-05 Restricted case list with KPIs and filters | `VioTests` RLS and mis-granted permission; E2E Compliance has no case screens even by URL; demo `06`, `14`, `16` |
| M16-US-06 Status flow with finding | Unit status machine; `VioTests` close needs a finding, reporter sees Closed; demo `11`–`13` |
| M16-US-07 Case team and assignment | `vio.assign_cases` (D-M16-7); `VioTests` team-only visibility; case team card with lead / member |
| M16-US-08 Settings (anonymity, categories, intake team, ITSM fields) | `VioTests` settings permissions; demo `21`; ITSM push is a contract until M20 (D-M16-10) |
| M16-US-09 Statistics without identity | Unit k-anonymity buckets; `IViolationStats` k-bucketed by category and document (D-M16-6) |
| Audit of every read (AUD-01) | `VioTests` reads are audited (`case.read`, `object_type = violation_case`) |
| Cross-tenant sweep incl. public endpoints | `TenancyAndApiTests.Cross_tenant_sweep_over_every_endpoint` (unchanged) passes; public endpoints refuse credentials (fix #2) |
| Cross-cutting RTL / 375 px / a11y | axe EN/AR × light/dark on cases, case, report form and follow-up; E2E 375 px; `role="log"` threads, labelled key input, copy announced via `aria-live` |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | Under load the case list, KPIs and even the badge count ran at p95 ≈ 600 ms with ~380 cases: the RLS helper `vio.on_team(id)` was inlined into each policy, so Postgres re-parsed the caller's case list into `uuid[]` for every row (51 ms for one count, growing with the square of a lead's case load) | Migration `0002_vio_rls_initplan.sql`: `vio.team_cases()` parses the list once and every policy calls the session helpers through scalar sub-selects, which the planner runs once (InitPlan). Visibility rules are unchanged. The same count: 51.8 → 0.7 ms | `VioTests` RLS and all tenancy RLS tests; load p95 600 → 100 ms (§5) |
| 2 | Major | The cross-tenant sweep found that the public speak-up endpoints answered a request carrying another tenant's token (the token was stripped and the call went through as anonymous). A signed-in client calling them also risked linking an identity to a report | Identity-less paths refuse any `Authorization`, `X-Dev-*` or `X-Api-Key` header with `400 identity_not_accepted` (EN/AR); foreign cookies are still dropped | `Cross_tenant_sweep_over_every_endpoint`; `VioTests` public pages refuse identity |
| 3 | Major | Argon2id (19 MiB each) ran with no limit on concurrency: a burst of reports or key checks could exhaust memory | A process-wide gate (one slot per CPU, at least 2) around key derivation | Load: 400 reports and 200 sessions at 20 in flight, no errors |
| 4 | Major | The reporter's reply appeared **before** the team's question on both sides: anonymous times are rounded down to the hour (privacy), and the thread was sorted by that time | Threads sort by the message id (UUIDv7, creation order); the shown time stays rounded | New assertions in `VioTests` (team and public thread end with the reply); demo `12`, `13` |
| 5 | Major | Category and document names came back in Arabic on an English screen (the API used the user's saved language) | Names follow the request's `Accept-Language` (D-M16-11) | Demo `01`–`03`; E2E |
| 6 | Major | On a closed case the action back to Investigating was labelled "Start investigation" | It reads **Reopen case** (button and dialog title) | Demo `12` |
| 7 | Major | The case page lacked the prompt's "Access to this case is logged" notice | Added under the header (`vio-logged`) | Demo `07`, `17` |
| 8 | Major | The case-team role was called "investigator", an IAM role name, which the `no-role-checks` rule forbids (SDC-23) | Team roles are `lead` / `member` in DB, API and UI (D-M16-8) | Lint; `VioTests` |
| 9 | Minor | The status doughnut's legend sat on top of the chart | Smaller ring placed at the start side, legend beside it | Demo `06`, `16` |
| 10 | Minor | A case opened today read "0 days ago" | "Today" / "اليوم" | Demo `06` |
| 11 | Minor | On the case page the card content touched the header divider | Top padding on the card bodies | Demo `08`, `12` |
| 12 | Minor | With no severity set, the case header showed a stray "—" separator (noticeable at 375 px) | The severity chip appears only once set | Demo `20` |
| 13 | Minor | The report receipt showed its title twice | One title | Demo `03` |
| 14 | Minor | Speak-up settings were missing from the tenant administrator's menu shown in the mockup | `config.org` also opens settings, in the UI and the API (D-M16-7) | `nav.test`; `VioTests` |
| 15 | Minor (tooling) | The load script reported by invited and suspended accounts, and sent all reads as one person beyond the 600/min per-user limit | It skips inactive accounts and keeps one person under the limit; the limiter itself is covered by the kernel tests | Load (§5) |

## 5. Non-functional

| Area | Result |
|---|---|
| Performance (load) | `node qa/M16/load.mjs` on a fresh seed. **Reports:** 400 anonymous reports at 20 in flight, p50 461 ms, p95 1.2 s, 11.4 s total, 0 errors (each runs Argon2id twice by design). **Lead reads** over 406 cases, 540 at 20 in flight: list p95 93 ms, KPIs 86, badge count 81, open filter 97, anonymous filter 108, case page 125; worst p95 **125 ms** (NFR-PER-01: 500). **Follow-up:** 200 sessions (key check + case + thread) at 20 in flight, p50 329 ms, p95 615 ms, 0 errors (Argon2id verification by design). Before fix #1 the same reads were p95 ≈ 600 ms. |
| Anonymity | No user id, IP, user agent or clear key for anonymous reports in the case, audit (DB CHECK), files, outbox payloads, notifications or logs (`VioTests`); times rounded to the hour; the IP is replaced by a keyed fingerprint used only for rate limiting; idempotency storage skipped on private paths (D-M16-4, D-M16-5). |
| Security | Permissions only (SDC-23); case rows decided by Postgres RLS by team membership, so a mis-granted permission sees nothing; every case read audited; keys stored as Argon2id + per-tenant HMAC lookup, one generic answer for any wrong key, per-client and per-key limits with doubling lockout; double-submit CSRF on public POSTs; uploads scanned; public pages load nothing from third parties (`notes.txt`); violations are never indexed for search (architecture test). Threat model: `docs/security/speak-up-threat-model.md`. |
| i18n / RTL | All text through i18n (3,865 keys, parity ok); public pages have their own language and theme switch; keys and references stay LTR inside RTL; threads and the stepper mirror. |
| Accessibility | axe clean on cases, case, report form and follow-up, EN/AR × light/dark; threads are `role="log"`; the key input is labelled and the copy action is announced. |
| Integration contracts | `IViolationStats` (M17), `ICaseExportService` (M20) documented in `backend/src/Modules/Epms.Modules.Vio/Contracts/README.md`. |

## 6. Open items (not blocking)

- **R-M16-1:** the OWASP ZAP baseline on `/speak-up/*` was not run on this machine (no ZAP image, disk space); it belongs in the CI security job.
- **R-M16-2:** uploaded evidence keeps its EXIF metadata (it can carry a phone's location); stripping is planned with the file pipeline work.
- **R-M16-3, R-M16-4:** reverse-proxy logs outside the app may keep IPs; reporters behind one NAT share a rate-limit fingerprint. Both are in the threat model.
- The Violation trends chart (demo step 6) arrives with Analytics in M17; its data source `IViolationStats` is in place.
- ITSM push arrives with M20 connectors (D-M16-10).
- Product-owner sign-off on the screens against `cases.html`, `case.html`, the report modal, the speak-up settings and the public pages, and on the severity scale.
