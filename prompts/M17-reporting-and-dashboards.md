# M17 · Reporting and Dashboards

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase D (Compliance) · Depends on: M00–M03, M07, M08, M09, M10, M13, M14, M15, M16 · Blocks: M18 (shares the export renderer), M20 (RPT-05 BI feed), M22 (AI insights reuse the charts), M23.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

This module turns the data of every other module into **decisions**:
- the role-aware **Dashboard** (BRD RP-01 executive view)
- **Analytics** with the BRD dashboards RP-02…RP-10, drill-down, export and scheduling
- **Reports**: saved custom reports with a builder and scheduled email delivery

Every number must be **scope-correct**. A manager sees only their team, an owner only their documents.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, kernel services, **SDC-01…22** (SDC-05 and SDC-19 are critical here) |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/DESIGN.md` | Chart palette (fixed order), status colours, KPI tile, hero band, ring, heatmap |
| `docs/00-SRS.md` §4.18 (RPT-01..05), BRD dashboards RP-01..RP-10 (named in RPT-01), §7 BR-11, §9 NFR-PER-01, §10 row "View reports and dashboards" (Policy Admin Y, Compliance Y, Owner = own docs, Line Manager = Team, Employee = Own, Auditor Y, Investigator = Cases) | Requirements |
| `docs/13-implementation-roadmap.md` (M17 card) | Scope and exit criteria |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts, `KpiTile`, chart theming on `/dev/design-kit` |
| `mockup/app/dashboard.html`, `mockup/app/analytics.html`, `mockup/app/reports.html` | Screens to port |
| `mockup/js/app.js` (`ui.kpis`, `ring`, `spark`, `themed`, `centerText`, `targetLine`, `PAL`, `SEM`, `PERMS`: `dash`, `dash.team`, `dash.own`, `reports`), `mockup/js/shell.js` (`NAV`: dashboard for policy_admin, compliance, auditor, manager, author; analytics + reports for policy_admin, compliance, auditor) | Permissions, chart helpers |
| `mockup/data/mock.js` `trends`, `deptAttest`, `activity`, `documents`, `exceptions`, `frameworks` | Seed and expected numbers |

**All system design constraints SDC-01 … SDC-22 apply.** The key ones:
- **SDC-05:** scope is applied server-side in every query, including exports and scheduled deliveries.
- **SDC-19:** dashboard API p95 < 500 ms.
- **SDC-13:** scheduled emails carry no Confidential/Restricted content. Attach the report only when its rows are allowed for the recipient's scope.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. **Dashboard** (`/dashboard`): a role-aware landing page for managers, owners, admins, compliance and auditors. It shows the compliance index, KPI row, trend, status mix, department attestation, framework readiness, approval pipeline, exception risk matrix, live activity and a "needs attention" list, with **period switching** (30d / quarter / YTD) and **Export PDF**.
2. **Analytics** (`/analytics?section=…`): the eight BRD dashboards (attestation, reviews, approval performance, exceptions, coverage, inventory, violation trends, user activity), each with **drill-down**, **export** (PDF/Excel/CSV) and **scheduled email**.
3. **Reports** (`/reports`): saved custom reports built from available fields (source → group by → fields → chart → schedule) with a live preview, export and delivery. Plus the entry points to the BI data feed (RPT-05, delivered by M20).
4. A **reporting read model** that is fast, consistent and scope-aware, fed by integration events. **No cross-schema joins** into other modules' tables (SDC-02).

## 3. Scope

### In scope
| SRS / BRD ref | What |
|---|---|
| RPT-01 / RP-01 | **Executive dashboard**: compliance index, KPIs, trends, status, departments, frameworks, pipeline, risk, activity, attention list |
| RP-02 | Review dashboard (Analytics › Reviews) |
| RP-03 | Attestation dashboard (Analytics › Attestation) |
| RP-04 | Approval performance (Analytics › Approval performance) |
| RP-05 | Exceptions (Analytics › Exceptions) |
| RP-06 | Control coverage (Analytics › Control coverage + link to `/coverage`) |
| RP-07 | Inventory (Analytics › Inventory) |
| RP-08 | Evidence pack: **link only** to M18 `/evidence` |
| RP-09 | Violation trends (Analytics › Violation trends): counts only, from `IViolationStats` |
| RP-10 | User activity (Analytics › User activity) |
| RPT-02 | Filter, drill-down, export (PDF, Excel, CSV) and **scheduled email delivery** for every dashboard and report |
| RPT-03, BR-11 | Scope enforcement: Manager = team (direct and indirect reports), Owner/Author = own documents, Employee = own, Investigator = own cases' counts only, Policy Admin/Compliance/Auditor = tenant |
| RPT-04 | Saved custom reports from available fields (permission `reports.build`) |
| Compliance index | Weighted score: attestation 40%, reviews on time 25%, control coverage 25%, approval SLA met 10%. Weights are **tenant-configurable**, must sum to 100%, and default to the mockup values. |
| SoD-disabled flag (decision 4 Dec 2026) | When the tenant's `sod.blockSelfApproval` policy is OFF (M01), the approval-performance and exception dashboards show an amber "Self-approval allowed" banner, and every approval or exception decision recorded with `sod_disabled: true` is counted and drillable ("Self-approved decisions"). |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| RPT-05 BI export API and scheduled data feed (SFTP/cloud) | **M20** (M17 provides the dataset definitions + the `IReportDataset` registry it reuses) |
| Evidence packs (RP-08) | **M18** |
| AI insights page (unanswered/low-confidence questions) | **M22** (reuses M17 chart components and dataset patterns) |
| Coverage heatmap page `/coverage` | **M15** |
| Personal "my compliance" ring on My Tasks | **M12** (uses `IReportQuery.MyAttestationRate`) |
| Email delivery and templates | **M07** (M17 asks it to send with an attachment) |

## 4. Dependencies

**Consumes (read contracts and events only; never other schemas)**
| Source | Contract / events | Feeds |
|---|---|---|
| M03 Library | `Lib.DocumentCreated`, `Lib.DocumentMetadataChanged`, `Lib.DocumentStatusChanged`, `IDocumentCatalogue` | Inventory, status donut, pipeline, published KPI |
| M05/M09 | `Pub.VersionPublished`, `Pub.DocumentRetired` | Published vs retired, inventory |
| M06 | `Loc.TranslationStatusChanged` | Language coverage, "Translation out of date" attention rows |
| M08 | `Wf.TaskAssigned`, `Wf.TaskDecided {durationHours, withinSla, decision}`, `Wf.InstanceApproved` / `Wf.InstanceRejected` / `Wf.InstanceCancelled`, fast-track flag | Approval cycle time, SLA %, approver turnaround, pipeline |
| M10 | `Att.Assigned`, `Att.Completed`, `Att.Declined`, `Att.Overdue`, `IAttestationReader` | Attestation rate, dept × month heatmap, lowest documents, ack KPI |
| M13 | `IReviewQuery`, `Rev.ReviewDue`, `Rev.ReviewCompleted`, `Rev.ReviewEscalated` | Review KPIs, reviews per month, review health by owner, attention rows |
| M14 | `IExceptionQuery` (KPIs, matrix), `Exc.*` | Exceptions KPIs, risk doughnut, bubble chart, trend |
| M15 | `ICoverageQuery`, `Cmp.CoverageChanged`, coverage snapshots | Coverage %, radar, trend, framework readiness |
| M16 | `IViolationStats` (k-anonymous counts) | Violation trends |
| M01/M02 | `IOrgDirectory` (team hierarchy, departments), user directory | Scope resolution, department grouping |
| M22 (later) | `Ai.InteractionLogged {answered: bool}` | "AI questions answered" KPI, AI questions per month (hidden if the AI flag is off) |
| Kernel | `IJobScheduler`, `IFileService` (export files), `INotifier`, `IAuditWriter`, `IFeatureFlags`, `ICalendar`; session counts from the kernel's `Iam.SessionStarted {userId, device}` | Activity heatmap, MAU, mobile share |

**Exposes**
| Contract | Used by |
|---|---|
| `IReportDataset` registry: named datasets with typed fields, filters, group-bys and a **scope resolver** | M20 (BI API/feeds), M22 |
| `IReportQuery.MyAttestationRate(userId)`, `TeamStatus(managerId)` | M12, M10 team page |
| `IExportRenderer` (PDF via Gotenberg from a print-styled HTML; XLSX via an OpenXML/ClosedXML-equivalent; CSV) | M18 (shares the renderer), M14/M15 list exports |
| `Rpt.ScheduledReportDelivered { reportId, recipients }` | M07 delivery log |

## 5. Domain model (schema `rpt`)

**Read model (projections built by event handlers; idempotent upserts by event id, SDC-07):**

| Table | Grain | Key columns |
|---|---|---|
| `fact_document` | document (current) | `tenant_id`, `document_id`, `code`, `type`, `category`, `classification`, `status`, `owner_id`, `department_id`, `master_language`, `translation_status`, `published_at`, `retired_at`, `next_review_date`, `is_review_overdue` |
| `fact_attestation_daily` | department × document × day | `assigned`, `completed`, `in_progress`, `overdue`, `declined`, `completed_on_time`, `median_hours_to_ack` |
| `fact_attestation_user` | user × document version (current status) | for team scoping and drill-down to people (`status`, `due_at`, `completed_at`, `manager_path ltree`) |
| `fact_workflow_step` | completed task | `document_id`, `step`, `assignee_id`, `hours`, `within_sla`, `decision`, `fast_track`, `completed_at` |
| `fact_review_cycle` | cycle | `document_id`, `owner_id`, `due_date`, `completed_at`, `outcome`, `days_late` |
| `fact_exception_snapshot` | day | `open`, `pending`, `expiring30`, `expired`, by risk level |
| `fact_coverage_snapshot` | framework × day | `controls`, `covered`, `by_domain jsonb` (copied from M15 events) |
| `fact_violation_month` | category × month | `count` (already k-anonymous from M16) |
| `fact_activity_hour` | weekday × hour × day | `sessions`, `mobile_sessions`, `searches`, `ai_questions` |
| `activity_feed` | event | `at`, `actor_id`, `verb_key`, `object_type`, `object_id`, `object_label_en/ar`, `icon`, `tone`, `scope_department_id`, `scope_owner_id`, `classification` (feed items for Restricted documents show only to users allowed to see them) |
| `index_weights` | tenant | `attestation`, `reviews`, `coverage`, `sla` (default 40/25/25/10) |

**Saved reports and schedules:**

| Table | Key columns | Rules |
|---|---|---|
| `saved_report` | `id`, `tenant_id`, `name_en`, `name_ar`, `source` (dataset key: `attestations`, `documents`, `exceptions`, `reviews`, `workflow`, `ai_interactions`), `group_by`, `fields text[]`, `filters jsonb`, `chart` (`bar`/`line`/`doughnut`/`table`), `owner_id`, `shared_with` (roles/users), `created_at` | Fields are validated against the dataset registry. A report is always **run in the viewer's scope**, not the author's. |
| `schedule` | `id`, `report_id` *or* `dashboard_section`, `cadence` (`weekly` + weekday/time, `monthly` + day/time), `timezone` (tenant default), `format` (`pdf`/`xlsx`/`csv`), `recipients` (users/groups), `active`, `last_run_at`, `last_status` | Each recipient gets a render **in their own scope and language**. Recipients outside the allowed roles are rejected at save. |
| `export_job` | `id`, `requested_by`, `kind`, `params`, `status`, `file_id`, `created_at` | Async exports for big datasets. The file expires after 7 days. Audited (`export.report`). |

**Compliance index (documented in the UI tooltip):**
```
index = w_att × attestationRate + w_rev × reviewsOnTimeRate + w_cov × coverageRate + w_sla × approvalSlaRate
```
- `attestationRate` = completed / (completed + in progress + overdue) of current assignments in scope
- `reviewsOnTimeRate` = documents with a schedule not overdue / documents with a schedule
- `coverageRate` = covered / controls over **active** frameworks
- `approvalSlaRate` = steps within SLA / completed steps in the period

The trend vs the previous period is the same formula over the previous window.

**Scope resolution (`ScopeResolver`, shared by all queries):**
- **Org** (Policy Admin, Compliance, Auditor): the whole tenant.
- **Team** (Line Manager): users whose `manager_path` contains me. Documents are those *assigned to my team* for attestation views, and those *owned by my team* for document views.
- **Own** (Owner/Author): documents where `owner_id = me`.
- **Self** (Employee): only `fact_attestation_user` for me.
- **Cases** (Investigator): only M16 stats, already restricted.

The scope is chosen from the user's **highest** grant. A user with several roles gets a scope switcher in the hero ("All departments" / "My team" / "My documents"), shown only when they have more than one.

## 6. API

All endpoints are under `/api/v1/reports` and follow doc 12 §3.4. Every endpoint accepts `period=30d|qtr|ytd|custom&from=&to=`, `scope=org|team|own` (validated against grants) and `lang`.

| Method & path | Permission | Returns |
|---|---|---|
| `GET /reports/dashboard/summary` | `dash` or `dash.team` or `dash.own` | `{ scopeTitle, index, indexTrend, heroStats[4], kpis[6] }` with sparklines (12 points) and `href` drill targets |
| `GET /reports/dashboard/trend` | same | 12 months of attestation % and coverage %, target 90 |
| `GET /reports/dashboard/status-mix` | same | Counts by status (published, in_review, approved, draft, under_revision, retired, archived) |
| `GET /reports/dashboard/departments` | same | Per department: completed %, in progress %, overdue % (sorted by completion desc) |
| `GET /reports/dashboard/frameworks` | same + `frameworks.view` for links | Active frameworks with mapped/controls/pct/domain shares |
| `GET /reports/dashboard/pipeline` | same | Draft (+under revision), in review, approved, published counts; avg days to approve; % steps within SLA; fast-track in flight |
| `GET /reports/dashboard/risk-matrix` | same + `exceptions.view` (else hidden) | 5×5 counts |
| `GET /reports/dashboard/activity?cursor=` | same | Feed items in scope |
| `GET /reports/dashboard/attention` | same | Rows `{documentId, issue: review_overdue / attestation_below_70 / translation_outdated, due}` |
| `POST /reports/dashboard/remind` | `review.remind` or `att.remind` | Bulk "Remind all owners" (delegates to M13/M10). Read-only roles get `403`. |
| `GET /reports/analytics/{section}` | `reports` (Policy Admin, Compliance, Auditor) | Section payloads (§7.2) |
| `GET /reports/analytics/{section}/drill?widget=&key=` | same | The underlying rows for a clicked bar or cell (paginated) |
| `POST /reports/exports` `{target: dashboard / analytics:{section} / report:{id}, format}` | view permission of the target + `reports.export` | Async job → `202 {jobId}`; `GET /reports/exports/{id}` → file URL. Audited. |
| `GET /reports/saved` · `POST` · `PUT /{id}` · `DELETE /{id}` | view: `reports`; build: `reports.build` (Policy Admin, Compliance) | Saved reports |
| `POST /reports/preview` `{source, groupBy, fields, filters, chart}` | `reports.build` | Live preview data (max 1,000 rows) |
| `GET /reports/datasets` | `reports.build` | Registry: datasets, fields (labels EN/AR, type), allowed group-bys |
| `GET/POST/PUT/DELETE /reports/schedules` | `reports.schedule` (Policy Admin, Compliance) | Schedules |
| `GET/PUT /reports/settings/index-weights` | `config.docs` (Policy Admin) | Weights (must sum to 100) |

**Jobs:**
- `rpt.projection-catchup`: rebuilds projections from module query contracts for a tenant (admin/DR use).
- `rpt.daily-snapshot`: 00:30 tenant time.
- `rpt.schedule-runner`: every 5 minutes, runs due schedules per tenant TZ, renders per recipient, sends via M07 with the attachment. Idempotent per (schedule, run window).

## 7. Screens

### 7.1 Dashboard: route `/dashboard`
**Mockup:** `mockup/app/dashboard.html`. **Nav:** Work › Dashboard (policy_admin, compliance, auditor, manager, author). Home route for compliance and auditor.

1. **Hero band** (dark teal `.hero`):
   - **start:** a **half-doughnut gauge** (230×130, green `#00ED64` on a 14% white track, cut-out 78%) with the index number large and "Compliance index" under it (centre-text plugin; keep the caption inside the canvas, see the M00 fix)
   - eyebrow "COMPLIANCE INDEX" (bright green, uppercase), **scope title** (e.g. "Nour Holding Co. — all departments" / "My team — Finance" / "Documents I own"), the formula note in muted on-dark text, a trend pill "+4.1" with "vs last period"
   - **end:** pill tabs **30 days / Quarter / Year to date** on the dark band, and an **Export PDF** button (outline on dark)
   - **4 hero stats:** value + 36 px ring each: Attestation rate (`#71F6BA`), Reviews on time (`#C3E7FE`), Control coverage (`#00ED64`), Approval SLA met (`#E4C8FA`)
