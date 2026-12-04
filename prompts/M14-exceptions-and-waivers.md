# M14 · Exceptions and Waivers

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase D (Compliance) · Depends on: M00, M01, M02, M03, M07, M08, M09 · Blocks: M17 (exceptions dashboards), M18 (exceptions in evidence packs), M20 (EXC-08 inbound API), M12 (exception tasks in My Tasks).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

An **exception** (waiver) is a **time-bound, approved deviation** from specific clause(s) of a published document. Examples: "Legacy SCADA console without MFA until 31 Dec". Each exception has a justification, scope, likelihood × impact risk rating, compensating controls and a mandatory expiry.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, kernel services, **SDC-01…22** |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/DESIGN.md` | Tokens, risk colours, chips, option cards, tracker |
| `docs/00-SRS.md` §4.12 (EXC-01..08), §6.5 (exception state machine), §7 BR-09, BR-22, §10 (rows "Request exception", "Approve exception"), §8.2 webhook catalogue (`exception.*`) | Requirements |
| `docs/13-implementation-roadmap.md` (M14 card) | Scope and exit criteria |
| `prompts/M00-kernel-and-shell.md`, `prompts/M08-workflow-and-approval.md` | Kernel contracts; the workflow engine you **reuse** for routing |
| `mockup/app/requests.html` (section `exceptions` + "Request exception" modal), `mockup/app/exceptions.html`, `mockup/app/exception.html`, `mockup/app/approvals.html` (tab "Exceptions"), `mockup/app/exception-rules.html` | Screens to port |
| `mockup/js/app.js` (`riskLevel`, `riskColor`, `riskc`, `PERMS`: `request`, `approve.exc`, `exceptions`), `mockup/js/shell.js` (`NAV`, `EXTRA.exception`) | Permission model and risk helpers |
| `mockup/data/mock.js` `exceptions[]` | Seed data |

**All system design constraints SDC-01 … SDC-22 apply.** The key ones: SDC-06 (no self-approval, BR-09), SDC-05 (scope), SDC-03 (audit), SDC-07 (expiry jobs idempotent), SDC-08 (tenant calendar), SDC-13 (no confidential content in notifications).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Let any eligible user **request** an exception against specific clauses of a published document, **route** it for approval by risk rating and document type (reusing the M08 engine), and **track** it through its lifecycle until expiry or closure. Along the way:
- reminders 30 days before expiry
- renewals that re-run approval
- automatic flagging when expired
- automatic closure when the document is retired

Compliance and admins get a **risk-matrix register**, and everyone sees their own requests under My Requests.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| EXC-01 | Request form: document + clause(s), title, justification, scope (users, systems, units), likelihood (1–5) × impact (1–5) → risk score/level, compensating controls, start date, requested duration |
| EXC-02 | Approval routing configurable by **risk level** and **document type**. Implemented as an M08 workflow template selected by a routing rule table. |
| EXC-03 | Statuses: Draft, Pending, Approved, Rejected, Expired, Closed, Revoked (state machine §6.5) |
| EXC-04, BR-09 | Expiry mandatory. Max duration configurable (default 12 months). The requester, or their direct manager **alone**, can't approve. |
| EXC-05 | Reminder 30 days before expiry (to the requester + document owner). **Renewal** creates a renewal request that re-runs approval (Approved → Pending). |
| EXC-06 | Expired exceptions are flagged and stay in the register until closed |
| EXC-07 | Register views and data for reports by document, department, risk and age (dashboards themselves in M17) |
| BR-22 | Exceptions on a retired document close automatically |
| Revoke | A Compliance Officer revokes an approved exception early, with a reason (§6.5 `Approved → Revoked`) |
| Import (generic framework) | Existing exceptions/waivers (legacy registers) can be imported from Excel/CSV via an `IImporter` (`exc.exceptions`): document code, clauses, requester, risk L×I, dates, status (Approved/Expired/Closed only), approver names as text evidence. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| EXC-08 raising exceptions from ITSM / vulnerability tools via API | **M20** (exposes the public endpoint, calls M14's `IExceptionService.Create`) |
| Workflow engine, task inbox, SLA timers, delegation, decision recording | **M08** (M14 provides the subject adapter + routing rules) |
| Notification delivery and templates | **M07** |
| Exceptions analytics (Analytics › Exceptions, dashboard risk matrix) | **M17** (reads M14 contracts) |
| Exceptions in evidence packs | **M18** |
| Clause list / stable clause keys of a document | **M04/M05** (M14 reads via `IClauseReader`) |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| Kernel: `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IJobScheduler`, `ICalendar`, `INotifier`, `IFileService`, `IFeatureFlags` | M00 | Standard |
| Feature flag `exceptions` (plan-gated, TEN-04) | M00/M19 | Whole module hidden when off |
| `IDocumentCatalogue.GetDocument(id)` (status, owner, type, department, classification, visibility for user) | M03 | Only **Published** documents the requester can see are selectable |
| `IClauseReader.ListClauses(versionId)` → `{ stableKey, number, title }` | M04/M05 | Clause picker; store `stable_key` + number |
| `IOrgDirectory.GetManager(userId)`, `GetDepartmentHead(unit)` | M02 | BR-09 check and step resolution |
| Exception settings (max months default 12, routing rules) are **M14-internal** (`exc.settings` table, edited on the M14 screen `/setup/exception-rules`, listed in M02's Document setup nav group); reminder offsets `[30]` come from M02's `IReminderPolicy` | M14 / M02 | Configurable without code |
| `IApprovalEngine.Start(subjectType: "exception", subjectId, templateId, context)` · `IApprovalEngine.Cancel(...)` | M08 | Routing |
| `Wf.InstanceApproved` / `Wf.InstanceRejected` / `Wf.InstanceCancelled` `{ subjectType, subjectId }`, `Wf.TaskAssigned` | M08 | Status transitions, inbox |
| `Pub.DocumentRetired { documentId }` | M09 | BR-22 auto-close |

**Exposes**
| Contract / event | Kind | Used by |
|---|---|---|
| `IImporter` implementation `exc.exceptions` | Extension point (M00) | M02 Import center |
| `IExceptionService.Create(request, actor)` | Contract | M20 (EXC-08 API), M12 |
| `IExceptionQuery.List(filter, scope)`, `Get(id)`, `CountByRiskCell()`, `Kpis()` | Contract | M12 (My Requests / My Tasks), M17, M18 |
| Workflow subject adapter `ExceptionSubject` (title, link, risk, change summary for the approver UI) | M08 plug-in | M08 inbox and approval screens |
| `Exc.Submitted`, `Exc.Approved`, `Exc.Rejected`, `Exc.Expiring {daysLeft}`, `Exc.Expired`, `Exc.Closed`, `Exc.Revoked`, `Exc.RenewalRequested` | Integration events | M07, M17, M18, M20 (webhooks `exception.approved/.expiring/.expired`) |

## 5. Domain model (schema `exc`)

| Table | Key columns | Rules |
|---|---|---|
| `exception` | `id uuid`, `tenant_id`, `code` (`EXC-0041`, per-tenant sequence, never reused), `document_id`, `document_version_id` (published version at request time), `title_en`, `title_ar` (at least one required), `justification`, `scope_text`, `scope_units uuid[]`, `scope_users uuid[]`, `scope_systems text[]`, `likelihood smallint 1..5`, `impact smallint 1..5`, `risk_score` (generated `likelihood*impact`), `risk_level` (generated: ≥17 critical, ≥10 high, ≥5 medium, else low), `compensating_controls text[]`, `start_date`, `requested_months`, `expiry_date`, `status`, `requester_id`, `requester_unit_id`, `workflow_instance_id`, `renewal_of uuid null`, `closed_reason`, `revoked_reason`, `created_at`, `decided_at` | `expiry_date = start_date + requested_months` and must be ≤ start + max months (default 12). Status changes go only through the domain state machine. |
| `exception_clause` | `exception_id`, `stable_key`, `clause_number` | ≥ 1 clause required (EXC-01) |
| `exception_attachment` | `exception_id`, `file_id` (kernel file) | Optional supporting evidence (scanned per SDC-12) |
| `exception_event` | `exception_id`, `type`, `actor_id`, `at`, `data jsonb` | Timeline for the detail page (also audited centrally) |
| `routing_rule` | `tenant_id`, `document_type_id null`, `risk_level`, `workflow_template_id`, `priority` | The most specific rule wins: type + risk → risk only → default. Managed in Document setup (M02 UI hosts a tab, M14 owns the API). |
| `settings` | `tenant_id`, `max_months` (default 12), `expiry_reminder_days int[]` (default `[30]`), `allow_renewal` | |

**State machine (SRS §6.5), enforced in `Domain/ExceptionStateMachine.cs`:**
```
Draft → Pending (submit; starts workflow)
Pending → Approved (workflow approved) | Rejected (any approver rejects)
Approved → Expired (expiry date reached) | Pending (renewal requested) | Closed (closed early / document retired) | Revoked (compliance)
Expired → Closed (remediated)
Rejected, Closed, Revoked are terminal
```

**Business rules**
- **BR-09 / SDC-06, governed by the tenant policy `sod.blockSelfApproval` (owned by M01, default **ON**):** while it's ON, the requester can't approve and the requester's **direct manager can't be the sole approver**. While it's OFF, both checks are skipped, and every such decision is recorded with `sod_disabled: true` and flagged in M17 reports. Decisions always require `exc.approve` in scope (permissions, never role names). If the resolved approver set is {manager} only, or a quorum could be met by the manager alone, the routing adds the next escalation approver (department head or Compliance) before starting. This is enforced in **domain**, re-checked at decision time through M01's `ISeparationOfDuties`, which M08's `IApprovalEngine` calls before accepting every decision.
- **EXC-04:** expiry is mandatory. A duration above the max returns `400 exception_duration_exceeds_max`.
- **Renewal (EXC-05):** allowed when Approved and within the reminder window, or Expired. It creates a **new** exception row with `renewal_of`. The original stays Approved until the renewal is decided, then becomes `Closed` (reason `renewed`) if the renewal is approved. The §6.5 arrow "Approved → Pending" is represented via the renewal record, so the original approval history stays immutable. If the PO prefers in-place status change, see the gaps.
- **BR-22:** on `Pub.DocumentRetired`, every Draft/Pending/Approved/Expired exception on that document becomes `Closed` with reason `document_retired`. Pending workflows are cancelled.
- Only **Published** documents can receive exceptions. Restricted documents only if the requester can see them (BR-11).

## 6. API

All endpoints are under `/api/v1/exceptions`.

| Method & path | Permission / scope | Purpose |
|---|---|---|
| `GET /exceptions?status=&risk=&l=&i=&document=&department=&requester=&q=&cursor=` | `exceptions.view` (Policy Admin, Compliance, Auditor = all); else own only | Register list, sorted by `risk_score desc` (default) |
| `GET /exceptions/mine` | `exception.request` | My requests (the requests page) |
| `GET /exceptions/kpis` | `exceptions.view` | `{ active, pending, expiring30, expired, sparkActive[] }` |
| `GET /exceptions/matrix` | `exceptions.view` | 5×5 counts of Approved + Pending |
| `GET /exceptions/{id}` | requester, approver on its workflow, document owner, `exceptions.view` | Detail + timeline + workflow steps |
| `POST /exceptions` | `exception.request` (all roles with `request`: employee, manager, author, approver, policy_admin, compliance) | Create as Draft or submit (`submit: true`). Idempotency key. |
| `PATCH /exceptions/{id}` | requester while Draft | Edit draft |
| `POST /exceptions/{id}/submit` | requester | Draft → Pending; starts workflow |
| `POST /exceptions/{id}/renew` | requester or `exceptions.manage` | Creates a renewal request |
| `POST /exceptions/{id}/close` | `exceptions.manage` or requester (when Expired/Approved) | `{ reason }` → Closed |
| `POST /exceptions/{id}/revoke` | `exception.revoke` (Compliance Officer) | `{ reason }` → Revoked |
| `GET/PUT /exceptions/settings`, `GET/PUT /exceptions/routing-rules` | `config.docs` (Policy Admin) | Max duration, reminders, routing |

Decisions (approve/reject/request info) go through **M08 task endpoints**. The exception detail page calls `POST /api/v1/workflow/tasks/{taskId}/decision`.

**Jobs:** `exc.expiry-sweep` runs daily at 08:00 tenant time:
- emits `Exc.Expiring` at each configured offset, once per offset per exception
- moves Approved past expiry → `Expired` and emits `Exc.Expired`

Idempotent (SDC-07).

**Webhooks (via M20):** `exception.approved`, `exception.expiring`, `exception.expired`, mapped from the events above.

## 7. Screens

### 7.1 My Requests › Exceptions: route `/requests?section=exceptions`
**Mockup:** `mockup/app/requests.html`. **Nav:** Me › My Requests (all roles except auditor, tenant_admin, investigator).
- **Layout:** two columns `260px | 1fr` (stacked under lg).
  - **Start column:** `secmenu` with **Exceptions** (gold `file-warning`, "Time-bound deviations", count) and **Reported concerns** (red `siren`, owned by M16).
  - **Main card:** "My exception requests · n", sub "Track approval and expiry of your exceptions". Toolbar: search + green **Request exception** primary.
- **Table:** ID (mono) · Title (bold, truncated) · Document (`POL-IT-0012 §3.4` mono, md+) · Risk chip (`High · 15`, colour by level: low green, medium amber, high red, critical dark) · Expiry (md+) · Status chip. The row links to the detail.
- **Request exception modal** (`?modal=add`, large). Title "Request exception", sub "Explain what you need, the risk and how you will reduce it". Fields:
  1. **Document*** select: Published only, shows `ID — Title`, preselected from `?doc=`
  2. **Clause(s)*** multi-select of clause numbers + titles. The mockup shows free text; use a picker.
  3. **Short title*** (placeholder "e.g. Design plugins for Adobe suite")
  4. **Business justification*** textarea
  5. **Scope (users, systems, units)** and **Compensating controls**, in a 2-column grid. Controls are a tag input; each tag becomes a chip on the detail page.
  6. **Likelihood (1–5)** and **Impact (1–5)** sliders, plus a live **risk badge** box showing the score in large type and the level, tinted with the risk colour at 14% opacity
  7. **Start date*** and **Requested duration*** (3 / 6 / 12 months (maximum), from settings), help text "Exceptions cannot exceed 12 months."
  - Footer: Cancel (ghost) and **Submit** (primary, `send` icon). A "Save draft" secondary is added beyond the mockup.
  - Success toast: "Exception submitted — routed by risk rating".

### 7.2 Exceptions register: route `/exceptions`
**Mockup:** `mockup/app/exceptions.html`. **Nav:** Compliance › Exceptions (policy_admin, compliance, auditor).
- **Header:** "Exceptions register", sub "Time-bound, approved deviations — max {max} months, never self-approved".
- **Top grid** `1fr | 380px`:
  - **Start:** 4 KPI tiles in 2 columns: **Active exceptions** (green `shield-check` + sparkline) · **Awaiting decision** (amber `hourglass`) · **Expiring in 30 days** (gold `alarm-clock`) · **Expired — action needed** (red `flag`, bad trend)
  - **End:** **Risk matrix** card: a 5×5 grid, likelihood rows 5→1 on the start axis, impact columns 1→5 at the bottom, axis captions "↑ Likelihood" / "Impact →". Cells are tinted by `riskColor(l*i)`, solid when the count > 0, else 15% tint, with the count shown. **Clicking a cell filters** the register (outline 3 px `--text`); clicking again clears it. Use `?cell=l-i`.
- **Register card:** "All exceptions · n", sub "Sorted by risk score" or "Filtered: likelihood {l} × impact {i}", and a **Reset** ghost button when filtered. Toolbar with search + filter panel (Status: pending/approved/expired/rejected/closed; plus Department, Document, Risk level added beyond the mockup).
- **Table:** ID · Title (tooltip shows compensating controls) · Document §clause (lg+) · Requester avatar + name (md+) · Risk chip · Expiry (amber bold if Approved and ≤ 30 days, with "in n days" below) · Status chip + red flag icon when Expired.
- Pagination footer. Export CSV/Excel via the toolbar (EXC-07).
- **Role variations:** the Auditor sees no action buttons anywhere (read-only). The Policy Admin can't revoke (Compliance only). Configurable.

### 7.3 Exception detail: route `/exceptions/{code}`
**Mockup:** `mockup/app/exception.html`. Accessible to the requester, approvers on its workflow, the document owner, and `exceptions.view` holders (mockup `EXTRA.exception`).
- **Header card:**
  - large gold `file-warning` tile
  - code (mono, green-dark), status chip, risk-level chip
  - H2 title
  - link `POL-IT-0012 §3.4` (LTR isolated) · document title
- **Actions on the end side:**
  - If Pending and the user has an open task: **Approve** (success) and **Reject** (danger, comment required). These open the M08 decision dialog. Also "Request information".
  - If Approved and the user has `exceptions.manage`: **Request renewal** (secondary, `refresh-cw`) and **Revoke** (ghost danger, Compliance only, reason modal).
  - If Expired: **Close** (with remediation note) and **Request renewal**.
- **Body grid** `2fr | 1fr`:
  - **Main card:**
    - a facts grid (2 columns): Requester (avatar), Department, Start, Expiry (+ due label), Scope, Routing ("By risk rating")
    - divider, **Business justification** paragraph
    - **Compensating controls** as tags with a green `shield-check` icon each
    - **Exception period** timeline: track bar, progress fill to today (green, or **danger** if Expired), a "Today" marker dot, start and expiry dates at the ends. Mirrors in RTL via logical inset.
  - **Aside:**
    - **Risk position** card: a mini 5×5 matrix with the exception's cell solid + `crosshair` icon, then the score large in risk colour "/ 25 · Likelihood l × Impact i"
    - **Approval route** card: `Tracker` of the workflow steps (done / current / rejected), each with an avatar + name, from M08 instance data. Footnote: "The requester and their direct manager cannot approve alone (BR-09)."
    - A timeline card (added): `exception_event` entries.

### 7.4 Approvals › Exceptions tab: route `/approvals?tab=exceptions` (page owned by M08)
**Mockup:** `mockup/app/approvals.html` tab "Exceptions". M14 provides the row model through the subject adapter: ID · Title + `doc §clause` · Requester · Risk chip · Period (`start → expiry`) · **Decide** secondary button → detail page. The KPI "Pending decisions" includes exception tasks.

### 7.5 Exception rules: route `/setup/exception-rules` (permission `config.docs`)
**Mockup:** `mockup/app/exception-rules.html`. Nav: Document setup › Exception rules (shown in M02's Document setup group via the nav registry).
- **Policy card:** max duration (months, default 12, BR-09 cap), reminder days before expiry (default `[30]`, EXC-05), allow renewal on/off.
- **Routing rules table:** Risk level (Low / Medium / High / Critical) × Document type (Any or a specific type) → workflow template (select from M08 templates) with a preview of the approver chain; rows reorderable, first match wins; **Add rule** modal.
- **SoD notice:** a read-only callout that shows the tenant's `sod.blockSelfApproval` state (owned by M01) and links to the Roles screen.
- Saving is versioned via M02 config history (ADM-10).

**States for all screens:** loading skeletons (KPIs, matrix, table), empty (`ScreenState empty`: "No exceptions yet" with a CTA "Request exception" when allowed), error with retry, forbidden. Feature flag off → the nav items are hidden and the routes return the `forbidden` state.
**EN/AR:** titles in both languages. Display in the UI language with fallback. Clause numbers and codes are LTR-isolated. Slider labels mirror. The risk-matrix axes mirror (likelihood axis on the start side).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M14-US-01 | As an **employee**, I want to request an exception to specific clauses with justification, scope, risk and compensating controls so that I can work legitimately outside a rule for a limited time. | EXC-01 |
| M14-US-02 | As a **compliance officer**, I want exceptions routed automatically by risk and document type so that high-risk waivers reach senior approvers. | EXC-02 |
| M14-US-03 | As the **organisation**, I need requesters not to approve their own exception, and their direct manager not to approve it alone, while our SoD policy is ON, so that waivers stay independent. | BR-09 |
| M14-US-04 | As an **approver**, I want to approve or reject an exception with full context (clause, risk position, controls, period) so that I can decide quickly. | EXC-02, WF-03 |
| M14-US-05 | As a **requester**, I want to see the status, risk and expiry of my exceptions so that I know where they stand. | EXC-03, PRT-01 |
| M14-US-06 | As a **requester and document owner**, I want a reminder 30 days before expiry and a one-click renewal that re-runs approval so that nothing lapses silently. | EXC-05 |
| M14-US-07 | As a **compliance officer**, I want expired exceptions flagged and kept in the register until closed so that I can chase remediation. | EXC-06 |
| M14-US-08 | As a **compliance officer**, I want a register with a risk matrix and filters (document, department, risk, age, status) and export so that I can report on exceptions. | EXC-07 |
| M14-US-09 | As a **compliance officer**, I want to revoke an approved exception early with a reason so that I can respond to new risk. | §6.5 |
| M14-US-10 | As the **system**, I want exceptions on a retired document closed automatically so that the register stays accurate. | BR-22 |
| M14-US-11 | As a **policy administrator**, I want to set the max duration, reminder days and routing rules without code so that the process fits our policy. | EXC-02, EXC-04, ADM-07 |

## 9. Acceptance criteria

**M14-US-01: request**
- **Given** I'm an Employee and POL-IT-0012 is Published and visible to me, **when** I submit a request for clauses 3.4 and 3.5 with likelihood 2, impact 2, start 2026-12-10 and 6 months, **then** EXC-00nn is created Pending with `expiry 2027-06-10`, `risk_score 4`, `risk_level low`, a workflow instance is started, audit `exception.submitted` is written, and the toast shows.
- **Given** the slider values change, **then** the risk badge updates live: score, level text and colour.
- **Negative:**
  - A Draft or Retired document isn't selectable and the API returns `422 document_not_published`.
  - A duration of 13 months returns `400 exception_duration_exceeds_max` (EN and AR message).
  - Missing justification or clause returns field errors.
  - A Restricted document I'm not assigned to is invisible and returns `404`.
  - Users without `exc.request` (e.g. holding only the Auditor, Tenant Admin or Investigator template) don't see "Request exception" and get `403` from the API.

**M14-US-02: routing**
- **Given** rules: High/Critical → "Owner → Compliance → CIO"; Medium → "Owner → Compliance"; Low → "Owner", **when** a likelihood 3 × impact 5 (15, high) request is submitted, **then** the instance uses the 3-step template, matching the mockup tracker "Document owner → Compliance officer → CIO (high risk)".
- **Given** a document-type-specific rule exists for (Standard, High), **then** it takes precedence over the risk-only rule.
- **Given** the routing rules change, **then** in-flight exceptions keep their original template (WF-11, inherited from M08).

**M14-US-03: separation of duties (policy ON and OFF)**
- *All criteria in this block assume the SoD policy is ON unless stated.*
- **Given** the requester is the document owner, **then** the owner step resolves to the department head (or the configured fallback), never the requester, and an integration test asserts the requester never receives a task.
- **Given** the only resolved approver would be the requester's direct manager, **then** an extra independent step (Compliance) is inserted before start, and the instance metadata records `sod_adjusted: true`.
- **Given** someone forges an approval API call as the requester, **then** the response is `403 sod_violation` and it is audited.
- **Policy OFF. Given** a tenant admin turned the policy off, **when** the requester holds `exc.approve` and is resolved as an approver, **then** the decision is accepted, the approval record carries `sod_disabled: true`, no extra independent step is inserted, and the exceptions report shows the flag.
- **Negative:** a user without `exc.approve` gets `403` regardless of the policy.

**M14-US-04: decision**
- **Given** I hold the current task, **when** I open the detail page, **then** I see Approve/Reject, the risk position, controls, period and the route with my step marked current.
- **When** I reject without a comment, **then** the response is `400`. With a comment, the status becomes Rejected and the requester is notified (M07).
- **When** the final step approves, **then** the status becomes Approved, `decided_at` is set, `Exc.Approved` and the `exception.approved` webhook fire, and the period timeline shows the progress to today.

**M14-US-05: my requests**
- **Given** the seeded requester u26, **then** My Requests › Exceptions lists exactly their exceptions with the correct chips, and the section count equals the table rows.
- **RTL:** in Arabic the secmenu is on the right, `§3.4` codes stay LTR, and the chips read correctly.

**M14-US-06: expiry reminder and renewal**
- **Given** Approved EXC-0036 expires 2026-12-20, **when** the sweep runs on 2026-11-20 at 08:00 Riyadh time, **then** one `Exc.Expiring{daysLeft:30}` goes to the requester and the document owner, and running the sweep again sends nothing.
- **When** the requester clicks **Request renewal** and submits 6 months, **then** a renewal exception (`renewal_of = EXC-0036`) is Pending with a fresh workflow, and the original stays Approved.
- **When** the renewal is approved, **then** the original becomes Closed (`renewed`) and the renewal Approved with start = original expiry + 1 day.
- **Given** the renewal is rejected, **then** the original continues to its expiry.

**M14-US-07: expiry**
- **Given** Approved EXC-0039 expires 2026-11-01, **when** the sweep runs on 2026-11-02, **then** the status is Expired, `Exc.Expired` and the webhook fire, the register row shows the Expired chip plus a red flag, and the KPI "Expired — action needed" counts it.
- **When** Compliance closes it with the note "Vendor contract ended", **then** it's Closed and leaves the KPI.

**M14-US-08: register**
- **Given** the seed, **then** the matrix cell (l=4, i=5) shows 1 and clicking it filters the register to EXC-0041 only, with sub "Filtered: likelihood 4 × impact 5" and Reset visible.
- **Given** I filter Status = Pending and export CSV, **then** the file contains only Pending rows with code, title, document, clause(s), requester, department, risk, start, expiry, status and age in days. The export is audited (`export.exceptions`).
- **Given** I'm an Employee calling `GET /exceptions`, **then** I get only my own (scope `Own`), never others (SDC-05).

**M14-US-09: revoke**
- **Given** I'm Compliance on an Approved exception, **when** I revoke with a reason, **then** it's Revoked (terminal), the requester and owner are notified, and audit holds the reason.
- **Negative:** a Policy Admin (without `exception.revoke`) gets no button and `403`. Revoking a Pending exception returns `409 invalid_transition`.

**M14-US-10: auto-close on retire**
- **Given** 2 Approved and 1 Pending exception on STD-IS-0004, **when** `Pub.DocumentRetired` arrives, **then** all 3 are Closed with reason `document_retired`, the pending workflow is cancelled, and redelivering the event changes nothing (SDC-07).

**M14-US-11: settings**
- **Given** the Policy Admin sets the max duration to 6 months, **then** the request modal offers only 3 and 6, and the API rejects 12.
- **Given** reminder days are set to `[30, 7]`, **then** two reminders fire at those offsets.

## 10. Expected result (demo script)
1. As **Sara (Employee)**, open a published policy → "Request exception" (or My Requests → Request exception). Fill clause 3.4, likelihood 3, impact 5 and watch the badge turn **High · 15** in red. Submit.
2. As **Dr. Faisal (Approver)** or the resolved owner, Approvals › **Exceptions** tab shows it with a **Decide** button. Open it: header, risk position, controls and an approval route with 3 steps. Approve.
3. As **Lina (Compliance)**, approve step 2, then the CIO step: the status turns **Approved**.
4. Compliance › **Exceptions**: the KPIs update. Click the matrix cell 3×5 to filter. Reset. Export CSV.
5. Dev clock +5 months: the expiry reminder email appears in Mailpit. As Sara, click **Request renewal**, and the renewal appears as Pending.
6. Dev clock past expiry with the renewal still pending: the original shows **Expired** + flag. Compliance **Closes** it with a note.
7. Retire STD-IS-0004 (M09). Its exceptions all show **Closed — document retired**.
8. Try to approve your own exception via the API: `403 sod_violation`.

## 11. Seed data
- All 10 exceptions from `mockup/data/mock.js` `exceptions[]` (EXC-0029 … EXC-0049) with their documents, clauses, requesters, units, l/i, statuses, dates and compensating controls (split `controls_en/ar` on `;`).
- Routing rules: Low → owner; Medium → owner + Compliance (u06); High/Critical → owner + Compliance + CIO (u14).
- Workflow instances for the pending ones (EXC-0047, 0048, 0049) at step 2 (Compliance), so the demo approver has tasks.
- Settings: max 12 months, reminders `[30]`.
- `M.trends.exceptions` drives the KPI sparkline history (store as monthly snapshots for M17).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Risk score and level boundaries (4→low, 5→medium, 9→medium, 10→high, 16→high, 17→critical); every legal and illegal state transition; expiry computation at month ends; routing-rule precedence; SoD adjustment cases |
| Integration | Submit → M08 instance (real engine in-process) → approve chain → Approved; reject path; renewal flow; expiry sweep idempotency and TZ; retire auto-close; cross-tenant sweep; export audited |
| Permission matrix | 10 roles × {request, view register, view detail (own / other), decide, revoke, close, settings}: allowed and denied |
| E2E (Playwright) | Request modal with live risk badge; approver decides from Approvals; register matrix filter; detail timeline in RTL; at 375 px (the modal scrolls, sliders usable) |
| Accessibility | Sliders have `aria-valuetext` ("Likelihood 3 of 5"); matrix cells are buttons with labels "Likelihood 4, impact 5: 1 exception"; axe clean |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] The state machine is unit-tested to 100% of the transitions in SRS §6.5
- [ ] No duplicated workflow logic: routing uses M08 only (an architecture test asserts there are no task tables in `exc`)
- [ ] Screens match `requests.html` (exceptions section + modal), `exceptions.html`, `exception.html` and the Approvals exceptions tab in the DESIGN.md style, EN/AR × light/dark, signed off by the product owner
- [ ] Webhook payloads documented for M20 (`exception.approved/.expiring/.expired`)
