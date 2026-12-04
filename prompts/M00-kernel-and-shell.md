# M00 · Kernel, Platform Skeleton and App Shell

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **XL** · Phase A (Foundation) · Depends on: nothing · Blocks: every other module.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | **The engineering baseline.** System shape, repo layout, module anatomy, kernel services, data/tenancy rules, API conventions, auth flow, libraries, the **SDC-01…22 constraints**. Everything in this prompt implements that document. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` | Why each tool was chosen. Don't swap tools without a decision-log entry. |
| `docs/DESIGN.md` | The visual language. Tokens, components, do/don't. |
| `docs/00-SRS.md` §2.2, §3, §8.2, §9, §10 | Tenancy model, architecture rules (ARC-01..03), API rules (API-01..06), NFRs, the role/permission matrix. |
| `mockup/js/shell.js`, `mockup/js/app.js`, `mockup/css/app.css`, `mockup/js/tw.js`, `mockup/design-kit.html` | The shell, permission model, tokens and component gallery you are porting to React. |
| `mockup/data/mock.js` | Seed tenant "Nour Holding Co." and its data. |

**All system design constraints SDC-01 … SDC-22 apply to this module.** M00 is where most of them are first *made enforceable*, so each later module inherits the enforcement for free.

## 2. Module goal

Build the **foundation every other module stands on**: the monorepo, the backend host with its shared kernel services, the database/tenancy safety net, the event and job machinery, the file and search pipelines, the CI/CD and local Docker stack, and the **React app shell** (sidebar, header, theming, language, the four screen states).

When M00 is done, a developer adding module M03 only writes domain logic, endpoints and screens. Tenancy, audit, permissions, events, jobs, files, i18n, errors and layout already work.

M00 ships **no business features**. It ships a hello-world `Sample` module that proves every kernel service end to end, and is deleted or hidden behind a dev flag before release.

## 3. Scope

### In scope
| SRS / doc ref | What |
|---|---|
| ARC-01 | Tenant resolution before any business logic: subdomain → tenant, checked against the token claim |
| ARC-02 | Job scheduler: idempotent, per-tenant fan-out, tenant time zone |
| ARC-03 | Search bootstrap: per-tenant index naming, EN + AR analyzers, permission-filter hook |
| TEN-03 | Row-Level Security on every tenant table, plus EF global filters (defence in depth) |
| AUD-01, AUD-02 | `IAuditWriter`: same-transaction audit events, per-tenant hash chain, append-only at DB level |
| NFR-SEC-03 | File pipeline: upload → quarantine → ClamAV → available, signed URLs |
| NFR-SEC-04 | Secrets from env/vault only. Secret scanning in CI. |
| NFR-OBS-01 | OpenTelemetry traces, metrics and logs with tenant/module labels. Grafana stack in Compose. |
| NFR-MNT-01 | Feature flags (`IFeatureFlags`), expand/contract migration convention, zero-downtime-ready host |
| Import framework (decision 4 Dec 2026) | `IImportPipeline` + `IImporter` extension point: template download, XLSX/CSV upload, column mapping, validation, dry-run report, chunked commit, error-file download, idempotent re-run, import history. Every data-owning module plugs in an importer. |
| Dynamic permissions (decision 4 Dec 2026) | The nav registry, `<Can>`, `can()` and `[RequirePermission]` are **permission-based only**. An architecture test and an ESLint rule forbid role-name checks. |
| API-01, API-04, API-05 | `/api/v1` conventions, OpenAPI 3.1 + Scalar, RFC 9457 errors, cursor pagination helpers, idempotency keys, ETag/If-Match, rate limiting |
| UI-04, UI-05, UI-06, LOC-06 | Four screen states, live EN↔AR switch with mirroring, keyboard and focus, a11y baseline, i18n infrastructure |
| doc 12 §2 | Monorepo layout, pnpm + Turborepo, .NET solution, architecture tests |
| doc 12 §7 | Docker Compose full stack, CI pipeline, Helm chart skeleton, seed tenant |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Real login, users, roles, permission catalogue content, `/me` with real roles | **M01** (M00 provides the permission *framework* and a dev-only fake identity) |
| Org units, document types, calendars and holidays content | M02 (M00 provides `ICalendar` with UTC/time zone only, plus a stub working-day provider) |
| Notification channels and templates | M07 (M00 provides the `INotifier` interface and a no-op/log implementation) |
| AI calls | M22 (M00 provides the `IAiGateway` interface that throws `FeatureDisabled`) |
| Operator console app | M19 (M00 scaffolds `apps/operator` with the shell only) |
| Mobile wrapper | M21 |

## 4. Dependencies

**Consumes:** nothing.

**Exposes (contracts other modules use):**
| Contract | Kind | Used by |
|---|---|---|
| `ITenantContext` | Kernel service | All |
| `IPermissionService` (+ `[RequirePermission]` endpoint filter, `Scope` helpers Own/Asg/Team/Aud) | Kernel service | All |
| `IAuditWriter`, `AuditAction` enum, `IAuditChainVerifier` | Kernel service | All; verifier UI in M18 |
| `IOutbox`, `IIntegrationEventHandler<T>`, `IntegrationEvent` base | Kernel service | All |
| `IJobScheduler` (`EnqueueForTenant`, `RecurringPerTenant`, idempotency key) | Kernel service | M07, M08, M10, M13, M14, M19, M20 |
| `IFileService` (`BeginUpload`, `Complete`, `GetDownloadUrl`, status events) | Kernel service | M03, M04, M10, M15, M16, M18 |
| `ISearchIndexer`, `ISearchQuery`, `SearchDocument` base | Kernel service | M03, M15, M22 |
| `IFeatureFlags` | Kernel service | All |
| `IImportPipeline` (`DownloadTemplate`, `Upload`, `SuggestMapping`, `DryRun`, `Commit`, `GetErrorFile`, `History`) | Kernel service | M02 Import center, every importer |
| `IImporter` (`Key`, `Schema` (fields, required, types, EN/AR labels), `Validate(row)`, `Apply(chunk)`, `NaturalKey(row)` for idempotency, required permission) | **Extension point** implemented by data-owning modules | M01 users, M02 org data, M03 documents, M10 offline attestations, M14 exceptions, M15 frameworks, M20 directory sources |
| `IClock`, `ICalendar` (UTC, tenant TZ; working days stubbed until M02) | Kernel service | All |
| `INotifier` (interface + log implementation) | Kernel service | Replaced by M07 |
| `IAiGateway` (interface + disabled implementation) | Kernel service | Replaced by M22 |
| `KernelEvents.FileScanned`, `KernelEvents.FileRejected` | Integration events | M03, M04 |
| `packages/ui` components, `packages/i18n`, `packages/api-client`, app shell `<AppShell>`, `<Can>`, `can()`, `<ScreenState>` | Frontend packages | All |

## 5. Domain model (kernel schema `kernel`)

| Table | Key columns | Rules |
|---|---|---|
| `tenant` | `id uuid pk`, `slug text unique`, `name_en`, `name_ar`, `region`, `edition` (`shared`/`dedicated`/`onprem`), `status` (`active`/`suspended`), `time_zone`, `default_language`, `created_at` | Minimal for M00. M19 extends it. **Not** RLS-filtered (resolver needs it). Read via a dedicated resolver role only. |
| `feature_flag` | `tenant_id`, `key`, `enabled`, `source` (`plan`/`override`), `updated_at` | Plan defaults come later (M19). |
| `audit_event` | `id uuid v7`, `tenant_id`, `seq bigint` (per tenant), `actor_id`, `actor_type` (`user`/`system`/`operator`/`api_client`), `action`, `object_type`, `object_id`, `before jsonb`, `after jsonb`, `ip inet`, `user_agent`, `trace_id`, `at timestamptz`, `prev_hash bytea`, `hash bytea` | **INSERT only.** Trigger rejects UPDATE/DELETE. `hash = SHA-256(prev_hash ‖ canonical_json(row without hash))`. `seq` is gap-free per tenant (advisory lock or per-tenant sequence row). RLS on. |
| `outbox_message` | `id`, `tenant_id`, `type`, `payload jsonb`, `occurred_at`, `processed_at`, `attempts`, `last_error` | Written in the same transaction as the business change. |
| `inbox_dedup` | `handler`, `message_id`, `processed_at` | Makes handlers idempotent (SDC-07). |
| `file_object` | `id`, `tenant_id`, `owner_module`, `owner_ref`, `name`, `content_type`, `size`, `sha256`, `storage_key`, `status` (`pending`/`quarantined`/`clean`/`rejected`), `dek_ref`, `created_by`, `created_at` | Downloads only when `clean` (SDC-12). |
| `import_job` | `id`, `tenant_id`, `importer_key`, `source` (`file`/`connector`), `file_id`, `mapping jsonb`, `options jsonb`, `status` (`uploaded`/`validated`/`dry_run_done`/`committing`/`done`/`failed`/`cancelled`), `counts jsonb` (create/update/unchanged/error), `error_file_id`, `started_by`, `started_at`, `finished_at` | Files go through the scan pipeline first. Commit runs in chunks of 500 as a resumable job. Re-running the same file is idempotent through the importer's natural key. |
| `import_row_error` | `import_id`, `row_no`, `column`, `code`, `message_en`, `message_ar` | Feeds the error file (original columns + an "Error" column). |
| `idempotency_key` | `tenant_id`, `key`, `request_hash`, `response_status`, `response_body`, `created_at` | 24 h TTL. A replay with the same key and body returns the stored response; a different body returns `409`. |

**Postgres roles:**
- `epms_app`: no `BYPASSRLS`, no DDL.
- `epms_migrator`: DDL only, used by the migration job.
- `epms_resolver`: SELECT on `kernel.tenant` only.

Every tenant table gets the policy `USING (tenant_id = current_setting('app.tenant_id', true)::uuid)`. If `app.tenant_id` is missing, queries return 0 rows. **Fail closed.**

## 6. API

All endpoints follow doc 12 §3.4. Errors are RFC 9457 with a stable `code`.

| Method & path | Auth | Purpose |
|---|---|---|
| `GET /health/live`, `GET /health/ready` | none | K8s probes. Ready checks Postgres, Valkey, OpenSearch, S3 and Keycloak reachability. |
| `GET /openapi/v1.json`, `GET /docs` | none (dev), auth (prod) | OpenAPI document and Scalar UI |
| `GET /api/v1/kernel/flags` | user | Feature flags for the current tenant (consumed by the shell) |
| `POST /api/v1/kernel/files` | user | Begin upload → `{ fileId, uploadUrl, expiresAt }` (pre-signed PUT) |
| `POST /api/v1/kernel/files/{id}/complete` | user | Mark uploaded → triggers scan job → `202` |
| `GET /api/v1/kernel/files/{id}` | user + owner check | Status and metadata. `downloadUrl` only when `clean`. |
| `GET /api/v1/kernel/importers` | user | Importers the caller may run (filtered by each importer's permission) |
| `GET /api/v1/kernel/importers/{key}/template?format=xlsx\|csv` | importer permission | Template with EN/AR headers and an example row |
| `POST /api/v1/kernel/imports` · `PUT /{id}/mapping` · `POST /{id}/dry-run` · `POST /{id}/commit` · `POST /{id}/cancel` · `GET /{id}` · `GET /{id}/errors.xlsx` · `GET /api/v1/kernel/imports?importer=` | importer permission | The generic import lifecycle and history |
| `GET /api/v1/kernel/audit/verify?from=&to=` | permission `audit.verify` | Recomputes the chain → `{ ok, firstBrokenSeq? }` |
| `GET/POST /api/v1/sample/items` (dev only) | user | Hello-world module that exercises every kernel service |

**Dev-only identity (removed in M01):** `X-Dev-User` and `X-Dev-Roles` headers, honoured only when `ASPNETCORE_ENVIRONMENT=Development` **and** `EPMS__DevAuth=true`. The tenant still resolves from the subdomain (`nour.localhost`).

**Integration events published:** `Kernel.FileScanned { fileId, ownerModule, ownerRef }`, `Kernel.FileRejected { fileId, reason }`, `Kernel.ImportCompleted { importId, importerKey, created, updated, failed }`.

## 7. Screens (React, `apps/web`)

Port from the mockup with the **same layout and behaviour**. Use `docs/DESIGN.md` tokens via `packages/ui`.

### 7.1 App shell, wrapping every route
**Mockup:** `mockup/js/shell.js` (any `mockup/app/*.html` page).

| Part | Requirements |
|---|---|
| Sidebar | `teal-deep` background, 264 px wide. Brand block (logo tile + "EPMS" + tenant name). Groups with 11 px uppercase eyebrow labels: Work, Knowledge, Me, Authoring & Publishing, Compliance, Cases, Document setup, Organization. Items come from a **typed nav registry** (`modules/*/nav.ts`), each with `id`, `icon` (lucide), `labelKey`, `permission` (a permission key, **never a role**), optional `badgeQuery`, and `also: string[]` (child routes that keep the item active). Items the user can't access are hidden, and empty groups are hidden. Active item: green 10% fill + 3 px green start bar (mirrors in RTL). Footer: avatar, name, role label. Under 1024 px it becomes an off-canvas drawer (☰ button, focus-trapped, Esc closes). |
| Header | Page title (from route meta). Global search box (⌘K / Ctrl K opens `cmdk` palette; Enter → `/search?q=`, which arrives in M03). "Ask AI" pill (hidden unless flag `ai.assistant`). Notifications bell (count from M07; a static 0 now). Language toggle (`EN` ↔ `عربي`). Theme toggle (light/dark/system). Avatar menu (Profile, Sign out). **No role switcher.** That was mockup-only. |
| Toasts | `sonner`, bottom-end, `teal-deep` background, success/error/info icons, optional **Undo** action (used by PUB-05 later). |
| Modal host | Modals open from a `?modal=<name>` search param, so they're deep-linkable like the mockup's `#modal=`. Esc and backdrop close them; focus returns to the trigger. |
| Direction | `<html lang dir>` switches instantly, with no reload, and Radix `DirectionProvider` follows. The choice persists via `PATCH /me/preferences` (M01). Before that it's stored in `localStorage`, wrapped in try/catch. |
| Theme | `.dark` class on `<html>`, tokens from DESIGN.md, no flash on load (inline pre-hydration script like the mockup's `tw.js`). |

### 7.2 Screen-state components (`packages/ui`)
`<ScreenState kind="loading|empty|error|forbidden|notFound|success">` with the mockup's SVG illustrations (`mockup/js/app.js` `ART.*`), all at **120 × 96 px**. `error` shows a Retry button and a copyable `traceId`. `forbidden` matches the mockup's "Not available for your role" card with a green "Go to my home page" pill. Plus list skeletons (`<TableSkeleton rows>`), card skeletons and KPI skeletons.

### 7.3 Error and system routes
| Route | Content |
|---|---|
| `/403` | `forbidden` state |
| `*` | `notFound` state |
| Route error boundary | `error` state with traceId. Errors are reported to OpenTelemetry. |
| `/dev/design-kit` (dev builds only) | React port of `mockup/design-kit.html`: colour tokens, type scale, buttons, chips (all status tones), inputs, tabs (underline + pill), cards, KPI tiles, tables, modal, drawer, stepper, toasts, the four states, charts (ECharts line/bar/donut/gauge/heatmap themed from tokens). **This page is the visual regression baseline.** |
| `/dev/sample` (dev builds only) | Hello-world list + create form for the `Sample` module, showing pagination, optimistic create, validation errors from the API, a file upload with live scan status, and an audit entry |

### 7.4 Component inventory in `packages/ui` (shadcn/ui based, themed to DESIGN.md)
Button (primary/secondary/ghost/danger/on-dark, sm/md/lg, all pill), IconButton, Input, Textarea, Select, Combobox, Checkbox, Switch, RadioCards (`option-card`), Tabs (underline), PillTabs (`seg`), Chip (tones: grey, amber, sky, green, violet, slate, dark, red, teal, navy→green, outline), StatusChip (maps lifecycle statuses → tones per DESIGN.md), Tag, Badge, Card (+Header/Body), KpiTile (with sparkline), ProgressBar (incl. stacked), Ring/Gauge, Avatar (+stack), Table (TanStack wrapper: toolbar, sort, filters panel, column visibility, pagination footer, row actions, sticky header, virtualised mode), Modal, Drawer, Stepper, Tracker, Timeline, Tooltip, DropdownMenu, Popover, CommandPalette, EmptyState/ScreenState, Skeletons, Toast, Callout, DiffInline (`diff-del`/`diff-ins`), AiLabel, CitationChip, Heatmap, RiskMatrix.

Every component: logical CSS only, works in RTL, has a visible focus ring, has a Vitest test and appears on `/dev/design-kit`.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M00-US-01 | As a **developer**, I want to start the entire product offline with one command so that I can build and demo features without cloud access. | NFR-POR-01, SDC-16 |
| M00-US-02 | As a **developer**, I want a new module to get tenancy, audit, permissions, events and jobs by following a template so that I only write domain logic. | doc 12 §3 |
| M00-US-03 | As the **platform**, I need every request bound to exactly one tenant before business logic runs so that no tenant can ever see another tenant's data. | ARC-01, TEN-03 |
| M00-US-04 | As an **auditor**, I want every state change recorded in a tamper-evident chain so that evidence holds up in an audit. | AUD-01, AUD-02 |
| M00-US-05 | As a **module author**, I want to publish an event in the same transaction as my change so that downstream modules react exactly once, even after crashes. | SDC-07 |
| M00-US-06 | As a **user**, I want uploaded files to be unavailable until scanned so that malware never reaches colleagues. | NFR-SEC-03 |
| M00-US-07 | As a **user**, I want to switch between English and Arabic instantly, with the whole layout mirrored, so that I can work in my language. | UI-05, LOC-06 |
| M00-US-08 | As a **user**, I want light and dark themes so that I can work comfortably. | doc 03 |
| M00-US-09 | As a **user**, I want to see only the menu items my roles allow so that the product stays simple. | §10, UI-02 |
| M00-US-10 | As a **user**, I want clear loading, empty and error states with a way to retry so that I'm never stuck on a blank screen. | UI-04 |
| M00-US-11 | As a **keyboard or screen-reader user**, I want the shell fully operable without a mouse so that the product is accessible. | UI-06, NFR-ACC-01 |
| M00-US-12 | As an **API client**, I want consistent errors, pagination, idempotency and rate-limit headers so that integrations are predictable. | API-01..05 |
| M00-US-13 | As an **operator**, I want health probes, traces and per-tenant metrics so that I can run the platform reliably. | NFR-OBS-01 |
| M00-US-15 | As a **module developer**, I want a generic import pipeline so that I only write a field schema and an apply function to support Excel/CSV import of my data. | Decision 4 Dec 2026 |
| M00-US-16 | As a **tenant**, I want every screen and action governed by permissions, never by role names, so that our custom roles work without code changes. | IAM-04, decision 4 Dec 2026 |
| M00-US-14 | As a **release manager**, I want CI to block merges on failing tests, security findings or breaking API changes so that quality can't regress. | NFR-SEC-02, SDC-21 |

## 9. Acceptance criteria

**M00-US-01: offline one-command stack**
- **Given** a clean machine with Docker, **when** I run `docker compose -f deploy/compose/docker-compose.yml up`, **then** the following start healthy within 3 minutes, with **no outbound internet calls** (verified with networking disabled after the image pull): Postgres, Valkey, OpenSearch, S3-compatible store (SeaweedFS or Ceph demo), Keycloak, ClamAV, Gotenberg, Tika, Hocuspocus, the API, the worker, the web app and Grafana/Prometheus/Loki/Tempo.
- **And** `http://nour.localhost:5173` shows the shell with the seeded tenant "Nour Holding Co." in English.
- **And** fonts (Figtree, Almarai, Source Code Pro) are served locally, not from Google.

**M00-US-02: module template**
- **Given** the `Sample` module, **when** I read it, **then** it contains exactly the five folders of doc 12 §3.1.
- **And** `Epms.Architecture.Tests` fails the build if any module references another module's non-`Contracts` namespace, or if `Domain` references EF Core or ASP.NET.
- **And** `docs/` or `backend/README.md` has a "new module checklist" that a developer can follow in under 30 minutes.

**M00-US-03: tenant isolation**
- **Given** tenants A and B, each with Sample items, **when** a user of A lists items, **then** only A's items return.
- **Given** a request to `a.localhost` with a token whose organization is B, **then** the response is `403` with `code: tenant_mismatch`, and nothing is queried.
- **Given** a raw SQL `SELECT` as `epms_app` without `app.tenant_id` set, **then** 0 rows return.
- **Given** a cache entry, file key or search index written by A, **then** its key or name contains A's tenant id, and an integration test proves B can't read it.
- **Negative:** an automated test sweeps **every** registered endpoint with a cross-tenant token and expects `403`/`404`, never `200` with data. This test runs in CI for all future modules.

**M00-US-04: audit chain**
- **Given** a Sample item is created, **then** exactly one `audit_event` row is written **in the same transaction** (rolling back the transaction leaves no audit row).
- **Given** 1,000 events, **when** `GET /kernel/audit/verify` runs, **then** `ok: true`.
- **Given** someone modifies any column of one audit row using a superuser, **when** verify runs, **then** `ok: false` and `firstBrokenSeq` equals that row's `seq`.
- **Given** the app role tries `UPDATE` or `DELETE` on `audit_event`, **then** Postgres rejects it.

**M00-US-05: outbox**
- **Given** a handler subscribed to `Sample.ItemCreated`, **when** an item is created and the worker is killed after dispatch but before marking it processed, **then** on restart the handler runs again and `inbox_dedup` prevents a second effect.
- **Given** a handler throws, **then** it retries with exponential backoff (max 10). After that the message is parked, visible in Hangfire dashboard, with an alert.

**M00-US-06: file pipeline**
- **Given** I upload the EICAR test file, **then** status goes `pending → quarantined → rejected` and `Kernel.FileRejected` is published, and **no** download URL is ever issued.
- **Given** a clean PDF, **then** status becomes `clean` within 30 s, the download URL is signed, expires in 5 min, and returns `403` after expiry.
- **And** the stored object is encrypted with the tenant's DEK (the raw object in the bucket isn't readable as a PDF).

