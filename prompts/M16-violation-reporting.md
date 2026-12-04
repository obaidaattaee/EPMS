# M16 · Violation and Concern Reporting

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase D (Compliance) · Depends on: M00, M01, M02, M03, M07 · Blocks: M17 (violation trends RP-09), M20 (VIO-05 ITSM push).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

This module is the **speak-up channel**. Employees, and if enabled anonymous people, report suspected violations linked to a policy. A **restricted investigation team** triages and investigates them, and outcomes feed aggregated trend reports. **Confidentiality is the product.** A leak of a reporter's identity or case details is a critical defect.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, kernel services, **SDC-01…22** |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/DESIGN.md` | Tokens, chips, chat bubbles, stepper |
| `docs/00-SRS.md` §4.14 (VIO-01..05), BRD BR-14 (traceability), §6.1/6.2 (Violation Case: `reporter_id` nullable, `anonymous_key_hash`, restricted access), §10 rows "Report violation" and "Manage violation cases", AUD-01 (reads of restricted content are audited), NFR-PRV-01 | Requirements |
| `docs/13-implementation-roadmap.md` (M16 card) | Scope and exit criteria |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts |
| `mockup/app/requests.html` (section `reports` + "Report a concern" modal), `mockup/report-followup.html` (public anonymous follow-up), `mockup/app/cases.html`, `mockup/app/case.html`, `mockup/app/speakup-settings.html` | Screens to port |
| `mockup/js/shell.js` (`NAV` › Cases: investigator only; Me › My Requests), `mockup/js/app.js` (`PERMS`: `report` for every role except auditor/tenant_admin, `cases` for investigator) | Permission model |
| `mockup/data/mock.js` `cases[]` | Seed data |