2. **KPI row** (6 tiles, `xl:3 / 2xl:6`), each with icon, value, label, trend, sparkline and a **click-through href**:
   - Published documents → library
   - Acknowledgments this month → analytics attestation
   - Overdue reviews (bad when up) → reviews
   - Open exceptions → exceptions
   - Avg. approval time (days) (down = good) → analytics approvals
   - AI questions answered % (hidden if AI is off) → ai-insights
3. **Trend + status:**
   - **Attestation & coverage trend** (2/3 width): 12-month line, attestation `#00684A` with a gradient fill, coverage `#00869B`, a dashed **target 90%** line, y 50–100%, index-mode tooltip, legend
   - **Documents by status** (1/3): doughnut cut-out 72% with the total in the centre and a 2-column legend of status counts. Each item links to `/documents?status=`.
4. **Departments + frameworks:**
   - **Attestation by department** (3/5): horizontal stacked 100% bars, completed green / in progress amber / overdue red, sorted by completion. **Click a bar → drill** to the department's assignments.
   - **Framework readiness** (2/5): per active framework, a 62 px ring, name, "{a} of {b} controls mapped", a domain shade strip (opacity = domain %) and a gaps chip (amber if more than 5, else green). It links to the framework. "View all" is shown only with `frameworks.view`.
