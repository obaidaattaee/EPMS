# M08 · Workflow and Approval

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **XL** · Phase B (Document lifecycle) · Depends on: M00, M01, M02, M04, M05, M06, M07 · Blocks: M09, M14 (reuses the engine), M17, M20 (Teams/Slack approve), M21 (mobile approve).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

A document version moves **Draft → In Review → Approved** only through a workflow. This module is the **approval engine**. It covers:
- **Versioned workflow templates** that admins design visually.
- **Runtime instances and tasks** with sequential, parallel (all / any / quorum) and conditional steps.
- **Assignee resolution** from users, roles, org-unit heads and groups.
- **SLAs, reminders and escalation chains.**
- **Separation of duties.**
- The **approvals inbox and approval screen** where reviewers decide.

M14 (Exceptions) reuses this engine for exception approval routing.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, module anatomy, events/jobs, **SDC-01…22** (especially SDC-04 immutability, SDC-06 SoD, SDC-07 idempotency, SDC-08 tenant calendar). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts: `IAuditWriter`, `IOutbox`, `IJobScheduler`, `ICalendar`, `IPermissionService`, `INotifier`. |
| `prompts/M07-notifications.md` | Notification events you raise and the deep-link builder. |
| `docs/00-SRS.md` §4.8 (WF-01..12), IAM-08, UC-03, UC-04, §6.2 "Workflow Task", §6.3 version state machine, BR-01, BR-02, BR-05, BR-17, BR-18, §10 matrix rows "Submit for approval", "Review / approve" | Requirements. |
| `docs/DESIGN.md` | Tokens and components. |
| `mockup/app/workflows.html`, `mockup/app/workflow.html`, `mockup/app/approvals.html`, `mockup/app/approval.html` | Screens to port. |
| `mockup/data/mock.js` → `workflowTasks`, `clauses`, `versions`, `users`, `orgUnits` | Seed data shapes. |

**All system design constraints SDC-01 … SDC-22 apply.**

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Deliver a configurable, auditable approval engine and the reviewer experience:
1. **Template designer:** Policy Admins draw workflows per document type, risk and change class. Publishing a template creates a new **immutable template version**. In-flight instances keep the version they started on (WF-11).
2. **Submission gate:** an author submits a draft. The engine validates mandatory metadata, change summary and change class (WF-05, BR-01), **selects the template by rules**, and creates step-1 tasks.
3. **Runtime:** tasks with actions Approve / Reject / Return for changes / Request information. Each records user, role, timestamp, **version content hash**, decision and comment, and is immutable after the decision (WF-06).
4. **Time:** per-step SLA in tenant **working days**, reminders 3 days before and on the due date, escalation per chain when overdue (default 2 days, BR-17).
5. **Governance:**
   - SoD: while the tenant policy `sod.blockSelfApproval` (owned by M01, default **ON**) is ON, the author or any editor of the version can't approve it (WF-09, BR-02). When a tenant admin turns the policy OFF, they may, and every such decision is flagged `sod_disabled` in the approval record and in reports.
   - **Permissions, not roles:** anyone holding `wf.review_approve` (in scope) can be an assignee and decide, including an author who was also given approve rights. Step assignees that name a "role" resolve to the users who currently hold that role, but authorization at decision time is always the permission check.
   - Fast-track path with justification and an executive step, flagged in reports (WF-08).
   - Admin reassign/cancel with a reason (WF-12).
   - Delegation for a date range (IAM-08).
