# M09 · Publishing and Distribution

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase B (Document lifecycle) · Depends on: M00, M01, M02, M03, M05, M06, M07, M08 · Blocks: M10, M12, M13, M14, M15, M17, M20.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

Publishing is the moment an **Approved** version becomes the one people must follow. This module:
- takes an approved version live, now or on a scheduled effective date
- decides **who** it applies to through an audience rule engine with a live count
- keeps that audience **dynamic** as people join and move
- supersedes the previous version
- hands the **attestation settings** to M10
- retires or withdraws documents, with a 10-minute undo
- exposes assigned documents to external users and, optionally, to the public

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, **SDC-01…22**, especially SDC-20 (mass-action confirm), SDC-07, SDC-08, SDC-19 (perf budget), and §3.6 (bulk work in batches of 1,000). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md`, `prompts/M07-notifications.md`, `prompts/M08-workflow-and-approval.md` | Kernel, notifications, and the approval that precedes publishing. |
| `docs/00-SRS.md` §4.9 (PUB-01..07), UC-06, §6.2 "Publication", §6.3 version state machine, BR-01, BR-04, BR-10, BR-13, BR-14, BR-24, LOC-04, NFR-PER-04, §10 row "Publish, withdraw, retire" | Requirements. |
| `docs/DESIGN.md` | Tokens and components. |
| `mockup/app/publish.html` (wizard), `mockup/app/document.html` (Publish / Retire buttons, retire modal, retired banner), `mockup/app/reviews.html` (retire outcome + undo toast) | Screens to port. |
| `mockup/data/mock.js` → `documents`, `orgUnits`, `users`, `campaigns` | Seed shapes. |

**All system design constraints SDC-01 … SDC-22 apply.**

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Turn an Approved version into a Published one, safely and at scale:
1. **Publish wizard** (Timing → Audience → Attestation → Review & confirm), straight from the mockup.
2. **Audience rule engine:** include/exclude rules on org unit, role, job title, location, group, employment type, individuals or everyone, with a **live count** and department breakdown before publishing (PUB-02).
3. **Dynamic audiences:** re-evaluated on HR joiner/mover/leaver events, adding newly matching people automatically (PUB-03).
4. **Publish transaction:**
   - The version becomes **Published** and the previous published version becomes **Superseded** (BR-04).
   - A `Pub.VersionPublished` event carries the publication id, so M10 can create attestation tasks for 25,000 users in < 5 min and M07 can notify within 15 min (NFR-PER-04).
   - Silent publish is allowed only for minor versions (PUB-04).
5. **Scheduled publish** at the effective date and time in tenant time (PUB-01).
6. **Withdraw / Retire** with reason and effective date, a confirm step, and **undo for 10 minutes** (PUB-05). Retired documents stay searchable but can't be acknowledged (BR-10).
7. **External portal** access for external users with separate branding (PUB-06), and an optional **public URL / embeddable widget** (PUB-07, Could).

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| PUB-01 | Publish an Approved version now or on a scheduled effective date/time (tenant TZ) |
| PUB-02, BR-14, BR-24 | Audience builder with include/exclude rules and live count. Audience required when attestation is required. Confirmation step showing counts when > 500 people. |
| PUB-03 | Dynamic audience: joiners/movers who match are added, leavers are removed (M10 cancels their open attestations per BR-18) |
| PUB-04 | Notify the audience on publish by configured channels. **Silent publish only for minor versions.** |
| PUB-05, BR-10, BR-13 | Withdraw (Approved, not yet effective → back to Approved/Draft) and Retire (Published → Retired) with reason + effective date, a confirm step, and **10-minute undo**. Retired stays searchable, not acknowledgeable. |
| PUB-06 | External portal: external users see only documents assigned to them, under the tenant's "Partner Portal" branding |
| PUB-07 (Could) | Public URL / embeddable widget for documents flagged "approved for public release". No auth. Feature-flagged off by default. |
| BR-01 | Publish refused unless owner, classification, effective date, review date and a completed approval exist |
| BR-04 | One Published version per document **and language** at a time. Publishing supersedes. |
| LOC-04 | Translation rule per document type: block publish until all required translations are current, **or** allow master-only with a banner (rule from M02/M06) |
| §6.2 Publication | Stores the attestation settings chosen in the wizard: required, due days (default 14, BR-06), frequency (once / each major / every N months), read-proof settings, campaign link. M10 consumes them. |
| NFR-PER-04 | 25,000-user publish: attestation tasks within 5 min and notifications within 15 min (the fan-out events are designed here; M10 does the rows) |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Creating attestation records, reminders, campaigns UI | M10 |
| Quiz content | M11 (the wizard links to it) |
| Version state storage and transitions | M05 (`IVersionLifecycle`). M09 requests `Published`, `Superseded`, `Retired`. |
| Review outcomes UI ("Retire" chosen in the review outcome modal) | M13 (calls M09's retire command) |
| Search index visibility of Retired | M03 reacts to `Pub.DocumentRetired` |
| HR sync producing joiner/mover/leaver events | M20 (M02 for manual edits) |
| Retention archive/purge | M13 |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IJobScheduler`, `ICalendar`, `IFeatureFlags` | M00 | Core |
| `IUserDirectory.Query(filter)` (by org unit incl. descendants, role, job title, location, group, employment type, ids, status active), `IUserDirectory.Count(filter)` | M01 | Audience resolution and count |
| `IOrgDirectory` (unit tree, names), `IOrgDirectory` | M01/M02 | Rule values, breakdown by department |
| `IDocumentTypeCatalogue` (translation publish rule, default attestation settings, silent-minor allowed) | M02 | Defaults and rules |
| `IDocumentCatalogue` (owner, classification, review date, type, audience-required flag) | M03 | BR-01/BR-14 validation |
| `IVersionQueries` (status, change class, effective date), `IVersionLifecycle.MarkPublished` (also supersedes the previous version), `Withdraw`, `MarkRetired` | M05 | State changes. M09 then writes the `Pub.*` events it owns in the same transaction. |
| `ITranslationStatus.IsCurrent(versionId, lang)` | M06 | LOC-04 |
| `IApprovalReader.IsApproved(versionId)` | M08 | BR-01 |
| `INotifier`, `IDeepLinkBuilder` | M07 | `document.published`, `document.retired` |
| `Iam.UserProvisioned`, `Adm.OrgMembershipChanged`, `Iam.UserDeactivated`, `Adm.OrgUnitChanged` | M01/M02/M20 | Dynamic audience re-evaluation |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `IPublicationReader` (current publication for a document/language, settings, audience rule) | Contracts | M10, M11, M12, M13, M17, M21 |
| `IAudienceResolver.Resolve(ruleId)` / `.Contains(ruleId, userId)` / `.Count(rule)` | Contracts | M10 (assignment), M12 ("applicable to me"), M17 |
| `IPublishing.Retire(documentId, reason, effectiveDate, actor)` | Contracts | M13 (review outcome "Retire") |
| `Pub.VersionPublished { publicationId, documentId, versionId, language(s), changeClass, silent, attestationRequired }` | Integration event | M03 (index), M07, M10, M12, M15, M17, M20 (webhook `document.published`) |
| `Pub.VersionSuperseded`, `Pub.DocumentRetired`, `Pub.RetireUndone`, `Pub.DocumentWithdrawn`, `Pub.PublicationScheduled` | Integration events | M03, M10, M14 (BR-22 auto-close), M17, M20 |
| `Pub.AudienceMembershipChanged { publicationId, added[], removed[] }` | Integration event | M10 (assign/cancel attestations) |

