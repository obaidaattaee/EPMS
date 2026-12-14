# Exceptions and waivers (M14, schema `exc`)

A time-bound, approved deviation from a clause of a published document. A requester states the clause(s), justification, scope,
compensating controls, likelihood × impact and a period. The request is routed by risk through the **M08 approval engine** (no task
tables here), stays in the register while it is active, gets an expiry reminder, expires, and is renewed or closed.

SRS: EXC-01…07, BR-09, BR-22, SDC-05/06/07/23/24. Contracts (doc 14): `IExceptionService`, `IExceptionQuery`, the `Exc.*` events
(see `Contracts/README.md`).

## Risk (EXC-03)

`risk_score = likelihood × impact` (generated column). Levels: **low** 1–4, **medium** 5–9, **high** 10–16, **critical** 17–25
(`RiskLevels.Of`, the same boundaries in the web app's `riskLevelOf`).

## Lifecycle (SRS §6.5, `ExceptionStateMachine`)

| From | To |
|---|---|
| draft | pending (submit), closed (withdrawn) |
| pending | approved, rejected, closed (withdrawn, document retired) |
| approved | expired (sweep), closed (closed early, renewed, document retired), revoked (compliance) |
| expired | closed (remediated, document retired) |

Rejected, closed and revoked are terminal; a database trigger refuses any change to a terminal row. `expiry_date = start_date +
requested_months` (calendar months, clamped to the month end). The expiry date is the last valid day.

## Routing and segregation of duties

- **Routing rules** (`exc.routing_rule`, `/exceptions/routing-rules`): risk level (+ optional document type) → an approval template of
  subject kind `exception`. A rule for the document type beats the any-type rule; each level keeps an any-type fallback.
  Seed: low → owner; medium → owner → compliance; high and critical → owner → compliance → CIO.
- **Owner** is an M08 assignee type (`owner`): the document owner, if they hold `exc.approve`, otherwise the node's fallback.
- **BR-09** while `sod.blockSelfApproval` is on: the requester is a conflicted user (never assigned; a decision attempt is
  `403 sod_violation` and audited as `wf.decision.sod_refused`); if the requester's manager would be the only approver at every step,
  an **Independent review** step (head of Compliance, else the executive head) is appended and the timeline says so. With the policy off,
  such decisions are recorded with `sodDisabled: true`.
- Decisions: `POST /api/v1/wf/tasks/{taskId}/decision` (`exc.approve` in scope; reject needs a comment, 422 `comment_required`).

## Configuration (never hard-coded)

| Setting | Source |
|---|---|
| Maximum duration | `exc.settings.max_months` (1–12, default 12); the form offers 3, 6, 12 up to the max |
| Expiry reminders | `exc.settings.expiry_reminder_days` (default `[30]`) |
| Renewal allowed | `exc.settings.allow_renewal`; the renewal window is the reminder window (`ExceptionPeriod`) |
| Feature flag | `exceptions` (TEN-04): off → the API answers 404 `feature_disabled`, the inbox tab, task source and screens disappear |

Settings and rules need `config.documents`; every change is audited.

## Jobs and events

- `exc.expiry-sweep` daily at 08:00 tenant time: one reminder per offset (`exc.reminder_log` key `(exception, days_before)`, so reruns
  and crashes never send twice; when several offsets are due at once, only the nearest is sent and the others are logged), then
  approved → expired the day after the expiry date, then the month-end KPI snapshot. Dev: `POST /exceptions/dev/sweep?asOf=`.
- `Pub.DocumentRetired` → every open exception of that document closes as `document_retired` (BR-22; redelivery changes nothing).
- Published: `Exc.Submitted`, `Exc.Approved`, `Exc.Rejected`, `Exc.Expiring`, `Exc.Expired`, `Exc.Closed`, `Exc.Revoked`,
  `Exc.RenewalRequested`.

## Permissions

| Key | Who (seed) | What |
|---|---|---|
| `exc.request` | every staff template | request, see own requests and their detail |
| `exc.approve` | author, approver, compliance | decide assigned tasks |
| `exc.view` | policy admin, compliance, auditor | register, KPIs, matrix, export, any detail |
| `exc.manage` | policy admin, compliance | close any open exception |
| `exc.revoke` | compliance | revoke an approved exception |

Detail scope (SDC-05): the requester, the document owner, anyone on the route, and `exc.view` holders; everyone else gets 404.

## Import (SDC-24)

`exc.exceptions` importer: historic exceptions with their status, dates and approval evidence (`approver_evidence`), no workflow.
