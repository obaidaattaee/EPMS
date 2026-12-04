# M13 · Review and Lifecycle

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase C (Engagement) · Depends on: M00, M01, M02, M03, M07, M08, M09 · Blocks: M17 (review dashboards), M18 (review data in evidence packs), M23.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

This module keeps every published document **current**. It schedules periodic reviews, reminds and escalates owners, records the review outcome, moves ownership when people leave, and runs the retention lifecycle (archive → purge, legal hold).

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline: module anatomy, kernel services, tenancy/RLS, API conventions, **SDC-01…22** |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/DESIGN.md` | Visual language: tokens, chips, tables, option cards, calendar heatmap colours |
| `docs/00-SRS.md` §4.11 (REV-01..06), §4.9 PUB-05, §6.3 (version state machine), §7 BR-08, BR-10, BR-12, BR-13, BR-16, §9 NFR-RET-01, §10 permission matrix | Requirements this module implements |
| `docs/13-implementation-roadmap.md` (M13 card) | Scope and exit criteria |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts you consume (jobs, calendar, audit, outbox, notifier) |
| `mockup/app/reviews.html`, `mockup/app/documents.html`, `mockup/app/legal-holds.html` | Screens to port |
| `mockup/js/app.js` (`PERMS`, `ui.kpis`, `days`, `dueLabel`), `mockup/js/shell.js` (`NAV`: `reviews` for author + policy_admin) | Permission model and helpers |
| `mockup/data/mock.js` (`documents[].nextReview`, `owner`, `unit`) | Seed data |

**All system design constraints SDC-01 … SDC-22 apply.** The most relevant here are SDC-05 (server-side scope filtering), SDC-07 (idempotent reminder jobs), SDC-08 (tenant calendar and time zone), SDC-03 (audit in the same transaction), SDC-04 (immutability) and SDC-20 (mass actions over 500 users).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Make sure no document silently goes stale:
- Every document gets a **review frequency** and a computed **next review date**.
- Owners get reminders at **90, 60 and 30 days before** the date and **on** it. They are **escalated to the department head 15 days after** it is overdue.
- From a reminder link, the owner records an **outcome**: No change (resets the date), Minor update (opens a light-workflow draft), Major revision (full approval + re-attestation), or Retire.
- Policy admins and owners see a **review calendar** and an **overdue view** with bulk actions.
- When an owner **leaves or moves**, ownership goes to the department head within 5 working days.
- Per document type, versions are **archived and later purged** by retention rules, unless a **legal hold** applies.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| REV-01 | Review frequency per document (12/24/36 months or custom), defaulted from the document type (M02). `next_review_date = effective_date + frequency`, recomputed on publish of a new version and on a "No change" outcome. |
| REV-02, BR-08 | Reminders at 90, 60 and 30 days before and on the review date. Escalation to the department head at **15 days overdue**. All offsets are tenant-configurable (M02 reminder rules), in the tenant's time zone and working calendar. |
| REV-03 | Outcomes: No change / Minor update / Major revision / Retire, recordable from the reminder deep link and from the Reviews screen. Notes are mandatory for Retire. |
| REV-04 | Review calendar (12-month day heatmap) and the "Reviews by due date" list with bulk "Remind owners". Overdue filter/flag on the Documents list. |
| REV-05, NFR-RET-01 | Retention per document type: **archive** Retired/Superseded versions after `archive_after` and **purge** after `purge_after`. Legal hold suspends purging. Attestation, approval and audit records are never purged before 7 years (BR-16). |
| REV-06, BR-12 | On an HR leaver/mover event for an owner, ownership transfers to the owner's department head within 5 working days. Both parties are notified, and open review tasks are reassigned. |
| BR-10 | Retired documents stay searchable for authorised users with a Retired label and can't be acknowledged. M13 triggers retirement; M09 owns the retire mechanics and the undo. |
| BR-13 | Documents can't be deleted after first approval, only retired or archived. M13 enforces this for its purge job: purge acts only on archived versions past retention, never on drafts or the published version. |
| "Overdue" flag (LIB-04) | Derived flag, not a status. M13 exposes `is_review_overdue` for lists and dashboards. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Document type defaults (review frequency, retention periods), reminder offsets UI | **M02** (`reminders.html`, `doc-types.html`). M13 reads them through M02's `IDocumentTypeCatalogue` and `IReminderPolicy`. |
| Creating the draft for Minor/Major outcomes, change class, approval routing | **M05** (versions) + **M08** (workflow). M13 calls their contracts. |
| Retire / withdraw mechanics, 10-minute undo toast, superseding | **M09** (PUB-05). M13's Retire outcome delegates to `IPublishing.Retire`. |
| Re-attestation on a major version | **M10** (reacts to `Pub.VersionPublished` with change class `major`) |
| Notification channels and templates | **M07**. M13 raises `INotifier` events only. |
| HR sync connectors that emit leaver/mover events | **M20** (M02 has manual edits, which also emit events) |
| Review dashboards RP-02 (Analytics › Reviews section), Dashboard "Needs attention" table | **M17** (consumes M13 read contracts) |
| Documents list as a whole (columns, filters, delete draft) | **M03**. M13 adds the overdue filter and next-review column data only. |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `IJobScheduler`, `ICalendar`, `IClock`, `IAuditWriter`, `IOutbox`, `INotifier`, `IPermissionService`, `IFeatureFlags` | M00 | Sweeps, working days, audit, events, notifications, scope |
| `IDocumentTypeCatalogue.Get(typeId)` → `reviewFrequencyMonths`, `archiveAfterMonths`, `purgeAfterMonths`, `minorOutcomeWorkflowId` | M02 | Defaults |
| `IReminderPolicy.Get("review")` → offsets `[90,60,30,0]`, escalation `+15 days`, chain | M02 | Configurable reminders (ADM-07) |
| `IOrgDirectory.GetDepartmentHead(orgUnitId)`, `GetManager(userId)` | M02 | Escalation and ownership transfer targets |
| `Iam.UserDeactivated`, `Adm.OrgMembershipChanged` (and the same events from M20 HR sync) | M02 / M20 | Trigger REV-06 |
| `IDocumentCatalogue.GetDocument(id)` (owner, department, status, effective date, type, classification) | M03 | Document facts |
| `IVersionCommands.StartRevision(documentId, changeClass, reason)` → draft id | M05 | Minor/Major outcomes |
| `IPublishing.Retire(documentId, reason, effectiveDate)` | M09 | Retire outcome |
| `Pub.VersionPublished { documentId, versionId, effectiveDate, changeClass }` | M09 | Recompute the next review date and close the open review cycle |
| `Pub.DocumentRetired` | M09 | Cancel open review cycles |

**Exposes**
| Contract / event | Kind | Used by |
|---|---|---|
| `IReviewQuery.GetSchedule(documentId)` → `{ frequency, nextReviewDate, stage, isOverdue, daysOverdue }` | Contract | M03 (documents list column), M12 (My Tasks "Review" items), M17, M18 |
| `IReviewQuery.ListDue(filter)` (scope-aware) | Contract | M12, M17 |
| `IRetentionService.IsUnderLegalHold(documentId)` | Contract | M18 (evidence), M19 (tenant purge) |
| `Rev.ReviewDue { documentId, cycleId, stage: d90/d60/d30/d0 }` | Integration event | M07 (notify), M12 (task feed) |
| `Rev.ReviewEscalated { documentId, cycleId, toUserId }` | Integration event | M07 |
| `Rev.ReviewCompleted { documentId, cycleId, outcome, nextReviewDate }` | Integration event | M17, M12 |
| `Rev.OwnershipTransferred { documentIds[], fromUserId, toUserId, reason }` | Integration event | M03 (owner field), M07, M12 |
| `Rev.VersionArchived`, `Rev.VersionPurged` | Integration events | M03 (search index), M18 |

## 5. Domain model (schema `rev`)

| Table | Key columns | Rules |
|---|---|---|
| `review_schedule` | `tenant_id`, `document_id pk`, `frequency_months int`, `frequency_source` (`type_default`/`override`), `anchor_date date` (effective date of the current published version), `next_review_date date`, `updated_at` | One row per document. Created on the first publish. `next_review_date = anchor_date + frequency_months`, computed in the tenant time zone. An override requires `review.configure` (Policy Admin or the owner, per type rule). |
| `review_cycle` | `id`, `tenant_id`, `document_id`, `due_date`, `status` (`open`/`completed`/`cancelled`), `stage` (`none`/`d90`/`d60`/`d30`/`due`/`escalated`), `owner_id_at_open`, `escalated_to`, `opened_at`, `completed_at`, `outcome` (`no_change`/`minor`/`major`/`retire`), `notes`, `decided_by`, `revision_version_id` (nullable) | One **open** cycle per document at a time. Opened by the sweep at the first reminder offset (90 days). The stage only moves forward. `outcome` and `decided_*` are immutable once completed (SDC-04). |
| `reminder_log` | `cycle_id`, `stage`, `sent_at`, `recipient_id`, `idempotency_key` unique (`cycle_id:stage:recipient`) | Guarantees each reminder is sent once (SDC-07) |
| `ownership_transfer` | `id`, `tenant_id`, `document_id`, `from_user`, `to_user`, `reason` (`leaver`/`mover`/`manual`), `due_by date` (event + 5 working days), `status` (`pending`/`done`/`failed`), `executed_at`, `error` | The transfer runs immediately, and `due_by` is monitored. A failure (no department head) alerts the Policy Admin. |
| `retention_policy_snapshot` | `document_type_id`, `archive_after_months`, `purge_after_months`, `effective_from` | Copied from M02 when it changes, so purges are explainable later |
| `legal_hold` | `id`, `tenant_id`, `scope_type` (`document`/`document_type`/`org_unit`/`tenant`), `scope_ref`, `reason`, `placed_by`, `placed_at`, `released_by`, `released_at` | While any active hold matches, purge is skipped and logged. Placing or releasing a hold is audited (`legal_hold.placed`/`legal_hold.released`). |
| `retention_action` | `id`, `version_id`, `document_id`, `action` (`archive`/`purge`/`skipped_hold`), `at`, `job_run_id` | Evidence of what the retention job did |

**State machine (review cycle):**
`open(none) → d90 → d60 → d30 → due → escalated`. Any stage can go to `completed` (outcome recorded) or `cancelled` (document retired or superseded by a publish).

**Business rules**
- **BR-08:** reminders at 90/60/30 days and on the date. Escalation at **15 days overdue** to the department head. Offsets come from M02 and are never hard-coded (SDC-08). Dates are computed in **calendar days** for reminders. Escalation uses **calendar days** too, unless the tenant sets "working days" in M02.
- **No change:** set `anchor_date = today` (tenant TZ), recompute `next_review_date`, close the cycle, and emit `Rev.ReviewCompleted`. No new version is created.
- **Minor update / Major revision:** call `IVersionCommands.StartRevision(changeClass)`. The cycle stays `open` and links `revision_version_id`. It completes automatically on `Pub.VersionPublished` for that document, which also re-anchors the date. If the revision is abandoned, the cycle keeps escalating.
- **Retire:** requires notes (the reason). Call M09 `Retire`, which handles the 10-minute undo and BR-24 mass confirmation if over 500 attesting users. The cycle completes when `Pub.DocumentRetired` arrives. If undone, the cycle reopens at its previous stage.
- **BR-12 / REV-06:** on `Iam.UserDeactivated` or `Adm.OrgMembershipChanged` where the user owns documents, transfer every owned, non-archived document to the **head of the user's (old) department**. If the user *is* the department head, use the parent unit's head. Done within 5 working days (`due_by`), in practice immediately. Notify both parties, record `ownership_transfer` and audit.
- **Retention (REV-05):** a nightly per-tenant job archives `retired`/`superseded` versions older than `archive_after_months` (status → `archived`, via the M05 contract), then purges archived versions older than `purge_after_months`, **unless under legal hold**. Purge deletes content and files (via `IFileService.Delete`) but keeps a tombstone row with id, code, version number, hashes and dates. **Never** purge attestations, approvals or audit before 7 years (BR-16). Those belong to other modules and are excluded by design.

## 6. API

All endpoints are under `/api/v1/reviews` and follow doc 12 §3.4.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /reviews?due_within=120&overdue=true&owner=&department=&cursor=` | `review.view` (scope: Policy Admin = all, Owner = own docs, Compliance/Auditor = read all) | "Reviews by due date" list. Sorted overdue first, then by date. Each row includes `stage`. |
| `GET /reviews/kpis` | `review.view` | `{ due30, due90, overdue, onTimeRate12m, onTimeTrend[] }`, scope-aware |
| `GET /reviews/calendar?from=&to=` | `review.view` | `[{ date, count, overdueCount }]` for the 12-month heatmap |
| `GET /reviews/documents/{documentId}` | `review.view` + doc visibility | Schedule, open cycle and history of outcomes |
| `PUT /reviews/documents/{documentId}/schedule` | `review.configure` | Override the frequency `{ frequencyMonths, reason }`. Audited. |
| `POST /reviews/cycles/{cycleId}/outcome` | owner of the document **or** `review.record_any` (Policy Admin) | Body `{ outcome, notes, retireEffectiveDate? }`. Idempotency key required. Returns the updated cycle (+ `revisionVersionId` / `undoToken`). |
| `POST /reviews/remind` | `review.remind` (Policy Admin) | Bulk reminder `{ cycleIds[] }` → `202`. Max 200 per call. Each recipient is reminded at most once per 24 h. |
| `GET /reviews/legal-holds` · `POST` · `POST /{id}/release` | `retention.legal_hold` (Compliance Officer, Tenant Admin per tenant config) | Manage legal holds. Placing or releasing requires a reason. |
| `GET /reviews/retention/actions?document=` | `retention.view` | What the retention job did, and why |