**All system design constraints SDC-01 … SDC-22 apply.** The critical ones here: SDC-05 (case visibility only for the case team, enforced in the query), SDC-13 (no case content in emails or push), SDC-22 (no case text or reporter data in logs), SDC-03 (every read of a case is audited), SDC-12 (evidence files scanned).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. Let any permitted user, or an **anonymous** reporter when the tenant enables it, **report a concern** linked to a document, with category, description and evidence.
2. Give anonymous reporters a **case key** that is the *only* way to follow up and exchange messages. Their identity is never stored.
3. Give the **investigation team** a restricted case workspace: triage, assignment, status flow, two-way messages with the reporter, private notes, evidence, outcome.
4. Feed **anonymized aggregates** (counts by category, document and outcome) to trend reports.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| VIO-01, BR-14 | Report a concern (named or anonymous, if enabled per tenant) linked to a document (optional but encouraged; pre-filled from a document page) |
| VIO-02 | Anonymous reporters receive a **case key** (e.g. `VC-6F2X-38`) to follow up and exchange messages **without revealing identity**. A public page needs no login. |
| VIO-03 | Case status: New → Triage → Investigating → Closed-Substantiated / Closed-Unsubstantiated. Assigned investigator, notes, evidence. **Visible only to the case team.** |
| VIO-04 | Outcomes linked to documents feed trend reports, via an anonymized aggregate contract for M17 |
| Category taxonomy | Tenant-managed categories (EN/AR) such as Conflict of interest, Data misuse, Harassment, Gifts & hospitality, Acceptable use, Expense fraud |
| Case team | Each case has an assigned investigator + optional additional case-team members. Only these users (and **no** admin role by default) can read it. |
| Named reporter view | My Requests › Reported concerns lists *named* reports with key, category, document, submitted date and status. Anonymous ones are never listed. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| VIO-05 push a case to ITSM / case-management (the "Push to ServiceNow" button) | **M20**. M16 exposes `ICaseExportService` and shows the button only when that integration is configured. |
| Violation trend charts (Analytics › Violation trends, RP-09) | **M17** (consumes `IViolationStats`) |
| Notification delivery | **M07** (M16 sends content-free notifications only) |
| HR disciplinary link from attestation | **M10** (ATT-13), not this module |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IFileService`, `INotifier`, `IFeatureFlags`, `IJobScheduler`, `IClock` | M00 | Standard. The feature flag `violations` (plan) and the tenant setting `anonymous_reporting_enabled`. |
| `IDocumentCatalogue.GetDocument(id)` (published documents visible to the reporter) | M03 | Related policy select. Anonymous reporters see **published, non-restricted** document titles only. |
| `IUserDirectory` (investigator role holders) | M01 | Assignment pickers |
| Public tenant resolution (subdomain) without a user | M00 | The anonymous pages run under tenant context with no user identity |

**Exposes**
| Contract / event | Kind | Used by |
|---|---|---|
| `IViolationStats.ByCategory(period)`, `ByMonth(period)`, `ByDocument(period)`, `OutcomeRates(period)` — **counts only, k-anonymity ≥ 3** (buckets under 3 are merged into "Other") | Contract | M17 (RP-09), Dashboard |
| `ICaseExportService.BuildPayload(caseId)` (minimal, configurable fields) | Contract | M20 (VIO-05) |
| `IMyReportsQuery.ListNamed(userId)` | Contract | M12 (My Requests) |
| `Vio.CaseCreated { caseId, categoryId, documentId? }` (no text, no reporter) | Integration event | M07 (notify the intake team), M20 webhook `violation.created`, M17 |
| `Vio.CaseStatusChanged { caseId, from, to }`, `Vio.CaseClosed { caseId, outcome, documentId? }` | Integration events | M17, M07 |
| `Vio.ReporterMessage { caseId }` | Integration event | M07 (notify the case team: "New message on case VC-…") |

## 5. Domain model (schema `vio`)

**Security design first:** the `vio` schema has its own **additional RLS policy**. A row is visible only if `current_setting('app.user_id')` is in the case team (`case_member`) **or** the request is the anonymous follow-up path bound to that case via `app.case_id` (set by the key-verification middleware). Tenant Admins, Policy Admins, Compliance and Auditors **don't** see cases unless they are case-team members. This is defence in depth on top of `IPermissionService`.

| Table | Key columns | Rules |
|---|---|---|
| `category` | `id`, `tenant_id`, `name_en`, `name_ar`, `active`, `sort` | Managed by the tenant (Investigator lead or Compliance with `cases.configure`) |
| `case` | `id uuid`, `tenant_id`, `key` (e.g. `VC-7K2P-91`, display only, **not stored in clear for anonymous cases**; see key handling), `key_hint` (last 2 characters for staff display), `anonymous bool`, `reporter_id uuid null` (**NULL when anonymous**), `category_id`, `document_id null`, `description` (encrypted with the tenant DEK), `status` (`new`/`triage`/`investigating`/`closed_sub`/`closed_unsub`), `severity null` (see gaps), `investigator_id null`, `opened_at`, `closed_at`, `outcome_finding` (encrypted), `itsm_ref null` | No IP, user agent or device data stored for anonymous reports. Timestamps are rounded to the hour for anonymous cases (reduces correlation). |
| `case_key` | `case_id`, `key_hash` (Argon2id of the normalised key), `created_at`, `last_used_at`, `failed_attempts`, `locked_until` | Anonymous **and** named cases get keys. Named reporters can also use their account. The key is shown **once**. |
| `case_member` | `case_id`, `user_id`, `role` (`investigator`/`member`), `added_by`, `added_at` | Defines the case team |
| `message` | `id`, `case_id`, `direction` (`reporter_to_team`/`team_to_reporter`), `author_user_id null` (team side only; NULL for the reporter), `body` (encrypted), `created_at`, `read_at` | The reporter side never stores an identity |
| `note` | `id`, `case_id`, `author_id`, `body` (encrypted), `created_at` | **Private:** never shown to the reporter |
| `evidence` | `id`, `case_id`, `file_id`, `uploaded_by_side` (`reporter`/`team`), `created_at` | Via `IFileService` (scan first). Files are encrypted at rest. Download only by the case team. |
| `status_history` | `case_id`, `from`, `to`, `by_user`, `at`, `reason` | Timeline |

**Key handling (VIO-02):**
- Format `VC-XXXX-NN`: an unambiguous alphabet (no 0/O/1/I), ≥ 40 bits of entropy across the full key, generated with a CSPRNG.
- Stored only as an **Argon2id hash**. Lookup uses a separate keyed HMAC index (`key_lookup = HMAC(tenant_secret, normalised_key)`) to find the row, then Argon2 to verify.
- Rate limit: 5 failed attempts per IP per 15 min, plus per-key lockout after 10 failures (exponential). The response is the same for a wrong key and a missing case ("Case not found or key incorrect") to prevent probing.
- The anonymous follow-up session is a short-lived, case-scoped cookie (30 min idle), **not** a user session. It sets `app.case_id`.
- "We cannot recover this key for you." There's no recovery path by design.

**State machine:**

| From | To | Who |
|---|---|---|
| `new` | `triage` | intake/triage |
| `triage` | `investigating` | after assignment |
| `triage` | `closed_unsub` | dismissed at triage, reason required |
| `investigating` | `closed_sub` or `closed_unsub` | finding required |

A closed case can be **reopened** to `investigating` by the investigator lead, with a reason (audited).

**Anonymity guarantees (testable):**
- No `reporter_id`, IP, user agent, session id or device fingerprint is persisted for anonymous cases. Nothing appears in `kernel.audit_event` either: the audit actor is `actor_type='anonymous'`, `actor_id NULL`, `ip NULL`.
- Request logs for `/public/speak-up/*` strip IP and user agent at the ingress and app log level (SDC-22).
- Even an authenticated user who submits anonymously from inside the app is **not** linked. The submit endpoint ignores the session identity when `anonymous: true`, and the audit is anonymous.

## 6. API

**Authenticated** endpoints are under `/api/v1/violations`. **Public** endpoints are under `/api/v1/public/speak-up` (tenant from subdomain, no user).

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /violations/categories` | any authenticated user with `report` | Category list (localized) |
| `POST /violations/reports` `{anonymous, categoryId, documentId?, description, evidenceFileIds[]}` | `violation.report` (all roles except Auditor and Tenant Admin, per SRS §10; External users allowed) | Create a case. Returns `{ key }` **once**. `anonymous: true` is allowed only if the tenant enabled it. Idempotency key. |
| `GET /violations/my-reports` | `violation.report` | Named reports by me: key, category, document, submitted, status. **Never anonymous ones.** |
| `GET /violations/cases?status=&category=&q=&cursor=` | `cases.view` **and** case-team membership (the query returns only my cases) | Case list |
| `GET /violations/cases/kpis` | `cases.view` | Open, new (needs triage), avg days to close, % substantiated (12 mo). Computed **over my visible cases only**. |
| `GET /violations/cases/{id}` | case member | Detail. **Each call writes audit `case.read`** (AUD-01: read of restricted content). |
| `POST /violations/cases/{id}/status` `{to, reason/finding}` | case investigator (or lead) | Transitions |
| `POST /violations/cases/{id}/members` · `DELETE` | `cases.assign` (investigator lead) | Assign the investigator / add members. Audited. |
| `POST /violations/cases/{id}/messages` | case member | Message to the reporter |
| `POST /violations/cases/{id}/notes` | case member | Private note |
| `POST /violations/cases/{id}/evidence` | case member | Upload team evidence |
| `POST /violations/cases/{id}/export-itsm` | case investigator + integration enabled | Delegates to M20 (VIO-05) |
| `GET/PUT /violations/settings` | `cases.configure` | `anonymous_reporting_enabled`, intake team (users/group), categories, external-user reporting on/off |
| **Public** `POST /public/speak-up/reports` | none (tenant enabled + rate limited + optional proof-of-work/captcha that is self-hosted, no third-party calls) | Anonymous report from outside SSO (e.g. a link on the intranet) |
| **Public** `POST /public/speak-up/session` `{key}` | none | Verify the key → case-scoped cookie |
| **Public** `GET /public/speak-up/case` | case cookie | Category, status (stepper), messages (team side shows "Case team", never names) |
| **Public** `POST /public/speak-up/case/messages` · `/evidence` | case cookie | Reply / add evidence |

**Notifications (M07, content-free, SDC-13):**
- New case → intake team: "A new report was received ({key_hint}). Open EPMS to triage."
- Reporter message → case team.
- Status change → the named reporter only ("Your report {key} was updated").

No category, no description and no document title for Restricted documents.

## 7. Screens

### 7.1 My Requests › Reported concerns: route `/requests?section=reports`
**Mockup:** `mockup/app/requests.html` (section `reports`). The secmenu item **Reported concerns** (red `siren`, "Named or anonymous", count = my named reports).
- **Card:** "My reports", sub "Concerns you reported under your name", header button **Report a concern** (primary).
- **Table:** Case key (mono) · Category · Document (mono, md+) · Submitted · Status chip.
- **Footer note:** info icon "Anonymous reports are not listed here." + link "Follow up with a case key" → `/speak-up/follow-up`.

### 7.2 Report a concern modal: `?modal=report` (also opened from the document page "Report a concern" with `?doc=`)
**Mockup:** `requests.html` "Report concern" modal (large).
- Header: red `siren` tile, "Report a concern", sub "Reports go only to the restricted investigation team".
- **Anonymous switch row** (default **on** when the tenant enables anonymity; hidden otherwise): "Report anonymously" / "Your identity is not stored. You get a case key to follow up."
- Grid: **Category*** select · **Related policy** select (published documents, preselected from `?doc=`).
- **What happened?*** textarea (placeholder "e.g. Describe what you saw, when and where").
- **Evidence (optional)** dashed drop zone "Drop files here or click to upload · max 50 MB" (multi-file; shows scan status per file).
- Footer: Cancel (ghost) and **Submit** (**danger** red, `send`), matching the mockup.
- **Success view** (same modal): `done` illustration, "Report received", "Keep this key safe — it is the only way to follow up anonymously.", a **key box** (large mono, wide tracking, LTR) with a **copy** icon button, "We cannot recover this key for you.", and a primary **Close**.
- **A11y:** the key is announced via `aria-live`. Copy confirms with a toast "Copied".

### 7.3 Public anonymous follow-up: route `/speak-up/follow-up` (public; also `/speak-up/report` for the public form)
**Mockup:** `mockup/report-followup.html`.
- **Minimal header:** tenant logo tile, tenant name, "· Speak-up channel", language toggle, theme toggle. **No sidebar and no login.**
- **Key entry card** (centred, max-w 2xl):
  - violet `venetian-mask` tile, "Follow up an anonymous report", "Enter the case key you received when you submitted the report."
  - a 48 px input with centred mono text, LTR, `aria-label="Case key"`
  - **Open** primary
  - footer: green `shield-check` "No sign-in. Your identity is never recorded."
- **Case view (after the key):**
  - header card: violet tile, key (mono, green-dark), category, status chip
  - **stepper** New → Triage → Investigating → Closed (reached steps filled green-dark). The reporter sees **"Closed"** only, never substantiated/unsubstantiated, unless the tenant opts in.
  - **Messages card** "Messages with the case team": the reporter's messages as `chat-u` (end side), team messages as `chat-a` labelled "Case team" (never the investigator's name)
  - a reply input + **Send** (toast "Message sent anonymously")
  - "Add evidence" link
- **Errors:**
  - wrong key: the same generic message
  - locked: "Too many attempts. Try again later." (no countdown, to avoid leaking info)
  - session expiry: return to the key entry
- **Privacy:** this page loads no third-party resources at all (fonts self-hosted), and sends no analytics.

### 7.4 Violation cases list: route `/cases`
**Mockup:** `mockup/app/cases.html`. **Nav:** Cases › Violation cases (`siren` icon, badge = new cases assigned to me). **Investigator only** by default.
- **Header:** title, sub with a red `lock` icon: "Restricted — visible only to the assigned case team".
- **Top grid** `1fr | 340px`:
  - **Start:** 4 KPI tiles in 2 columns: **Open cases** (red `folder-open`) · **New — needs triage** (sky `inbox`) · **Avg. days to close** (violet `timer`, trend down = good) · **Substantiated (12 mo)** (gold `gavel`)
  - **End:** a "Cases by status" doughnut (cut-out 65%, legend at the end) with colours: new `#016BF8`, triage `#E9A100`, investigating `#7B3FF2`, closed_sub `#00A35C`, closed_unsub `#A8B3BC`
- **Table card:**
  - toolbar search (key/category) + filters (status, category, investigator, anonymous yes/no)
  - columns: **Case key** (mono) · **Category** (bold) · **Document** (mono, md+) · **Reporter** chip (violet `venetian-mask` "Anonymous" / slate `user` "Named"; the named reporter's identity is **not** shown in the list) · **Severity** chip (md+; see the gaps) · **Opened** "n days ago" (lg+) · **Status** chip
  - the row opens the case

### 7.5 Case workspace: route `/cases/{key}`
**Mockup:** `mockup/app/case.html` (max-w 1300).
- **Header card:**
  - large red `siren` tile, key (mono), status chip, "Anonymous reporter" chip (if anonymous), H2 category, document link + title
  - actions on the end side: **Push to ServiceNow** (secondary, `external-link`; only if M20's ITSM integration is enabled; label uses the configured system name)
  - below: a horizontal **status stepper** New → Triage → Investigating → Closed-Substantiated (filled up to the current step)
- **Main column (2/3):**
  - **Report card:** description paragraph + evidence tags (file icon + name). Click to download, audited.
  - **Tabs card:**
    - **Messages with reporter** (count): a note "The reporter's identity is never revealed in this thread." (violet mask icon), the chat thread (team = `chat-u` on the end side; reporter = `chat-a`), and a reply input + **Send**
    - **Private notes:** note cards on warning-soft with the author avatar/name/time, and a textarea "Add a private note (case team only)"
- **Aside (1/3):**
  - **Facts card:** Investigator (avatar + name), Opened, Severity, Case team (avatar stack). **Manage team** link for the lead.
  - **Outcome card:** Status select (the allowed transitions only), **Finding** textarea (required for closing; placeholder "e.g. Relationship confirmed; referred to HR"), **Save changes** primary.
- **Every open of this page writes `case.read` audit.** The page shows a subtle footer: "Access to this case is logged."

### 7.6 Speak-up settings: route `/cases/settings` (`cases.configure`)
**Mockup:** `mockup/app/speakup-settings.html`. A settings form:
- anonymous reporting on/off
- allow external users to report
- intake team picker (users/groups with the investigator role)
- categories table (EN/AR, active, order)
- public speak-up link (copyable URL)
- the ITSM push field selection (if M20 is configured)

Flag it for design review.

**States:** all lists have skeleton, empty ("No cases assigned to you"), error and forbidden states. Feature flag off → nav hidden, routes `forbidden`, public pages return a neutral 404.
**EN/AR:** categories bilingual. The key is always LTR. The chat bubbles mirror (the reporter on the start side in LTR, the end side in RTL). The reporter-facing public page is fully localized, including the error messages.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M16-US-01 | As an **employee**, I want to report a suspected violation linked to a policy, with evidence, so that misconduct is addressed. | VIO-01, BR-14 |
| M16-US-02 | As a **reporter**, I want to report anonymously and receive a case key so that I can speak up without fear. | VIO-01, VIO-02 |
| M16-US-03 | As an **anonymous reporter**, I want to follow up with my key, see the status and exchange messages without revealing who I am, so that I can add information safely. | VIO-02 |
| M16-US-04 | As a **named reporter**, I want to see my reports and their status under My Requests so that I know they're being handled. | VIO-01, PRT-07 |
| M16-US-05 | As an **investigator**, I want a restricted list of my cases with KPIs and filters so that I can manage my workload. | VIO-03 |
| M16-US-06 | As an **investigator**, I want to triage, investigate, message the reporter, keep private notes, attach evidence and record an outcome so that every case is handled properly. | VIO-03 |
| M16-US-07 | As the **organisation**, I need cases visible only to the case team, with every access logged, so that reporters are protected. | VIO-03, AUD-01, BR-11 |
| M16-US-08 | As a **compliance officer**, I want case outcomes linked to documents to feed anonymized trend reports so that I can spot policies that are often breached. | VIO-04 |
| M16-US-09 | As an **investigator lead**, I want to configure categories, anonymity and the intake team so that the channel fits our policy. | VIO-01, ADM (config) |

## 9. Acceptance criteria

**M16-US-01: named report**
- **Given** I'm Sara (Employee) on POL-IT-0012, **when** I click "Report a concern", turn anonymity off, choose "Acceptable use", describe it and attach a PDF, **then** a case is created with `reporter_id = Sara`, status `new`, the key is shown once, the intake team gets a content-free notification, and the case appears in my "My reports".
- **Negative:**
  - Users without `vio.report` (e.g. holding only the Auditor or Tenant Admin template) don't see the action and get `403`.
  - Missing description or category returns field errors.
  - An EICAR attachment is rejected before submit completes.

**M16-US-02: anonymous report**
- **Given** the tenant enabled anonymity, **when** I submit with the switch on, **then**:
  - the stored case has `reporter_id NULL`, `anonymous = true`, no IP/UA
  - the audit row has `actor_type='anonymous'`, `actor_id NULL`, `ip NULL`
  - application logs for the request contain no IP, UA, user id or session id (a test greps the captured logs)
  - the key appears once, with a copy button
- **And** the case does **not** appear in my "My reports".
- **Given** the tenant disabled anonymity, **then** the switch is hidden and the API rejects `anonymous: true` with `422 anonymous_reporting_disabled`.

**M16-US-03: follow-up**
- **Given** key `VC-7K2P-91`, **when** I open `/speak-up/follow-up` without logging in and enter it, **then** I see the category, the stepper at Triage, and the messages (the team labelled "Case team" only).
- **When** I send a reply, **then** a `message` row with `author_user_id NULL` is stored and the case team is notified (content-free).
- **Given** a wrong key, **then** I get the generic error. After 5 wrong tries from my IP in 15 minutes, the response is `429` with the generic "Too many attempts".
- **And** the key entry and the case view make **zero** third-party network requests (Playwright network assertion).
- **And** the session expires after 30 minutes idle.

**M16-US-04: my reports**
- **Given** Sara made 2 named and 1 anonymous report, **then** "My reports" shows exactly the 2 named ones, and the section count is 2.

**M16-US-05: case list**
- **Given** investigator u08 is a member of 6 cases and investigator u35 of 2, **then** u08 sees 6 rows and KPIs computed over those 6, and u35 sees 2.
- **Given** Lina (Compliance) or the Tenant Admin calls `GET /violations/cases`, **then** the result is `403` (no `cases.view`). Even if a permission is granted by mistake, the RLS policy returns 0 rows (a test switches the permission on and asserts 0 rows).

**M16-US-06: case handling**
- **Given** a `new` case assigned to me, **when** I move it to Triage then Investigating, **then** `status_history` records each change with the actor, and the named reporter (if any) gets a status notification.
- **When** I try to close it without a finding, **then** `400`. With a finding, `closed_sub` and `closed_at` are set.
- **When** I add a private note, **then** it never appears on the reporter's follow-up page (the public API response is asserted).
- **When** I message the reporter, **then** it appears on their follow-up page as "Case team".
- **Given** the ITSM integration isn't configured, **then** the Push button is hidden. Configured → the payload is built from the configured fields only, and audited (`case.exported`).

**M16-US-07: confidentiality**
- **Given** any case read, message read or evidence download, **then** an audit event with `object_type='violation_case'` is written (AUD-01).
- **Given** a user is removed from the case team, **then** their next request for the case returns `404`.
- **Given** an email, push or Teams notification about a case, **then** its rendered body contains no description, no category name and no reporter information (M07 template test with fixtures).
- **Given** the global search (M03) or the AI assistant (M22), **then** cases are **never** indexed or retrievable (an architecture test asserts `vio` registers no search indexer).

**M16-US-08: trends**
- **Given** 34 closed cases over 12 months, **then** `IViolationStats.ByCategory` returns counts per category, with any category under 3 merged into "Other", and no case ids, text or reporter data. M17's chart matches these numbers.

**M16-US-09: settings**
- **Given** I add the category "Safety / السلامة", **then** it appears in the report modal in both languages. Deactivating it hides it for new reports but keeps it on existing cases.

**RTL and responsive:** in Arabic the chat alignment mirrors, the key stays LTR, and the stepper runs right to left. At 375 px the case workspace stacks (aside under main) and the public page stays usable.

## 10. Expected result (demo script)
1. As **Sara**, open POL-IT-0012 → **Report a concern** → anonymous on → category "Acceptable use" → description → Submit. Copy the key `VC-…`.
2. Open a private window → `nour.localhost/speak-up/follow-up` → paste the key: status "New", no messages yet. Check the DB: `reporter_id` is NULL, and the audit actor is anonymous.
3. As **Khalid (Investigator)** → **Cases**: the KPIs and doughnut update, and the new case shows the Anonymous chip. Open it: "Access to this case is logged". Move it to Triage. Send "Can you share the dates?" and add a private note.
4. In the private window, refresh: the stepper is at Triage, "Case team: Can you share the dates?". Reply.
5. Khalid sees the reply. Move it to Investigating, then close it as **Substantiated** with a finding.
6. As **Lina (Compliance)**, try `/cases`: forbidden. Analytics › Violation trends (M17) shows the new count by category only.
7. As **Sara**, My Requests › Reported concerns does **not** list the anonymous case.

## 11. Seed data
- Categories: Conflict of interest, Data misuse, Harassment, Gifts & hospitality, Acceptable use, Expense fraud (EN/AR from `mock.js`).
- The 6 cases from `mockup/data/mock.js` `cases[]` with keys, documents, anon flags, investigator u08, opened dates and statuses. Add u35 as a case-team member on the first case (mockup "Case team" avatar stack).
- Seeded keys (dev only, printed in the seed log): `VC-7K2P-91` is anonymous at Triage with the 3 messages from `case.html` (`m1`–`m3`) and 2 private notes.
- Two named cases for Sara (u-employee) so My reports isn't empty. 12 months of closed cases for trend stats consistent with `M.trends.violations`.
- Tenant setting: anonymity **enabled**. Intake team = u08.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Key generator entropy and format; Argon2/HMAC lookup; lockout policy; state machine; k-anonymity bucketing |
| Integration | Anonymous submission leaves no identity anywhere (DB, audit, logs, outbox payloads); RLS on `vio` with permissions mis-granted; every case read audited; notes never exposed on the public API; content-free notifications; cross-tenant sweep incl. the public endpoints (a key from tenant A on tenant B's subdomain → generic error) |
| Security | Brute-force rate limit; timing-safe comparison; no third-party requests on public pages; CSRF on the public POSTs (double-submit with the case cookie); file scan; OWASP ZAP baseline on `/speak-up/*` |
| Permission matrix | 10 roles × {report, report anonymously, my reports, cases list, case read, case update, assign, settings} |
| E2E | Full anonymous round-trip across two browser contexts; named report in My reports; investigator workflow; EN/AR; 375 px |
| Accessibility | Key input labelled; copy announced; chat roles (`log` region); axe clean on the public pages |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] A **threat model** for the speak-up channel (anonymity, insider access, brute force, correlation) is written in `docs/security/speak-up-threat-model.md` and reviewed
- [ ] The anonymity tests (no identity in DB, audit, logs or events) run in CI on every PR touching `vio`, `kernel` logging or ingress config
- [ ] Screens match `requests.html` (reports section + modal), `report-followup.html`, `cases.html` and `case.html` in the DESIGN.md style, EN/AR × light/dark, signed off by the product owner
- [ ] The settings screen and the severity field are confirmed by the product owner (see the gaps)
