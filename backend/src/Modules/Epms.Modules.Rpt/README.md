# Epms.Modules.Rpt — Reporting and dashboards (M17)

Schema `rpt`. Turns every other module's data into the role-aware **Dashboard** (RP-01), **Analytics** (RP-02…RP-10) and saved **Reports** (RPT-04),
with drill-down, async export (PDF/XLSX/CSV) and scheduled e-mail delivery (RPT-02). Every number is computed in the caller's scope (RPT-03, BR-11).

## Read model (SDC-02: no reads of other schemas)
Projections are idempotent upserts of the current state, refreshed from the owning module's **query contract** when one of its events arrives
(`RptProjectionHandler`, 27 events from Lib, Pub, Loc, Rev, Att, Wf, Iam, Cmp, Exc). The architecture test `Reporting_queries_touch_only_the_rpt_schema`
fails the build if rpt code or migrations name another module's schema.

| Table | Source |
|---|---|
| `fact_document` | `IDocumentCatalogue`, `IVersionQueries` (published / retired), `IReviewQuery` (next review, overdue) |
| `fact_attestation` | `IAttestationReader.ListForReportingAsync` + `IUserDirectory` (unit, manager) |
| `fact_workflow_instance`, `fact_workflow_step` | `IApprovalReader.InstanceFactsAsync` / `DecidedTaskFactsAsync` |
| `fact_review_cycle` | `Rev.ReviewCompleted` |
| `fact_session`, `fact_activity_hour` | `Iam.SessionStarted` |
| `activity_feed` | events (key = event id) |
| `metric_month` | seed back-fill, `rpt.history` import, `rpt.daily-snapshot` |

Exceptions (`IExceptionQuery`), coverage (`IFrameworkQuery`, `ICoverageQuery`) and violations (`IViolationStats`, k-anonymous counts) are read live
through their contracts in the caller's own scope.

## Scope (`ScopeResolver`)
`rpt.view` scope → reporting scope: `all` → org, `team` → team (direct and indirect reports: attestations assigned to them, documents owned by them,
steps they decided), `own_docs` → own (documents I own), `own` → self (my attestations), `cases` → violation counts only. The default is the broadest
held; asking for another returns `403 scope_not_allowed`. Exports and scheduled deliveries render **as the recipient** (`RunAs`), so their scope,
permissions and language apply.

## Dataset registry (`IReportDataset`, for M20 BI API / feeds and M22)
| Dataset | Group-bys | Measures | Scope rule |
|---|---|---|---|
| `attestations` | department, document, month, status, line_manager | assigned, completed, in_progress, overdue, declined, rate (%) | manager = team's assignments; owner = assignments on own documents; employee = own; org = all |
| `documents` | type, status, classification, department, owner, language | documents, published, overdue_reviews, outdated_translations | manager = documents owned by the team; owner = own; org = all |
| `reviews` | owner, department, month, type | scheduled, overdue, due_90d, avg_days_overdue | as documents |
| `workflow` | step, assignee, month, decision, document | steps, avg_days, within_sla_pct (%), returned, self_approved | manager = steps decided by the team; owner = steps on own documents |
| `exceptions` | risk, status, department, document, month | exceptions, avg_score, expiring_60 | the caller's exception register scope (`exc.view` all, else own requests) |
| `ai_interactions` | month, topic | questions, answered_pct (%) | hidden while `ai.assistant` is off; fed by M22 |

Field types: `text` (group-bys), `number`, `percent`. Unknown names → `400 unknown_source / unknown_group_by / unknown_field`. Max 1,000 rows per query.

## Permissions (SDC-23)
`rpt.view` (scoped), `rpt.build` (saved reports), `rpt.schedule` (schedules), `config.documents` (index weights), `review.remind` or
`att.manage_campaigns` (Remind all owners). The Auditor template views and exports everything and changes nothing.

## Jobs
`rpt.daily-snapshot` (00:30 tenant time), `rpt.schedule-runner` (every 5 minutes; one delivery per schedule, window and recipient),
`rpt.projection-catchup` (`CatchUpJob`, admin / DR and the seed; `POST /api/v1/reports/dev/catch-up` in Development).

## Importer (SDC-24)
`rpt.history`: monthly KPI history (metric, key, month, value); imported months are never overwritten by snapshots.