5. **Pipeline / risk / activity** (3 columns at 2xl):
   - **Approval pipeline:** funnel bars (Draft → In review → Approved → Published, decreasing width, status colours, icons, counts), then 3 stat boxes: avg days to approve, steps within SLA (green), fast-track in flight (amber)
   - **Exceptions risk matrix:** the 5×5 grid (same component as M14). "View all" goes to `/exceptions`. Hidden without `exceptions.view`.
   - **Live activity:** a pulsing green dot. Items: avatar, **name** + localized action + object, relative time, tone icon tile. Polled every 30 s or via SSE (`/reports/dashboard/activity/stream`).
6. **Needs attention** table:
   - title + count, sub "Overdue reviews and low-attestation documents", **Remind all owners** (hidden when read-only)
   - columns: Document (title + ID) · Issue chip (Review overdue red / Attestation below 70% amber / Translation out of date violet) · Owner (md+) · Department (lg+) · Due (red flag + label) · actions (open, remind)

**Role variations:**
- **Manager:** scope "My team". Frameworks, risk matrix and AI KPI are hidden unless permitted. The departments chart becomes "My team by person".
- **Author:** scope "Documents I own", attention rows only for own documents.
- **Auditor:** everything is read-only (no remind or schedule).

**Period switch** refetches all widgets with `period`, and the URL keeps `?period=ytd`.