6. **Reviewer UX:** approvals inbox and an approval screen with change summary, clause-level redline, full text in EN/AR, comments, a decision panel and a workflow tracker (WF-07). The same endpoints are used later by mobile, email deep links and Teams (WF-10).

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| WF-01 | Visual designer: sequential, parallel (all/any/quorum N of M), conditional steps on metadata, change class and classification. Templates per document type and risk level. |
| WF-02 | Assignees: named user, role, org-unit head (resolved from hierarchy), group |
| WF-03 | Actions Approve, Reject, Return for changes, Request information. A comment is required for Reject and Return. |
| WF-04, BR-17 | Step SLA. Reminders at due −3 days and on the due date. Escalation after N days overdue (default 2) to the assignee's manager, then a configured chain. |
| WF-05, BR-01 | Submit blocked until mandatory metadata, change summary and change class are complete. The blocker list is shown. |
| WF-06 | Approval record: user, role, timestamp, version hash, decision, comment. E-signature hook interface only (INT-06 is Could, M20). |
| WF-07 | Visual tracker: current step, pending assignees, completed steps, history |
| WF-08 | Fast-track: justification required, executive approval step injected, flag on the instance for reports |
| WF-09, BR-02 | SoD via M01's `ISeparationOfDuties`, honouring the tenant policy `sod.blockSelfApproval` (owned by M01, default **ON**). When ON, the author and anyone in the version's `editors[]` are excluded at assignment **and** blocked at decision time. When OFF, they're eligible, and decisions carry `sod_disabled: true`. |
| WF-10 | Decision endpoints usable from web, mobile and deep links (UI for mobile/Teams in M21/M20) |
| WF-11 | Template versioning. In-flight instances stay on their template version. |
| WF-12 | Admin reassign or cancel an in-flight task or instance with a mandatory reason |
| IAM-08 | Delegation: a user delegates review/approval tasks to an eligible user for a date range. Ad-hoc per-task delegation from the approval screen. |
| BR-05 | Reject/Return keeps comments and history. The workflow restarts from the configured step (template setting: `restart_from = first | returning_step`). |
| BR-18 | When an assignee leaves (HR event), their open tasks are reassigned to the step's fallback assignee |
| UC-03 step 7, UC-04 | End-to-end submit and decide flows |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Document/version state field and transitions storage | M05 (Versions). M08 **requests** transitions through `IVersionLifecycle` and reacts to its events. |
| Redline diff computation | M05 (`IVersionDiff`). M08 renders it. |
| Translation currency rule before publish | M06/M09 |
| Publishing after approval | M09 |
| Exception-specific form and register | M14 (uses this engine via `IApprovalEngine`) |
| Teams/Slack Adaptive Card approve | M20 · Mobile one-tap approve UI: M21 |
| E-signature providers | M20 (INT-06, Could) |
| Notification delivery | M07 (this module only raises events) |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IJobScheduler`, `ICalendar`, `IFeatureFlags` | M00 | Core |
| `IUserDirectory` (user, manager chain, status), `IUserDirectory.UsersInRole`, `IOrgDirectory.Members` (M02) | M01/M02 | Assignee resolution, escalation chain |
| `IOrgDirectory.HeadOf(orgUnitId)`, `IOrgDirectory.Ancestors` | M02 | "Org-unit head" assignees, escalation |
| `IDocumentTypeCatalogue` (workflow template selection rules, mandatory metadata schema, change-class rules), `ICalendar` working days/holidays/time zone, reminder/SLA defaults | M02 | Template selection, SLA maths |
| `IDocumentCatalogue` (owner, department, classification, metadata, type) | M03 | Conditions, validation |
| `IVersionQueries` (status, change class, change summary, `editors[]`, `author_id`, `content_hash`), `IVersionLifecycle.Submit` / `ReturnToDraft` / `Approve(approvalRecordId, expectedHash)`, `IVersionDiff.Compare(a,b,lang)` | M04/M05 | Validation, SoD, hash, state change, redline |
| `ITranslationStatus` (variants available) | M06 | EN/AR toggle on the approval screen |
| `INotifier`, `IDeepLinkBuilder` | M07 | Raise `workflow.*` notifications |
| `Iam.UserDeactivated`, `Adm.OrgMembershipChanged` events | M01/M20 | BR-18 reassignment |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `IApprovalEngine.Start(subjectRef, templateSelector, context)`, `.Decide(taskId, decision, comment, actor)`, `.Cancel(instanceId, reason)` | Contracts | M04 (submit), M14 (exceptions), M20, M21 |
| `IApprovalReader` (instance + tasks + history for a subject, my pending tasks) | Contracts | M12 (My Tasks feed), M17, M18, M21 |
| `IApprovalInboxSource` | Contracts (extension point) | M14 adds the "Exceptions" tab rows to the approvals inbox |
| `Wf.InstanceStarted`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Wf.TaskEscalated`, `Wf.InstanceApproved`, `Wf.InstanceRejected`, `Wf.InstanceReturned`, `Wf.InfoRequested`, `Wf.InstanceCancelled`, `Wf.TemplateChanged` (new template version saved; M02 config history) | Integration events | M04/M05 (state), M07, M09, M12, M14, M17, M20 |

## 5. Domain model (schema `wf`)