**M00-US-07: language**
- **Given** the shell in English, **when** I press the language toggle, **then** within 100 ms `<html lang="ar" dir="rtl">` is set, the sidebar moves to the right, the active bar is on the right, chevrons flip, and every visible string is Arabic in Almarai. There's no page reload, and the current route, scroll position and open modal are preserved.
- **And** the CI i18n check fails if any key exists in `en` but not in `ar` (or the reverse), or if any JSX text node is a raw literal (ESLint `i18next/no-literal-string`).
- **And** an ESLint rule fails on physical direction utilities (`ml-`, `mr-`, `pl-`, `pr-`, `left-`, `right-`, `text-left`, `text-right`).

**M00-US-08: theme**
- **Given** dark mode, **then** all tokens switch per DESIGN.md, charts re-theme without reload, and there's no light flash on hard refresh.
- **And** axe reports **zero** serious contrast violations on `/dev/design-kit` in all four combinations (EN/AR × light/dark).

**M00-US-09: permission-driven navigation**
- **Given** the dev identity holds only the permissions of the Employee template, **then** the sidebar shows exactly Work › My Tasks, Knowledge › Policy Library + AI Assistant (only if the flag is on), Me › My Acknowledgments + My Requests. This matches the mockup for the Employee persona.
- **Given** I deep-link to a route whose permission I lack, **then** I see the `forbidden` state (not a blank page and not a redirect loop), **and** the API independently returns `403`.
- **And** a unit test snapshots the visible nav for the permission sets of each of the 10 seed templates against the mockup's `NAV`/`PERMS` tables, plus one ad-hoc permission set (e.g. Employee + `wf.review_approve`) to prove the nav follows permissions, not roles.