### 7.2 Analytics: route `/analytics?section=attestation|reviews|approvals|exceptions|coverage|inventory|violations|activity`
**Mockup:** `mockup/app/analytics.html`. **Nav:** Compliance › Analytics.
- **Header:** title, sub "Every BRD dashboard (RP-02 to RP-10) with drill-down, export and scheduling", **Schedule email** (secondary, `calendar-clock`, opens the schedule modal for the current section) and **Export** (primary, a format menu PDF/Excel/CSV).
- **Layout:** `250px secmenu | content`. Each secmenu item has an icon tile + name + description (e.g. "Attestation — Completion by unit & document").

| Section | KPIs (4) | Widgets |
|---|---|---|
| **Attestation** | Overall attestation rate (+spark) · On-time completion · Median time to acknowledge (down good) · Declined (30 d) | **Heatmap** department × month (12 cols, values %, colour < 60 red, 60–74 amber, ≥ 75 green-dark, white text > 80). Cell click → drill. **Lowest attestation documents**: horizontal bar of the 10 worst, coloured by `pctColor`, click → document. |
| **Reviews** | Due this quarter · Overdue · Avg. days late · "No change" outcomes % | **Reviews due per month (next 12)**: bars (current month amber, others violet). **Review health by owner**: avatar, name, stacked bar ok/soon/overdue, sorted by overdue. |
| **Approval performance** | In flight · Approved (90 d, spark) · Returned/rejected · Fast-track used | **Average approval cycle (days) by month**: line with a gradient and a dashed target 5 d. **Steps within SLA**: half gauge "94%", "Last 90 days · 312 steps". **Approver turnaround**: 2-column list, avatar, name, avg days (red if > 3), thin bar. |
| **Exceptions** | Open · Expiring in 30 days · Expired, not closed · Avg. age (days) | **Open exceptions by risk** doughnut (low/medium/high/critical colours). **Likelihood × impact bubble chart** (bubble size = days to expiry). **Open exceptions over time** line. |
| **Control coverage** | — | **Coverage by domain** radar (one dataset per active framework, framework colours, legend). **Coverage trend vs target** line (target 85%). Button **Open coverage heatmap** → `/coverage`. |
| **Inventory** | — | **By type** doughnut (`PAL`). **By classification** pie (public teal, internal green-dark, confidential amber, restricted red). **Language coverage** bars (both current / translation out of date / English only). **Published vs retired per month** stacked bar (retired negative). |
| **Violation trends** | — | **Cases by category (12 months)** polar area. **New cases per month** bars (pink). Callout: "Counts only — case details are visible to the investigation team." |
| **User activity** | Monthly active users (+spark) · Mobile share · Searches (30 d) · AI questions (30 d) | **Portal activity heatmap** weekday × hour (24 cols, tenant TZ label, e.g. "Asia/Riyadh"). **Assistant questions per month** line (hidden if AI is off). |