## 5. Domain model (schema `pub`)

| Table | Key columns | Rules |
|---|---|---|
| `audience_rule` | `id`, `tenant_id`, `rules jsonb` (ordered list of `{mode: include\|exclude, attr: all\|org_unit\|role\|job_title\|location\|group\|employment_type\|user, values[], include_descendants}`), `dynamic bool`, `created_by`, `created_at` | Evaluation: union of includes minus union of excludes. Active users only. Restricted classification (BR-11) allows only `user` and `group` includes; other attributes are refused with `422 restricted_requires_explicit`. |
| `publication` | `id`, `tenant_id`, `document_id`, `version_id`, `languages text[]`, `status` (`scheduled` / `published` / `superseded` / `retired` / `withdrawn` / `cancelled`), `effective_at timestamptz`, `published_at`, `published_by`, `audience_rule_id`, `audience_count_at_publish`, `silent bool`, `attestation_required bool`, `attestation_due_days int` (default 14), `frequency` (`once` / `each_major` / `every_n_months`), `frequency_months`, `read_proof jsonb` (`scroll_to_end`, `min_reading_seconds`, `open_attachments`), `quiz_required bool`, `campaign_id?`, `master_only_banner bool`, `external_visible bool`, `public bool` | Unique partial index: one `published` row per (`document_id`, language), enforcing BR-04. Settings are immutable after publish. Changing them needs a new publication (re-publish) by the Policy Admin. |
| `audience_member` | `tenant_id`, `publication_id`, `user_id`, `added_at`, `removed_at`, `reason` (`initial` / `joiner` / `mover` / `leaver` / `rule_change`) | Snapshot + history for dynamic audiences. Indexed (`publication_id`, `user_id`). |
| `retirement` | `id`, `tenant_id`, `document_id`, `publication_id`, `kind` (`retire` / `withdraw`), `reason`, `effective_on`, `requested_by`, `requested_at`, `undo_until` (= requested_at + 10 min), `undone_at?`, `committed_at?` | The retire is committed by a job at `undo_until`. Until then it is **pending** and reversible. |
| `public_link` | `id`, `tenant_id`, `document_id`, `slug`, `enabled`, `created_by` | PUB-07 only, flag `pub.public` |

