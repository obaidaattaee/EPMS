# M10 · Attestation and Campaigns

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase C (Engagement) · Depends on: M00, M01, M02, M03, M05, M06, M07, M09 · Blocks: M11, M12, M17, M18, M20, M21.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

**Attestation is the proof that a person read and accepted a specific version of a document.** It's the main evidence auditors ask for, so it must be precise, immutable and kept for 7+ years. This module creates attestation requests when M09 publishes, enforces read-proof and quiz gates, records the acknowledgment with full context, chases people with reminders and escalations, groups documents into **campaigns**, and gives managers their team view.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Baseline and **SDC-01…22**, especially SDC-04 (immutability), SDC-07, SDC-08 (tenant calendar), SDC-05 (scope filters: Own/Team), SDC-20. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md`, `prompts/M07-notifications.md`, `prompts/M09-publishing-and-distribution.md` | Kernel, notifications, and the publication settings and events you consume. |
| `docs/00-SRS.md` §4.10 (ATT-01..13), LOC-07, UC-06, §6.2 "Attestation", §6.4 attestation state machine, BR-03, BR-06, BR-07, BR-16, BR-18, BR-21, §10 rows "Attest", "View attestation status", "Manage campaigns", "Export evidence packs" | Requirements. |
| `docs/DESIGN.md` | Tokens and components. |
| `mockup/app/document.html` (acknowledge side panel, quiz/ack/decline modals), `mockup/app/acknowledgments.html`, `mockup/app/campaigns.html`, `mockup/app/campaign.html`, `mockup/app/team.html` | Screens to port. |
| `mockup/data/mock.js` → `myAttest`, `myHistory`, `campaigns`, `deptAttest`, `users` | Seed shapes. |

**All system design constraints SDC-01 … SDC-22 apply.**

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. **Assignment.** Create attestation records for every audience member on `Pub.VersionPublished` (when attestation is required):
   - 25,000 rows within 5 minutes (NFR-PER-04)
   - keep them in sync on `Pub.AudienceMembershipChanged`
   - auto-assign new joiners with an onboarding due date (default 14 days, ATT-08)
   - re-request on each **major** version (ATT-09, BR-03), or per the publication's frequency (once / periodic)