**Deep link for reminders (NTF-05):** `/reviews?cycle={cycleId}&modal=outcome` opens the outcome modal directly after login.

**Events published:** see §4 Exposes. **Consumed:** `Pub.VersionPublished`, `Pub.DocumentRetired`, `Pub.RetireUndone`, `Iam.UserDeactivated`, `Adm.OrgMembershipChanged`, `Adm.DocumentTypeChanged` (refresh the retention snapshot and default frequency for documents with `frequency_source = type_default`).

**Jobs (all per-tenant fan-out, idempotent, tenant TZ):**
| Job | Schedule | Work |
|---|---|---|
| `rev.reminder-sweep` | hourly, acts once per tenant-local day after 08:00 | Open cycles at d90. Advance stages. Emit `Rev.ReviewDue` per stage, once per `reminder_log` key. |
| `rev.escalation-sweep` | hourly, same gating | Cycles with `due_date + 15d ≤ today` and not escalated → `Rev.ReviewEscalated` to the department head |
| `rev.ownership-watchdog` | daily | `ownership_transfer` rows past `due_by` and not done → alert the Policy Admin |
| `rev.retention` | nightly 02:00 tenant time | Archive and purge, honouring legal holds. Writes `retention_action`. |

## 7. Screens

### 7.1 Reviews: route `/reviews`
**Mockup:** `mockup/app/reviews.html`. **Nav:** Authoring & Publishing › Reviews (`calendar-clock` icon). Visible to **author** and **policy_admin** (mockup `NAV`). Compliance and auditor can open it read-only by URL if granted `review.view`.