### Rules
- **Validation (BR-01, BR-14, LOC-04)** before the Review step:
  - version Approved (M08)
  - owner, classification, effective date and next review date present
  - if attestation is required, the audience is non-empty
  - translation rule satisfied, or master-only allowed (then `master_only_banner = true`)
  - silent only when `changeClass = minor`
  Failures return `422 { blockers[] }`.
- **Publish transaction:**
  1. Insert the publication.
  2. Resolve the audience into `audience_member` in **COPY batches of 1,000**.
  3. Request `Published` for the version and `Superseded` for the prior one.
  4. Write the outbox `Pub.VersionPublished` and `Pub.VersionSuperseded`.
  5. Write the audit event.
  For audiences over 5,000, step 2 runs as a resumable job, and the publication shows `materialising` progress. The event is emitted after materialisation completes.
- **Scheduled:** `status = scheduled`. A per-tenant job publishes at `effective_at` (idempotent key `pub:{id}:go`). Cancel is allowed before then.
- **Dynamic audience:** on `Iam.UserProvisioned`, `Adm.OrgMembershipChanged`, `Iam.UserDeactivated`, re-evaluate every `published` publication with `dynamic = true` for that user, insert or close the `audience_member` row, and emit `Pub.AudienceMembershipChanged`. Target: processed within 15 minutes of the HR event.
- **Retire (PUB-05):**
  1. Insert a `retirement` (pending) and immediately hide the document from new attestation assignment.
  2. Show the undo toast.
  3. At `undo_until`, a job commits: version → Retired, `Pub.DocumentRetired` (M10 cancels open attestations per BR-18-like rule, M14 auto-closes exceptions per BR-22, M03 relabels in search).
  4. **Undo** before commit deletes the pending state and emits `Pub.RetireUndone`.
  Effective date in the future: commit marks it `retire_scheduled`, and the state flips on that date.