- **Drill-down:** clicking any bar, cell, slice or bubble opens a **drawer** with the underlying rows (paginated table, the same columns as the source list, an "Open full list" link with filters applied, and an Export button).
- **Schedule modal:** cadence (weekly + weekday + time / monthly + day + time), format, recipients (user/group picker limited to roles allowed to view this section), language "per recipient". Toast: "Weekly report scheduled every Sunday 08:00".

### 7.3 Reports: route `/reports`
**Mockup:** `mockup/app/reports.html`. **Nav:** Compliance › Reports.
- **Saved reports card:**
  - "Saved reports · n", sub "Filter, drill down, export to PDF / Excel / CSV". Toolbar with search and **New report** (hidden when read-only).
  - table: Name (tone tile + name) · Source tag (md+) · Owner (lg+) · **Schedule** chip (sky `calendar-clock` "Weekly · Sun 08:00" / grey "None") · Last run (md+)
  - actions: view (`eye`, opens the builder read-only or the results drawer), PDF, Excel, delete (danger; owner or `reports.build` only)
- **Three info cards:** **BI export API** ("REST endpoint with cursor paging for Power BI / Tableau"), **Scheduled data feed** ("Nightly CSV to SFTP or cloud storage"), **Data scope respected** ("Managers see their team only, everywhere"). The first two link to M20's integration settings when configured (else "Contact your administrator").
- **Report builder modal** (xl): a `280px | 1fr` grid.
  - **Start column:**
    - **Source** select (Attestations, Documents, Exceptions, Reviews, Approvals, AI interactions*; *only if AI is on)
    - **Group by** (Department, Type, Owner, Month, Classification…, from the dataset registry)
    - **Fields** chips (toggleable; e.g. Department, Assigned, Completed, Overdue, Rate %)
    - **Filters** (added: period, status, department)
    - **Chart** segmented icons (bar / line / doughnut, + table)
    - **Schedule** (None / Weekly · Sun 08:00 / Monthly · 1st)
    - Name EN/AR, Share with (roles)
  - **End column:** a bordered **Preview** box with a live chart (320 px), updated on every change (debounced 300 ms), plus a results table toggle.
  - Footer: Cancel and **Save report**.

