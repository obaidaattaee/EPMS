# Full browser sweep M00–M16 (senior manual QA)

Date: 2026-12-16 · Build: `main` @ 75361d9 (live dev Compose stack, dotnet watch) · Browser: Chrome (claude-in-chrome) · Tenant: `nour` (http://nour.localhost:5173), Keycloak sign-in (localhost:8081).

## Summary

| Module | Result | Notes |
|---|---|---|
| M00 Kernel & shell | Pass (2 low findings) | Shell, theme, RTL/Almarai, phone width, error card verified |
| M01 Identity & access | Partial / blocked | Users list loads; user search filters only the 200 loaded rows (FS-M01-1); roles call failed while the API was going down; rest blocked by FS-ENV-1 |
| M02–M16 | Not tested | Blocked by FS-ENV-1 (API, worker and Keycloak OOM-killed, not restarted) |

## Not tested / limits
- **M01 (rest), M02–M16: not tested.** At 16:49–16:53 UTC Docker OOM-killed `epms-keycloak-1`, `epms-worker-1` and `epms-api-1` (`OOMKilled=true`, exit 137). They stayed down for 20+ minutes; the brief forbade restarting containers, so the sweep stopped. Every `/api/*` call returns an empty 500 from the Vite proxy and sign-in is impossible (Keycloak down).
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
| FS-M00-1 | Cosmetic | Tenant admin | `/tasks` at 390 px, Arabic | Open My Tasks on a phone in Arabic | Page title "مهامي" fully visible | Title truncated to "مها…" because the header icons take the row |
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
| FS-M01-3 | Major | Tenant admin | `/security?section=mfa` | Set "Minimum password length" to 3 → Save changes | Inline error on the field (e.g. "Must be between 8 and 128") or an error toast | Nothing visible happens: the footer keeps "You have unsaved changes"; no toast, no field error. The API rejects it | `PUT /api/v1/iam/security-policy` → 400 `validation_failed` "One or more fields are invalid." with **no `errors` map**, so the UI cannot even say which field |
| FS-M01-4 | Minor | Tenant admin | `/users` → Invite user | Send an invitation while Keycloak is slow (it had just been restarted) | 503-style message "Sign-in service is unavailable, try again" and no partial state | After 19.5 s: generic toast "Something went wrong. Try again."; API logs an unhandled `TaskCanceledException` (HttpClient.Timeout 15 s on `keycloak-admin` token call) → 500. A retry succeeded (201) | api log 17:15:13Z `Unhandled exception … HttpClient.Timeout of 15 seconds` |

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
| FS-M02-2 | Minor | Policy admin | `/doc-types` at 1399 px | Add a type with a long name ("QA Standard Operating Procedure") | Table fits; row actions visible | Table becomes wider than its card (scrollWidth 1283 vs 1085) and the In use / Edit / Deactivate columns move out of view behind a horizontal scrollbar | DOM measurement |
| FS-M03-2 | Cosmetic | Policy admin | `/search?q=POL-IT` | Search an exact document ID in fallback mode | No relevance bar, or 100 % for an exact ID match | Every result shows "Relevance 0%" with an empty bar | screenshot |
| FS-M07-1 | Major | Policy admin | `/templates` | Open Notification templates | Every event has a readable name (EN and AR) | 16 events show raw i18n keys as their name: `ntf.ev.attestation.declined`, `…attestation.disciplinary`, `…attestation.team_reminder`, `…campaign.escalation`, `…framework.version_imported`, `…question.answered`, `…question.asked`, `…report.attention_reminder`, `…report.delivered`, `…report.export_ready`, `…violation.assigned`, `…violation.received`, `…violation.reporter_message`, `…violation.status_changed`, `…workflow.approved`, `…workflow.unassignable` | DOM text scan |
| FS-M07-2 | Major | Policy admin / compliance | bell, `/notifications`, Mailpit | Look at approval notifications raised for an exception (EXC-0048) | Title names the item, e.g. "Approval needed: EXC-0048 Business class for 14h+ flights" | "Approval needed: A document requires your attention", "No approver found for A document requires your attention"; e-mail subject "Reminder: approval pending for A document requires your attention" (Mailpit, to omar.alzahrani@nour.example). The fallback sentence is inserted as the document title, so the text is ungrammatical and does not say what to approve | inbox + Mailpit |
| FS-M07-3 | Minor | Policy admin | `/templates` | Edit the subject, click Save and immediately Send test to me | Test uses the text just saved (or Send test is disabled while saving) | Both requests run in parallel; the first test e-mail had the old subject. A second test after the save completed had the new one | network: `PUT …/email` pending while `POST …/test` pending |