- **Withdraw:** only for a `scheduled` publication or an Approved-not-yet-effective version. Returns to Approved (or Draft if the owner chooses "needs changes").
- **BR-13:** documents are never deleted after first approval. The retire/withdraw API is the only removal path.

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /api/v1/pub/documents/{docId}/publish-draft` | `publish` | Defaults for the wizard (doc type defaults, translation status, previous publication's audience if any) |
| `POST /api/v1/pub/audience/preview` `{ rules[], dynamic }` | `publish` | `{ total, perRule: [{index, delta}], byOrgUnit: [{unitId, name, count}] }`. Debounced from the UI, p95 < 800 ms at 25k users. |
| `POST /api/v1/pub/validate` `{ versionId, timing, audience, attestation, silent }` | `publish` | `200` or `422 { blockers[] }` |
| `POST /api/v1/pub/publications` `{ versionId, when: now\|scheduled, effectiveAt?, silent, languages, audience{rules,dynamic}, attestation{required,dueDays,frequency,frequencyMonths,readProof,quizRequired,campaignId}, massConfirm }` + `Idempotency-Key` | `publish` | Publish or schedule. `422 mass_confirmation_required` if > 500 and `massConfirm != count`. |
| `GET /api/v1/pub/publications/{id}` | `publish`, `doc.all`, Auditor | Status + materialisation progress + audience count |
| `POST /api/v1/pub/publications/{id}/cancel` | `publish` | Cancel a scheduled publication |
| `GET /api/v1/pub/publications/{id}/members?cursor=` | `publish`, `campaigns`, Auditor | Audience list (name, unit, added reason/date) |
| `POST /api/v1/pub/documents/{docId}/retire` `{ reason, effectiveOn }` | `retire` | Creates the pending retirement → `{ retirementId, undoUntil, affectedPeople }` |
| `POST /api/v1/pub/retirements/{id}/undo` | `retire` (same tenant) | Undo within 10 min, else `409 undo_window_closed` |
| `POST /api/v1/pub/documents/{docId}/withdraw` `{ reason, toStatus }` | `publish` | Withdraw an approved/scheduled version |
| `GET /api/v1/pub/external/documents` | role `external` | Documents assigned to me (external portal) |
| `GET /public/{tenant}/docs/{slug}` (+ `/embed.js`) | none, flag `pub.public` | PUB-07 public render (published version only, Public classification only) |

**Events published:** `Pub.VersionPublished`, `Pub.VersionSuperseded`, `Pub.PublicationScheduled`, `Pub.DocumentRetired`, `Pub.RetireUndone`, `Pub.DocumentWithdrawn`, `Pub.AudienceMembershipChanged`.
**Events consumed:** `Wf.InstanceApproved` (enables the Publish button and can notify the Policy Admin "ready to publish"), `Iam.UserProvisioned`, `Adm.OrgMembershipChanged`, `Iam.UserDeactivated`, `Adm.OrgUnitChanged`.
**Notifications raised:** `document.published` (to the audience unless silent; M07 dedups with attestation notices), `document.retired` (owner + Policy Admin + audience if configured).

## 7. Screens

### 7.1 Publish wizard: `/documents/:id/publish`
**Mockup:** `mockup/app/publish.html`. Entry: **Publish** primary button on the document page (visible when `can('publish')` and status = Approved). Max width 1200 px.

**Page header:** title "Publish document", subtitle "`PRC-IT-0014 · v1.2` · title" (id LTR), sky chip "Approved".

**Stepper** (4 steps, numbered circles, done = filled green-dark with ✓, connecting lines): **Timing**, **Audience**, **Attestation**, **Review & confirm**. Labels are hidden on small screens.

**Step 1: Timing**
- Two option cards (2 columns):
  - **Publish now** (`zap`, green): "Effective immediately; the previous version is superseded"
  - **Schedule** (`calendar-clock`, sky): "Publish automatically on the effective date"
  Selected = 2 px green border + mint.
- When Schedule is selected: Effective date (required) + Time (default 08:00), with help text "Asia/Riyadh (tenant time zone)" showing the tenant TZ name, plus a Hijri date hint when the tenant calendar shows both.
- Switch row **Publish silently**: "Only allowed for minor versions — no notifications". **Disabled with tooltip on major versions.**
- Translation status banner:
  - all current: success "All required translations are current (Arabic ✓)."
  - out of date with rule = block: danger banner + Next disabled
  - rule = master-only: warning "The Arabic translation is out of date. Readers will see the English master with a notice."

**Step 2: Audience** (grid: rules left, count panel 300 px right)
- Heading "Who should receive this document?"
- Rule rows, each a bordered row with a faint red tint for Exclude:
  - Include/Exclude select
  - attribute select (Everyone, Org unit, Role, Job title, Location, Group, Employment type, plus "Specific people")
  - "is"
  - value chips (green-dark tags) + "+ Add" (opens a searchable multi-select popover; org units show a tree with "include sub-units")
  - per-rule delta "+2,480" (success) / "−46" (danger)
  - remove (danger icon-button)
- Secondary sm **Add rule**.
- Switch **Dynamic audience — joiners and movers who match are added automatically** (default on).
- **Count panel** (`teal-deep` card, white text):
  - eyebrow "Audience" (bright green)
  - big number (44 px, tabular) with "people will be assigned"
  - donut "Breakdown by department" (ECharts, top 6 units + "Other")
  Updates live (debounced 300 ms) with a skeleton while loading.
- Restricted documents: the attribute select shows only Group and Specific people, with a callout "Restricted documents can only target named people or groups (BR-11)."

**Step 3: Attestation**
- Switch **Require acknowledgment** (defaulted from the doc type; forced on when the type mandates attestation, A-04).
- 3 fields:
  - **Due (days after assignment)**, default 14, help "Default 14 days"
  - **Frequency**: On each major version / Once / Every 12 months (months editable)
  - **Add to campaign**: None + active campaigns from M10
- **Read-proof conditions**: three option cards with checkboxes:
  - Scroll to end: "Button enables at the last clause"
  - Minimum reading time: "3 minutes, based on length". The minutes are editable, and the default is computed from word count at 200 wpm.
  - Open each attachment: "2 attachments". Disabled when the version has none.
- **Knowledge check** row (violet tile): "4 questions · pass mark 80% · 2 attempts" from M11, with secondary **Edit** → `/documents/:id/quiz`. When there's no quiz: "No quiz — add one" link.

**Step 4: Review & confirm**
- 4 summary tiles (surface-2): Effective (date or "Publish now"), Audience (count), Acknowledge by (effective + due days, working days not required), Channels (from M07 enabled channels, e.g. "Email · Teams · Push").
- **Mass-action box** when audience > 500 (BR-24, SDC-20):
  - 2 px warning border + warning-soft
  - "This affects more than 500 people"
  - "{n} people will receive notifications and acknowledgment tasks. The previous version (v3.1) will be superseded."
  - checkbox "I confirm publishing to {n} people"
  The submit button stays disabled until it's checked.

**Sticky bar:** ghost **Cancel** on step 1, **Back** after it (arrow flips in RTL). On steps 1–3 the next button is primary **Next**. On step 4 it is success **Publish now** or **Schedule publication**.

**Done state** (replaces the wizard):
- done illustration
- "Published!" / "Scheduled", with "{n} acknowledgment tasks are being created."
- 3 status tiles: "Previous version superseded" ✓, "Audit entry written" ✓, "Sending notifications…" (pulsing loader until M07/M10 report completion via polling `GET /publications/{id}`; then ✓)
- buttons: secondary **Documents**, primary **Track attestation** → the M10 campaign/publication progress page

**States:** loading skeleton per step. Error on submit shows a toast plus the blocker list at the top of the relevant step. Forbidden for users without `publish`.

### 7.2 Retire / withdraw: modal on the document page
**Mockup:** `mockup/app/document.html` (Retire ghost danger button, `#modal=retire`).
- Button **Retire** (`archive-x`, ghost, danger text), shown when `can('retire')` and status = Published.
- Modal: red tile, title "Retire this document?", subtitle "It stays searchable but can no longer be acknowledged".
  - Reason textarea (required), e.g. "Replaced by POL-IT-0015"
  - Effective date (required, default today)
  - Danger callout with the **live** affected count: "2,480 people have this document assigned. Open acknowledgments will be cancelled and kept in history."
  - When affected > 500, a confirm checkbox appears (BR-24).
  - Footer: Cancel / danger **Retire**.