**M00-US-10: screen states**
- **Given** any list using `useApiQuery`, **then** loading shows a skeleton within 100 ms, empty shows the empty illustration and CTA, and error shows Retry and the traceId copied from the `traceparent` response.
- **And** Storybook-equivalent coverage: each state renders on `/dev/design-kit`.

**M00-US-11: accessibility**
- **Given** keyboard only, **then** I can reach the skip link → sidebar → header controls → main content in that order. Focus is always visible (2 px green-dark ring). The mobile drawer traps focus, and Esc closes drawers and modals.
- **And** Playwright + axe runs on the shell and design-kit in LTR and RTL with **zero serious or critical** violations.

**M00-US-12: API conventions**
- **Given** an invalid body, **then** the API returns `400` with `application/problem+json`, `code`, `traceId` and per-field `errors`, with messages in the `Accept-Language` language.
- **Given** the same `Idempotency-Key` twice, **then** the second response is identical and no duplicate row exists. With the same key and a different body, the response is `409`.
- **Given** 601 requests in a minute from one client, **then** the 601st gets `429` with `Retry-After`.
- **Given** a PUT with a stale `If-Match`, **then** the response is `412`.
- **And** list endpoints return `{ items, nextCursor }`, and `limit` is capped at 200.

**M00-US-13: observability**
- **Given** a request, **then** one trace spans HTTP → handler → SQL → outbox → worker handler, labelled `tenant.id` and `module`. Logs are JSON with `traceId` and contain **no** document text or PII (a test greps the logs for a seeded sentinel string).
- **And** Grafana has a starter dashboard: request rate, p95 latency, error rate per module, job queue depth, outbox lag, per tenant.

