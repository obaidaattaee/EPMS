# M14 · Exceptions and waivers: senior QA report

| | |
|---|---|
| Module | M14 (`prompts/M14-exceptions-and-waivers.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Hocuspocus, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS) |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **1,004 / 1,004 passed** |
| New backend tests: `Epms.Modules.Exc.Tests` (unit) | • risk boundaries (4 → low, 5 → medium, 9 → medium, 10 → high, 16 → high, 17 → critical) and the level of all 25 cells; • every legal transition of SRS §6.5 and every illegal one (100 % of the transition table), terminal states, stamps on decisions and endings; • expiry at month ends (31 Aug + 6 → 28 Feb, leap years); • renewal start and window; duration choices up to the tenant maximum; • routing-rule precedence (type beats any-type, ties); • SoD adjustment cases (manager alone, manager in a quorum, policy off); • CSV escaping and tag trimming |
| New architecture test | `Exceptions_have_no_task_tables`: no `exc` table holds tasks, steps or approvals (routing is M08 only) |
| New backend tests: `ExcTests` (20 integration tests) | • submit → real M08 instance → owner → compliance → CIO → Approved, `Exc.Approved` in the outbox; • the requester's forged decision → `403 sod_violation`, audited; • manager-alone request gets the independent compliance step; policy off → self-approval allowed and flagged `sodDisabled`; • reject path; renewal rejected, then approved (the original closes as `renewed`); • expiry sweep: one reminder per offset, idempotent on rerun, approved → expired the next day, tenant time zone; • retire auto-close (BR-22) and redelivery; • register scope, matrix, risk-descending sort, export header and audit; revoke; settings and routing rules; • validation (13 months, draft document 422 / 404, missing Idempotency-Key); • feature flag off → 404 `feature_disabled`, no Approvals tab; • permission matrix: 10 role templates × request, register, own / other detail, decide, revoke, close, settings (allowed **and** denied) |
| Frontend Vitest | **apps/web 94 passed** (new `exc.test.ts`: risk level helper, risk label parsing, subtitle parsing; nav test: the `exceptions` flag hides the register and the rules), permissions 47, ui 36, api-client 5 |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 3,434 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **232 / 232 passed** on a fresh seed (13 new in `exc.spec`: the request form's live score and validation; high risk owner → compliance → CIO with the requester unable to decide, then revoke; reject with a reason shown to the requester; Approvals › Exceptions → Decide; register KPIs, matrix-cell filter, clear, CSV download; Sara: no menu entry, register forbidden, other people's exception 404; auditor read-only; rules: 13 months refused; 375 px without sideways scroll; axe EN/AR × light/dark on register, detail, request form and rules). The first full run had 7 editor failures because the co-editing server (`epms-collab`) had not been restarted after the Docker restart; with it running, `aut.spec` + `ver.spec` passed 28 / 28. |
| Load | **Pass** (§5): register p95 82 ms over 5,013 exceptions; daily sweep 3.0 s per tenant, idempotent |

## 2. Demo script walk-through (prompt §10)

`node qa/M14/capture.mjs` on a fresh seed; 20 screenshots in `qa/M14/screens`, each reviewed. Substitutes are listed in PROGRESS.md (D-M14-4).

| Step | Screens | Result |
|---|---|---|
| 1. Sara opens POL-IT-0012 → **Request exception** (new document header action); clause §3.4, likelihood 3, impact 5: the badge reads **15 · High** in red; submit → EXC-0050 Pending with a 3-step route | `01`–`03` | ok after fixes #6, #7 |
| 2. Noura (document owner): Approvals › **Exceptions** lists EXC-0050 with **High · 15** and **Decide**; the detail shows header, risk position, controls, period and the route; Approve | `04`, `05` | ok after fix #1 |
| 3. Omar (Compliance) approves step 2, Yousef (CIO) step 3: **Approved** | `06` | ok |
| 4. Compliance › Exceptions: KPIs (5 active, 3 awaiting, 2 expiring, 1 expired), matrix; cell 3×5 filters to EXC-0047 and EXC-0050; clear; **Export CSV** → `exceptions-20261214.csv` | `07`, `08` | ok after fixes #2, #3, #8 |
| 5. "+5 months" (D-M14-4): the exception now ends in 20 days; the sweep sends the 30-day reminder (`reminded: 1`, shown in History); Sara **Request renewal** → EXC-0051 Pending, linked from the original | `09`–`11` | ok |
| 6. Past expiry with the renewal still pending: the sweep expires it (`expired: 1`), the register shows **Expired** + flag; Omar **Closes** it with a note | `12`, `13` | ok |
| 7. Retire STD-IS-0004 (M09): EXC-0041 and EXC-0049 show **Closed — document retired** | `14`, `15` | ok |
| 8. Sara approves her own exception through the API: **403 sod_violation** | (API) | ok |
| Rules page; Arabic dark register and detail; Arabic request form; detail at 375 px | `16`–`20` | ok after fixes #9, #10 |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| EXC-01 Request form | Unit validation; `ExcTests` validation and Idempotency-Key; E2E form validation, live score, clause picker by document; demo `01`–`03` |
| EXC-02 Risk-based routing | Unit precedence; `ExcTests` routing per level and type rules; architecture test (no task tables); E2E high-risk chain |
| EXC-03 Risk score and matrix | Unit boundaries; `ExcTests` matrix counts; E2E matrix filter and labels ("Likelihood 4, impact 5 … 1 exception"); sliders announce "Likelihood 3 of 5 (…)" |
| EXC-04 Duration and expiry | Unit month ends and max months; `ExcTests` 13 months → 400; E2E rules page refuses 13 |
| EXC-05 Reminders and renewal | `ExcTests` sweep idempotency and renewal flows; demo `09`–`11` |
| EXC-06 Expired flag, register | `ExcTests` expiry; E2E register; demo `12` |
| EXC-07 Register, KPIs, export | `ExcTests` scope, KPIs, export audit; E2E KPIs, filter, CSV; demo `07`, `08` |
| BR-09 Segregation of duties | Unit SoD cases; `ExcTests` forged decision, manager-alone step, policy off; demo step 8 |
| BR-22 Retire closes exceptions | `ExcTests` retire auto-close + redelivery; demo `14`, `15` |
| Permission matrix (10 roles) | `ExcTests` matrix (allowed and denied); catalogue + role templates + `docs/srs-permission-matrix.yaml`; nav snapshot test |
| TEN-04 feature flag | `ExcTests` flag off; nav test |
| Responsive / a11y | E2E 375 px detail and request form; axe EN/AR × light/dark |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | Approvals › Exceptions showed the right count but an empty list: the page never asked the server for that tab's rows (`?kind=`) | A second query fetches the open extra tab's rows; search filters them | E2E Approvals › Exceptions; demo `04` |
| 2 | Major | Export CSV was a plain link: it carried no session, so it only worked with the dev header and saved a file called `export` | The register uses the shared authenticated `download` helper and names the file `exceptions-YYYYMMDD.csv` | E2E CSV download |
| 3 | Major | axe: matrix buttons used `role=gridcell` with `aria-pressed` (not allowed), the expired flag had a label without a role, the "due soon" date was amber on white (contrast 2.3:1) | The matrix is a labelled group of buttons, empty cells are labelled images, the flag is `role=img`, the date uses `--warning-ink` | axe × 4 |
| 4 | Major | axe (Arabic): the matrix buttons' accessible name did not contain their visible number ("استثناء واحد") | Every Arabic plural form keeps the count | axe AR light/dark |
| 5 | Major | The Exc module had no feature flag although the prompt makes it plan-gated (TEN-04) | Flag `exceptions` (seeded on): API 404 `feature_disabled`, inbox tab, task source, menu, routes and document action hidden when off | `ExcTests` flag off; nav test |
| 6 | Minor | The demo starts from a document, but there was no "Request exception" on the document page | Document header action on published documents (needs `exc.request` and the flag), opening the form with the document filled in | Demo `01` |
| 7 | Minor | The "Today" label of the exception period spilled outside the card at the start of the period | The label is clamped inside the bar | Demo `03`, `09` |
| 8 | Minor | Card headers on the register and rules pages showed a doubled icon tile | Bare icons; `CardHeader` draws the tile | Demo `07`, `16` |
| 9 | Minor | The Arabic detail showed the routing template in English ("Exception — high risk") | The API returns the Arabic name too; the page picks by language | Demo `18` |
| 10 | Minor | Steps that hadn't started said "Unassigned", which read like a fault | "Assigned when this step starts"; "Unassigned" stays for a started step with nobody | Demo `03`, `20` |
| 11 | Minor | The observability integration test failed when it ran after the exception tests: one dispatch takes 100 outbox messages and the backlog was larger | The test flushes in a loop until the outbox is empty | Backend suite |
| 12 | Minor | Re-running the integration fixture stalled on Docker Desktop's port proxy (IPv6 + SSL handshake, 15–30 s per connection) | 127.0.0.1, SSL off for the throw-away container, and a readiness wait (D-M14-7) | Backend suite |

## 5. Non-functional

| Area | Result |
|---|---|
| Performance (load) | `node qa/M14/load.mjs 5000 600 20`: 5,013 exceptions in one tenant (all levels; approved, expired, closed, rejected), 20 requests in flight, the three readers with the whole register. `GET /exceptions` first page p50 56 / p95 82 ms; `/kpis` p95 36 ms; `/matrix` p95 31 ms; filtered list (approved, 4×5) p95 44 ms; full CSV export (5,013 rows) 72 ms. Target p95 < 500 ms: **pass**. Expiry sweep: first pass 3.0 s (210 reminders), second pass 1.1 s with nothing sent (idempotent). Each phase starts in a fresh one-minute window because the API allows 600 requests per user per minute, a limit the first run hit (429, as designed). |
| Security | Permissions only (SDC-23); detail scope requester / owner / route / `exc.view`, everyone else 404 (no existence leak); decisions re-check SoD in M08 at decision time; refusals audited; RLS on all `exc` tables; terminal rows are immutable (trigger); every settings, rule, close, revoke and export is audited. |
| Data safety | Status changes only through the domain state machine; retire auto-close is idempotent; imported history keeps its evidence and never starts a workflow. |
| i18n / RTL | All text through i18n (3,434 keys, parity ok); Arabic plurals; matrix axes and the period bar mirrored in RTL; dates in the tenant time zone. |
| Accessibility | axe clean on the register, detail, request form and rules, EN/AR × light/dark; sliders with `aria-valuetext`; matrix cells are labelled buttons; 375 px without sideways scroll. |
| Configuration | Max months, reminder offsets and renewal from `exc.settings`; routing from `exc.routing_rule`; SoD from the tenant policy; no hard-coded day counts in the domain (named constants). |
| Webhooks | Payloads for `exception.approved/.expiring/.expired` (and the rest) documented for M20 in `backend/src/Modules/Epms.Modules.Exc/Contracts/README.md`. |

## 6. Open items (not blocking)

- The demo's "dev clock" steps move one exception's period back in the database and then run the real sweep (D-M14-4); a global dev clock does not exist yet.
- The reminder email is shown through the exception's History; Mailpit delivery itself is covered by M07.
- Reject without a comment returns M08's `422 comment_required` rather than the prompt's 400 (D-M14-2).
- The exceptions dashboard (RP-05) and evidence packs that read `IExceptionQuery` arrive with M17/M18; webhooks with M20.
- Product-owner sign-off on the screens against `requests.html`, `exceptions.html`, `exception.html` and the Approvals tab.