- After submit: toast (info, 9 s, the max the toast stays) "Document retired. You can undo for 10 minutes." with **Undo** → `POST undo` → toast "Retirement undone". The document header shows a small "Retirement pending — undo until 14:32" chip for 10 minutes, with an Undo link, so undo stays possible after the toast disappears.
- **Withdraw** (not in the mockup): for Approved/scheduled versions, a ghost "Withdraw" action in the document's more-menu with reason + "back to Approved / back to Draft".

### 7.3 Retired banner and document page states (rendering owned by M12/M03, data from M09)
- Retired: info callout under the header "This document is retired. It stays searchable for reference but can no longer be acknowledged." The Acknowledge panel is hidden.
- Master-only publication with an outdated translation, viewed in Arabic: warning callout "The Arabic translation is being updated. Some clauses may differ from the English master version." (LOC-05).

### 7.4 External portal (PUB-06)
- Same React app, role `external`: brand label "Partner Portal" in the sidebar subtitle, tenant external branding (logo/colour override from M02 branding "External portal" section).
- Menu: My Tasks, Policy Library (assigned only), AI Assistant (assigned docs only), My Acknowledgments, Report a concern.
- `GET /pub/external/documents` backs the library. The library toggle "browse all" is hidden.

### 7.5 Public document (PUB-07, flag off by default)
Minimal read-only page `/public/{tenant}/docs/{slug}`: tenant logo, title, version, effective date, content in the chosen language (EN/AR toggle), "Uncontrolled when printed" footer. There's no app chrome. An embed script renders the same content in an iframe.

