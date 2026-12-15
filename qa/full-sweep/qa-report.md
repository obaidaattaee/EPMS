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
| FS-ENV-1 | Blocker (environment) | all | whole stack | Run the dev Compose stack next to the other projects' containers on this Docker VM (5.8 GiB) | api, worker and Keycloak stay up | All three were OOM-killed within 4 minutes and did not come back (no restart policy in dev). Docker VM: 5.787 GiB total; other projects' containers (awarex-*, testcontainers, unnamed build containers) used ~4 GiB at the time | `docker inspect` → `OOMKilled=true exit=137` for epms-api-1 (16:53:07Z), epms-worker-1 (16:51:59Z), epms-keycloak-1 (16:49:28Z) |

Suggested fix: give the Docker VM ≥ 9 GiB (PROGRESS.md documents 9 GB) or stop unrelated stacks; consider `restart: unless-stopped` and `mem_limit` for api/worker/keycloak in `compose.yaml` so a dev OOM self-heals.

## M01 Identity & access
Persona: Abdullah (tenant admin). Page: `/users`.

- KPI tiles (Active 2,560 · External 87 · MFA 90% · Leavers 19) and the first 200 rows load; Invite user dialog opens with required-field markers.

| ID | Severity | Persona | URL | Steps | Expected | Actual | Evidence |
|---|---|---|---|---|---|---|---|
| FS-M01-1 | Major | Tenant admin | `/users` | Type `sara.alq` (an existing seeded user, sara.alqahtani@nour.example) in "Search name or email…" | Sara's row is found (server-side search over all 2,588 users) | Table becomes empty with no empty-state text, footer still says "1–200 of 2588" with Load more; no request is sent, so search filters only the 200 rows already loaded | Network: no `/iam/users?…q=` call on typing; only `GET /api/v1/iam/users?limit=200` |
| FS-M01-2 | Unconfirmed | Tenant admin | `/users` → Invite user | Open Invite user | Role checkboxes listed under "Roles" | "Roles" section empty; `GET /api/v1/iam/roles` → 500 (×3, empty body). Happened while the API was being OOM-killed, so could not be re-checked — retest when the stack is up | network log |