**M00-US-15: import pipeline**
- **Given** the Sample module's importer, **when** I download the template, **then** I get an XLSX with EN and AR header rows and an example row.
- **Given** an uploaded XLSX with 1,000 rows (10 invalid), **when** I run the dry run, **then** the report shows create/update/unchanged/error counts and nothing is written. **When** I commit, **then** 990 rows apply in chunks, `Kernel.ImportCompleted` is published once, and the error file contains the 10 rows with an "Error" column in the user's language.
- **Given** the same file is committed again, **then** 0 rows are created (natural-key idempotency).
- **Given** the worker is killed mid-commit, **then** the job resumes from the last committed chunk without duplicates.
- **Negative:** an uploaded file that fails the malware scan can't be validated or committed. A user without the importer's permission gets `403`.

**M00-US-16: permission-only checks**
- **Given** the nav registry, **then** every item declares a `permission`, and a unit test fails if any item, route guard or `<Can>` usage references a role key.
- **And** the backend architecture test fails on any comparison against role keys outside seed/template data, and the frontend ESLint rule `epms/no-role-checks` does the same.

**M00-US-14: CI gates**
- **Given** a PR, **then** CI runs:
  - backend build and tests, including Testcontainers integration tests
  - frontend typecheck, lint and Vitest
  - Playwright smoke against Compose
  - Semgrep, Trivy (images + IaC), gitleaks, oasdiff against `main`
  - i18n parity check and licence check (deny AGPL, SSPL, BSL unless allow-listed)