2. **Gate.** Enforce read-proof conditions server-side (scroll to end, minimum reading time, open each attachment) and the quiz pass (via M11) before the Acknowledge action is accepted (ATT-03, ATT-04).
3. **Record.** Store user, version, language read, timestamp, IP, user agent, the exact statement text shown, and the quiz result. Immutable, retained 7+ years (ATT-02, LOC-07, BR-16).
4. **Decline.** The user declines with a mandatory reason, and the owner and compliance are notified (ATT-05).
5. **Chase.** Reminders per BR-07, escalating to the line manager at 7 days overdue and the department head at 14 days (ATT-06). Managers see their team and remind in bulk (ATT-11).
6. **Campaigns.** Group several documents for an audience with one due date and live progress: funnel, daily trend, by department, non-completers (ATT-07).
7. **Evidence and edge cases:**
   - My acknowledgments with history and personal evidence PDF (PRT-07)
   - evidence export by document, version, campaign, org unit or user in PDF/CSV (ATT-10)
   - offline attestation with uploaded proof (ATT-12)
   - optional HR disciplinary link (ATT-13)

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| ATT-01 | Attestation required with due date and frequency: once, each major version, periodic (every N months). Settings come from the M09 publication. |
| ATT-02, LOC-07 | Record user, version, language, timestamp, IP, device/user agent, statement text, quiz result |
| ATT-03 | Read-proof conditions enforced (client UX + server validation of proof events) |
| ATT-04, BR-21 | Quiz gate: acknowledgment accepted only after a pass **on that version** (quiz engine in M11) |
| ATT-05 | Decline with mandatory reason → notify owner + compliance |
| ATT-06, BR-07 | Reminders 3 days before due, on due date, then every 3 days. Escalate to line manager at 7 days overdue and department head at 14. |
| ATT-07 | Campaigns: multiple documents, one audience, one due date, progress tracking. Rolling campaigns for new joiners. |
| ATT-08 | New joiners auto-assigned applicable documents with an onboarding due date (default 14 days) |
| ATT-09, BR-03 | Major version publish creates new requests. Minor doesn't (unless frequency rule says so). |
| ATT-10 | Evidence export by document, version, campaign, org unit, user in PDF and CSV |
| ATT-11 | Managers view team status and send reminders in bulk |
| ATT-12 | Offline attestation (e.g. signed paper) with uploaded evidence, flagged offline |
| ATT-13 | Optional HR disciplinary link: overdue threshold or decline → notification/webhook/HR case. Off by default, per document type. |
| BR-06 | Default due date = 14 days after publication/assignment |
| BR-16 | Completed attestations immutable, retained ≥ 7 years, overriding document retention |
| BR-18 | Leaver: open attestations cancelled (kept in history) |
| §6.4 | State machine Assigned → InProgress → Completed / Declined / Overdue → Completed late / Cancelled |
| PRT-07 | My Acknowledgments list + personal evidence download |
| Import (generic framework) | Offline attestations (ATT-12) can be bulk-imported from Excel/CSV (user email, document code, version, language, date, evidence reference) via an `IImporter` (`att.offline`), flagged as offline like single records. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Quiz builder, question bank, attempts, scoring | M11 (M10 calls `IQuizGate`) |
| Document reading page layout, My Tasks home, ask-owner | M12 (M10 provides the acknowledge panel component and APIs) |
| Audience resolution, publication settings | M09 |
| Signed audit evidence packs bundling multiple record types | M18 (M10 provides the attestation slice) |
| Org-wide attestation dashboards (RP-03) | M17 (M10 exposes read models) |
| HR system connector for ATT-13 cases | M20 (M10 raises the event + optional webhook) |
| Mobile attest UI | M21 |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService` (scopes Own / Team / Aud), `IAuditWriter`, `IOutbox`, `IJobScheduler`, `ICalendar`, `IFileService`, `IFeatureFlags` | M00 | Core, offline evidence upload |
| `IUserDirectory` (manager chain, department head, status, preferred language), `IOrgDirectory` | M01/M02 | Escalation targets, team scope, breakdown by department |
| `IDocumentTypeCatalogue` (attestation statement template EN/AR, ATT-13 settings, mandatory attestation) | M02 | Statement text, disciplinary link |
| `IDocumentCatalogue`, `IVersionQueries` (number, change class, attachments list, word count) | M03/M05 | Read-proof parameters, version data |
| `ITranslationStatus` | M06 | Which languages are readable |
| `IPublicationReader`, `IAudienceResolver` | M09 | Settings + membership |
| `Pub.VersionPublished`, `Pub.AudienceMembershipChanged`, `Pub.DocumentRetired`, `Pub.VersionSuperseded` | M09 | Create / cancel requests |
| `IQuizGate.HasPassed(userId, versionId)` + `Trn.QuizPassed` / `Trn.QuizFailedFinal` | M11 | ATT-04 |
| `INotifier`, `IDeepLinkBuilder` | M07 | Reminders, escalations, decline notices |
| `Iam.UserDeactivated`, `Adm.OrgMembershipChanged` | M01/M20 | BR-18 cancellation |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `IImporter` implementation `att.offline` | Extension point (M00) | M02 Import center |
| `IAttestationReader` (my open/completed, status per user × version, team rollups, campaign rollups) | Contracts | M12 (My Tasks + document panel), M17, M18, M21 |
| `<AcknowledgePanel documentId versionId />` React component + `useAttestation()` hook in `apps/web/src/modules/attestation` | Frontend export | M12 document page, M21 mobile |
| `Att.Assigned`, `Att.Opened`, `Att.ReadProofMet`, `Att.Completed`, `Att.Declined`, `Att.Overdue`, `Att.Escalated`, `Att.Cancelled`, `Att.OfflineRecorded`, `Att.DisciplinaryThresholdReached` | Integration events | M07, M12, M17, M18, M20 (webhooks `attestation.completed` / `.overdue`, HR case) |
| Evidence export service `IAttestationEvidence.Export(scope, format)` | Contracts | M18 evidence packs |

## 5. Domain model (schema `att`)

| Table | Key columns | Rules |
|---|---|---|
| `attestation` | `id`, `tenant_id`, `user_id`, `document_id`, `version_id`, `publication_id`, `campaign_id?`, `status` (`assigned` / `in_progress` / `completed` / `declined` / `overdue` / `cancelled`), `assigned_at`, `due_at`, `source` (`publication` / `joiner` / `periodic` / `campaign` / `offline`), `opened_at`, `read_proof_met_at`, `completed_at`, `language`, `ip inet`, `user_agent`, `statement_text`, `statement_hash`, `quiz_score`, `quiz_attempt_id`, `offline bool`, `offline_evidence_file_id`, `offline_recorded_by`, `decline_reason`, `cancel_reason`, `escalation_level int`, `reminders_sent int` | Unique open request per (`user_id`, `version_id`). **Immutable after `completed` / `declined`** (DB trigger, SDC-04). Never hard-deleted. Retention ≥ 7 years regardless of document retention (BR-16). `overdue` is derived by job but stored for querying. The SRS calls it a state in §6.4. |
| `read_progress` | `attestation_id`, `max_scroll_pct`, `active_seconds`, `attachments_opened uuid[]`, `last_heartbeat_at` | Updated by heartbeats every 15 s from the reading page (rate-limited). `active_seconds` only counts while the tab is visible and focused. |
| `campaign` | `id`, `tenant_id`, `name_en`, `name_ar`, `status` (`draft` / `active` / `completed` / `cancelled`), `kind` (`fixed` / `rolling`), `audience_rule_id` (M09 rule format), `starts_on`, `due_on` (null for rolling), `created_by` | Rolling = onboarding campaign: due = assignment + N days. |
| `campaign_item` | `campaign_id`, `document_id` | Only Published documents that require attestation |
| `reminder_log` | `attestation_id`, `kind` (`before_due` / `due` / `overdue_repeat` / `esc_manager` / `esc_head` / `manual` / `bulk`), `sent_at`, `sent_by?` | Idempotency for SLA jobs (`att:{id}:{kind}:{n}`) |
| `disciplinary_case` | `id`, `tenant_id`, `attestation_id`, `trigger` (`overdue_threshold` / `declined`), `channel` (`notification` / `webhook` / `hr_integration`), `status`, `created_at` | ATT-13. Only when enabled for the document type. |

### Rules
- **Create on publish:** for `attestationRequired` publications, insert `assigned` rows for all members in COPY batches of 1,000. `due_at` = assignment + `due_days` (calendar days, ending 23:59 tenant TZ). An existing open request for an **older version** of the same document is `cancelled` with reason `superseded_by_major`. For **minor** versions an open request is moved to the new version (keeping `assigned_at`), and no new request is created for completed users (BR-03).
- **Frequency:**
  - `once`: completed users are never re-asked for the same document.
  - `each_major`: re-ask on major.
  - `every_n_months`: the periodic job creates a new request N months after the last completion.
- **Joiner (ATT-08):** on `Pub.AudienceMembershipChanged.added` with reason `joiner`, assign with `due_at` = now + onboarding days (tenant setting, default 14). The same applies to active rolling campaigns.
- **Gate check on acknowledge:**
  - `read_proof` conditions from the publication are met per `read_progress`: scroll ≥ 98% of the clause list, `active_seconds ≥ min_reading_seconds`, all attachment ids opened. The server is authoritative.
  - If `quiz_required`, `IQuizGate.HasPassed(user, version)` must be true (BR-21).
  - The document isn't retired, and the version is the current published version.
- **Record:** statement text = doc-type template rendered with title + version, in the language read. Store the text **and** its SHA-256. IP from the trusted proxy header. Raw user agent.
- **Reminder / escalation job** (daily per tenant at 08:00 tenant time, working days only for sends; dates are calendar):
  - `due −3d` → reminder
  - `due` → reminder
  - every 3 days after due → reminder
  - `+7d overdue` → escalate to line manager (notification to the manager listing the person + document)
  - `+14d` → department head
  All idempotent per `reminder_log`.
- **ATT-13:** if enabled for the type, when `overdue ≥ threshold days` or `declined`, create a `disciplinary_case`, raise `Att.DisciplinaryThresholdReached` and send through the configured channel.
- **Cancellation (BR-18):**
  - On `Iam.UserDeactivated`, open requests become `cancelled` with reason `user_left` and are kept.
  - On `Pub.DocumentRetired`, open requests become `cancelled` with reason `document_retired`.
  - On removal from the audience (mover), the request is `cancelled` with reason `left_audience`.
- **Scope (SDC-05):** Employee = own. Manager = reporting line (direct + indirect via `IUserDirectory`). Owner = own documents. Policy Admin / Compliance / Auditor = all. Every query applies the scope filter in SQL.

## 6. API

| Method & path | Permission / scope | Purpose |
|---|---|---|
| `GET /api/v1/att/mine?status=open\|history&cursor=` | own | Pending (with due label, status) and history (version, language, acknowledged at, quiz) |
| `GET /api/v1/att/mine/summary` | own | Completion %, counts completed / pending / overdue, per-month histogram (12 months) |
| `GET /api/v1/att/mine/evidence.pdf` | own | Personal evidence PDF (PRT-07), branded, EN/AR per UI language |
| `GET /api/v1/att/documents/{docId}/my` | own | My open request for the document + read-proof requirements + progress + quiz status → drives the panel |
| `POST /api/v1/att/{id}/open` | own | Assigned → InProgress, `opened_at` |
| `POST /api/v1/att/{id}/progress` `{ scrollPct, activeSecondsDelta, attachmentOpened? }` | own, rate-limited 1/10 s | Heartbeat |
| `POST /api/v1/att/{id}/acknowledge` `{ language, statementHash, agree: true }` + `Idempotency-Key` | own | Validates the gates → `422 read_proof_not_met { missing[] }`, `422 quiz_not_passed`, `409 document_retired`, `409 version_superseded` → Completed |
| `POST /api/v1/att/{id}/decline` `{ reason }` | own | Reason required (≥ 10 chars) → Declined + notify |
| `GET /api/v1/att/team?cursor=&q=` | `team` (Manager) | Members: name, title, progress %, open, overdue, last active. KPIs. Completion by document. |
| `POST /api/v1/att/team/remind` `{ userIds[] \| allOpen: true, note? }` | `team` | Bulk reminder (ATT-11). Note ≤ 500 chars. |
| `GET/POST /api/v1/att/campaigns` | `campaigns` (Policy Admin, Compliance) | List (KPIs + cards + table) / create (`nameEn*`, `nameAr`, `documentIds*`, `audience*`, `dueOn*` or rolling days) |
| `GET /api/v1/att/campaigns/{id}` | `campaigns`, Auditor | Hero data, funnel (assigned / opened / read fully / acknowledged), daily series, by department, non-completers |
| `POST /api/v1/att/campaigns/{id}/remind` / `…/escalate` | `campaigns` | Remind non-completers / escalate to managers |
| `POST /api/v1/att/offline` `{ userId, versionId, language, signedOn, evidenceFileId, note }` | `campaigns` or Policy Admin | ATT-12. The evidence file must be `clean` (M00 file service). |
| `GET /api/v1/att/export?scope=document\|version\|campaign\|org_unit\|user&id=&format=pdf\|csv` | `evidence` (Policy Admin, Compliance, Auditor) or own (user scope) | ATT-10. Async job for > 5,000 rows → download link. |
| `POST /api/v1/att/{id}/remind` | owner of doc, Policy Admin, Compliance, manager of user | Single reminder |

**Events published:** see §4 Exposes. **Events consumed:** `Pub.VersionPublished`, `Pub.AudienceMembershipChanged`, `Pub.DocumentRetired`, `Pub.VersionSuperseded`, `Trn.QuizPassed`, `Iam.UserDeactivated`, `Adm.OrgMembershipChanged`.
**Notifications raised (M07):** `attestation.assigned`, `attestation.reminder`, `attestation.overdue_escalation` (to manager / head), `attestation.declined` (to owner + compliance), `campaign.launched`.

## 7. Screens

### 7.1 Acknowledge panel: component used on the document page (`/documents/:id`)
**Mockup:** `mockup/app/document.html`, aside "Acknowledge this policy" + modals `quiz`, `ack`, `decline`. Shown when the user has an open request **and** the document is Published.
- Card header: green-dark tile `shield-check`, title "Acknowledge this policy", subtitle due label + date toned by due ("Due in 3 d · 6 Dec 2026", or red flag when overdue).
- Three progress rows, each with an icon that turns into a green check when met, a label, a value and a bar. Only the conditions enabled in the publication are shown.
  1. **Read to the end**: % (from scroll of the clause list).
  2. **Minimum reading time**: `m:ss / m:ss`. Counts only while the page is visible.
  3. **Open each attachment**: `opened / total`. Opening happens on the Attachments tab, where each row shows an "Opened" / "Not opened" chip.
- Quiz row (surface-2): violet `list-checks` icon, "Short quiz · pass mark 80%", chip "Passed" (green) / "Pending" (grey). Shown only if the quiz is required.
- Primary large full-width button: **Take the quiz** (when the quiz is required and not passed) or **I acknowledge**. Disabled until read-proof is met, with the hint "Complete the reading steps above to continue."
- Ghost danger sm **Decline to acknowledge**.
- **No "demo skip" link.** That was mockup-only.

**Quiz modal (lg):** rendered by M11 (`<QuizRunner>`). On pass it opens the ack modal automatically.

**Acknowledge modal:**
- green tile `badge-check`, title "Acknowledge this policy", subtitle "`POL-IT-0012 · v3.1` · English" (language being read)
- statement box (surface-2), with text from the doc-type template in the reading language, e.g. "I confirm that I have read and understood the Acceptable Use Policy (version 3.1) and agree to comply with it. I understand that violations may lead to disciplinary action."
- two info tiles: Quiz score (e.g. 100%, hidden if no quiz) and "Recorded with: time, IP, device"
- checkbox "I have read the statement above and agree."
- footer: Cancel / success **I acknowledge** (disabled until checked)
- On success: toast "Acknowledgment recorded". The panel is replaced by the done card (done illustration, "Acknowledged — thank you!", "Your acknowledgment is recorded with version, language, time and device.", secondary link **My Acknowledgments**).

**Decline modal:** red tile, "Decline to acknowledge", subtitle "The owner and Compliance will be notified". Reason (required) with placeholder "e.g. Clause 3.4 conflicts with tools my team needs" and help "Be specific so the owner can respond." Danger **Decline** → toast "Declined — the owner has been notified".

**Language:** the panel records the **content language** currently shown (English / العربية toggle in the document header). If the user switches language mid-read, the reading time and scroll are tracked per attestation, not per language. The language recorded is the one active at acknowledge time.

### 7.2 My Acknowledgments: `/acknowledgments`
**Mockup:** `mockup/app/acknowledgments.html`. Nav: Me › My Acknowledgments (all except Auditor, Tenant Admin).
- Header: title + subtitle "Your personal record of acknowledged documents — downloadable as evidence". Primary **Download my evidence (PDF)** (`file-badge`).
- Left card (320 px):
  - ring 170 px with completion % and caption "completed"
  - 3 tiles: Completed (green), Pending (amber), Overdue (red)
  - bar chart "Acknowledgments per month" (12 months, green bars, no y axis)
- Right card: underline tabs **Pending (n)** / **History (n)** (`?section=`), toolbar search.
  - **Pending** columns: Document (title + id), Version (hidden < md), Due (toned label), Status chip (overdue / assigned / in progress), primary sm **Read & acknowledge** → document page.
  - **History** columns: Document, Version, Language tag (English / العربية, hidden < md), Acknowledged (date + time), Quiz chip "100%" or "—" (hidden < md), actions: download single evidence (`file-down`), open (`external-link`). Offline records show an "Offline" tag.
- States: skeleton 6 rows, empty per tab ("Nothing pending — you're up to date"), error.

### 7.3 Campaigns list: `/campaigns`
**Mockup:** `mockup/app/campaigns.html`. Nav: Authoring & Publishing › Campaigns (Policy Admin, Compliance).
- Subtitle "Group documents for an audience with one due date — and watch completion live".
- **KPI row:** Active campaigns; Acknowledged (active) with trend + sparkline; Average completion % with bar; Overdue people with trend.
- **Active campaign cards** (grid 1/2/3):
  - ring 96 px coloured by % (≥ 85 green, ≥ 70 amber, else red)
  - name; meta "{d} documents · {n} people"
  - due label with `calendar-clock`, or "Rolling — new joiners"
  - mini stacked bar: acknowledged (success) / read (info) / opened (warning)
  The card links to the campaign page.
- **All campaigns** card: toolbar search + primary **New campaign**.
  - Columns: Name; Documents count (hidden < md); Audience (hidden < md); Due; Progress (bar + %); Status chip.
  - Actions: remind (`bell-ring`) → toast "Reminders sent"; export (`download`).
- **New campaign modal (lg):**
  - Name (English, required, LTR) + Name (Arabic, RTL)
  - Documents: multi-select combobox, **not** the native multi-select. Only Published + attestation-required documents.
  - Audience: rule picker reusing M09's audience builder in compact form, with the live count
  - Kind: Fixed due date (date) / Rolling (days after joining)
  - Footer: Cancel / primary **Launch campaign** → toast "Campaign launched". When the audience is > 500, the confirmation checkbox is required (BR-24).

### 7.4 Campaign detail: `/campaigns/:id`
**Mockup:** `mockup/app/campaign.html`.
- **Hero band** (`teal-deep`):
  - ring 150 px (bright green on translucent track) with % "acknowledged"
  - eyebrow "Campaign" (bright green), name 26 px, meta "{d} documents · {n} people · {start} → {due}"
  - document id tags (white/10%, LTR) linking to documents
  - actions: primary green **Remind non-completers**, outlined-on-dark **Export evidence**
- Row 1:
  - **Completion funnel** card: 4 stepped bars Assigned → Opened → Read fully → Acknowledged with "n · %", and the insight line ("Biggest drop: opened → read. Consider shorter summaries." computed from the largest drop).
  - **Daily acknowledgments** (span 2): bars per day + cumulative % line on a secondary axis (y1 at the inline end; mirror in RTL).
- Row 2:
  - **Completion by department**: per unit a stacked thick bar (completed / in progress / overdue) + completed % (top 8, sorted desc).
  - **Not yet completed**: table (Name + avatar, Department, Pending "2/4", Status chip overdue / in progress) + secondary sm **Escalate to managers** → confirm → toast "Escalated to line managers". Paginated.
- States: skeletons per card, empty funnel for a new campaign ("No activity yet"), error.

### 7.5 My team: `/team`
**Mockup:** `mockup/app/team.html`. Nav: Work › My Team (Manager only, `team`).
- Subtitle "Attestation status of the people who report to you". Primary **Remind selected** → modal.
- Row: ring card (team average %, caption "Average completion across {n} direct and indirect reports.") + 3 KPIs: Fully compliant members "x / n" with bar, Overdue acknowledgments with trend, Due this week.
- **Team members** card (span 2), subtitle "Only your reporting line is visible", toolbar search.
  - Columns: select checkbox (header = select all); Name (avatar, name, job title); Progress bar + % (hidden < md); Open items: red flag "{n} overdue", or amber chip "{n} open", or green chip "All done"; Last active "n days ago" (hidden < lg); row remind icon-button (disabled when nothing is open).
- **Completion by document** card: horizontal bar chart per document id (mono labels), coloured by threshold, with a tooltip showing the full title.
- **Remind modal:** amber tile, "Remind selected", subtitle "{n} people will get a reminder in their preferred language" (n = selected, or all with open items if none are selected). Personal note (optional, ≤ 500) with help "Added above the standard reminder text." Cancel / primary **Send reminders**.

### 7.6 Offline attestation: `/campaigns?modal=offline` and document admin menu
Not in the mockup. Modal "Record offline acknowledgment":
- user (search), document + version (defaults to current published), language, date signed
- evidence upload (PDF/image, scanned → must become clean before save)
- note
Saved records show the "Offline" tag everywhere and the uploader's name in evidence.

### 7.7 Disciplinary link settings
Not in the mockup. Section in M02's document-type settings, implemented by M10:
- switch "Send to HR when overdue or declined" (default off)
- threshold days (default 30)
- channel (Notification to HR group / Webhook URL / HR integration from M20)

**All screens:** EN/AR, light/dark, the four states, axe clean. Numbers in tabular figures. Rings and charts mirror in RTL.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M10-US-01 | As an **employee**, I want acknowledgment tasks created for me automatically when a document applies to me so that I know what I must read. | ATT-01, ATT-09 |
| M10-US-02 | As a **compliance programme**, we need proof that people actually read the document (scroll, time, attachments) before acknowledging. | ATT-03 |
| M10-US-03 | As a **Policy Admin**, I want acknowledgment allowed only after passing the quiz so that understanding is verified. | ATT-04, BR-21 |
| M10-US-04 | As an **auditor**, I need each acknowledgment stored with user, version, language, time, IP, device, statement and quiz score, and unchangeable, so that it stands as evidence. | ATT-02, LOC-07, BR-16 |
| M10-US-05 | As an **employee**, I want to decline with a reason so that the owner hears my concern instead of me silently not complying. | ATT-05 |
| M10-US-06 | As a **compliance officer**, I want automatic reminders and escalation to managers and department heads so that overdue items get resolved. | ATT-06, BR-07 |
| M10-US-07 | As a **Policy Admin**, I want to group documents into a campaign with one due date and live progress so that annual programmes are easy to run. | ATT-07 |
| M10-US-08 | As a **new joiner**, I want my required documents assigned on day one with a reasonable deadline so that I'm compliant from the start. | ATT-08 |
| M10-US-09 | As an **employee**, I want to be asked again only when a version changes materially so that I'm not re-asked for typo fixes. | ATT-09, BR-03 |
| M10-US-10 | As an **auditor**, I want to export attestation evidence by document, version, campaign, unit or user in PDF and CSV so that I can answer audit requests fast. | ATT-10 |
| M10-US-11 | As a **line manager**, I want to see my team's status and remind them in bulk so that my team stays compliant. | ATT-11 |
| M10-US-12 | As a **Policy Admin**, I want to record offline (paper) acknowledgments with evidence so that staff without system access are covered. | ATT-12 |
| M10-US-13 | As a **Tenant Admin**, I want an optional HR disciplinary link for chronic non-compliance so that HR can act per our policy. | ATT-13 |
| M10-US-14 | As an **employee**, I want my acknowledgment history and a personal evidence PDF so that I can prove my own compliance. | PRT-07 |
| M10-US-15 | As the **organisation**, we need leavers' and retired documents' open requests cancelled but kept so that metrics stay accurate. | BR-18, BR-10 |

## 9. Acceptance criteria

**M10-US-01: assignment**
- **Given** POL-IT-0012 v4.0 (major) published to 2,472 people with attestation required, **then** 2,472 `assigned` rows exist with `due_at` = publish date + 14 days at 23:59 Asia/Riyadh. Open v3.1 requests are cancelled with `superseded_by_major`. `attestation.assigned` is raised once per person.
- **Given** 25,000 members, **then** all rows exist within 5 minutes of `Pub.VersionPublished`.
- **Given** the event is delivered twice, **then** no duplicates (unique open request per user × version).

**M10-US-02: read-proof**
- **Given** scroll 60%, 3:00 required with 1:10 counted, and 1 of 2 attachments opened, **then** the button is disabled and shows the hint. **And** `POST /acknowledge` returns `422 read_proof_not_met` with `missing: ["scroll","time","attachments"]`, even if the client is tampered with.
- **Given** the tab is hidden, **then** `active_seconds` doesn't increase (heartbeat payload delta 0 while hidden).
- **Given** a publication without read-proof, **then** no progress rows show and acknowledge is allowed immediately.

**M10-US-03: quiz gate**
- **Given** quiz required and not passed, **then** the primary button reads "Take the quiz", and the acknowledge API returns `422 quiz_not_passed`.
- **Given** a pass on v3.1, **when** v4.0 is published, **then** a new quiz pass is required for v4.0 (BR-21).

**M10-US-04: record**
- **Given** Sara acknowledges in Arabic on Chrome from IP 10.1.2.3, **then** the record holds `language = ar`, `ip = 10.1.2.3`, the user agent, the **exact Arabic statement text** shown, its hash, the quiz score and `completed_at`.
- **Given** a superuser tries to change `completed_at`, **then** the DB trigger rejects it for the app role, and the audit chain flags tampering by others (M00).
- **Given** a document type retention of 3 years, **then** attestation rows are still present after year 3 (retention job skips them until year 7+, BR-16).

**M10-US-05: decline**
- **Given** an empty or 5-char reason, **then** `422 reason_required`. **Given** a valid reason, **then** the status is Declined, the owner and compliance get `attestation.declined`, and it appears in the M17 report.
- **Negative:** a user can't decline someone else's attestation (`404`).

**M10-US-06: reminders and escalation**
- **Given** `due_at` = 17 Dec, **then** reminders are sent 14 Dec, 17 Dec, 20 Dec, 23 Dec. Escalation goes to the line manager on 24 Dec (+7) and to the department head on 31 Dec (+14). Sends falling on Fri/Sat are sent on the next working day (Sunday).
- **Given** the job reruns the same day, **then** no duplicate sends (`reminder_log` idempotency).
- **Given** the user completes on 22 Dec, **then** no further reminders.

**M10-US-07: campaigns**
- **Given** I create "Annual Code of Conduct 2027" with 4 documents, everyone (2,480), due 31 Jan, **then** the confirm checkbox is required (> 500). On launch, the requests are linked to the campaign, existing open requests for those documents are attached, and the card shows 0%.
- **Given** campaign activity, **then** the funnel counts equal: assigned = rows; opened = `opened_at` not null; read fully = `read_proof_met_at` not null; acknowledged = completed. The daily chart sums to the acknowledged count.
- **Given** "Remind non-completers", **then** only people with open items in that campaign are reminded.
- **Negative:** an Employee or Approver opening `/campaigns` gets forbidden. Auditor gets read-only (no launch/remind buttons).

**M10-US-08: joiners**
- **Given** a new IT joiner on 1 Dec, **then** within 15 minutes they get requests for all dynamic publications they match, plus the rolling onboarding campaign, due 15 Dec (14 days).

**M10-US-09: minor vs major**
- **Given** v3.1 → v3.2 (minor), **then** completed users aren't re-asked, and open requests move to v3.2 keeping their due date.
- **Given** frequency `every_n_months = 12`, **then** 12 months after completion a new `periodic` request is created.

**M10-US-10: export**
- **Given** scope = campaign, format CSV, **then** the file has one row per (user, document) with user, employee no., unit, document id, version, language, status, assigned/due/completed timestamps, IP, quiz score and offline flag. Values are Arabic-safe UTF-8 with BOM for Excel.
- **Given** PDF, **then** it's branded, paginated, Arabic renders correctly (Gotenberg), and it includes the statement hash per row.
- **Negative:** a user whose `att.view_status` scope is Team (e.g. via the Line Manager template) can't export org-wide (`403`). A user with scope Own (e.g. via the Employee template) can only export their own.

**M10-US-11: team**
- **Given** Manager Hamad with 11 reports (direct + indirect), **then** only those 11 appear, and the API with another user id returns `404`.
- **Given** I select 3 people and send with a note, **then** 3 reminders are sent in each person's language with the note on top, logged as `bulk`.

**M10-US-12: offline**
- **Given** an offline record with an EICAR "scan", **then** save is blocked until the file is clean. With a clean PDF, the record is Completed, `offline = true`, and the evidence is linked and visible to auditors.

**M10-US-13: disciplinary**
- **Given** the feature is off (default), **then** nothing is sent. **Given** it's on with threshold 30 and webhook channel, **when** a request is 30 days overdue, **then** one `disciplinary_case` and one HMAC-signed webhook call are made (with retries).

**M10-US-14: my history**
- **Given** Sara's 7 completed and 5 pending, **then** the ring shows 58% (7/12). The tabs show counts. The evidence PDF lists the 7 with version, language, date and statement hash.

**M10-US-15: cancellation**
- **Given** a leaver with 3 open requests, **then** they become `cancelled (user_left)`, are excluded from completion % denominators, and remain in exports with that status.
- **Given** a retired document, **then** acknowledge returns `409 document_retired`.

## 10. Expected result (demo script)
1. As **Reem**, publish POL-IT-0012 v4.0 (M09) to everyone with read-proof + quiz. Requests are created, and Sara's bell shows a new item.
2. As **Sara (Employee)**, open the document. The panel shows 3 progress rows. Scroll to the end, wait for the reading time and open both attachments. "Take the quiz" enables. Pass it (M11). The Acknowledge modal shows the statement. Tick it and press **I acknowledge**. The done card shows.
3. Switch the content to **العربية** on another document and acknowledge. History shows the language "العربية".
4. Open **My Acknowledgments**: ring %, monthly bars, download the evidence PDF.
5. As **Hamad (Manager)**, open **My Team**, select 3 overdue members, and send reminders with a note.
6. As **Reem**, open **Campaigns**, then "Annual Code of Conduct 2026": hero ring, funnel, daily chart, departments, non-completers. Press **Escalate to managers**.
7. Advance the test clock 24 days on an overdue request. Mailpit shows reminder and escalation emails to the manager.
8. Arabic + dark mode check on all four screens.

## 11. Seed data
- `mock.js → myAttest` (Sara's 5 pending: POL-IT-0012 overdue, POL-HR-0003 in progress, POL-LG-0004, POL-PR-0002, STD-IS-0004) and `myHistory` (completed, with languages and quiz scores).
- Campaigns from `mock.js → campaigns` (Annual Code of Conduct 2026 at 50%, Security Awareness Q4 at 33%, rolling onboarding) with assigned / opened / read / ack counts and the daily series from the mockup.
- `deptAttest` for the by-department bars. Hamad's Finance team (from `users` with unit FIN) with the open/overdue pattern from `team.html`.
- Statement templates EN/AR per document type (Policy statement from the mockup).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | State machine transitions (§6.4); due date maths in tenant TZ; reminder schedule generation (BR-07) incl. weekend shifting; gate evaluation; minor-vs-major handling; frequency rules; scope filters (Own / Team / Aud) |
| Integration | Publish event → bulk create (idempotent); audience changes (joiner / mover / leaver); acknowledge with tampered client (server gates); quiz gate via M11 contract; immutability trigger; retention exemption; exports CSV/PDF (Arabic); offline with file scan; disciplinary webhook signing + retries; RLS sweep |
| E2E (Playwright) | Full read → quiz → acknowledge; decline; My Acknowledgments; campaign create (mass confirm) + detail; team bulk remind; EN/AR × light/dark at 1440 and 375 px; axe |
| Load (k6) | 25k assignment < 5 min; heartbeat endpoint at 5,000 concurrent readers (NFR-SCA-01) p95 < 200 ms; team page for a manager with 2,000 indirect reports < 1 s |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] Read-proof and quiz gates are enforced server-side, with a tamper test
- [ ] `<AcknowledgePanel>` exported for M12/M21 with Storybook-style entries on `/dev/design-kit`
- [ ] Evidence export formats documented (CSV columns, PDF layout) for M18 reuse
- [ ] Screens reviewed against `document.html` (panel + modals), `acknowledgments.html`, `campaigns.html`, `campaign.html`, `team.html` in EN/AR × light/dark
