# M17 · Reporting & dashboards: senior QA report

| | |
|---|---|
| Module | M17 (`prompts/M17-reporting-and-dashboards.md`) |
| Build | `main`, backend tests in throwaway SDK containers (Testcontainers Postgres, Valkey, OpenSearch, Gotenberg), web checks in the `epms-web-1` dev container |
| Environment | macOS, Docker Desktop (~6 GB shared), .NET 10, Node 22 / pnpm |
| Tester | Senior QA (automated + code review); the browser walk-through of §10 is run by the QA agent that owns the browser (see §2) |
| Verdict | **Pass (automated).** No open Blocker, Critical or Major issue in M17. Everything found (incl. three security-review findings) was fixed and retested (§4). The browser walk-through, screenshots and the Playwright run are handed to the QA agent (§2). |

## 1. Automated suite

| Suite | Result |
|---|---|
| `Epms.Modules.Rpt.Tests` (unit) | **24 / 24 passed** (incl. formula-injection neutralisation in CSV and XLSX): index formula and rounding (40/25/25/10, 50/20/20/10, single-weight), weights must total 100 (6 cases), YTD boundary on 1 Jan **local** (Asia/Riyadh at 22:30 UTC on 31 Dec), quarter / 30 d / custom and the previous window, weekly Sunday 08:00 and monthly day-1 cadence in tenant time, scope predicates (org / team / own / self / cases), dataset validation (`unknown_source`, `unknown_group_by`, `unknown_field`, `fields_required`, bilingual labels), CSV (BOM, one block per table, quoting), XLSX (one sheet per widget + "Filters", RTL sheets in Arabic), invariant export cells, brand colour sanitising for the PDF CSS (malicious `red;background:url(http://169.254.169.254/)` falls back to `#00684A`) |
| `Epms.Architecture.Tests` | **10 / 10 passed**, incl. the new `Reporting_queries_touch_only_the_rpt_schema` (every schema named in rpt code or migrations is rpt or kernel) and `No_role_name_checks_in_backend_code` |
| `Epms.Modules.Notifications.Tests` | **92 / 92 passed** (the 3 new events have bilingual defaults using only their placeholders) |
| `RptTests` (integration, Nour seed) | **13 / 13 passed** in a combined run with `WfTests`, `ExcTests` and `TenancyAndApiTests` (51 tests: 50 passed; the one failure is `WfTests.A_leavers_open_tasks_move_to_the_fallback`, see §6 O6). The cross-tenant sweep covers every new `/api/v1/reports` route. Run with `EPMS_TEST_OPENSEARCH_HEAP=256m` (D-M17-10) |
| Web Vitest (`src/modules/rpt`, `src/shell`) | **26 / 26 passed** (colour thresholds, query strings, palette order, 8 sections, EN/AR parity of every `rpt.*` key) |
| `packages/permissions` | **51 / 51 passed** (templates vs `docs/srs-permission-matrix.yaml`, now with `rpt.build`, `rpt.schedule`) |
| Typecheck / ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean for every M17 file |
| i18n parity | ok (`rpt.*` 300+ keys in EN and AR) |
| Playwright `e2e/rpt.spec.ts` | written (dashboard period switch with network assertion, status links, department drill + CSV, manager scope and analytics forbidden, auditor read-only, PDF export, all analytics sections + heatmap drill + violations counts only, schedule modal, builder preview + save, axe EN/AR × light/dark on the three pages, 375 px). **Run by the QA agent** with the browser walk-through. |

## 2. Demo script (prompt §10)

The browser walk-through and its screenshots are done by the QA agent that owns Chrome (this agent had no browser). The API behind every step is
covered by `RptTests`:

| Step | Covered by |
|---|---|
| 1. Compliance → Dashboard: hero index + 4 rings, KPIs with sparklines, trend with target 90, status donut, departments, frameworks, pipeline, risk matrix, live activity, Needs attention | `Org_dashboard_index_matches_an_independent_computation` (index vs an independent computation from `att` and the review projection; 12-point sparklines; donut total = documents) |
| 2. Quarter refresh; Export PDF EN/AR | E2E network assertion; `Excel_export_is_async_audited_and_has_one_sheet_per_widget` (same pipeline; PDF through Gotenberg) |
| 3. Finance bar → drawer → Export CSV | `DrillDrawer` + `drill:dashboard:departments:FIN` export target; E2E |
| 4. Analytics › Attestation Finance × Nov drawer; Approvals, Exceptions bubble, Inventory, Violations | `Analytics_sections_drill_down_and_violations_have_no_drill` (drawer total = the cell's denominator; violations drill 404; exceptions KPIs = `IExceptionQuery`) |
| 5. Reports → New report Attestations by Department bar → Save → schedule weekly to managers | `Saved_reports_run_in_the_viewers_scope_and_validate_fields`, `Schedules_render_per_recipient_in_their_scope_once_per_window` |
| 6. Runner: two managers each get only their team | same test: Khalid's file never names Rakan and vice versa; one delivery per window; M07 asked once per recipient |
| 7. Omar (Manager) → "My team — Finance"; `/analytics` forbidden | `Manager_sees_only_the_team_and_no_org_or_analytics` (persona: Khalid u02 is the seed's Finance manager; Omar u06 is Compliance) |
| 8. Auditor: everything visible and exportable, no remind or schedule | `Auditor_is_read_only_and_remind_is_permission_checked` |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 dashboard | index test; status total; KPIs href keep the period (E2E); period switch refetch (E2E) |
| US-02 manager scope | manager test (`403 scope_not_allowed`, analytics 403, frameworks/risk hidden, chart by person) and `Scope_leak_another_departments_data_never_moves_a_managers_numbers` (inserting another department's overdue assignment changes Rakan's chart and leaves every one of Khalid's six widgets byte-identical) |
| US-03 owner scope | `Owner_sees_only_documents_they_own` (status total = documents owned; attention rows = the org rows for her documents) |
| US-04 analytics + drill | analytics test |
| US-05 export | export test (202 → job → file, Filters sheet, one sheet per widget, `export.report` audited, other users 404, manager can export the dashboard but not analytics) |
| US-06 schedule | schedule test; `422 recipient_not_permitted`; e-mail body carries the report name and period only (SDC-13) with the file behind a 7-day link |
| US-07 custom reports | preview, save, list with owner, auditor 403 on create / datasets, run in the viewer's scope, `400 unknown_field` |
| US-08 needs attention | attention rows and chips; `POST /dashboard/remind` one reminder per owner (`report.attention_reminder`), auditor 403 |
| US-09 weights | 50/20/20/10 accepted and reflected; 60/20/20/10 → `400 weights_must_total_100`; auditor 403 |
| US-10 auditor | auditor test + E2E |
| Projections | `Projections_mirror_the_source_modules`, `Redelivered_events_and_catch_up_never_double_count` (handler twice = one feed row; catch-up = live projection hash) |
| Cross-tenant | `TenancyAndApiTests.Cross_tenant_sweep_over_every_endpoint` covers every new `/api/v1/reports` route |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Critical (security review) | The tenant brand colour was written raw into the PDF's CSS that Gotenberg renders (CSS/HTML injection, possible SSRF via `url(...)`) | Colour used only when it is `#RRGGBB`, else `#00684A`; the logo data URL only for raster image types; every other value HTML-encoded | Unit theory with malicious colours |
| 2 | Major | A dataset group-by key `manager` matched a role-template key (`No_role_name_checks_in_backend_code`, SDC-23) | Renamed `line_manager` | Architecture tests |
| 3 | Major | The schema-boundary test flagged `extract(epoch FROM alias.column)` | The rule now checks real module schemas read from every migration | Architecture tests |
| 4 | Major | Links with a query string (`/documents?status=…`, KPI hrefs with `period`) went through the typed router | Plain anchors for query links; typed links only for paths | tsc |
| 5 | Critical (security review) | CSV / spreadsheet formula injection: text cells starting with `= + - @` tab or CR were written as is | One kernel helper `CellSafety` (also used by the M14 register export) prefixes `'` on text cells in CSV and XLSX; numbers stay numbers | Unit test (CSV and XLSX, `HasFormula` false, `-3` stays numeric) |
| 6 | Critical (security review) | The live feed's visibility check ran only when the object id parsed as a document id (fail open) | Feed rows carry `document_id` (migration 0002); Confidential / Restricted items are checked with `IDocumentVisibility` and hidden when no document resolves | `Restricted_documents_are_never_named_to_people_who_cannot_see_them` (an orphan restricted item never shows) |
| 7 | Critical (security review) | Attention rows, the lowest-attestation widget, drill-downs, dataset document group-bys and therefore exports named Restricted documents to org-scope viewers outside the audience | `DocGuard` redacts code and title ("Restricted document") unless `IDocumentVisibility` allows the viewer; counts unchanged | same integration test (drill-down JSON and CSV export) |
| 8 | Blocker (found by the orchestrator) | The working tree briefly had `DocGuard` unregistered, so the live API and `migrate` failed DI validation | Registered; `docker compose run --rm migrate` applied `rpt:0001`, `rpt:0002` and seeded both tenants; committed together | migrate run |

## 5. Non-functional

| Area | Result |
|---|---|
| Performance | Dashboard widgets are single aggregate SQL statements over indexed rpt tables (`tenant_id` + owner / user / status / dates); no per-row calls except name look-ups batched per request. k6 at BRD scale was not run (O2). Dev seed after `migrate`: 22k attestation facts across both tenants; the integration suite's dashboard calls answer in tens of milliseconds. |
| Security | Permissions only (SDC-23): `rpt.view` with scopes, `rpt.build`, `rpt.schedule`, `config.documents`, `review.remind` / `att.manage_campaigns`; scope enforced server-side in every query, export and scheduled delivery (SDC-05) by rendering **as the recipient**; RLS on all 14 rpt tables; exports readable only by their requester, 7-day expiry, audited; PDF HTML encoded, brand colour validated |
| Privacy | Violations are k-anonymous counts from `IViolationStats` with no drill-down (404); Confidential / Restricted feed items are shown only to people who may see the document; delivery mails carry name and period only |
| i18n / RTL | All UI text through i18n (EN + AR); charts mirror axes in RTL (category axes inverse, value axis on the start side), Latin digits; exports in the recipient's language (XLSX sheets RTL in Arabic, PDF `dir="rtl"` with Almarai) |
| Accessibility | Every chart has a `<details>` "View data" table and an `aria-label`; heatmap cells and drill targets are buttons (keyboard reachable); per-widget skeleton / empty / error-with-retry states |
| Idempotency | Projections are upserts by natural key; feed rows keyed by event id; schedule runs keyed by (schedule, window, recipient) |

## 6. Decisions and open items

- **D-M17-1** New permission keys `rpt.build` and `rpt.schedule` (Policy Admin, Compliance), added to the catalogue, templates and the SRS matrix extensions. Existing tenants get them on a fresh seed or by resetting the role to its template (as with M13/M14 keys).
- **D-M17-2** Exceptions, coverage and violations are read live through `IExceptionQuery`, `IFrameworkQuery` / `ICoverageQuery` and `IViolationStats` in the caller's scope instead of rpt snapshot tables (their modules already keep the monthly / daily history). `fact_attestation_daily` is derived from `fact_attestation` by query.
- **D-M17-3** Contract additions in done modules: `IAttestationReader.ListForReportingAsync` (M10) and `IApprovalReader.InstanceFactsAsync` / `DecidedTaskFactsAsync` (M08); M07 events `report.delivered`, `report.export_ready`, `report.attention_reminder` and the `report_export` deep link.
- **D-M17-4** Approval-SLA rate uses all recorded steps when the period has none, so the index never drops on a quiet month.
- **D-M17-5** Scheduled deliveries send a secure link to the recipient's own export (kept 7 days) rather than an attachment: M07 has no attachment channel yet; the file is rendered per recipient in their scope and language.
- **D-M17-6** Group recipients: a person who can't view the target is refused at save (`422`); group members who can't are skipped at delivery (recorded as `skipped`).
- **D-M17-7** Org-scope trends overlay `rpt.metric_month` (11 seeded months from `mock.js`, then month-end snapshots or the `rpt.history` import); team / own trends are computed from facts.
- **O1** Browser walk-through, screenshots and the Playwright run: QA agent.
- **O2** k6 load at BRD scale (25k users / 5k documents) not run here (shared 6 GB Docker); queries are aggregate SQL over indexed rpt tables.
- **O3** "Share with" roles on saved reports is stored by the API but has no picker in the builder yet; the home route for compliance/auditor stays My Tasks.
- **O4** Activity SSE stream: the feed polls every 30 s.
- **O5** The seeded index is ≈ 66, not the mockup's 83 (D-M17-8): the M10 seed leaves most assignments open (attestation ≈ 46%).
- **O6** `WfTests.A_leavers_open_tasks_move_to_the_fallback` fails in the shared working tree (expected 1 open task, got 3) — **pre-existing**: it fails the same way on a clean export of the commit before M17 (`dc2135a^`) and of HEAD, so it is not caused by M17; reported to the gap-closure owner.
- **O7** Dev stack: `docker compose run --rm --no-deps migrate` applied `rpt:0001` and `rpt:0002` and seeded both tenants; the API starts.