- **And** any failure blocks merge. On `main` it builds and pushes multi-arch images and packages the Helm chart.

## 10. Expected result (demo script)
1. Run `docker compose up` with the network cable unplugged. Everything goes green in Grafana's "Platform" dashboard.
2. Open `nour.localhost:5173` as dev identity *Sara (employee)*. The shell matches `mockup/app/tasks.html`'s frame: dark teal sidebar with the employee menu, header with search, Ask AI hidden (flag off), language and theme toggles. The content area shows the empty My Tasks placeholder.
3. Toggle **عربي**: the layout mirrors instantly into Almarai. Toggle dark: the theme flips with no flash.
4. Switch the dev identity to *Reem (policy admin)*. The sidebar now shows Authoring & Publishing and Document setup groups, the same as the mockup.
5. Open `/dev/design-kit`. Every component matches `mockup/design-kit.html` in the new DESIGN.md style.
6. Open `/dev/sample`: create an item (a toast appears), upload EICAR (status turns *rejected*), upload a PDF (it turns *clean* and downloads).
7. Call `/api/v1/kernel/audit/verify`, which returns `ok: true`. Tamper with a row in psql and verify again: `ok: false` with the broken seq.
8. Try tenant B's data with tenant A's subdomain: `403 tenant_mismatch`.
9. Open the PR in GitHub. All CI checks pass, and the Helm chart is built.