**All screens:** EN/AR, light/dark, the four states, axe clean. Count numbers use tabular figures and locale digits.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M09-US-01 | As a **Policy Admin**, I want to publish an approved version now or on a scheduled date so that it takes effect at the right time. | PUB-01 |
| M09-US-02 | As a **Policy Admin**, I want to target an audience with include/exclude rules and see the exact count before publishing so that the right people are assigned. | PUB-02 |
| M09-US-03 | As a **Policy Admin**, I want the audience to stay up to date as people join and move so that new staff are covered automatically. | PUB-03 |
| M09-US-04 | As a **Policy Admin**, I want the audience notified on publish, and minor updates optionally silent, so that people aren't spammed for typo fixes. | PUB-04 |
| M09-US-05 | As a **Policy Admin**, I want to set the acknowledgment rules (due days, frequency, read-proof, quiz, campaign) at publish time so that attestation matches the document's importance. | §6.2, ATT-01..04 |
| M09-US-06 | As the **organisation**, we need only one published version per document and language so that nobody follows an outdated rule. | BR-04, VER-04 |
| M09-US-07 | As the **organisation**, we need publishing blocked when prerequisites are missing so that incomplete documents never go live. | BR-01, BR-14, LOC-04 |
| M09-US-08 | As a **Policy Admin**, I want a confirmation step for mass actions so that I don't accidentally notify thousands of people. | BR-24 |
| M09-US-09 | As a **Policy Admin**, I want to retire a document with a reason and undo it for 10 minutes so that mistakes are recoverable. | PUB-05 |
| M09-US-10 | As an **employee**, I want retired documents to stay findable but clearly marked so that I understand history without acting on it. | BR-10 |
| M09-US-11 | As an **external contractor**, I want to see only documents assigned to me in a partner-branded portal so that I can comply without seeing internal material. | PUB-06 |
| M09-US-12 | As a **Policy Admin**, I want selected public documents available at a public link so that customers and suppliers can read them. | PUB-07 |
| M09-US-13 | As the **platform**, publishing to 25,000 users must finish fan-out quickly so that deadlines are fair. | NFR-PER-04 |