**States:** every widget has its own skeleton (not one full-page spinner), empty ("No data for this period"), and an inline error with retry per widget, so one failing widget doesn't blank the page.
**Charts:** ECharts themed from DESIGN.md tokens. Re-theme on dark/RTL without reload. RTL: axes mirror where meaningful (horizontal bars start from the right), legends are on the start side, numbers use tabular figures with Latin digits by default (tenant option for Arabic-Indic digits, NFR-LOC-01).
**Print/PDF:** a print stylesheet hides nav and controls. Export PDF renders the same components through Gotenberg with the tenant branding header/footer (ADM-06) and correct Arabic shaping.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M17-US-01 | As an **executive or compliance officer**, I want a single dashboard with a compliance index and the key indicators so that I know the state of the programme at a glance. | RPT-01 (RP-01) |
| M17-US-02 | As a **line manager**, I want the dashboard limited to my team so that I can act on my people only. | RPT-03, BR-11 |
| M17-US-03 | As a **policy owner**, I want a dashboard limited to documents I own so that I can see their attestation and review health. | RPT-03 |
| M17-US-04 | As a **compliance officer**, I want the eight BRD analytics dashboards with drill-down to the underlying records so that I can investigate any number. | RPT-01 (RP-02..RP-10), RPT-02 |
| M17-US-05 | As a **compliance officer or auditor**, I want to export any dashboard or report to PDF, Excel or CSV so that I can share it with the board or auditors. | RPT-02 |
| M17-US-06 | As a **policy administrator**, I want to schedule a report to be emailed weekly or monthly so that stakeholders receive it without asking. | RPT-02 |
| M17-US-07 | As a **compliance officer**, I want to build and save custom reports from available fields so that I can answer new questions without engineering help. | RPT-04 |
| M17-US-08 | As a **policy administrator**, I want to see the documents that need attention and remind all their owners in one click so that problems get fixed. | RPT-01, REV-04, ATT-11 |
| M17-US-09 | As a **policy administrator**, I want to configure the compliance-index weights so that the score reflects our priorities. | RPT-01 (configurable) |
| M17-US-10 | As an **auditor**, I want read-only access to all dashboards and reports so that I can test controls without changing anything. | AUD-04, §10 |

