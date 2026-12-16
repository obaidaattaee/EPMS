# Full browser sweep M00–M16 (senior manual QA)

Date: 2026-12-16 · Build: `main` @ 75361d9 (live dev Compose stack, dotnet watch) · Browser: Chrome (claude-in-chrome) · Tenant: `nour` (http://nour.localhost:5173), Keycloak sign-in (localhost:8081).

## Summary

| Module | Result | Notes |
|---|---|---|
| M00 Kernel & shell | Pass | Shell, theme, RTL/Almarai, phone width, error card; FS-M00-1/2 low |
| M01 Identity & access | Pass with defects | Roles clone/edit with impact preview, invite (+ Keycloak e-mail), validation. FS-M01-3 Major (MFA policy save fails silently), FS-M01-4/5/6 Minor. FS-M01-1 fixed during sweep, FS-M01-2 not a defect |
| M02 Organization & configuration | Pass | Org unit add + duplicate check, branding live preview + contrast guard, config diff + rollback, doc type with ID preview. FS-M02-2 Minor |
| M03 Library & search | **Fail** | **FS-M03-1 Critical/Blocker**: document content 500 for every document with attachments (missing `extracted_text` column). Search fallback, Arabic normalisation, status tiles pass |
| M04 Authoring & templates | Pass with defects | Wizard, validation, editor, autosave, Arabic clause. FS-M04-1 Major (mandatory sections not enforced), FS-M04-2 cosmetic |
| M05 Version control | Pass | Timeline, redline EN/AR, side by side |
| M06 Bilingual content | Pass | Translation grid flags, mini redline, lock while in review |
| M07 Notifications | Pass with defects | Template edit/test e-mail/Mailpit, bell, inbox deep link. FS-M07-1 Major (16 raw i18n keys), FS-M07-2 Major ("A document requires your attention" as title), FS-M07-3 Minor |
| M08 Workflow & approval | **Fail** | Designer, simulate, approve/return validation pass; **FS-M08-1 Blocker**: Submit for approval → 500 (same root cause), no error shown. FS-M08-2 Minor |
| M09 Publishing & distribution | **Blocked** | Publish wizard 500 (`publish-draft`, FS-M03-1) |
| M10 Attestation & campaigns | Partial | Campaign list/detail, funnel, escalate to managers pass; employee read-and-acknowledge blocked by FS-M03-1 |
| M11 Training & quizzes | Partial | Builder, preview (100 %), statistics pass; taking the quiz blocked by FS-M03-1 |
| M12 Employee portal | Partial | My Tasks hero/ring/feed, Library, phone width pass; Read → content fails (FS-M03-1). FS-M12-1 Minor |
| M13 Review & lifecycle | Pass | KPIs, heatmap filter, remind owners (dedupe), record outcome |
| M14 Exceptions & waivers | Pass | Request from document (High · 15), route, register + matrix. FS-M14-1 Minor |
| M15 Frameworks & mapping | Pass | Cards, heatmap → filtered controls, change log, auditor read-only |
| M16 Violation reporting | Pass | Anonymous report → key → follow-up page → triage/message/investigate/close; compliance forbidden; not in My Requests. FS-M16-1/2 Minor, FS-M16-3 cosmetic |

**Blocker/Critical:** FS-M03-1 (and FS-M08-1, same root cause) — one missing migration takes out reading, publishing, submitting and acknowledging. Applying `Authoring/Migrations/0005_attachment_text.sql` (re-run `migrate`) should unblock M03/M08/M09/M10/M11/M12; those flows need a retest afterwards. FS-ENV-1 mitigated by a0de93b.

**Retest 2026-12-16 (see the section at the end):** FS-M03-1 and FS-M08-1 fixed; M09 publish, M10 acknowledge, M10 My Team reminders, M12 Read, M07 preferences pass. New: FS-ENV-3 Blocker (in-flight `aud.elevated_access` missing → every document 500), FS-ENV-2 Critical (Vite serves stale locales: all M17 text raw keys), FS-M17-1 Critical (existing tenant roles lack `rpt.build`/`rpt.schedule`: no report builder or schedule), Majors FS-M04-3, FS-M17-2/3/4.

## Not tested / limits
- **Sweep 2 (17:05–17:55 UTC) blocked flows:** reading any document with attachments, publish wizard (M09), submit for approval (M04/M08), employee read-proof → quiz → acknowledge (M10/M11/M12) — all by FS-M03-1. Retest after the migration is applied.
- Not walked for time / data safety: M09 retire + undo, M10 My Team reminders (manager persona), M07 preferences save and digest, M02 import dry run and template downloads (downloads need the user's approval), M15 framework import wizard (file upload), M01 MFA enrolment/TOTP for the external user, line manager and external personas, Mailpit reminder/escalation e-mails after clock advance (no dev clock UI used).
- The API restarted every few minutes (`dotnet watch` rebuilds from other agents' edits) and Vite reloaded pages on frontend edits; every 500 or reset was re-checked after the restart before filing.
- New in-flight schema drift seen in the logs at 17:45Z: `relation "rpt.fact_document" does not exist` (M17 reporting work, not in scope here).
- *(Sweep 1, superseded by sweep 2 above)* At 16:49–16:53 UTC Docker OOM-killed `epms-keycloak-1`, `epms-worker-1` and `epms-api-1` (`OOMKilled=true`, exit 137). They stayed down for 20+ minutes, so sweep 1 stopped; sweep 2 ran after a0de93b brought the stack back. Every `/api/*` call returns an empty 500 from the Vite proxy and sign-in is impossible (Keycloak down).
- Real window resize to 390 px was ignored by the browser window, so phone width was checked in a 390 px same-origin iframe instead.
- `responseStatus` from the Performance API is 0 for aborted React-Query duplicate requests (dev StrictMode); those `ERR_ABORTED` entries are not defects.

## Findings per module

### Environment note
The API container (`dotnet watch`) restarted repeatedly during the sweep because other agents were editing backend code (`Restart is needed to apply the changes` → `Exited` → rebuild). While it restarts, the Vite proxy answers every `/api/*` call with an empty `500`, and pages show the generic "We couldn't load this" card. Every 500 below was re-checked after the API came back; only reproducible ones are filed.

## M00 Kernel & shell
Persona: Abdullah (tenant admin). Pages: `/tasks`, theme menu, language toggle, 404.

- Shell, sidebar groups, header search, bell, theme menu (Light / Dark / System) and language toggle all work. Light ↔ dark flips instantly.
- عربي: `dir=rtl`, `lang=ar`, body font `Almarai`; sidebar moves to the right, arrows on "اقرأ" buttons mirror, no Latin leftovers in `<main>` (scripted scan).
- Phone width (390 px, iframe at same origin): no horizontal overflow (scrollWidth = clientWidth), KPI tiles stack, table rows become cards.
- During an API restart the shell shows the "We couldn't load this / Try again" card (good error state, no crash).

| ID | Severity | Persona | URL | Steps | Expected | Actual |
|---|---|---|---|---|---|---|
| FS-M00-1 | Cosmetic — **fixed 89918d3** | Tenant admin | `/tasks` at 390 px, Arabic | Open My Tasks on a phone in Arabic | Page title "مهامي" fully visible | Title truncated to "مها…" because the header icons take the row |
| FS-M00-2 | Minor | Tenant admin | `/org/users` (unknown path) | Open any unknown URL under a known prefix | Header title "Page not found" | 404 card is correct but the header title still says "Organization" (الهيكل التنظيمي), taken from the first path segment |

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-ENV-1 | Blocker (environment) — **mitigated by a0de93b** (containers auto-restart after an OOM; api runs the jobs, worker stopped) | all | whole stack | Run the dev Compose stack next to the other projects' containers on this Docker VM (5.8 GiB) | api, worker and Keycloak stay up | All three were OOM-killed within 4 minutes and did not come back (no restart policy in dev). Docker VM: 5.787 GiB total; other projects' containers (awarex-*, testcontainers, unnamed build containers) used ~4 GiB at the time | `docker inspect` → `OOMKilled=true exit=137` for epms-api-1 (16:53:07Z), epms-worker-1 (16:51:59Z), epms-keycloak-1 (16:49:28Z) |

Suggested fix: give the Docker VM ≥ 9 GiB (PROGRESS.md documents 9 GB) or stop unrelated stacks; consider `restart: unless-stopped` and `mem_limit` for api/worker/keycloak in `compose.yaml` so a dev OOM self-heals.

## M01 Identity & access
Persona: Abdullah (tenant admin). Page: `/users`.

- KPI tiles (Active 2,560 · External 87 · MFA 90% · Leavers 19) and the first 200 rows load; Invite user dialog opens with required-field markers.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M01-1 | Major — **fixed during the sweep** (retest 17:12 UTC: typing sends `GET /iam/users?q=sara.alq&limit=200`, Sara is found, "1–1 of 1") | Tenant admin | `/users` | Type `sara.alq` (an existing seeded user, sara.alqahtani@nour.example) in "Search name or email…" | Sara's row is found (server-side search over all 2,588 users) | Table becomes empty with no empty-state text, footer still says "1–200 of 2588" with Load more; no request is sent, so search filters only the 200 rows already loaded | Network: no `/iam/users?…q=` call on typing; only `GET /api/v1/iam/users?limit=200` |
| FS-M01-2 | **Not a defect** (retest: `GET /iam/roles` 200, all 10 templates + custom roles listed in the dialog) | Tenant admin | `/users` → Invite user | Open Invite user | Role checkboxes listed under "Roles" | "Roles" section empty; `GET /api/v1/iam/roles` → 500 (×3, empty body). Happened while the API was being OOM-killed, so could not be re-checked — retest when the stack is up | network log |

### M01 retest after the stack came back (17:05–17:20 UTC)
- Roles & permissions: list of 10 system templates with user/permission counts; **New role** keeps Create disabled until both names are filled; created "QA Sweep Policy Admin" from the Policy Administrator template (toast "Role created", `POST /iam/roles` 201); unticked `pub.publish_retire` → **Review changes** modal ("0 users get this change… Publish, withdraw, retire All → None") → Save changes → `PUT` 200, toast "Changes saved", API shows 22 permissions. Pass.
- Security & SSO: Identity providers (Okta (test) OIDC + Local accounts), Password & MFA toggles load from `GET /iam/security-policy`.
- Invite user: empty submit shows inline "This field is required" / "Enter a valid email address" on name, e-mail, department. Valid invite (IT, Employee + QA Sweep role) → `POST /iam/users/invitations` 201, user listed with status `invited`, Keycloak "Update Your Account" e-mail in Mailpit. Pass.
- Note: Vite full-page reloads (other agents editing the frontend) reset unsaved form state several times; not filed.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M01-3 | Major — **fixed f35b5cb** | Tenant admin | `/security?section=mfa` | Set "Minimum password length" to 3 → Save changes | Inline error on the field (e.g. "Must be between 8 and 128") or an error toast | Nothing visible happens: the footer keeps "You have unsaved changes"; no toast, no field error. The API rejects it | `PUT /api/v1/iam/security-policy` → 400 `validation_failed` "One or more fields are invalid." with **no `errors` map**, so the UI cannot even say which field |
| FS-M01-4 | Minor — **fixed 89918d3 (503 idp_unavailable, "The sign-in service isn't reachable right now.")** | Tenant admin | `/users` → Invite user | Send an invitation while Keycloak is slow (it had just been restarted) | 503-style message "Sign-in service is unavailable, try again" and no partial state | After 19.5 s: generic toast "Something went wrong. Try again."; API logs an unhandled `TaskCanceledException` (HttpClient.Timeout 15 s on `keycloak-admin` token call) → 500. A retry succeeded (201) | api log 17:15:13Z `Unhandled exception … HttpClient.Timeout of 15 seconds` |

## M02 Organization & configuration
Persona: Abdullah (tenant admin). Pages: `/org`, `/branding`, `/config-history`, `/import-center`.

- Org tree: 12 departments with member counts; selecting Finance shows head, people (186), sub-units, documents owned and member cards. **Add department** under Finance: duplicate code `FIN` → toast "This code is already used."; code `QTRS` "QA Treasury"/"الخزينة اختبار" → "Changes saved", appears under Finance, department count 12 → 13. Pass.
- Branding: picking a swatch updates the app and PDF previews live; custom `#FFFF00` shows "White text on this colour is hard to read (contrast below 4.5:1)" and Save sends nothing; blue `#1E3A8A` → `PUT /adm/branding` 200, toast "Branding saved. Everyone sees it on their next page load", shell `--brand` updated after reload (G-M02-1 is fixed). Pass.
- Config history: the branding change is listed with a `- primaryColor "#00684A"` / `+ "#1E3A8A"` diff; **Roll back to v4** shows a preview modal, then "Rolled back. Saved as v6." with a new history row. Org-unit add (`unit:QTRS v1`) is also listed. Pass.
- Import center: 8 importer cards (Users, Org units, Locations, Job titles, Groups, Notification preferences, Approval delegations, Sample items) with Start import / Download template. Arabic: page mirrors, no untranslated labels (column lists keep value tokens such as "immediate or digest" — acceptable).
- Not run: template download and file import (downloads need the user's approval; covered by the module's automated suite).
- No new defects in M02.

## M02 (policy admin part) · M03 · M05 · M07 — persona Reem (policy admin)
Sign-in: login page → work e-mail → Keycloak local form → `/tasks` as Reem. Works.

- **M02 Document types:** Add type `QAS` "QA Standard Operating Procedure" with pattern `QAS-{DEPT}-{####}` → live "Next ID (IT department) QAS-IT-0001" → saved ("Changes saved"), 6 types. Metadata & taxonomy fields list (5 fields, Risk rating single choice, required/in-use counts) loads. Pass.
- **M03 Documents:** status tiles (Draft 2, In review 2, Approved 1, Published 22, Under revision 1, Retired 1, Archived 3); clicking "Under revision" filters to Remote Work Policy with translation "Outdated". Header search `POL-IT` → `/search?q=POL-IT` lists POL-IT-0012 and POL-IT-0004 (fallback banner "Full-text search is temporarily limited…" because OpenSearch is off — expected). Arabic `امن المعلومات` (without hamza) finds Information Security Policy (normalisation works). Pass with notes.
- **M05 Versions:** POL-IT-0012 › Versions shows v4.0 In review (Major), v3.1 Published (Minor, lock), v3.0/v2.0 Superseded with "Restore as draft", v1.0 Archived. Compare v3.1→v4.0: AI-draft summary, chips "1 added · 2 modified · 0 removed · 0 moved", clause redline; **ع** shows the Arabic redline and Side by side aligns rows RTL. Pass.
- **M07 Notifications:** templates list with channels/languages/30-day delivery; edit subject → Save (`PUT` 200, version 2) → Send test → Mailpit "[TEST] Action needed: acknowledge Acceptable Use Policy today" to reem.aldosari@nour.example, branded "Nour Holding Co.", no policy text. (Subject restored afterwards, version 3.) Bell shows 2 unread, "View all" → `/notifications` Inbox/Preferences tabs; clicking an item deep-links to `/exceptions/EXC-0048`. Pass with defects below.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M03-1 | Critical (in-flight, schema drift) | any reader (seen as policy admin) | `/documents/POL-IT-0012` (also POL-IS-0001, STD-IS-0004) | Open a published document that has attachments | Clauses render on the Content tab | "We couldn't load this" with a trace id; no one can read these documents (blocks M10 read-and-acknowledge, M12 Read button, M11 quiz) | `GET /api/v1/lib/documents/POL-IT-0012/content` → 500; api log `Npgsql.PostgresException 42703: column a.extracted_text does not exist`. Code already reads the column but the new uncommitted migration `Authoring/Migrations/0005_attachment_text.sql` has not been applied (migrate ran before it existed). PRC-IT-0014 (no attachments) → 200. Re-run `migrate` or ship code + migration together |
| FS-M02-2 | Minor — **fixed 89918d3** | Policy admin | `/doc-types` at 1399 px | Add a type with a long name ("QA Standard Operating Procedure") | Table fits; row actions visible | Table becomes wider than its card (scrollWidth 1283 vs 1085) and the In use / Edit / Deactivate columns move out of view behind a horizontal scrollbar | DOM measurement |
| FS-M03-2 | Cosmetic — **fixed 89918d3** | Policy admin | `/search?q=POL-IT` | Search an exact document ID in fallback mode | No relevance bar, or 100 % for an exact ID match | Every result shows "Relevance 0%" with an empty bar | screenshot |
| FS-M07-1 | Major — **fixed c6034ac** | Policy admin | `/templates` | Open Notification templates | Every event has a readable name (EN and AR) | 16 events show raw i18n keys as their name: `ntf.ev.attestation.declined`, `…attestation.disciplinary`, `…attestation.team_reminder`, `…campaign.escalation`, `…framework.version_imported`, `…question.answered`, `…question.asked`, `…report.attention_reminder`, `…report.delivered`, `…report.export_ready`, `…violation.assigned`, `…violation.received`, `…violation.reporter_message`, `…violation.status_changed`, `…workflow.approved`, `…workflow.unassignable` | DOM text scan |
| FS-M07-2 | Major — **fixed 4d907d3 (exception notification source with per-recipient NTF-04 check)** | Policy admin / compliance | bell, `/notifications`, Mailpit | Look at approval notifications raised for an exception (EXC-0048) | Title names the item, e.g. "Approval needed: EXC-0048 Business class for 14h+ flights" | "Approval needed: A document requires your attention", "No approver found for A document requires your attention"; e-mail subject "Reminder: approval pending for A document requires your attention" (Mailpit, to omar.alzahrani@nour.example). The fallback sentence is inserted as the document title, so the text is ungrammatical and does not say what to approve | inbox + Mailpit |
| FS-M07-3 | Minor — **fixed 89918d3** | Policy admin | `/templates` | Edit the subject, click Save and immediately Send test to me | Test uses the text just saved (or Send test is disabled while saving) | Both requests run in parallel; the first test e-mail had the old subject. A second test after the save completed had the new one | network: `PUT …/email` pending while `POST …/test` pending |

## M08 · M09 · M10 · M13 — persona Reem (policy admin)
- **M08 Workflows:** 7 templates (Fast-track, Light, Policy — major change, Standard/procedure, three Exception routes) with steps, version and in-flight counts. Designer for "Policy — major change": lanes Unit head → Legal → parallel Compliance + Security architecture → high-risk gate; step panel (EN/AR names, assignee type, completion rule, SLA, escalation). **Simulate** POL-IT-0012 Internal/Major → "4 steps · about 11 working days", estimated approval 30 Dec 2026, assignee per step. Arabic: canvas, step panel and simulation results mirror; no English leftovers. Pass (did not publish a new template version, to keep the shared demo data stable).
- **M09 Publish:** PRC-IT-0014 (Approved) shows a Publish button and the "not published" banner, but the wizard at `/documents/PRC-IT-0014/publish` fails — see FS-M03-1 (same missing column; `GET /pub/documents/{id}/publish-draft` → 500). **Blocked.**
- **M10 Campaigns:** list with KPI tiles (3 active, 6,305 acknowledged, 45 % average, 1,083 overdue), three ring cards and the table. "Annual Code of Conduct 2026": ring 42 %, 4 document chips, funnel 9,918 → 7,190 → 6,109 → 4,164, daily chart, departments, "Not yet completed 2,403". **Escalate to managers** → confirm modal "The line managers of 2,403 people who haven't completed will be notified." → toast "Escalated to line managers". Pass.
- **M13 Reviews:** KPIs (due in 30 = 4, due in 90 = 8, overdue 2, on time 88 %), 12-month heatmap; clicking a day filters to `?date=2026-12-28` (Remote Work Policy) with "Clear day"; **Remind owners** → "Reminders sent to 6 owners (4 already reminded today)"; **Record outcome** → modal (No change / Minor / Major / Retire + notes) → No change → "Review recorded — next review on 15 Dec 2028 (in 24 months)"; overdue KPI 2 → 1, on-time 88 % → 85 %. Pass.

## M04 · M06 · M08 (submit) · M11 — persona Noura (author)
- **M04 New document:** type picker lists the 5 seeded types and the new `QAS` type with "Template sections (mandatory)" chips; Details: ID preview **POL-IT-0016**, Next with empty form → inline "Enter a title so people can find this document." / "This is required." on Category, Regulatory reference, Risk rating; Content step: Blank / Upload / Clone / From a framework template (now enabled) / Draft with AI. **Create & open editor** → `/documents/POL-IT-0016/edit` with the 8 guided sections, outline and word count. Typed an Arabic clause with "MDM" inside → clause switches to RTL, "Saved just now"; a full reload keeps the text. Pass.
- **M08 Submit:** the Submit dialog lists blockers ("Set the planned effective date", "Write the change summary in the master language") and the route preview (4 steps, Unit head → Legal → Compliance & security → Executive approval, ≈ 11 working days). Filling both and pressing **Submit** fails — FS-M08-1. Approver steps (Faisal/Khalid) could therefore not be walked.
- **M06 Translation:** POL-IT-0012 editor header chip "AR: 3 out of date"; **Translation** → `/translate?lang=ar`: progress 80 %, "3 clauses out of date", Mark translation current disabled with the warning banner; Flagged filter shows 3.2 and 3.4 "Master changed" with a mini redline and 3.5 "New clause / Not translated yet". The grid is read-only with "Translation is locked while the version is in review", which is correct for v4.0 in review; Mark updated not exercised. Pass.
- **M11 Quiz builder:** POL-IT-0012 v4.0: 2 questions linked to §3.2/§3.3, AI-draft banner, settings (pass mark 80 %, 2 attempts, randomise). Preview shows the shuffled options, all-correct → "Passed with 100 % · Preview only, nothing was recorded". Statistics drawer shows the empty state. Taking the quiz as an employee is blocked by FS-M03-1. Pass for the builder.
- **Permissions:** as Noura, `/users` shows "Not available for your role"; API `iam/users`, `iam/roles`, `violations/cases`, `adm/branding`, `ntf/templates` all → 403. Pass.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M08-1 | Blocker (same root cause as FS-M03-1) — **dialog error handling fixed f43bea5 (inline error + trace id); the 500 itself is FS-M03-1's migration** | Author | `/documents/POL-IT-0016/edit` → Submit for approval | Fill change summary + effective date, press Submit | Version goes In review, approvers notified | `POST /api/v1/wf/submissions` → 500 after ~15 s; dialog stays open with **no error message or toast** (the user just waits) | api log 17:38:34Z `42703: column a.extracted_text does not exist` |
| FS-M04-1 | Major — **fixed f43bea5** | Author | `/documents/POL-IT-0016/edit` → Submit | New policy with 7 of the 8 "mandatory" template sections still empty (only 1.1 filled) | Submit lists "Purpose/Scope/… is empty" as blockers (the type picker calls these sections mandatory) | Only effective date and change summary are blockers; an almost empty policy can be sent for approval | Submit dialog |
| FS-M04-2 | Cosmetic — **fixed 89918d3** | Author | editor side panel | Open any document in the editor at 1399 px | All side tabs readable | Tab strip "Mapping · Learning · Comments · Files · D…" is cut off; the last tab is clipped | screenshot |

## M12 · M14 · M16 — persona Sara (employee, Arabic preference)
- **M12 My Tasks:** lands on `/tasks` in Arabic: hero with Gregorian + Hijri date, "مساء الخير، سارة", 4 stat tiles, 58 % ring, overdue Acceptable Use Policy first with a green **اقرأ** button; sidebar shows only Work / Knowledge / Me. Library: category tiles and the table, favourites star. **Read** opens POL-IT-0012 but the content card fails (FS-M03-1, screenshot `FS-M03-1-employee-cannot-read.jpg`), so read-proof, quiz and **acknowledge (M10)** could not be completed. Phone width (390 px iframe): `/tasks`, `/library`, `/exceptions/EXC-0050` have no horizontal overflow.
- **M14 Request exception:** Document page → **طلب استثناء** opens the request modal (G-M12-1 is fixed). Empty submit shows Arabic field errors; clause 3.4, likelihood 3 × impact 5 → badge **15 مرتفع** in red; submit → `/exceptions/EXC-0050` Pending, High, route Document owner → Compliance officer → CIO (high risk), risk matrix cell highlighted. Compliance register (`/exceptions` as Omar): KPIs, risk matrix counts include the new request, Export CSV button. Pass.
- **M16 Speak-up:** Document → **الإبلاغ عن مخالفة** → anonymous on by default → category "الاستخدام المقبول" → description → submit (`POST /violations/reports` 201 after ≈ 20 s) → key **VC-USG8-VCX9**. `GET /violations/my-reports` does not list it (only the 2 named reports). Signed out → `/speak-up/follow-up`: wrong key → Arabic "not found" error; real key → status New, 4-step stepper, "no messages yet". Pass.

## M08 approvals · M15 · M16 investigator · permissions — personas Majed (investigator), Omar (compliance), Lina (auditor)
- **M16 Cases (Majed):** `/cases` KPIs and status doughnut; the new case CASE-0032 shows "Anonymous", masked key `VC-····-X9`, "Access to this case is logged". Start triage (confirm modal) → Triage; message "Can you share the dates?" appears in the reporter thread; Start investigation → Investigating; **Close · substantiated** requires a finding → Closed · substantiated with the finding shown. Pass.
- **Compliance permissions (Omar):** `/cases` → "Not available for your role"; API `violations/cases` 403, `iam/users` 403. Pass.
- **M08 Approve (Omar):** Approvals inbox (Documents 1 / Exceptions 3); task WT-2295 STD-IT-0011 "8 days overdue" SLA chip; Return for changes without comment → "A comment is required to reject or return."; Approve with comment → `POST …/decision` 200, task leaves the inbox, Pending 4 → 3. Pass.
- **M15 (Omar):** Frameworks cards (CSCF 72 %, PDP 77 %, Internal IT 85 %, QMS 5 % inactive toggle); Coverage heatmap per domain; clicking "Third-party 50 %" opens CSCF controls filtered to that domain; Version change log v1.0 → v2.0 with Added / Changed / Removed and impacted documents. Pass. Import wizard not run (needs a file upload).
- **M15 Auditor (Lina):** CSCF framework page shows no Add / Import / Edit / Delete controls, only the evidence-pack icon per control; counts Full 28 · Partial 11 · None 15 = 54 controls. Pass.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M14-1 | Minor — **fixed 89918d3** | Employee (AR) | Request exception modal | Submit empty, then fill every field | Field errors clear as each field becomes valid | The red "required" messages stay under the filled fields until the next submit | screenshot |
| FS-M16-1 | Minor — **fixed 89918d3** | Investigator | `/cases/CASE-0032` | Look at the case header and the reporter thread | One time zone for the page | Header says "Opened 15 Dec 2026" (tenant time, Asia/Riyadh 20:47) while the message says "16 Dec 2026, 01:47" (browser time, UTC+8): same event, two dates | screenshot |
| FS-M16-2 | Minor — **open — dev-stack latency (15–20 s on POST /violations/reports) needs profiling; the submit button now shows a spinner and stays disabled while sending (no double submit), 68c9829** | Employee | Report a concern modal | Submit an anonymous report | Confirmation within ~2 s | 15–20 s spinner before the key appears (`POST /violations/reports`) on the dev stack; no progress text, easy to double-submit | network timing |
| FS-M16-3 | Cosmetic — **fixed 89918d3** | Employee (AR) | Report a concern modal | Type an English description in the Arabic UI | Text box uses `dir="auto"` | English text is right-aligned with the final full stop on the left | screenshot |
| FS-M08-2 | Minor — **fixed 89918d3** | Compliance | `/approvals` | Approve a task | Sidebar badge drops with the Pending KPI | Page shows Pending 3, sidebar still "Approvals: 4 items" until the next poll | a11y name of the nav link |
| FS-M12-1 | Minor — **fixed 89918d3** | Employee | `/requests` at 390 px | Open My Requests on a phone | Rows become cards (M12 rule for tables on phones) | The exceptions table keeps its desktop columns; only ID and title are visible, status and dates are scrolled off inside the card | iframe 390 px |
| FS-M01-5 | Minor (unconfirmed) — **fixed 5191350 (defect confirmed: a failed /bff/logout was reported as signed out, and Keycloak's surviving SSO session answered the next sign-in for the old account; now logout only succeeds server-side, the callback rotates the session, and an IdP answer for another account than the typed e-mail forces prompt=login)** | Policy admin → author | `/login` | Sign out as Reem while the API was restarting, then sign in with Noura's e-mail | Keycloak asks for Noura's password | Landed straight back in Reem's session. Two later sign-outs ended the Keycloak session correctly, so this looks tied to a failed `POST /bff/logout` during an API restart (the client then goes to `/login?signedOut=1` without ending the IdP session). Worth a test: if `/bff/logout` fails, the user must not be told they are signed out | observed once |
| FS-M01-6 | Minor — **open — Keycloak rejects an id_token_hint signed with keys from before a realm re-import (dev-only); dropping the hint would make every sign-out show Keycloak's confirmation page, so left as is** | Tenant admin | Sign out | First sign-out after Keycloak was re-imported | Signed out | Keycloak "We are sorry… Invalid parameter: id_token_hint" page (old id_token signed with the previous realm keys); the app session was cleared but the user is left on a Keycloak error page. Fall back to `client_id` when the hint is rejected, or catch it on the login page | screenshot |

## Fix round (after the sweep)
- Fixed with a test each: FS-M01-5 (5191350, BffTests + login.test.ts), FS-M01-3 (f35b5cb, IamTests + policy.test.ts), FS-M04-1 and the FS-M08-1 dialog (f43bea5, WfTests + ContentModelTests + wf/authoring vitest), FS-M07-1 (c6034ac, EventLabelTests), FS-M07-2 (4d907d3, ExcTests: approver sees "Approval needed: EXC-… <title>", a recipient outside the exception gets the generic sentence), minor/cosmetic findings (89918d3, 68c9829; FS-M01-4 covered by KeycloakIdentityAdminTests).
- Note for FS-M04-1: submitting now requires every mandatory template section to have text (the generated revision history excepted). Integration and e2e helpers write the sections of new drafts.
- `WfTests.A_leavers_open_tasks_move_to_the_fallback` (pre-existing failure, expected 1 got 2–3): test isolation, not a double reassignment. The leaver handler moves each open task once; the assertion counted every `assignee_left` audit event for Nawaf in the shared database, which includes tasks other tests left open for the OPS head. Now scoped to the test's own task (f43bea5); WfTests + ExcTests green under the lock.
- Still open: FS-M01-6, FS-M16-2 (see rows). FS-M03-1 migration retest is with the orchestrator.

---

## Retest 2026-12-16

Date: 2026-12-16 (18:30–19:10 UTC) · Build: `main` @ 81a7b82 + uncommitted work of other agents (live dev stack, `dotnet watch` restarted the API 4 times during the session; every 500 was retried after the restart before filing) · Browser: Chrome (claude-in-chrome) · Personas: Reem (policy admin), Omar (compliance), Khalid (line manager), Noura (author), Lina (auditor), Sara (employee, Arabic).

| Item | Result | Evidence / notes |
|---|---|---|
| FS-M03-1 document content 500 | **Fixed** | `GET /lib/documents/{POL-IT-0012, POL-IS-0001, STD-IS-0004, PRC-IT-0014}/content` → 200; POL-IT-0012 renders clauses, Attachments tab lists "Acceptable use quick guide.pdf" and "Approved software list.xlsx" |
| FS-M08-1 submit for approval 500 | **Fixed** | Reem: PRC-IT-0014 New version → filled 5 clauses → Submit (minor, effective 15 Jan 2027, summary) → `POST /wf/submissions` 201; v2.1 "In review", editor locked ("editing is locked until the workflow returns it"), route Owner manager approval (Yousef Al-Malki) → Compliance review (Omar) |
| M08 approver approves (new submission) | Not completed | First step is Yousef Al-Malki, who has no dev account; Omar's inbox shows 0 documents until step 1 is decided. Approve on an existing task passed in the previous sweep (WT-2295) |
| M09 publish wizard | **Pass** | PRC-IT-0014 v2.0: Timing (publish now, translations current) → Audience (Everyone, 2,480, department breakdown) → Attestation (require acknowledgment, scroll to end + 1 min, due 14 days) → Review (">500 people" confirmation checkbox gates the button) → "Published! 2,480 acknowledgment tasks are being created", Versions tab v2.0 Published |
| M09 retire + undo | **Blocked** | Retire PRC-IS-0007 → `POST /pub/documents/{id}/retire` 200 and "Document retired. You can undo for 10 minutes" toast, but the page then fails (FS-ENV-3). Pressing **Undo** in the toast sent no request (FS-M09-3). **PRC-IS-0007 is left retired by this test** and has to be restored once the stack is healthy. FS-M09-2 |
| M10 employee acknowledges (Sara, AR) | **Pass** | My Tasks → اقرأ on the overdue Acceptable Use Policy → content loads → scroll to end 100 % + minimum reading time → أقر بذلك → confirmation dialog with checkbox → `POST /att/{id}/acknowledge` 200, panel "تم الإقرار — شكرًا لك". (First attempt 500 during an API restart, retried.) FS-M10-1 observation |
| M10 My Team reminders (Khalid) | **Pass** | `/team`: 185 members, 53 % (matches the manager dashboard), bell on a row → modal with personal note → `POST /att/team/remind` 200, toast "Reminder sent to 1 person" |
| M11 take a quiz (employee) | Not testable | No published version carries a quiz (the 2-question quiz is on POL-IT-0012 v4.0, still a draft; `trn/documents/{id}/learning` returns no training for every published document) |
| M12 Read button from My Tasks | **Pass** | Read opens `/documents/POL-IT-0012` with the content (previously FS-M03-1) |
| M07 notification preferences (Sara) | **Pass** | Preferences tab: turn off e-mail for review reminders → Save → `PUT /ntf/preferences` 200 → reload shows it off; turned back on and saved |

### Findings (retest)

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-ENV-3 | Blocker (in-flight, schema drift) | any | `/documents/PRC-IS-0007` (every document) | After 19:02Z open any document | Document loads | "We couldn't load this" + trace id; `GET /lib/documents/*`, `/lib/catalog`, `/pub/documents/{id}/status` → 500 | api log `42P01: relation "aud.elevated_access" does not exist`; new uncommitted module `backend/src/Modules/Epms.Modules.Aud/` (+ `Kernel/Migrations/0005_audit_indexes.sql`) is loaded but its migration is not applied. Same pattern as FS-M03-1: ship code and migration together / re-run `migrate` |
| FS-M04-3 | Major — **fixed 4028491, 4802d1c (editor guard redirects typing into the clause; server refuses heading/flag/key changes, duplicates and deletions)** | Policy admin | `/documents/PRC-IT-0014/edit` | In a new version, click just after a locked section heading (lock icon, e.g. "2. Scope") and type | Locked template headings can't be edited; text goes into the clause | The text is appended to the heading ("ScopeIt applies to all employees…") and the outline shows it; only Undo restores it | screenshot, outline entries "ScopeIt applies…", "Procedure stepsThe line m…" |
| FS-M08-3 | Minor — **fixed 4e4d38d** | Policy admin | Submit for approval dialog (POL-IT-0015) | Open Submit on a draft with missing metadata | Blockers name the field label | "Fill in the required field "regulatory_reference"" / ""risk_rating"" — raw field keys. (The 5× `aut.check.section_empty` lines in the same box are FS-ENV-2) | screenshot |
| FS-M09-1 | Minor — **fixed 4e4d38d** | Policy admin | `/documents/PRC-IT-0014` | Submit v2.1 for approval while v2.0 is published | Banner says a new version is in review; v2.0 stays in force | Banner "This document is not published. Only people working on it can see it." although v2.0 is published and effective | screenshot |
| FS-M09-2 | Minor — **fixed 4e4d38d** | Policy admin | Retire dialog, PRC-IS-0007 | Open Retire on a document nobody is assigned | No warning, or a neutral note | Red warning "0 people have this document assigned. Open acknowledgments will be cancelled…" | screenshot |
| FS-M09-3 | Major (unconfirmed, page was in the FS-ENV-3 error state) — **not reproducible: regression test 4e4d38d (Undo fires after the dialog is unmounted while open); PRC-IS-0007 restored (its committed, still-scheduled retirement marked undone, document stays published)** | Policy admin | `/documents/PRC-IS-0007` | Retire, then press Undo in the "You can undo for 10 minutes" toast | Retirement reverted, toast closes | No network request at all after Undo; the toast stays. Recheck once FS-ENV-3 is gone | network log empty after the click |
| FS-M10-1 | Observation | Employee | `/documents/POL-IT-0012` | Read with the panel open | Stable minimum reading time | Target shown as 1:00, then 3:00, then 1:00 across reloads (frontend was hot-reloading); the timer only advances while the pointer moves (idle time not counted — fine if intended, but nothing tells the reader) | zoom screenshots |

## M17 Reporting & dashboards

Demo script (prompt §10) mapped to seed personas: compliance = Omar, auditor = Lina, line manager = Khalid (Finance), owner = Noura, policy admin = Reem, employee = Sara.

| Area | Result | Notes |
|---|---|---|
| `/dashboard` org (Reem, Omar) | Pass with defects | Hero index 68 with 4 rings (42 / 96 / 77 / 83 %), 5 KPIs with sparklines, 12-month trend with 90 % target, status donut (draft 3, in review 2, published 22, under revision 2, retired 1, archived 3 = Documents page tiles), department bars, pipeline, risk matrix, live activity, Needs attention (14). Frameworks widget for Omar only (CSCF 72 %, PDP 77 %, Internal IT 85 % = M15). **All labels are raw keys (FS-ENV-2)** |
| Period switch | Pass | 30d / Quarter / YTD refetch all 8 widgets with `period=` (network), URL keeps `?period=qtr`, KPI hrefs carry the period |
| Drill-down | Pass | Finance chip → drawer with person/document rows (`drill?widget=departments`) → Export CSV 202 → job → file 200. Analytics heatmap Finance × Nov → drawer |
| KPI click-throughs | Pass with defect | Open exceptions → `/exceptions?period=qtr` (4 active + 4 awaiting = 8); status links go to `/documents?status=…` but don't filter (FS-M17-3) |
| Export PDF | **Fail (env)** | FS-M17-2: job stays `running` 20+ min (Gotenberg not running) |
| Export CSV / XLSX | Pass | Drill CSV and Analytics XLSX: 202 → status → `/file` 200 within 2 s |
| Needs attention remind | Pass | Omar: row bell → `POST /dashboard/remind` 200, toast |
| `/analytics` 8 sections | Pass with defects | Attestation (heatmap + drill), Reviews, Approvals, Exceptions (donut + bubble + trend), Coverage (radar), Inventory, Violations (counts only, no drill), Activity (hour × weekday heatmap). All endpoints 200 in < 100 ms |
| `/reports` | **Fail** | List of 4 saved reports, view drawer (chart), PDF/XLSX per row. **No "New report" / schedule for compliance or policy admin** (FS-M17-1) — builder, live preview, save and schedule could not be walked |
| Manager scope (Khalid) | Pass | "My team" title, team chart by person, no frameworks/risk/analytics/reports; `/analytics` and `/reports` show "Not available for your role"; API: analytics 403, `scope=org` 403 `scope_not_allowed`, frameworks 403, saved 403 |
| Owner scope (Noura) | Pass | "own" title, 3 published, 1,149 acks |
| Auditor (Lina) | Pass | Dashboard + analytics + reports visible, Export PDF present, no remind/schedule controls; `POST /dashboard/remind` 403 |
| Employee (Sara) | Pass | `/dashboard`, `/analytics`, `/reports` → "Not available for your role"; summary/analytics/saved 403 |
| Arabic RTL | Pass with defects | `dir=rtl`, layout mirrored, Arabic month names on the trend axis; FS-M17-10 |
| Light/dark | Pass | Both themes readable; hero stays dark by design |
| Phone width (390 px iframe) | Pass with defects | No horizontal overflow; FS-M17-8/9 |
| Console / network | Defects | FS-M17-11; no failed API calls apart from FS-ENV-3 and API restarts |

### Findings (M17)

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-ENV-2 | Critical (dev env) | everyone | `/dashboard`, `/analytics`, `/reports`, submit dialog | Open any M17 page | English/Arabic labels | Every M17 string is a raw key (`rpt.scope.orgTitle`, `rpt.kpi.published`, `rpt.p.qtr`, `rpt.exportPdf`, `rpt.verb.*` …) and the M04 blocker `aut.check.section_empty`. The keys are in `packages/i18n/src/locales/en.json`/`ar.json` on disk and in the container (302 `rpt.` keys), but Vite keeps serving an older transform of `/@fs/repo/packages/i18n/src/locales/en.json?import` (185 KB, 0 `rpt.` keys) even with a cache-busting query; touching the files did not invalidate it (`EPMS_WATCH_POLL=false`). Restart the `web` container (or enable polling) — a production build is not affected, but nothing M17 is readable in dev | `fetch('/@fs/repo/packages/i18n/src/locales/en.json?import&t=…')` → 0 `rpt.` matches |
| FS-M17-1 | Critical — **fixed e599552, cf4f357 (additive template upgrade v2; dev DB: Policy Admin + Compliance have rpt.build/rpt.schedule in nour and test-b)** | Compliance (Omar), policy admin (Reem) | `/reports` | Open Reports as compliance | "New report" and schedule controls (`rpt.build`, `rpt.schedule` = Y for these roles in `docs/srs-permission-matrix.yaml`) | No New report button; `GET /me` permissions contain only `rpt.view`; `POST /reports/saved` → 403 forbidden. The Nour tenant's roles were seeded before the new keys existed (`RoleTemplates` is "seed data only"), so existing tenants never get them. Demo steps 5–6 (builder, live preview, save, weekly schedule) are unreachable | `/api/v1/me` |
| FS-M17-2 | Major — **fixed 4028491, 42a0a8c (503 pdf_unavailable in seconds, job ends failed, UI says the PDF service is unavailable; same renderer for M04/M10/M15/M18)** | Policy admin | `/dashboard` → Export PDF | Click Export PDF | Job finishes, or fails within seconds with "PDF service unavailable" | Job `01a27b05-f367…` stays `status: running` for 20+ min, button spinner, no message; worker retries 10× (`gotenberg:3000` name not known — `docs` profile not started) | `GET /reports/exports/{id}`, api log |
| FS-M17-3 | Major — **fixed 4e4d38d** | Policy admin | `/dashboard` → status donut / pipeline links | Click "Published 22" | `/documents?status=published` lists the 22 published documents | Documents page ignores `?status=` and lists all 33 | screenshot |
| FS-M17-4 | Major — **fixed 42a0a8c, 4e4d38d (finished cycles, else step turnaround as on Approvals, else "—"; negative step hours clamped)** | Compliance | `/dashboard` vs `/approvals` | Compare "Approval days" KPI with Approvals "Average turnaround" | Same order of magnitude | Dashboard KPI 0 (−5.2) and Analytics › Approvals cycle line falls to 0 in Dec; Approvals page says 13.3 d. Omar approved two documents today | screenshots |
| FS-M17-5 | Minor — **fixed 42a0a8c** | Policy admin | `/dashboard` live activity | Publish PRC-IT-0014, look at Live activity | "Reem Al-Dosari published Access Management Procedure" | `actor: null` → empty "·" avatar and no name for `published` and `reviewed` events | `GET /reports/dashboard/activity` |
| FS-M17-6 | Minor — **fixed 42a0a8c (dev duplicate row removed)** | Policy admin | `/dashboard` live activity | — | One entry per decision | "Omar Al-Zahrani approved Backup & Recovery Standard" listed twice (ids `01a27ad4…` and `4bf16252…`, 1 ms apart) | activity JSON |
| FS-M17-7 | Minor — **fixed 42a0a8c (analytics "open" = approved + awaiting)** | Compliance | `/dashboard` vs `/analytics?section=exceptions` | Compare open exceptions | Same definition | Dashboard "Open exceptions 8" (active + awaiting) vs Analytics "open 4" | screenshots |
| FS-M17-8 | Minor — **fixed 4e4d38d** | all | `/dashboard` | Look at trend and status charts (desktop and 390 px) | Clean charts | ECharts' own legend is drawn inside the plot in addition to the card legend and overlaps the status donut ring; the partial-month Dec attestation value falls below the 50 % axis floor so the line runs out of the plot | screenshots |
| FS-M17-9 | Minor — **fixed 4e4d38d (labels contained/truncated); top-N fixed 6b86d84 (12 bars, the rest folded into "Others", `rpt.test.ts`)** | all | `/dashboard` departments | Desktop and 390 px | Full labels | "ormation Technology" clipped on desktop; at 390 px the department names overlap the bars. Manager variant draws one bar per person (185 bars, duplicate-looking names) with no top-N/paging | screenshots |
| FS-M17-10 | Minor — **fixed 4e4d38d (signed deltas); names fixed 6b86d84 (report labels follow the request's UI language, `RptTests.Data_driven_names_follow_the_ui_language_of_the_request`; Latin names truncate at their end with `dir="auto"`)** | Compliance (AR) | `/dashboard` | Switch to Arabic | Signed deltas read "+4", "−1"; names localised | Delta chips show "4+", "1−", "5.2−", "858+" (no LTR isolation); framework names truncated at the start ("…ntrols Framework (sample)"); department names stay English in the Arabic UI | screenshot |
| FS-M17-11 | Minor — **fixed 4e4d38d** | all | `/dashboard` | Open DevTools console | No errors | `[ECharts] Component title is used but not imported` (TitleComponent not registered) | console |
| FS-M17-12 | Minor — **fixed 4e4d38d** | Auditor | `/reports` → view "Overdue attestations by manager" | Open the report | Readable axis | Rotated x-axis labels overlap the legend | screenshot |

### Not tested (M17)
- Report builder, live preview, save, schedule weekly to "Line managers", schedule runner and Mailpit deliveries (FS-M17-1).
- PDF content in EN/AR (FS-M17-2; downloads not opened by instruction).