## 9. Acceptance criteria

**M09-US-01: timing**
- **Given** an Approved version and "Publish now", **then** the version becomes Published, the prior version Superseded, and `Pub.VersionPublished` is emitted once.
- **Given** Schedule 15 Dec 2026 08:00, **then** the status is `scheduled`. At 08:00 Asia/Riyadh (05:00 UTC) the job publishes. A second job run doesn't publish twice.
- **Given** I cancel a scheduled publication before it runs, **then** nothing is published and the version stays Approved.
- **Negative:** a version not Approved → `422 not_approved`. A user without `publish` (Author, Compliance) → `403`, and the button is hidden.

**M09-US-02: audience**
- **Given** rules Include Everyone (2,480), Exclude Employment type = Intern (46), Include Group = IT contractors (38), **then** the preview shows 2,472 with per-rule deltas, and the donut sums to the same total.
- **Given** a Restricted document, **then** only Group and Specific people are selectable, and an API call with `org_unit` returns `422 restricted_requires_explicit`.
- **Given** an inactive user matching a rule, **then** they're not counted.

**M09-US-03: dynamic**
- **Given** a dynamic publication targeting Org unit = IT, **when** HR creates a new IT joiner, **then** within 15 minutes an `audience_member` row (`reason = joiner`) exists and `Pub.AudienceMembershipChanged` is emitted (M10 assigns with the onboarding due date).
- **Given** a user moves from IT to Finance, **then** they're removed from the IT-only publication (`reason = mover`) and added to Finance-targeted ones.
- **Given** `dynamic = false`, **then** membership is frozen at publish.

**M09-US-04: notify / silent**
- **Given** a major version, **then** the silent switch is disabled. API `silent = true` with major returns `422 silent_major_not_allowed`.
- **Given** a minor silent publish, **then** no `document.published` notifications are raised, while the audit and the event (flag `silent = true`) are still written.

**M09-US-05: attestation settings**
- **Given** I set due 21 days, frequency every 12 months, scroll + 5 min reading, quiz required, **then** the publication stores exactly these, and `IPublicationReader` returns them to M10.
- **Given** the doc type mandates attestation, **then** "Require acknowledgment" can't be switched off.
- **Given** "Require acknowledgment" with an empty audience, **then** `422 audience_required` (BR-14).

**M09-US-06: one published**
- **Given** v3.1 published in EN and AR, **when** v4.0 is published in EN and AR, **then** v3.1 is Superseded in both. A DB-level unique index prevents two published rows for (doc, lang) even under concurrent requests (test with parallel publishes, where one gets `409`).

**M09-US-07: prerequisites**
- **Given** a missing next review date, **then** the blockers include `review_date_missing`. **Given** the AR translation out of date and the type rule "all current", **then** `translation_not_current:ar`, and the wizard step 1 shows the danger banner with Next disabled.
- **Given** the rule "master-only allowed", **then** publish succeeds with `master_only_banner = true`, and Arabic readers see the fallback notice.

**M09-US-08: mass confirm**
- **Given** an audience of 2,472, **then** step 4 shows the warning box and the Publish button stays disabled until the checkbox is ticked. **And** the API without `massConfirm = 2472` returns `422 mass_confirmation_required`.
- **Given** an audience of 120, **then** no box is shown.