## 9. Acceptance criteria

**M17-US-01: dashboard**
- **Given** the seed tenant (YTD), **then** the hero index equals `round(att×.40 + rev×.25 + cov×.25 + sla×.10)` computed by an independent test from fixture data, and each hero stat equals its component.
- **And** the six KPI tiles show the values and 12-point sparklines from the API, and clicking each navigates to its `href` with the period kept.
- **And** the status donut total equals the number of documents in scope, and each legend count links to `/documents?status=…` with the same count.
- **And** switching to **Quarter** refetches every widget (network assertion), and the URL holds `?period=qtr`.
- **And** p95 of `GET /reports/dashboard/*` is < 500 ms at the BRD scale (25k users, 5k documents) (k6).

**M17-US-02: manager scope**
- **Given** I'm a Finance line manager, **then** the scope title is "My team — Finance", every number is computed over my direct and indirect reports only, the department chart shows people in my team, and the frameworks/risk widgets are hidden.
- **Negative:** `GET /reports/dashboard/summary?scope=org` as a manager returns `403 scope_not_allowed`. Analytics routes are `forbidden` for managers (no `reports` permission).
- **And** an automated test seeds two departments and asserts **no** number on the manager dashboard changes when the other department's data changes (scope leak test).

**M17-US-03: owner scope**
- **Given** Noura (Owner) owns 6 documents, **then** "Documents I own" shows status, attestation and attention rows for those 6 only.

**M17-US-04: analytics and drill-down**
- **Given** Analytics › Attestation, **when** I click the heatmap cell Finance × Nov, **then** a drawer lists the Finance assignments for November with status, and the drawer's count equals the cell value's denominator.
- **And** each section's KPIs match the API, and a contract test compares them with the source module query (e.g. exceptions KPIs = `IExceptionQuery.Kpis`).
- **And** the Violations section shows counts only. No drill-down to cases exists (the endpoint returns `404` for `section=violations&drill`).
- **Given** the AI flag is off, **then** AI KPIs and charts are hidden everywhere.

**M17-US-05: export**
- **When** I export the dashboard as PDF, **then** a branded PDF (tenant logo, header/footer, generated date, scope and period) renders all widgets, Arabic text shapes correctly in AR, and audit `export.report` is written.
- **When** I export Analytics › Exceptions to Excel, **then** the workbook has one sheet per widget with the raw numbers and a "Filters" sheet.
- **Given** a dataset over 50k rows, **then** the export runs async and the toast "Export is being prepared" is followed by a notification with the link.

**M17-US-06: schedule**
- **Given** I schedule "Overdue attestations by manager" weekly on Sunday 08:00 to the group "Line managers", **when** the runner fires at 08:00 Riyadh time, **then** **each manager receives a file rendered in their own team scope and preferred language**, and a manager's file never contains another team's rows (test with 2 managers).
- **Negative:** adding a recipient whose role can't view the report source fails at save with `422 recipient_not_permitted`.
- **And** the email body contains the report name and period only, with the file attached (or a secure link if over 10 MB). No Restricted titles appear in the body (SDC-13).

**M17-US-07: custom reports**
- **When** I choose Source = Attestations, Group by = Department, fields Assigned/Completed/Overdue/Rate %, chart Bar, **then** the preview renders within 1 s, and saving lists the report with my name and "None" schedule.
- **Given** another user opens my shared report, **then** it runs in **their** scope.
- **Negative:** a field not in the registry returns `400 unknown_field`. A user with `rpt.view` but without the report-builder permission (e.g. via the Auditor template) can view and export but not create (`403`).

**M17-US-08: needs attention**
- **Given** the seed, **then** the table lists overdue-review, low-attestation (< 70%) and translation-outdated documents with the right chips, and **Remind all owners** calls M13/M10 once per owner, showing toast "Owners reminded".
- **Negative:** a user without the required permission (e.g. holding only the Auditor template) doesn't see the button, and the API returns `403`.

**M17-US-09: weights**
- **When** I set weights 50/20/20/10, **then** the index recomputes, and the tooltip shows the new formula.
- **Negative:** a sum ≠ 100 returns `400 weights_must_total_100`.

