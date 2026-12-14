# Vio contracts (M16 · Violation reporting)

What other modules may use from `Epms.Modules.Vio.Contracts`. The module holds the most sensitive data in EPMS, so the contracts are deliberately
narrow: **counts, ids and statuses only — never report text, messages, notes, evidence or reporter identity.** Case content is reachable only
through the module's own endpoints, by the case team, and every read is audited.

## Permissions (`VioPermissions`)

| Key | Who (role templates) | Opens |
|---|---|---|
| `vio.report` | every role except auditor and tenant admin | Report a concern, My Requests › Reported concerns |
| `vio.manage_cases` | investigator (`asg`) | The Cases screens — but only the cases the person is on the team of (RLS). A mis-granted key shows nothing. |
| `vio.assign_cases` | investigator | Add or remove case-team members |
| `vio.configure` | investigator; `config.org` also opens it | Speak-up settings (categories, intake team, anonymity, ITSM fields). Never case content. |

## `IViolationStats` (for M17 · Analytics, RP-09 and the dashboard)

- `ByCategoryAsync`, `ByDocumentAsync`: counts per bucket; any bucket under k = 3 is merged into `other` so a number can't point at a person.
- `ByMonthAsync`: cases opened per month, every month of the period (a bare total isn't bucketed, D-M16-6).
- `OutcomeRatesAsync`: closed, substantiated, not substantiated and the rate.
- Reads run in the module's system scope (aggregates only). The consumer guards its own endpoint (`rpt.view`), as `GET /violations/stats` does.

## `ICaseExportService` (for M20 · ITSM, VIO-05)

- `AvailableFields` lists what a tenant may send; the settings screen stores the chosen subset (`ref`, `category`, `status`, `severity`,
  `opened_at` by default; `document` and `description` only if the tenant ticks them).
- `BuildPayloadAsync(caseId)` returns only the chosen fields, for a case the caller is on the team of, and audits `case.exported`. The reporter
  is never part of the payload. Until M20 registers a connector, `POST /violations/cases/{ref}/export-itsm` answers `422 itsm_not_configured`.

## `IMyReportsQuery` (for M12 · My Requests)

Named reports of a user with key, staff reference, category, document and status. Anonymous reports are **never** listed, not even to the
person who filed them: nothing links them to anyone.

## Integration events (outbox)

| Event | Payload | Notes |
|---|---|---|
| `Vio.CaseCreated` | case id, category id, document id | No text, no reporter |
| `Vio.CaseStatusChanged` | case id, from, to | |
| `Vio.CaseClosed` | case id, outcome (`closed_sub`/`closed_unsub`), document id | M17 trends, M13 review triggers |
| `Vio.ReporterMessage` | case id | No text |

## Notifications

`violation.received` (intake team), `violation.assigned` (a person added to a case team), `violation.reporter_message` (case team) and
`violation.status_changed` (a **named** reporter only) carry the staff reference or the key hint and a link — never content. Anonymous reporters
get no notification: there is no one to send it to; they follow up with their key.

## What is not offered, on purpose

- No search indexer and no search source (architecture test `Violations_are_never_indexed_for_search`); the AI assistant (M22) can't retrieve cases.
- No query by reporter, and no way to turn a key or an anonymous case into a person.
