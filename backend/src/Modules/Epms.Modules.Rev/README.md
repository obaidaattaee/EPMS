# Review and lifecycle (M13, schema `rev`)

This module keeps every published document current and governs its end of life:
- **Periodic review** (REV-01…04): a schedule per document (frequency from the document type, or an override), review cycles that open at the first reminder, reminders at the tenant's offsets, escalation to the department head, and the owner's outcome (No change, Minor update, Major revision, Retire);
- **Ownership transfer** when an owner leaves or moves (REV-06);
- **Retention** (REV-05, NFR-RET-01, BR-13, BR-16): superseded and retired versions are archived, archived versions are purged after the retention period, and nothing in scope of an active **legal hold** is purged.

SRS: REV-01…06, NOT-02, BR-13, BR-16, BR-24, NFR-RET-01. Contracts (doc 14): `IReviewQuery`, `IRetentionQuery`, the `Rev.*` events (see `Contracts/README.md`).

## Configuration (never hard-coded)

| Setting | Source |
|---|---|
| Review frequency | Document type `reviewMonths` (M02), or a per-document override |
| Reminder offsets and escalation day | M02 reminder rule `review` (`IReminderPolicy.ScheduleAsync("review", due)`) |
| Archive period | `rev.type_rule.archive_after_months` (default 24, `ReviewDefaults.ArchiveAfterMonths`) |
| Purge period | Document type `retentionYears` × 12 (0 = never purge) |
| Owner may override the frequency | `rev.type_rule.owner_override` (seed: policies no, other types yes) |

All other numbers live in `Domain/ReviewDefaults.cs`; a unit test fails on any literal 90/60/30/15 elsewhere in the domain and application code.

## Review cycle

- **Next date** = anchor + frequency in calendar months, clamped to the month end (31 Aug + 6 → 28 Feb; 29 Feb 2028 + 12 → 28 Feb 2029).
- **Stages**: `none` → `d{n}` (the n-day reminder went out) → `due` → `escalated`. A stage never goes backwards.
- **Sweep** (`rev.reminder-sweep` at :20, `rev.escalation-sweep` at :25, hourly per tenant): opens a cycle when the first milestone arrives, sends the latest milestone of each family once (older ones that were missed are skipped silently), and only from 08:00 in the tenant's time zone. Each send is a `reminder_log` row with the key `cycle:stage:recipient`, so a rerun or a crash mid-run never sends twice.
- **Escalation target**: the first head up the department chain who isn't the owner; if nobody, every holder of `review.record_any`.
- **Outcomes** (`POST /cycles/{id}/outcome`, needs an `Idempotency-Key`):
  - *No change*: completes the cycle and re-anchors to today;
  - *Minor* / *Major*: opens (or reuses) the next draft with that change class (`IRevisionStarter`); the cycle completes when `Pub.VersionPublished` arrives for that document;
  - *Retire*: notes required; starts M09's retirement (10-minute undo, BR-24 typed count over 500 people); the cycle completes on `Pub.DocumentRetired` for that retirement, and `undo-retire` reopens it at its previous stage.
  - A completed outcome can't be changed (database trigger, SDC-04).
- **Remind owners** (`review.remind`): up to 200 cycles, one notification per owner, at most once per owner per 24 hours.

## Who sees and does what (permissions only, SDC-23)

| Permission | Effect |
|---|---|
| `review.view:all` | Every schedule and cycle (Policy Admin, Compliance, Auditor) |
| `review.view:own_docs` | Documents the user owns (Author) |
| *(owner)* | The owner always sees and records their own documents' reviews |
| `review.record_any` | Record an outcome on any document |
| `review.remind` | Remind owners |
| `review.configure:all` / `:own_docs` | Change the frequency anywhere / on own documents where the type allows it (`review_override_not_allowed` otherwise) |
| `retention.legal_hold` | Place and release legal holds, run retention by hand (dry run) |
| `retention.view` | Read holds and the retention log |

Without any review scope on a document the API answers `404` (no existence leak). The Reviews menu item follows the mockup: shown to holders of `review.record_any` or `review.configure`.

## Ownership transfer

- **Leaver**: `Iam.UserDeactivated` with status `deactivated` (a suspension is not a leaver). Each document they own goes to the head of their unit, or up the chain.
- **Mover**: `Iam.UserUpdated` with `orgUnit`. Documents of their new unit stay with them; others go to the head of the document's department.
- No active head → the transfer is `failed`, Policy Admins get `review.owner_unresolved`, and the daily watchdog (`rev.ownership-watchdog`, 06:40) retries and re-alerts once a day.
- Each move is audited (`lib.document.owner_changed` with the reason) and both people are notified (`review.owner_assigned`, `review.owner_released`).

## Retention and legal holds

- **Run** (`rev.retention`, hourly, acts at 02:00 tenant time): candidates are superseded, retired and archived versions. Archive when the archive period has passed since the version ended; purge when the purge period has passed since it was archived.
- **Purge** keeps a tombstone: the version row, its label and content hash stay (`purged_at` set); the content variants, attachments and their files go. Approvals, attestations and the audit trail are never touched.
- **Holds** match by document, document type, department or the whole tenant. A purge that a hold covers is logged as `skipped_hold` with the hold ids. Placing and releasing are audited; release needs a reason of at least 10 characters. "Items preserved" counts every unpurged version in scope.
- `POST /reviews/retention/run?dryRun=true` previews the same actions without changing anything.

## API (`/api/v1/reviews`)

| Method | Path | Notes |
|---|---|---|
| GET | `/` | `due_within`, `overdue`, `date`, `owner` (all-scope only), `department`, `q`, `cursor`, `limit`; overdue first |
| GET | `/kpis` | due in 30 / 90, overdue (+ 7-day delta), on-time rate and monthly trend, the tenant's offsets |
| GET | `/calendar` | `from`, `to`: count per day |
| GET | `/documents/{id}` | schedule, open cycle, history, what the caller can do |
| PUT | `/documents/{id}/schedule` | `frequencyMonths` 1–120, `reason` |
| POST | `/cycles/{id}/outcome` | `outcome`, `notes`, `retireEffectiveDate`, `massConfirm` |
| POST | `/cycles/{id}/undo-retire` | within M09's undo window |
| POST | `/remind` | `cycleIds` (≤ 200) → `202` with sent / already reminded / skipped |
| GET, POST | `/legal-holds` | list with KPIs; place |
| POST | `/legal-holds/{id}/release` | `reason` ≥ 10 |
| GET | `/retention/actions` | the retention log |
| POST | `/retention/run?dryRun=` | dry run for `retention.legal_hold`; a real run only in Development |
| POST | `/dev/sweep?cycle=&days=`, `/dev/watchdog` | Development only (demo and load) |