**M17-US-10: auditor**
- **Given** I'm an Auditor, **then** I see the dashboard (org scope), analytics and reports, can export, and every mutate control is hidden and its API returns `403`.

**Cross-cutting**
- RTL: the hero mirrors, horizontal bars grow from the right, the heatmap months read right to left, and chart tooltips are RTL.
- Dark mode: chart grids, ticks and tooltips use dark tokens, with no white flashes.
- 375 px: KPI tiles 2 per row, charts full width, the heatmaps scroll horizontally, no page-level horizontal scroll.
- Accessibility: every chart has a visually hidden data table alternative (`<details>` "View data") and an `aria-label` summary. Keyboard focus can reach the drill targets.

## 10. Expected result (demo script)
1. As **Lina (Compliance)** → **Dashboard**: the dark-teal hero shows index **83** with the four component rings, the six KPIs with sparklines, the 12-month trend with the 90% target line, the status donut, department bars, framework readiness rings, pipeline funnel, risk matrix, live activity and the "Needs attention" table.
2. Switch to **Quarter**: everything refreshes. Click **Export PDF** and open the branded PDF in EN, then repeat in AR.
3. Click the Finance bar → drill drawer with Finance assignments → Export CSV.
4. **Analytics › Attestation** → click the Finance × Nov cell → drawer. Switch to **Approval performance**, **Exceptions** (bubble chart), **Inventory**, **Violation trends** (counts only).
5. **Reports** → **New report**: Attestations by Department as a bar chart → Save → schedule weekly to "Line managers".
6. Trigger the schedule runner (dev clock): two managers each receive a file with **only their team** (open both in Mailpit).
7. Log in as **Omar (Manager)** → Dashboard says "My team — Finance". Try `/analytics`: forbidden.
8. As **Auditor**: everything is visible and exportable, with no remind or schedule buttons.

## 11. Seed data
- Back-fill the projections from the module seeds (M03, M08, M10, M13, M14, M15, M16) via `rpt.projection-catchup`, plus 12 months of synthetic history so the charts match the mockup:
  - `M.trends.attestation`, `coverage`, `approvalDays`, `exceptions`, `aiAnswered`, `aiQuestions`, `published`, `retired`, `violations`
  - `M.deptAttest` per department
  - `M.activity` for the live feed
- Index weights 40/25/25/10. Expected YTD index **83** with the seed (assert in a test).
- Saved reports from the mockup: "Board compliance pack — monthly" (u06, monthly), "Overdue attestations by manager" (u05, weekly), "Exceptions expiring next 60 days" (u06, weekly), "Documents without owner review" (u05, none), "AI questions by topic" (u06, none; hidden if AI is off).
- Approver turnaround fixture from the mockup `approvers` list.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Index formula and weights validation; scope resolver (org/team/own/self, multi-role); each widget's aggregation on fixtures; period windows in tenant TZ (YTD boundary on 1 Jan local) |
| Integration | Event → projection idempotency (redeliver the same event = no double count); projection catch-up equals live projections; export rendering (PDF EN/AR snapshot via Verify, XLSX structure, CSV header); schedule runner per-recipient scope; cross-tenant sweep |
| Scope-leak suite | For every dashboard/analytics/report endpoint and export: a manager in Dept A vs Dept B, an owner vs a non-owner. Results must differ exactly by scope. **Runs in CI for any change in `rpt`.** |
| Contract | Numbers vs source module queries (M10, M13, M14, M15, M16) on shared fixtures |
| E2E | Dashboard period switch, drill drawer, export download, report builder preview and save, schedule creation; EN/AR × light/dark; 375 px |
| Performance (k6) | Dashboard summary and widgets p95 < 500 ms at 25k users / 5k documents / 12 months of facts; analytics heatmap p95 < 800 ms; export of 100k rows < 60 s async |
| Accessibility | Chart data-table alternatives; axe clean on all three pages |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI, including the scope-leak suite
- [ ] No query in `rpt` touches another module's schema (architecture test). All data arrives via events or contracts.
- [ ] Chart components (`KpiTile`, `Gauge`, `Heatmap`, `RiskMatrix`, `Funnel`, ECharts wrappers) live in `packages/ui`, appear on `/dev/design-kit`, and are reused by M14/M15/M22
- [ ] Screens match `dashboard.html`, `analytics.html` and `reports.html` in the DESIGN.md style, EN/AR × light/dark, signed off by the product owner
- [ ] The dataset registry is documented for M20 (BI API) with field names, types and scope rules