| Table | Key columns | Rules |
|---|---|---|
| `template` | `id`, `tenant_id`, `key`, `name_en`, `name_ar`, `subject_kind` (`document_version` / `exception`), `status` (`draft` / `active` / `retired`), `current_version` | One active version at a time. |
| `template_version` | `id`, `template_id`, `version int`, `graph jsonb`, `selector jsonb` (doc types, change classes, risk range, classification), `restart_from`, `fast_track bool`, `published_at`, `published_by` | **Immutable after publish** (DB trigger). `graph` is validated: one start, one end, no orphan nodes, quorum N ≤ branch count, every path reaches the end. |
| `instance` | `id`, `tenant_id`, `template_version_id`, `subject_kind`, `subject_id`, `subject_hash` (version content hash at submit), `status` (`running` / `approved` / `rejected` / `returned` / `cancelled` / `info_requested`), `fast_track`, `fast_track_justification`, `started_by`, `started_at`, `ended_at` | One running instance per subject. |
| `step_run` | `id`, `instance_id`, `node_id`, `kind` (`step` / `parallel` / `condition`), `rule` (`all` / `any` / `quorum`), `quorum_n`, `status`, `started_at`, `due_at`, `completed_at` | `due_at` is computed from SLA in **working days** in tenant TZ (SDC-08). |
| `task` | `id`, `tenant_id`, `instance_id`, `step_run_id`, `assignee_id`, `assignee_role`, `delegated_from`, `status` (`open` / `decided` / `reassigned` / `cancelled` / `skipped`), `due_at`, `decision` (`approve` / `reject` / `return` / `info`), `comment`, `decided_at`, `decided_by`, `version_hash`, `reminders_sent int`, `escalation_level int` | After `decision` is set, the row is **immutable** (trigger). `version_hash` must equal `instance.subject_hash`, or the decision is refused with `409 subject_changed`. |
| `comment` | `id`, `tenant_id`, `instance_id`, `clause_key?`, `author_id`, `body`, `mentions uuid[]`, `created_at` | Mentions raise `mention.created` (M07). |
| `delegation` *(M08-internal: delegation storage is owned by M08 and is not a cross-module contract)* | `id`, `tenant_id`, `from_user`, `to_user`, `starts_on`, `ends_on`, `scope` (`all` / `template_ids[]`), `created_at` | IAM-08. Created by self or admin. Overlapping delegations for the same user are rejected. |
| `admin_action` | `id`, `tenant_id`, `instance_id`, `task_id?`, `action` (`reassign` / `cancel`), `reason`, `actor_id`, `at` | WF-12. Mirrored in audit. |

### Engine rules
- **Template selection:** first active template whose `selector` matches (doc type ∈, change class ∈, classification ∈, risk in range). Ties are resolved by `priority`. No match → submit blocked with `no_workflow_configured`.
- **Assignee resolution** at step start:
  - `user` → that user
  - `role` → users holding the role, scoped to the document's department when the role is scoped
  - `head` → `IOrgDirectory.HeadOf(document.department)` (or `owner.org_unit`, per node setting)
  - `group` → members
  - Then apply active **delegations**, then, **if `ISeparationOfDuties.PolicyEnabled`**, remove `author_id ∪ editors[]` (SoD). Finally keep only users who hold `wf.review_approve` in scope.
  - An empty set after filtering → assign to the node's `fallback` (role or user), else the Policy Admin role, and raise `workflow.unassignable`.
