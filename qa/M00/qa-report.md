# M00 · Kernel, platform skeleton and app shell: senior QA report

| | |
|---|---|
| Module | M00 (`prompts/M00-kernel-and-shell.md`) |
| Build | branch `build`, Compose stack built from the working tree, 4 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10.0.100, Node 26 / pnpm 12.26, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Four environment limits are recorded below, each with how and where it gets verified. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` (unit, architecture, Testcontainers integration), from `backend/` | **82 / 82 passed** (`-warnaserror` build clean) |
| Frontend Vitest: ui 34, web 16, api-client 4, permissions 3, operator 1 | **58 / 58 passed** |
| Typecheck and ESLint (incl. `epms/no-role-checks`, `epms/no-physical-direction`, `i18next/no-literal-string`) | clean, 7 packages |
| ESLint plugin self-test (`node --test`) | 2 / 2 passed |
| i18n parity | 310 keys, EN = AR, no empty values, placeholders match |
| Playwright + axe **against the Compose stack** (nginx and the production build) | **21 / 21 passed** |
| k6 smoke at 200 RPS for 30 s (`qa/M00/k6-smoke.txt`) | p95 health **2.1 ms**, p95 Sample list **4.2 ms**, errors **0 %** (budget: p95 < 200 ms, < 1 %) |
| Helm `lint` + `template` (shared and dev values) | pass, 8 objects rendered |

## 2. Demo script walk-through (prompt §10)

Screenshots are in `qa/M00/screens/`, reproducible with `node qa/M00/capture.mjs`. API evidence is in `qa/M00/api-demo.txt`.

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Compose up, everything green | **Pass, with a limit.** 10 services healthy (`compose-ps.txt`). Keycloak, Gotenberg, Tika and OTel-LGTM were not pulled because of disk space (see L1). | `compose-ps.txt` |
| 2 | Sara (employee): mockup frame, employee menu, Ask AI hidden, toggles, empty My Tasks | Pass | `01`, `04`, `06`, `17` |
| 3 | عربي mirrors instantly in Almarai; dark with no flash | Pass. The E2E measures the switch at < 100 ms. A pre-hydration script sets lang, dir and theme before paint. | `02`, `03`, `18` |
| 4 | Reem (policy admin) sees Authoring & Publishing and Document setup | Pass. The nav snapshot test matches the mockup for all 10 templates. | `05` |
| 5 | `/dev/design-kit` matches the mockup design kit | Pass. Both languages, dark mode, charts and the 2,000-row virtual table. | `07`, `08`, `09` |
| 6 | `/dev/sample`: create (toast), EICAR goes *rejected*, PDF goes *clean* and downloads | Pass. Bilingual validation errors shown. | `10`, `11`, `12`, `13` |
| 7 | Audit verify `ok: true`; tamper in psql gives `ok: false` with the broken seq | Pass. `firstBrokenSeq: 5`. The row was restored afterwards and the chain verifies again. | `api-demo.txt` |
| 8 | Tenant B's identity on tenant A's host returns `403 tenant_mismatch` | Pass | `api-demo.txt` |
| 9 | PR with all CI checks green, Helm chart built | **Not run yet:** the rules say don't push unless asked. The workflow is written and its YAML validated. (L4) | `.github/workflows/ci.yml` |

Also checked: forbidden deep link (`14`), not-found (`15`), command palette Ctrl K (`16`), app role can't `UPDATE`/`DELETE` audit rows, RLS returns 0 rows without a tenant, rate-limit and `traceparent` headers, and a 403 without permission.

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 offline stack | Compose run (10/14 services, L1). Local fonts asserted by E2E. New CI `stack` job brings up all services within 180 s. Offline run not done (L2). |
| US-02 module template | `Every_module_has_the_five_folders`, `Modules_reference_only_other_modules_contracts`, `Domain_is_pure`; checklist in `backend/README.md` |
| US-03 tenant isolation | `Each_tenant_lists_only_its_own_items`, `Token_for_another_organization_gets_tenant_mismatch`, `Rls_fails_closed_without_tenant_setting`, `Cache_keys_…`, `Index_name_…`, `Cross_tenant_sweep_over_every_endpoint` |
| US-04 audit chain | `Audit_row_is_written_in_the_same_transaction`, `Chain_verifies_for_1000_events_and_detects_tampering`, `App_role_cannot_update_or_delete_audit_rows`, demo step 7 |
| US-05 outbox | `Redelivered_event_has_exactly_one_effect`, `Handlers_retry_ten_times_then_park` |
| US-06 files | `Eicar_is_rejected_and_never_downloadable`, `Clean_pdf_becomes_downloadable_encrypted_and_link_expires`, `Signed_url_expires`, E2E sample |
| US-07 language | E2E (< 100 ms, route, scroll and modal kept, focus returns), parity check, ESLint rules |
| US-08 theme | E2E across 8 viewport/lang/theme combos; axe on design kit EN/AR × light/dark: 0 serious |
| US-09 nav by permission | `nav.test.ts` (10 templates vs mockup, plus the ad-hoc set), E2E forbidden + API 403 |
| US-10 screen states | ScreenState (6 kinds) on design kit; error state shows the trace ID from `traceparent` |
| US-11 accessibility | E2E keyboard path, drawer focus trap, Esc closes; axe × 4 clean |
| US-12 API conventions | `Invalid_body_returns_localized_problem_details`, `Idempotency_key_replays_and_rejects_a_different_body`, `Rate_limit_returns_429_with_retry_after`, `Stale_if_match_is_412_and_missing_is_428`, `Lists_use_cursor_pagination_capped_at_200` |
| US-13 observability | **New in this QA pass:** `One_trace_spans_http_sql_outbox_and_worker_handler`, `Logs_are_json_with_trace_id_and_hold_no_content_or_pii`, `Request_and_outbox_metrics_carry_tenant_and_module`; Grafana "EPMS · Platform" dashboard |
| US-14 CI gates | `ci.yml`: backend, frontend, e2e vs Compose, full stack, Semgrep, Trivy fs + image, gitleaks, oasdiff, licence, Helm (L4) |
| US-15 import | `Thousand_rows_dry_run_commit_resume_and_idempotent_rerun`, `Template_has_english_and_arabic_headers_and_an_example`, `Rejected_files_and_missing_permission_are_refused` |
| US-16 permission-only | `No_role_name_checks_in_backend_code`, `Principals_follow_permissions_not_roles`, `nav.test.ts` no-role-keys, ESLint `epms/no-role-checks` |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Non-functional / ops | `/health/ready` ran every dependency probe one after another on every call, with no timeout (about 4 s; 10 s under load). At 100 RPS the k6 smoke failed 100 % of readiness calls. | Probes run in parallel with a 2 s timeout. A 5 s single-flight cache serves the result. | Unit tests `ReadinessCacheTests` ×2; k6 p95 2.1 ms |
| QA-02 | Major | Observability | The worker's handler span started a new trace, so HTTP → outbox → handler was not one trace (US-13). | The handler continues the stored `trace_parent`. | `One_trace_spans_…` |
| QA-03 | Major | Observability | No metrics on the `Epms` meter: no outbox lag, queue depth, parked jobs, or per-tenant/module request tags (US-13). | Added `epms.outbox.lag`, `epms.jobs.enqueued` and `epms.jobs.failed`, plus `tenant.id` and `module` tags on HTTP metrics. | `Request_and_outbox_metrics_…` |
| QA-04 | Major | Observability | The Grafana dashboard filtered `service_name="epms"`, but the services report `epms-api` and `epms-worker`, so every panel was empty. | Filter changed to `epms-.*`. Added panels for per-tenant rate, error rate by module, outbox lag p95, and queue depth with parked jobs. | JSON validated; visual check pending (L1) |
| QA-05 | Major | Test coverage | No test proved logs hold no document text or PII (US-13). | A capture sink via `ReadFrom.Services`, and a sentinel test (body, query string, validation error). | `Logs_are_json_…` |
| QA-06 | Major | Deploy | SeaweedFS and Hocuspocus healthchecks called `localhost`, which resolves to `::1` in those images, so `compose up --wait` never went green. | Healthchecks use `127.0.0.1` (all services, for consistency). | All 10 services healthy |
| QA-07 | Major | Deploy / E2E | The production web image hid the dev identity switcher and dev pages, so E2E on Compose failed. | One `devTools` flag (`VITE_DEV_ROUTES` build arg), on only in Compose/CI images. | E2E 21/21 on Compose |
| QA-08 | Minor | Ops | Readiness reported "down" on Keycloak while dev auth (which doesn't use Keycloak) was on. | Keycloak probe skipped only when Development and DevAuth are both on. | Ready = Healthy |
| QA-09 | Minor | Performance | The `@epms/ui` barrel wasn't tree-shaken: ECharts landed in every bundle (operator 911 KB, web 1.18 MB). | `"sideEffects": ["*.css"]` | operator 308 KB, web 606 KB (197 KB gz) |
| QA-10 | Minor | Docs / CI | The `dotnet test backend/Epms.sln` command in the README and CI fails, because `backend/global.json` selects Microsoft.Testing.Platform only from inside `backend/`. | README and CI run from `backend/`; TRX via `--report-xunit-trx`. | Verified locally |
| QA-11 | Minor | Test tooling | The k6 script used one identity, so the per-user rate limit (600/min, correct behaviour) dominated. It also used u11/u12, who correctly get 403. | Random identity among u01–u10. | 0 % errors |

## 5. Non-functional review

- **Performance:** API p95 is under 5 ms at 200 RPS locally. The language switch takes < 100 ms. Initial web JS is 197 KB gzipped, and dev pages are code-split. A JS budget will be set in the performance module (O-1).
- **Security:**
  - RLS fails closed, and the app role can't modify audit rows.
  - Files are encrypted per tenant with AES-GCM, and EICAR is never downloadable.
  - Signed URLs expire, and dev identity headers only work in Development with DevAuth on.
  - Problem details leak no stack traces. Request logs record the path only (no query string or body).
  - Containers run non-root. Helm sets `runAsNonRoot`, a read-only root filesystem and drops all capabilities.
  - gitleaks has an allowlist for dev-only values; no real secrets are in the repo.
- **Accessibility:** axe on 4 language/theme combinations shows 0 serious or critical issues. The keyboard path, focus trap, Esc to close, visible focus and the skip link all work. The AA contrast deviation for amber is recorded in PROGRESS.
- **Localisation:** EN/AR parity holds. All layout CSS is logical (lint-enforced). Almarai is used for Arabic, and numbers and dates are localised. Server validation messages are bilingual.
- **Reliability:**
  - The outbox absorbs redelivery (inbox de-dup).
  - Handlers retry 10 times and are then parked; the `epms.jobs.failed` gauge drives the alert.
  - Readiness is cached and has timeouts.
- **Maintainability:**
  - Architecture tests guard module boundaries.
  - There's a new-module checklist (`backend/README.md`) and a web how-to (`apps/web/README.md`).
  - The operator console is scaffolded as a separate app.

## 6. Environment limits and open items (none Blocker, Critical or Major)

| ID | Item | Why | Where it gets verified |
|---|---|---|---|
| L1 | Keycloak, Gotenberg, Tika and OTel-LGTM (Grafana) not started locally; dashboard not checked visually | Only about 9 GB of free disk. These images take about 8 GB unpacked. M00 code doesn't call them (dev auth replaces Keycloak). | CI job `stack` (all services healthy within 180 s). Locally once disk is freed. |
| L2 | Offline run with the network disabled not done | Requires cutting the host network mid-session | Re-run before release (M23 hardening). Fonts and assets are already proven local by E2E. |
| L3 | Helm install on kind not attempted | Disk, as in L1 (the kind node image plus loaded images) | `helm lint` and `template` pass here and in CI. Install test in the deployment module. |
| L4 | GitHub Actions not executed | The rules say don't push unless asked | Runs on the first push of `build` |
| O-1 | Initial web JS budget (197 KB gz) | Not defined for M00 | Performance work (M22/M23) |
| O-2 | Arabic FluentValidation sentences put the quoted field name at an odd spot in RTL (cosmetic) | Library default wording | Custom Arabic message templates when forms grow (M01+) |