## 11. Seed data
- Tenant `nour` ("Nour Holding Co." / "شركة نور القابضة"), region `ksa`, edition `shared`, time zone `Asia/Riyadh`, default language `en`.
- A second tenant `test-b` for isolation tests only.
- Dev identities carrying the permission sets of the 10 seed role templates, using the persona names from `mockup/data/mock.js`.
- Feature flags: all **off** except `kernel.sample` (dev).
- The seeder is idempotent (`dotnet run --project Epms.Host -- seed`) and runs automatically in Compose.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit (backend) | Hash-chain computation and verification; idempotency-key replay logic; cursor encode/decode; permission scope helpers; tenant resolver (subdomain, custom domain placeholder, mismatch) |
| Integration (Testcontainers) | RLS fail-closed; cross-tenant read on every endpoint (reusable sweep); audit in the same transaction (rollback test); outbox crash/retry/dedup; file scan clean/EICAR/expiry; OpenSearch index-per-tenant naming; rate limit 429; problem-details shape |
| Architecture | Module boundary rules; no `Microsoft.EntityFrameworkCore` in `Domain`; no MediatR or AutoMapper references (licence) |
| Frontend unit | Nav filtering per role (10 snapshots); `<Can>`; `<ScreenState>` variants; direction switch keeps route/modal; i18n parity script |
| E2E (Playwright) | Shell smoke in EN/AR × light/dark at 1440 px and 375 px (no horizontal scroll); keyboard path; axe on the shell + design-kit; Sample create/upload flow |
| Load (k6, smoke only) | `/health/ready` and Sample list at 200 RPS: p95 < 200 ms on a laptop Compose |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] `docker compose up` works offline on macOS (arm64) and Linux (amd64)
- [ ] Helm chart installs on a kind cluster with `values-shared.yaml` and reaches Ready
- [ ] `backend/README.md`: how to add a module (checklist), run tests and seed. `apps/web/README.md`: how to add a route, nav item, i18n keys and a screen state.
- [ ] The cross-tenant endpoint sweep, the i18n/RTL lint rules and the **no-role-checks** rules are **shared CI steps** that every later module inherits automatically
- [ ] `IImportPipeline` works end to end with the Sample importer, including resume after a crash
- [ ] `/dev/design-kit` reviewed against `mockup/design-kit.html` and DESIGN.md by the product owner
- [ ] Decision log updated for any library added beyond doc 12 §5