**M09-US-09: retire + undo**
- **Given** I retire POL-IT-0012 with reason "Replaced by POL-IT-0015", **then** the toast with Undo appears, the header shows "Retirement pending", and the affected count matches the live audience.
- **Given** I click Undo at minute 7, **then** the document stays Published, `Pub.RetireUndone` is emitted and no attestation is cancelled.
- **Given** 10 minutes pass, **then** the commit job sets Retired, emits `Pub.DocumentRetired`, and undo returns `409 undo_window_closed`.
- **Given** an empty reason, **then** `422`. A non-Policy-Admin gets `403`.

**M09-US-10: retired visibility**
- **Given** a retired document, **then** search still returns it with a "Retired" chip (M03), the page shows the retired banner, and the acknowledge panel is hidden. Any attestation API call for it returns `409 document_retired` (M10).

**M09-US-11: external portal**
- **Given** contractor Omar (role external) is in the audience of 2 documents, **then** his library lists exactly those 2, and requesting any other document id returns `404`.
- **And** the sidebar shows "Partner Portal" with the tenant's external branding.

**M09-US-12: public (flag on)**
- **Given** a Public-classification published document with a public link, **then** `/public/nour/docs/acceptable-use` renders without login. **Given** an Internal document, **then** creating a public link is refused with `422 classification_not_public`.

**M09-US-13: scale**
- **Given** an audience of 25,000, **then** audience materialisation completes in < 60 s, `Pub.VersionPublished` is emitted, and (with M10) all attestation rows exist within 5 minutes. The publish API call itself returns in < 2 s (async progress).

## 10. Expected result (demo script)
1. As **Reem (Policy Admin)**, open PRC-IT-0014 (Approved) and click **Publish**.
2. Timing: choose **Schedule** for 15 Dec 08:00 and see the tenant time-zone hint. The silent switch is disabled (major). Switch back to **Publish now**.
3. Audience: Include Everyone, Exclude Interns, Include IT contractors. The count updates to 2,472, and the donut shows departments. Toggle Dynamic on.
4. Attestation: due 14 days, each major version, scroll + reading time on, quiz linked.
5. Review: the summary tiles and the "more than 500 people" box show. Tick the confirm and click **Publish now**. The done screen shows superseded ✓, audit ✓, notifications spinner → ✓.
6. Open POL-IT-0012 and click **Retire** with a reason. The toast with Undo appears. Click **Undo**, and it stays published. Retire again and wait (or use the test clock) 10 minutes. It's now Retired with the banner, still searchable.
7. As **Omar (external)**, the Partner Portal shows only his assigned documents.
8. Repeat in Arabic and dark mode. The wizard, rule rows and count panel mirror.

## 11. Seed data
- PRC-IT-0014 v1.2 in **Approved** state, ready to publish. POL-IT-0012 v3.1 published in EN + AR to everyone (2,480), dynamic.
- Org units, groups ("IT contractors", 38) and employment types ("Intern", 46) consistent with `mock.js → orgUnits/users` headcounts.
- External user Omar (role external) assigned 2 documents. External branding: logo variant + accent.
- One scheduled publication (STD-PR-0002, effective in 7 days).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Audience evaluation (include/exclude, descendants, Restricted restriction, inactive users); validation blockers; silent rule; acknowledge-by date maths; undo window |
| Integration | Publish now/scheduled (clock-controlled) and supersede; unique-published race (parallel requests); retire pending → commit job → events; undo; dynamic audience on joiner/mover/leaver events; LOC-04 both rules; mass-confirm guard; RLS sweep; audit rows |
| E2E (Playwright) | Full wizard with the live count; mass box; retire + undo toast + pending chip; external portal library; EN/AR × light/dark; axe |
| Load (k6) | Audience preview at 25k users p95 < 800 ms; publish to 25k: materialisation < 60 s; end-to-end with M10 attestation rows < 5 min |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] `Pub.VersionPublished` payload documented and frozen for M10, M15, M20 consumers
- [ ] Mass-action confirmation enforced in UI **and** API (SDC-20)
- [ ] Wizard and retire modal reviewed against `publish.html` / `document.html` in EN/AR × light/dark
- [ ] The 25k publish load test result is recorded in the PR
