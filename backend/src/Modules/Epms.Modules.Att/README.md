# Attestation & campaigns (M10, schema `att`)

This module turns a publication that requires acknowledgment into one request per person, and keeps the evidence:
- assignment on publish, on audience changes and for new joiners;
- the read-proof and quiz gate, enforced on the server;
- the immutable acknowledgment record, retained 7+ years;
- decline with a reason, with an optional HR disciplinary link;
- reminders and escalations (BR-07) by an hourly sweep;
- manager team view and bulk reminders;
- campaigns (several documents, one audience, one due date, live funnel);
- evidence exports (PDF through Gotenberg, CSV with BOM) and offline records with scanned proof.

SRS: ATT-01…12, BR-03, BR-07, BR-16, BR-21, PRT-07. Contracts (doc 14): `IAttestationReader`, `IAttestationEvidence`; it consumes `IQuizGate` (M11), `IAudienceResolver` and `IPublicationReader` (M09).

## Model

- **Request** (`attestation`). One row per person × document version, with `status` (assigned → in_progress → completed | declined | overdue | cancelled), `source` (publication, campaign, joiner, periodic, offline), `due_at` (23:59 tenant time), `campaign_id`.
  - A partial unique index allows one open request per user × version, so a redelivered event creates nothing.
  - On completion the row stores the language read, the exact statement text and its SHA-256, IP, user agent, quiz score, `late` and `retain_until` (+7 years).
  - The `attestation_immutable` trigger refuses updates and deletes of completed or declined rows for the application role.
- **Read progress** (`read_progress`). Max scroll %, active seconds and opened attachments. Heartbeats are capped at 20 s each, and at the wall-clock time since the previous beat. A heartbeat (`POST /att/{id}/progress`) answers only status, progress, missing gates and opened attachments (`ProgressResult`); the panel merges it. It reads the publication's attestation settings with one indexed query, so it stays cheap with thousands of readers (p95 106 ms at 400 beats/s).
- **Reminder log** (`reminder_log`). One row per (request, kind, sequence): the key that makes the sweep idempotent.
- **Campaign** (`campaign`, `campaign_item`). Fixed (one due date) or rolling (N days after joining). Launch attaches the existing open requests for those documents and creates the rest.
- **Statement templates** (`statement_template`). Per document type and language, with `{title}`, `{version}` and `{date}` placeholders.
- **Disciplinary** (`disciplinary_setting`, `disciplinary_case`). Off by default. Per document type: a threshold in overdue days, and a channel of notification or HMAC-signed webhook with retries.

## Flows

- `Pub.VersionPublished` → `AssignmentService.OnPublishedAsync`. A **major** version cancels open requests of older versions (`superseded_by_major`) and creates new ones. A **minor** version moves open requests to the new version and keeps their due date. Completed people are not asked again.
- `Pub.AudienceMembershipChanged` adds requests for joiners and movers and cancels them for people removed. `Iam.UserDeactivated` cancels with `user_left`. `Pub.DocumentRetired` cancels with `document_retired`.
- `Iam.UserProvisioned` assigns the dynamic publications the person matches, plus the rolling campaigns, due in 14 days by default.
- Sweep (`att.sweep`, hourly per tenant):
  - marks requests overdue;
  - computes each request's milestones from the attestation reminder policy (−3 and 0 days, repeats every 3 days until the first escalation, line manager at +7, department head at +14);
  - moves Friday and Saturday sends to the next working day;
  - sends the milestones that are due and not logged;
  - opens disciplinary cases past the threshold.
- Acknowledge is refused with:
  - `read_proof_not_met` (with `missing`);
  - `quiz_not_passed`;
  - `statement_changed` (hash mismatch);
  - `agreement_required`;
  - 409 `attestation_closed`, `document_retired` or `version_superseded`.

## Permissions

| Permission | Allows |
|---|---|
| `att.attest` | Own requests |
| `att.view_status` | Scope `own` is your own record; `team` is your reporting line (direct and indirect; others answer 404); `all` is org-wide reports |
| `att.manage_campaigns` | Campaigns and offline records |
| `evidence.export` | Org-wide exports |
| `config.documents` | Disciplinary settings |

## Development hooks (Development only)

- `POST /api/v1/att/{id}/dev/quiz-pass`: records a quiz pass until M11 ships the real quiz.
- `POST /api/v1/att/dev/sweep?attestation=&days=`: shifts one request back by N days and runs the sweep now.