- **Parallel:** `all` completes when every branch approves. `any` completes when the first approves, and the others are `skipped`. `quorum N` completes when N approve. Any **reject** in any rule ends the instance as rejected. **Return** returns immediately.
- **Condition node:** evaluates an expression on version/document fields (`classification == 'restricted'`, `change_class == 'major'`, metadata fields from M02 schema). Yes/No edges. Unknown field → template publish validation error.
- **Fast-track (WF-08):** selected at submit with a justification (≥ 20 chars). The engine appends an executive approval step (template's `fast_track_exec` node or role `executive`) and sets the `fast_track` flag.
- **Decision effects:**
  - All steps approved → `IVersionLifecycle.Approve(approvalRecordId, expectedHash)`, then `Wf.InstanceApproved`, then notify the author and Policy Admin.
  - Reject → instance `rejected`, version back to `Draft` (BR-05, comments kept).
  - Return → instance `returned`, version `Draft`. Resubmission starts a **new instance** from `restart_from`.
  - Request info → task paused (`info_requested`), SLA clock paused, author notified. The author's reply resumes it.
- **SLA jobs** (per tenant, idempotent key `task:{id}:{milestone}`):
  - reminder at `due_at − 3 working days`
  - reminder at `due_at`
  - escalation at `due_at + 2 working days` (configurable): notify the assignee's manager, then the next chain level every N days
  - Escalation **does not** reassign unless the node setting `escalate_reassign = true`.

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /api/v1/wf/templates` | `config.docs` | List: name, applies-to tags, step glyphs, version, in-flight count, updated |
| `POST /api/v1/wf/templates` / `POST …/{id}/clone` | `config.docs` | Create / clone as draft |
| `GET /api/v1/wf/templates/{id}/draft` / `PUT …/draft` | `config.docs` | Read/save the draft graph + selector |
| `POST /api/v1/wf/templates/{id}/simulate` | `config.docs` | Dry-run against a sample document → resolved assignees per step + estimated working days |
| `POST /api/v1/wf/templates/{id}/publish` | `config.docs` | Validate + publish a new immutable version |
| `POST /api/v1/wf/submissions` `{ versionId, changeSummary, changeClass, fastTrack?, justification? }` | `doc.edit` + owns or is an editor | Validate (WF-05) → `422 { blockers: [...] }` or `201 { instanceId }` |
| `GET /api/v1/wf/tasks/mine?kind=documents\|exceptions` | any assignee | Approvals inbox rows + KPIs |
| `GET /api/v1/wf/tasks/{taskId}` | assignee, delegate, Policy Admin, Compliance, Auditor (read-only) | Task + instance + steps + comments + SoD flag |
| `POST /api/v1/wf/tasks/{taskId}/decision` `{ decision, comment }` + `Idempotency-Key` | assignee/delegate holding `wf.review_approve`; **not** author or editor while SoD policy is ON | Record the decision. `422 comment_required`, `403 sod_violation`, `409 subject_changed`, `409 already_decided`. |
| `POST /api/v1/wf/tasks/{taskId}/delegate` `{ toUserId, note }` | assignee | Ad-hoc delegation. The target must be eligible and not an author or editor. |
| `POST /api/v1/wf/instances/{id}/info-reply` `{ body }` | author | Resume after Request information |
| `POST /api/v1/wf/tasks/{taskId}/reassign` `{ toUserId, reason }` / `POST /api/v1/wf/instances/{id}/cancel` `{ reason }` | `config.docs` | WF-12 |
| `GET/POST/DELETE /api/v1/wf/delegations` | self (own), `config.org` (any) | IAM-08 |
| `GET/POST /api/v1/wf/instances/{id}/comments` | participants | Comments with `@mentions` |

**Events published:** `Wf.InstanceStarted`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Wf.TaskEscalated`, `Wf.InstanceApproved`, `Wf.InstanceRejected`, `Wf.InstanceReturned`, `Wf.InfoRequested`, `Wf.InstanceCancelled`, `Wf.TemplateChanged`.
**Events consumed:** `Iam.UserDeactivated` / `Adm.OrgMembershipChanged` (BR-18 reassign), `Aut.ContentSaved` (if a draft changes while In Review, the instance is cancelled with reason `subject_changed`; M05 should block editing In Review versions, so this is a safety net).
**Notifications raised (M07):** `workflow.task.assigned`, `workflow.task.reminder`, `workflow.task.escalated`, `workflow.decision_recorded`, `workflow.info_requested`, `workflow.returned`, `workflow.approved`, `workflow.unassignable`.

## 7. Screens

### 7.1 Workflows list: `/setup/workflows`
**Mockup:** `mockup/app/workflows.html`. Nav: Document setup › Workflows (Policy Admin, `config.docs`).
- Page title "Workflows", subtitle "Design approval routes visually — sequential, parallel and conditional steps".
- Card header: violet tile `workflow`, title + count, subtitle "Selected automatically by type, risk and change class".
- Toolbar: search + primary **New workflow** (no filter panel).
- Table columns:
  - **Name**
  - **Applies to**: tags, e.g. Policy, Major; Standard, Procedure; Minor; Urgent; Risk ≥ 10. Hidden < md.
  - **Steps**: row of 24 px square glyphs: sequential step `circle-dot` (green-dark), parallel `git-fork` (violet), condition `split` (green)
  - **Version**: tag `v3`. Hidden < md.
  - **In flight**: number. Hidden < lg.
  - **Updated**: hidden < lg.
  - **Actions**: edit `pen-line`, clone `copy` → toast "Workflow cloned as draft"
- Row click → designer.
- Callout under the card: "Editing a workflow creates a new version. In-flight approvals continue on the version they started with."
- States: skeleton, empty ("No workflows yet" + New workflow), error.

### 7.2 Workflow designer: `/setup/workflows/:id`
**Mockup:** `mockup/app/workflow.html`. Full-width page.

**Top bar card**
- Back icon-button (flips in RTL), name ("Policy — major change"), meta line ("Applies to: Policy · change class Major · 2 in flight on v3").
- Amber chip "Draft v4".
- Secondary sm **Simulate** (`play`) → result panel/toast "Simulation: 4 steps, est. 9 working days" with resolved assignees.
- Primary sm **Publish v4** (`upload`) → confirm → toast "Workflow v4 published — new submissions only".

**Canvas** (React Flow, `canvas-grid` dotted background, min height 620 px, vertical top-to-bottom layout)
- **Start** pill: success fill, `play`, "Submitted".
- **Step** node (`wf-node`):
  - tile + step name + assignee description (e.g. "Org-unit head (from hierarchy)", "Role: Legal Counsel", "Group: Security Architecture", "User: CEO")
  - tags: SLA `timer 3 d` and `Escalation` when configured
  - selected node gets the 2 px green ring
- **Parallel** block: violet pill "Parallel · all must approve" (label follows rule: all / any / quorum N of M), with branches side by side connected by a horizontal line.
- **Condition** node: bright-green diamond with ink text (e.g. "Classification = Restricted?") and **Yes** (success) / **No** (muted) edge labels.
- **Add** button: dashed circle `+` between nodes and at the end, opening a step-type picker (Step, Parallel, Condition).
- **End** pill: `teal-deep`, `flag`, "Approved".
- The layout mirrors in RTL (branch order reversed). Keyboard: Tab between nodes, Enter selects, Delete removes (with confirm).

**Inspector** (aside, 340 px, sticky): "Step settings", "Click any step on the canvas"
- Step name (EN + AR inputs; the mockup shows one, so add an AR field below).
- Assignee type pill-tabs: User | Role | Unit head | Group.
- Assignee select (searchable; options depend on type).
- Completion rule: All must approve / Any one approves / Quorum (N of M) with an N field.
- SLA (days) and Escalate after (days) side by side.
- Escalate to: Assignee's manager / named role / chain.
- Read-only row "Block authors/editors from approving" that mirrors the tenant-wide tenant policy `sod.blockSelfApproval` (owned by M01, default **ON**). It shows ON/OFF with a link "Change in Roles & permissions" (visible to holders of `sod.policy.manage`). It isn't a per-template switch.
- Extra (not in the mockup, required by SRS): fallback assignee, `restart_from` (template level), fast-track executive role (template level), and selector editor (doc types, change classes, classification, risk range) in a "Template settings" tab of the inspector.

**Validation on Publish:** an unreachable node, missing assignee, quorum > branches, condition on an unknown field, or no path to End → errors are listed in the inspector and the nodes are outlined red.

### 7.3 Approvals inbox: `/approvals`
**Mockup:** `mockup/app/approvals.html`. Nav: Work › Approvals with badge = pending count. Visible to roles with `approve` or `approve.exc` (Approver, Compliance, Author for exceptions on own docs).
- Subtitle "Decisions waiting for you — with SLA countdown and full change context".
- **KPI row** (4 tiles): Pending decisions (`inbox`), Due within 2 days (`timer`, amber), Past SLA (`flag`, red), My avg. turnaround (`gauge`, green, trend + sparkline).
- Card with underline tabs: **Documents** (only if `approve`) and **Exceptions** (rows supplied by M14 through `IApprovalInboxSource`; before M14 the tab is hidden), each with a count. Toolbar search.

**Documents table**
- **Document**: title + red "Fast-track" chip with `zap` when flagged. Second line: id + version (mono).
- **Step**: name + segmented progress (done = green, current = amber, future = grey). Hidden < md.
- **Change class**: chip, Major = violet, Minor = slate. Hidden < lg.
- **Author**: avatar + name. Hidden < lg.
- **SLA**: `timer` / `flag` icon + "Due in 3 d" / "2 d overdue", toned by due.
- Primary sm **Review** button.
- Row click → approval screen. Sorted by due date ascending.

**Exceptions table (M14)**: ID, title + doc §clause, requester, risk chip "High · 12", period, secondary **Decide** → exception page.

States: skeleton (5 rows), empty ("No decisions waiting — nice work"), error.

### 7.4 Approval task: `/approvals/:taskId`
**Mockup:** `mockup/app/approval.html`.

**Header card**
- Large amber tile `stamp`.
- Line 1: id + version (mono, green-dark), status chip "In review", change-class chip, Fast-track chip.
- Title (22 px).
- Meta: "Submitted by **Noura Al-Harbi** · 28 Nov 2026" and "Step **2/4 — Legal review**".
- SLA box at the inline end: warning-soft (danger-soft when overdue), label "SLA", value "Due in 1 d" / "2 d overdue", date.

**Main card** (left), underline tabs plus an EN | ع pill toggle for **content** language (not UI language):
1. **Change summary**
   - The "What changed" box: AI-label style eyebrow + "AI draft · confirmed by author" when VER-07 summary was AI-assisted (M22). Otherwise it's labelled author-written.
   - Three stat boxes: "+1 clause added" (success), "2 clauses modified" (warning), "2,480 people to re-attest (major)" (violet; audience count from M09 preview when available, else hidden).
   - "Control mapping impact" tags (from M15 when available, else hidden).
2. **Redline vs v{previous published}**: legend (Inserted / Deleted). Changed clauses only, with clause numbers (mono). `diff-ins` / `diff-del` spans from M05 `IVersionDiff`. Direction follows the content language.
3. **Full text**: all clauses, headings with clause numbers.
4. **Comments (n)**: threaded list (avatar, name, relative time, `§3.5` clause tag, body), input "Add a comment, use @ to mention" + **Post**.

**Decision card** (aside, sticky)
- Title "Your decision" (`gavel`).
- **SoD callout** (danger), shown only while the SoD policy is ON, when the current user is the author or an editor: "You edited this version, so you cannot approve it (segregation of duties)." All decision options are disabled.
- 2×2 option cards: **Approve** (`circle-check`, success), **Return for changes** (`undo-2`, warning), **Request info** (`message-circle-question`, info), **Reject** (`circle-x`, danger).
- Comment textarea. The required asterisk appears for Reject and Return. Error text: "A comment is required to reject or return."
- Full-width large submit button whose style follows the choice (approve → success, reject → danger, else primary): "Submit decision". Disabled until a choice is made.
- Ghost sm **Delegate task** → modal.
- Caption: "Your decision is recorded with the version hash and cannot be changed."

**Workflow tracker card**: vertical tracker. Done steps green ✓ with avatar, name and date. The current step is amber with "Due in 1 d". Future steps are grey. Parallel branches render as nested items. Escalations appear as an `arrow-up-circle` sub-line.

**Delegate modal** (`?modal=delegate`): title "Delegate task", subtitle "The delegate must be eligible and not an editor of this version". "Delegate to" select (eligible users only; the API filters) and comment input "e.g. On leave until 10 Dec". Cancel / Delegate.

**After submit:** toast "Decision recorded — workflow advanced" → back to `/approvals`.

**Read-only mode:** Compliance or Auditor viewing someone else's task sees the content and tracker. The decision card is replaced by the recorded decision(s).

### 7.5 Delegations: `/profile?section=delegation` (section in M01's profile page)
Table of my delegations (to, from–to dates, scope) + **Add delegation** modal (user, date range, scope: all workflows / selected templates). Admins see the same per user in `/org/users/:id`.

### 7.6 Author-side submit dialog (rendered inside M04's editor, logic owned here)
"Submit for approval" modal:
- Change summary (required, EN, plus AR when the master language is AR).
- Change class (Major / Minor, defaulted by M02 rules).
- Fast-track switch → justification textarea (required ≥ 20 chars) + warning "Requires executive approval and is flagged in reports".
- Preview of the selected workflow (step names + resolved assignees).
- Blocker list on `422` (e.g. "Owner missing", "Effective date missing", "Change summary missing").

**All screens:** EN/AR, light/dark, the four states, axe clean. Redline and full text respect content direction independently of UI direction.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M08-US-01 | As a **Policy Admin**, I want to design approval workflows visually with sequential, parallel and conditional steps so that each document type gets the right route. | WF-01 |
| M08-US-02 | As a **Policy Admin**, I want step assignees to be users, roles, org-unit heads or groups so that routes survive staff changes. | WF-02 |
| M08-US-03 | As a **Policy Admin**, I want edits to create a new version without disturbing in-flight approvals so that changes are safe. | WF-11 |
| M08-US-04 | As an **Author**, I want submission blocked with a clear list of what's missing so that I fix it before reviewers waste time. | WF-05, BR-01 |
| M08-US-05 | As an **Author**, I want the right workflow chosen automatically so that I don't have to know the routing rules. | WF-01, UC-03 |
| M08-US-06 | As an **Approver**, I want an inbox sorted by SLA so that I handle the most urgent decisions first. | WF-07, UC-04 |
| M08-US-07 | As an **Approver**, I want to see the change summary, redline and full text in either language so that I decide quickly with full context. | WF-10, VER-03 |
| M08-US-08 | As an **Approver**, I want to Approve, Reject, Return or Request info, with comments required where it matters, so that the author knows exactly what to do. | WF-03 |
| M08-US-09 | As an **Auditor**, I need every decision recorded with user, role, time and the exact version hash, and immutable, so that approvals are provable. | WF-06 |
| M08-US-10 | As the **organisation**, we need authors and editors to be unable to approve their own version while our SoD policy is ON, and able to when a tenant admin has turned it OFF, so that the rule fits our size and is always traceable. | WF-09, BR-02 |
| M08-US-11 | As a **Compliance Officer**, I want reminders before and on the due date and escalation when overdue so that approvals don't stall. | WF-04, BR-17 |
| M08-US-12 | As an **Author**, I want an urgent regulatory change to use a fast-track path with justification so that it isn't blocked, while staying visible in reports. | WF-08 |
| M08-US-13 | As a **Policy Admin**, I want to reassign or cancel in-flight tasks with a reason so that I can fix stuck approvals. | WF-12 |
| M08-US-14 | As an **Approver going on leave**, I want to delegate my tasks for a date range so that work continues. | IAM-08 |
| M08-US-15 | As any **participant**, I want a visual tracker of the route so that I know where a document is and who is holding it. | WF-07 |
| M08-US-16 | As the **organisation**, we need tasks of people who leave reassigned automatically so that nothing gets orphaned. | BR-18 |

## 9. Acceptance criteria

**M08-US-01/02: designer and assignees**
- **Given** I build Start → Unit head → Condition(Restricted?) → Parallel(Legal role, Security group, rule all) → Compliance role → End and press **Publish**, **then** validation passes, v1 is created, and it shows in the list with glyphs `● ◆ ⑂ ●`.
- **Given** a quorum node "2 of 3" with only 2 branches, **then** publish fails with "Quorum exceeds branches", and the node is outlined red.
- **Given** a condition on `metadata.unknown_field`, **then** publish fails.
- **Given** "Simulate" with a sample Restricted IT policy, **then** I see resolved assignees per step (e.g. IT head = Khalid) and "est. 9 working days" computed on the tenant calendar.
- **Negative:** an Employee or Approver opening `/setup/workflows` sees the forbidden state, and the API returns `403`.

**M08-US-03: versioning (WF-11)**
- **Given** 2 instances running on v3, **when** I publish v4, **then** both continue on v3's graph (verified by completing them), and a new submission uses v4.
- **And** `template_version` rows can't be updated (DB trigger).

**M08-US-04: submit gate**
- **Given** a draft without an effective date and change summary, **when** I submit, **then** `422` with `blockers: ["effective_date_missing","change_summary_missing"]`. The dialog lists both in my language, and no instance is created.
- **Given** a complete draft, **then** an instance starts, the version becomes **In Review** (via M05), step-1 tasks are created, `workflow.task.assigned` is raised, and audit entries exist.

**M08-US-05: selection**
- **Given** templates "Policy — major" (Policy, Major) and "Light — minor" (Minor), **when** a Policy minor change is submitted, **then** "Light — minor" is chosen.
- **Given** no matching template, **then** `422 no_workflow_configured`.

**M08-US-06: inbox**
- **Given** Faisal (Approver) has tasks due 4, 2 (past) and 9 Dec, **then** they're ordered past SLA first. KPIs show Pending 3, Due within 2 days 1, Past SLA 1.
- **Given** a fast-track task, **then** the red "Fast-track" chip shows.
- **Negative:** Faisal never sees tasks assigned to others (unless Compliance, which sees all in read-only).

**M08-US-07: context**
- **Given** the redline tab and **ع**, **then** the Arabic redline shows right-to-left with insert/delete highlights, and the UI language stays English.
- **Given** the comments tab, **when** I post "@Noura please check 3.6", **then** Noura gets a `mention.created` notification.

**M08-US-08: actions**
- **Given** I choose Reject with an empty comment, **then** the client shows "A comment is required to reject or return." **And** the API independently returns `422 comment_required`.
- **Given** Request info, **then** the task is paused (SLA paused), and the author gets `workflow.info_requested`. After the author replies, the task resumes with the remaining SLA.
- **Given** Return, **then** the version goes back to Draft, comments are preserved, and resubmission starts a new instance from `restart_from`.

**M08-US-09: immutable record**
- **Given** an approve decision, **then** the task stores user, role, `decided_at`, `version_hash` = the version's content hash, decision and comment, plus an audit event. Any later `UPDATE` on that row fails at DB level.
- **Given** the version content changed after submit (hash mismatch), **then** the decision is refused with `409 subject_changed`.
- **Given** a double-click (same Idempotency-Key), **then** one decision is recorded. A different key after the decision returns `409 already_decided`.

**M08-US-10: SoD (policy ON and OFF)**
- **Policy ON. Given** Noura authored v4.0 and Ahmed edited it, **when** a step resolves to a group containing Noura and Ahmed, **then** neither receives a task.
- **Policy ON. Given** Noura opens the task URL anyway, **then** the SoD callout shows, the options are disabled, **and** `POST /decision` returns `403 sod_violation`.
- **Policy ON. Given** Faisal tries to delegate to Ahmed (an editor), **then** `422 delegate_ineligible`.
- **Policy OFF. Given** a tenant admin turned the policy off (with reason) and Noura holds `wf.review_approve`, **then** she receives the task, no callout shows, her decision is accepted, and the approval record and M17's approval report carry `sod_disabled: true`.
- **Permissions, not roles. Given** the Owner/Author role was edited to include `wf.review_approve`, **then** authors become eligible assignees with no code change. Removing the permission removes them from future assignments, and the decision API returns `403` for open tasks they no longer may decide.

**M08-US-11: SLA and escalation**
- **Given** a 3-working-day SLA starting Thu 3 Dec 2026 in `Asia/Riyadh` (Fri/Sat weekend), **then** `due_at` = Tue 8 Dec end of day. Reminders fire Thu 3 Dec (−3 wd) and Tue 8 Dec. Escalation to the assignee's manager fires Thu 10 Dec.
- **Given** the reminder job runs twice (retry), **then** one reminder is sent (idempotency key).

**M08-US-12: fast-track**
- **Given** fast-track with a 10-char justification, **then** `422 justification_too_short`.
- **Given** a valid fast-track, **then** an executive step is appended, the instance is flagged, and the chip shows in inbox, tracker and M17 reports.

**M08-US-13: admin actions**
- **Given** I reassign a task with an empty reason, **then** `422`. With a reason, the old task is `reassigned`, a new task is created for the target, and audit + `admin_action` rows are written.
- **Negative:** a user without the reassign/cancel permission (e.g. holding only the Reviewer/Approver template) gets `403` on reassign/cancel.

**M08-US-14: delegation**
- **Given** Faisal delegates all tasks to Hamad from 10–20 Dec, **then** new tasks in that window go to Hamad with `delegated_from = Faisal`, and the tracker shows "Hamad (for Faisal)".
- **Given** an overlapping second delegation, **then** `409 delegation_overlap`.

**M08-US-15: tracker**
- **Given** a 4-step instance at step 3, **then** the tracker shows 2 done (names, dates), 1 current (amber, due label), 1 pending, in RTL when Arabic.

**M08-US-16: leaver**
- **Given** `Iam.UserDeactivated` for Faisal with 2 open tasks, **then** both are reassigned to the step's fallback within 15 minutes, with audit reason `assignee_left`.

## 10. Expected result (demo script)
1. As **Reem (Policy Admin)**, open Workflows. See 5 seeded templates. Open "Policy — major change", select "Legal review", change the SLA to 3, press **Simulate** (9 working days), then **Publish v4**.
2. As **Noura (Author)**, submit Acceptable Use Policy v4.0 without a change summary. Blockers are listed. Fill it in and submit. The status becomes In Review.
3. As **Khalid (unit head)**, approve step 1 from the inbox.
4. As **Faisal (Approver)**, the inbox shows the task with the SLA. Open it, switch the redline to **ع**, comment "@Noura", choose **Return** without a comment (blocked), add a comment and submit. Noura is notified, and the version is Draft again.
5. Noura resubmits. A new instance starts. Faisal approves. Parallel Legal + Security both approve. Compliance approves. The version is **Approved**, and Noura and Reem get notified.
6. Open the same task as Noura: the SoD callout shows and the decision is disabled. (Optional: turn the SoD policy OFF in Roles & permissions; Noura can now decide, and the record shows "SoD disabled".)
7. Advance the clock (test hook) 5 working days on another task. The reminder and escalation emails are visible in Mailpit.
8. Switch to Arabic and dark mode. The designer canvas and tracker mirror.

## 11. Seed data
- Templates (from the mockup): "Policy — major change" (Policy+Major; Unit head → Condition Restricted? → Parallel[Legal, Security] → Compliance → Executive), "Standard / procedure" (Standard, Procedure; step → condition → step), "Light — minor change" (Minor; 2 steps), "Fast-track — regulatory" (Urgent; 2 steps), "Exception — high risk" (exceptions, risk ≥ 10; step → parallel → step). Versions 3, 2, 1, 1, 2.
- In-flight instances and tasks matching `mock.js → workflowTasks` (WT-2291 … WT-2299), including WT-2297 fast-track, assignees u04, u06, u14, authors u03, u19, u12.
- Comments on WT-2291 per the mockup (§3.5, §3.6).
- One delegation (u04 → u35, next week).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Graph validation; selector matching; parallel all/any/quorum; condition evaluation; assignee resolution with delegation + SoD filter + fallback; SLA working-day maths across weekends, holidays and the Hijri-display tenant (UTC storage); restart_from |
| Integration | Submit → approve end to end with M05 transitions; reject/return/info paths; hash mismatch 409; immutability triggers; idempotent decision; reminder/escalation jobs with idempotency; leaver reassignment; RLS cross-tenant sweep; audit rows for every decision and admin action |
| Property-based | Random valid graphs always reach End or Reject. No task is ever assigned to the author or editors. |
| E2E (Playwright) | Designer build + publish; inbox ordering; approval decide flows incl. SoD lock and the required comment; delegate modal; EN/AR × light/dark; axe |
| Load | 200 concurrent approvals per tenant (NFR-SCA-01): decision p95 < 500 ms; escalation sweep over 50k open tasks < 2 min |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] `IApprovalEngine` documented with an example for M14 (exception subject)
- [ ] SoD is enforced in three places (assignment filter, decision guard, delegation guard), each with a negative test, and each honours the tenant policy with an ON and an OFF test
- [ ] Designer reviewed against `workflow.html` in EN/AR; inbox and approval screens reviewed against the mockup
- [ ] Workflow timing documented for the M17 approval-performance dashboard (RP-04)