| Region | Content |
|---|---|
| Page header | Title "Reviews". Subtitle "Keep every document current — reminders at 90, 60 and 30 days" (the numbers come from the tenant's reminder rules). |
| KPI row (`KpiTile` ×4) | **Due in 30 days** (amber, `calendar-clock`) · **Due in 90 days** (sky, `calendar-range`) · **Overdue reviews** (red, `flag`, trend "+1" marked bad) · **Reviewed on time (12 mo)** (green, `circle-check`, % with an 11-point sparkline) |
| Calendar card | Icon tile violet `calendar-range`, title "Review calendar — next 12 months", subtitle "Each square is a day; darker means more reviews due". A legend on the end side: Less ▢▢▢▢ More, plus a red square "Overdue". A **GitHub-style calendar heatmap**: 53 columns (weeks) × 7 rows (Mon-first, labels M/W/F/S), with month labels above. Cell colours: none = `surface-3`; 1 = `#C1CCD6`; 2 = `#00A35C`; 3+ = `#00684A`; past days with an unfinished review = `danger`. Tooltip: date + count. Clicking a cell with reviews filters the list below to that date (the mockup stores `sel`; implement it as the `?date=` search param). Horizontally scrollable on small screens. In RTL, weeks run right to left. |
| List card | Icon tile navy `list-todo`. Title "Reviews by due date · {n}". Subtitle "Overdue first, then the next 120 days". Toolbar: search (title/ID), **Remind owners** secondary button (`bell-ring`, Policy Admin only, bulk on the selected or all overdue rows; confirm if more than 50 recipients). Table columns: **Document** (title bold + ID mono) · **Owner** (avatar + name, md+) · **Department** (lg+) · **Next review** (date label, red + flag icon if overdue, amber if under 30 days, with the absolute date below) · **Reminder stage** chip (md+): `Escalated to dept. head` red / `30-day reminder sent` amber / `60-day reminder sent` sky / `90-day reminder sent` slate / `Not started` grey · **action**: green primary pill **Record outcome**, only if the user is the owner or holds `review.record_any`. |
| Outcome modal (`?modal=outcome&cycle=`) | Title "Review outcome", sub "{ID} · {title}". Four **option cards** in a 2×2 grid, each with an icon tile: **No change** (green `check`, "Resets the next review date") · **Minor update** (sky `pen-line`, "Opens a draft with the light workflow") · **Major revision** (violet `git-branch`, "Full approval and re-attestation") · **Retire** (red `archive-x`, "Withdraw the document with a reason"). A **Notes** textarea (required, with asterisk, when Retire is selected). Placeholder "e.g. Still accurate; references checked". Footer: Cancel (ghost) and Save (primary, or **danger** when Retire is selected). |
| After save | No change → toast "Review recorded — next review in {n} months". Minor/Major → toast + "Open draft" action linking to `/documents/{id}/edit`. Retire → info toast "Document retired. Undo available for 10 minutes." with an **Undo** action (calls M09 undo). |

**States:** loading = KPI skeletons + calendar skeleton + 8-row table skeleton. Empty = "No reviews due in the next 120 days" with the `done` illustration. Error = `ScreenState error` with retry. Forbidden = `ScreenState forbidden`.
**Role variations:** an author sees only their own documents (plus, as in the mockup, documents of their unit if they hold a unit-scoped grant). Policy Admin sees all. Read-only roles see no Record or Remind buttons.
**EN/AR:** day/month labels from `Intl` in the UI language. The optional Hijri secondary date in tooltips follows the tenant calendar setting (ADM-11). Numbers use tabular figures.

### 7.2 Documents list additions: route `/documents` (owned by M03)
**Mockup:** `mockup/app/documents.html`. M13 provides data for:
- the **Next review** column: date, red flag + `flag` icon when overdue, amber bold when under 45 days, `—` when none
- an **"Overdue review" quick filter** (`?overdue=review`), added to the filter panel as a checkbox
- the Dashboard "Needs attention" rows with issue "Review overdue" (rendered by M17)

### 7.3 Document page panel (owned by M03; M13 supplies a component)
`<ReviewSummary documentId>` shows frequency, next review date, current stage chip and the last outcome (who/when/notes). Owners and Policy Admins see a "Record outcome" button. Policy Admins also see "Change frequency" (a modal with months select 6/12/24/36/custom and a reason).

### 7.4 Legal holds: route `/compliance/legal-holds`
**Mockup:** `mockup/app/legal-holds.html`. Port it 1:1:
- **Table:** Scope (chip + name), Reason, Placed by/at, Status (Active green / Released grey), Release button.
- **"Place hold" modal:** scope type radio-cards (Document / Document type / Department / Whole tenant), scope picker, reason (required), and a warning callout: "Purging is suspended for everything in scope until released."
- **Visibility:** Compliance Officer, plus Tenant Admin if the tenant allows it.
- **Nav:** under Compliance, after "Evidence packs", behind permission `retention.legal_hold`.
- Flag this screen for **design review** (see the gaps).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M13-US-01 | As a **policy owner**, I want each of my documents to have a review frequency and next review date so that I know when it must be revisited. | REV-01 |
| M13-US-02 | As a **policy owner**, I want reminders 90, 60 and 30 days before and on the review date so that I can plan the review. | REV-02, BR-08 |
| M13-US-03 | As a **department head**, I want to be alerted when a review in my department is 15 days overdue so that I can intervene. | REV-02, BR-08 |
| M13-US-04 | As a **policy owner**, I want to record the review outcome straight from the reminder link so that a "no change" review takes seconds. | REV-03, NTF-05 |
| M13-US-05 | As a **policy owner**, I want "Minor update" and "Major revision" to open the right draft and workflow so that the change follows the rules. | REV-03, VER-01, BR-03 |
| M13-US-06 | As a **policy owner**, I want to retire a document as a review outcome, with a reason, so that obsolete content leaves circulation. | REV-03, PUB-05 |
| M13-US-07 | As a **policy administrator**, I want a review calendar and an overdue list across departments with bulk reminders so that I can manage the whole programme. | REV-04 |
| M13-US-08 | As a **policy administrator**, I want ownership to move to the department head when an owner leaves or moves so that no document is orphaned. | REV-06, BR-12 |
| M13-US-09 | As a **compliance officer**, I want versions archived and purged by retention rules so that we keep only what we must. | REV-05, NFR-RET-01 |
| M13-US-10 | As a **compliance officer**, I want to place a legal hold so that nothing in scope is purged during litigation or investigation. | REV-05, NFR-RET-01 |
| M13-US-11 | As an **auditor**, I want to see each document's review history and every retention action so that I can verify the review programme works. | REV-04, AUD-04 |

## 9. Acceptance criteria

**M13-US-01: schedule**
- **Given** document type "Policy" defaults to 12 months, **when** POL-IT-0012 v4.0 is published with effective date 2026-12-10, **then** `next_review_date = 2027-12-10` and `frequency_source = type_default`.
- **Given** the Policy Admin overrides the frequency to 24 months with a reason, **then** the date recomputes to 2028-12-10, and an audit event `review.schedule_changed` holds before/after.
- **Given** the document type default later changes to 36 months, **then** documents with `type_default` recompute and overridden ones don't.
- **Negative:** a user without the review-schedule permission (e.g. holding only the Employee template) calling `PUT …/schedule` gets `403`. An Owner overriding a type whose rule forbids owner overrides gets `403` with `code: review_override_not_allowed`.

**M13-US-02: reminders**
- **Given** tenant time zone `Asia/Riyadh` and a review due 2027-03-01, **when** the sweep runs on 2026-12-01 at 08:00 Riyadh time, **then** a cycle opens at stage `d90` and exactly one `Rev.ReviewDue{stage:d90}` is emitted to the owner.
- **Given** the sweep runs again the same day, or the worker restarts mid-run, **then** no duplicate reminder is sent (`reminder_log` unique key).
- **Given** the tenant changed the offsets to `[60, 14, 0]` in M02, **then** the next cycles use the new offsets.
- **And** the reminder email (rendered by M07) contains only the title (if permitted), ID and due date, plus a deep link. It contains no document body (SDC-13).

**M13-US-03: escalation**
- **Given** a cycle due 2026-11-15 with no outcome, **when** the sweep runs on 2026-11-30, **then** stage = `escalated`, `escalated_to` = the head of the owner's department, and `Rev.ReviewEscalated` is emitted once.
- **Given** the owner **is** the department head, **then** escalation goes to the parent unit's head. If there's none, it goes to all Policy Admins.
- **And** the list shows the chip "Escalated to dept. head" in red.

**M13-US-04: record outcome from the link**
- **Given** I'm the owner and open `/reviews?cycle=C1&modal=outcome` from the email, **when** I select **No change** and save, **then** the cycle completes, `next_review_date` = today + frequency, a toast confirms, and audit `review.outcome_recorded {outcome:no_change}` is written in the same transaction.
- **Given** I submit the same request twice with one `Idempotency-Key`, **then** only one outcome is stored.
- **Negative:** a different owner's cycle returns `403`. A completed cycle returns `409 cycle_already_completed`. Retire without notes returns `400` with a field error on `notes` (EN and AR message).

**M13-US-05: minor and major**
- **Given** outcome **Minor update**, **then** M05 creates a draft with change class `minor`, the cycle stays open with `revision_version_id`, and I'm offered "Open draft".
- **Given** that draft is later published, **then** `Pub.VersionPublished` completes the cycle (outcome `minor`) and re-anchors the next review on the new effective date.
- **Given** outcome **Major revision**, **then** the draft has change class `major`, so publishing it triggers re-attestation in M10 (verified by an integration test with M10's handler stub).

**M13-US-06: retire**
- **Given** outcome **Retire** with notes "Replaced by POL-IT-0020", **then** M09 `Retire` is called, the cycle completes on `Pub.DocumentRetired`, and the info toast with **Undo** shows for 10 minutes.
- **Given** I press Undo within 10 minutes, **then** the document returns to Published and the cycle reopens at its previous stage.
- **Given** the document has more than 500 attesting users, **then** the BR-24 confirmation dialog with affected counts appears before retiring (SDC-20).
- **And** after retirement the document is still searchable for authorised users with a "Retired" chip and no Acknowledge button (BR-10, verified with M03/M10).

**M13-US-07: calendar and overdue list**
- **Given** the seed tenant, **then** the KPI tiles show counts that equal the API `/reviews/kpis` and match the list filters (a test checks that the sums agree).
- **Given** I click a heatmap cell with 2 reviews, **then** the list filters to those 2 rows and the URL holds `?date=YYYY-MM-DD`.
- **Given** my review permission has scope Own (e.g. via the Owner/Author template), **then** I see only documents I own. The API enforces this, and a crafted `owner=` param for someone else returns my rows only (SDC-05).
- **Given** I select 3 overdue rows and press **Remind owners**, **then** `202` is returned, each owner gets one reminder, and pressing again within 24 h sends none, with toast "Already reminded today".
- **RTL:** in Arabic the heatmap's first week is on the right, month labels are Arabic, the table is mirrored, and the date column stays readable.
- **Accessibility:** heatmap cells are buttons with `aria-label="{date}: {n} reviews due"`, and arrow-key navigation moves between days.

**M13-US-08: ownership transfer**
- **Given** owner u13 (Finance) owns 4 documents, **when** `Iam.UserDeactivated{u13}` arrives, **then** all 4 transfer to the Finance department head within the same job run. `ownership_transfer` rows are `done`, both users are notified, and audit `document.owner_changed` is written per document.
- **Given** the department has no head, **then** the transfer is `failed` and Policy Admins get an alert. The watchdog re-alerts daily until it's resolved.
- **Given** u13 had an open review cycle, **then** the new owner receives the next reminder.

**M13-US-09: retention**
- **Given** type "Procedure" with `archive_after = 24` and `purge_after = 84` months, **when** the nightly job runs, **then** retired/superseded versions older than 24 months become `archived` and archived versions older than 84 months are purged, leaving a tombstone. `retention_action` rows are written, along with audit events.
- **Negative:** the job never touches drafts or the current published version, and never deletes attestation, approval or audit records (an integration test asserts row counts in those schemas are unchanged).

**M13-US-10: legal hold**
- **Given** a hold on document type "Policy", **when** the retention job runs, **then** no Policy versions are purged, and `retention_action` logs `skipped_hold`.
- **Given** the hold is released, **then** the next run purges the eligible versions.
- **Negative:** a user without `retention.legal_hold` (e.g. holding only the Employee or Owner/Author template) calling `POST /legal-holds` gets `403`. Releasing without a reason gets `400`.

**M13-US-11: history for auditors**
- **Given** I'm an Auditor, **then** `GET /reviews/documents/{id}` returns the full outcome history read-only. Mutating endpoints return `403`, and the UI hides Record and Remind.

## 10. Expected result (demo script)
1. Log in as **Reem (Policy Admin)** → Authoring & Publishing › **Reviews**. The KPIs show due-in-30, due-in-90, overdue and on-time %. The calendar shows a year of review dots with past-due days in red.
2. Click a dark heatmap day. The list filters to that date.
3. Select the overdue rows and click **Remind owners**: toast "Reminders sent". Click again: "Already reminded today".
4. Fast-forward the dev clock (`/dev/clock`, dev-only kernel tool) by 15 days. Run the escalation sweep, and the row chip turns red: "Escalated to dept. head".
5. Log in as **Noura (Owner)** and open the reminder email link from Mailpit (local SMTP in Compose). The outcome modal opens. Choose **No change** and save. The next review moves 12 months out.
6. On another document choose **Major revision**. The draft opens in the editor with change class Major.
7. On a third choose **Retire** with a reason. The info toast with Undo appears; press Undo and the document is back.
8. As Tenant Admin, mark u13 as left in Organization. u13's documents now show the Finance head as owner, and both received notifications.
9. As **Compliance**, place a legal hold on the "Policy" type. Run `rev.retention`: the retention log shows `skipped_hold` for Policy versions and `purge` for an old Procedure version.

## 11. Seed data
- Use `mockup/data/mock.js` `documents[]`: `nextReview`, `owner`, `unit`, `type`, `status`. Create `review_schedule` rows from each `nextReview`, and back-compute `anchor_date` from the type default.
- Make sure the seed has: 2 overdue reviews (one over 15 days, so escalated), 3 due within 30 days, 4 due within 90 days, and the 14 extra future dates used by the mockup heatmap (`2027-01-15` … `2027-11-11`).
- 12 months of completed cycles for the "Reviewed on time" KPI: 88% on time, with a rising sparkline (70 → 88).
- One retired document older than its archive period, one archived version older than its purge period, and one legal hold (released) in history.
- The Finance department head is set, so the ownership-transfer demo works.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Next-date computation across month ends and leap years (e.g. 2027-02-29 doesn't exist → 2027-02-28); stage progression; escalation target resolution (owner is head, no head); outcome validation; retention eligibility with holds of every scope type |
| Integration (Testcontainers) | Reminder sweep idempotency (run twice, crash mid-run); tenant time-zone gating (Riyadh vs UTC boundary at 21:00 UTC); outcome → M05 draft (contract stub) → `Pub.VersionPublished` completes the cycle; retire + undo via the M09 stub; leaver transfer; retention never touches `att`, `wf` or `kernel.audit_event` row counts; cross-tenant sweep on all `/reviews` endpoints (inherited M00 test) |
| Permission matrix | For each of the 10 roles: list visibility, record outcome, remind, override frequency, legal hold. Allowed **and** denied. |
| E2E (Playwright) | Owner records No change from the deep link; Policy Admin bulk-reminds; heatmap filter; Retire with undo; all in EN and AR, light and dark; 375 px layout (calendar scrolls, table collapses columns) |
| Accessibility | axe on `/reviews` and the outcome modal; keyboard navigation of the heatmap and option cards |
| Load | Reminder sweep for 500 tenants × 5,000 documents finishes under 10 minutes; `/reviews` list p95 < 500 ms |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] Reminder offsets, escalation days and retention periods come only from M02 config (a grep test finds no literal 90/60/30/15 in M13 domain code outside defaults/tests)
- [ ] `IReviewQuery` and the events are documented in `Contracts/README.md` and consumed by M03/M12/M17 stubs without referencing M13 internals
- [ ] The outcome modal and Reviews page match `mockup/app/reviews.html` in the DESIGN.md style (product owner sign-off), EN/AR × light/dark
- [ ] The legal-holds screen matches `mockup/app/legal-holds.html` (product owner sign-off)
- [ ] The retention job dry-run mode (`?dryRun=true`, admin only) produces the same `retention_action` preview without changing data
