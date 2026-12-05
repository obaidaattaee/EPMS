# EPMS build progress
Current: M03 · step A · start Library & search (read prompts/M03-library-and-search.md). M02 done and tagged M02-done.
Updated: 2026-12-06

## Environment
- Prerequisites: ✅ except free disk (26 GB on C:, 60 GB recommended) — see qa/env-check.txt
- Docker resources: 9 GB RAM, 4 CPUs (WSL2 backend)
- Toolchain smoke tests passed: docker hello-world, dotnet console build, pnpm + Vite build, Playwright test
- Notes: Docker Compose ships as v5; check-prereqs.ps1 now accepts v2+

## Modules
| Module | Status | Tag | QA report | Open issues |
|---|---|---|---|---|
| M00 Kernel & shell | done | M00-done | qa/M00/qa-report.md | L1–L4 env limits, O-1, O-2 (minor) |
| M01 Identity & access | done | M01-done | qa/M01/qa-report.md | D1 (Publish/Approvals demo → M08/M09), D2 realm-wide password policy, D3 invite e-mail → M07 |
| M02 Organization & configuration | done | M02-done | qa/M02/qa-report.md | O1 working-day table owner sign-off, O2 E2E shares the demo tenant (minor) |
| M03 Library & search | todo | | | |
| M04 Authoring & templates | todo | | | |
| M05 Version control | todo | | | |
| M06 Bilingual content | todo | | | |
| M07 Notifications | todo | | | |
| M08 Workflow & approval | todo | | | |
| M09 Publishing & distribution | todo | | | |
| M10 Attestation & campaigns | todo | | | |
| M11 Training & quizzes | todo | | | |
| M12 Employee portal | todo | | | |
| M13 Review & lifecycle | todo | | | |
| M14 Exceptions & waivers | todo | | | |
| M15 Frameworks & mapping | todo | | | |
| M16 Violation reporting | todo | | | |
| M17 Reporting & dashboards | todo | | | |
| M18 Audit & evidence | todo | | | |
| M19 Operator console & subscriptions | todo | | | |
| M20 Integrations & public API | todo | | | |
| M21 Mobile apps | todo | | | |
| M22 AI assistant | todo | | | |
| M23 Hardening & go-live | todo | | | |

## Decisions made during build
- Nav visibility uses permission rules (`perm` + optional allowed scopes, `anyOf`, `allOf`) over the M01 seed keys. Checked against the mockup's role-based NAV for all 10 templates: no differences.
- Base key `self.service` (held by every template) gates My Tasks, Profile and Notifications.

- Migrations are SQL-first (embedded `*.sql` per module, tracked in `epms_meta.schema_migrations`) rather than EF migrations: RLS policies, grants and triggers are plain SQL anyway.
- Uploads go through a signed API proxy URL (`/kernel/files/{id}/content?exp&sig`) instead of a direct S3 presigned PUT, so the bucket never needs to be reachable from browsers.
- XLSX/CSV import and export use ClosedXML (MIT).
- Accessibility over exact tokens: amber chip text is #7A5A2E (DESIGN.md #946F3F gives 4.1:1 on #FFF8E0, below AA). Avatar colours and risk-matrix text were picked for ≥ 4.5:1.
- Front-end libraries beyond doc 12 §5: @tanstack/react-router (routing), @fontsource/* (self-hosted fonts), clsx.

- Readiness probes run in parallel (2 s timeout) and are cached 5 s; Keycloak is skipped only when Development + DevAuth.
- One image flag `VITE_DEV_ROUTES` (build arg) turns on dev pages and the dev identity switcher; on in Compose/CI, off in release images.
- Kernel metrics on the `Epms` meter: `epms.outbox.lag`, `epms.jobs.enqueued`, `epms.jobs.failed`; HTTP metrics tagged `tenant.id` + `module`.
- Backend tests run from `backend/` (its global.json selects Microsoft.Testing.Platform).

- Role templates are not stored in the database: they are read from `packages/permissions/role-templates.json` and copied into each tenant as ordinary roles (with `template_key`/`template_version`) so they can be edited and reset.
- Template choices for JIT users, external invitees and the baseline role are data (`defaults` in role-templates.json); C# never names a role (SDC-23). Employment type is an enum (`EmploymentKind`).
- Users endpoints accept `config.org` or `users.manage`; security/IdP endpoints accept `config.org` or `security.manage`. Assigning a role needs `roles.manage` or already covering its permissions (privilege-escalation guard).
- Non-demo tenants (test-b, new ones) are seeded with the ten dev identities so dev headers keep working; "nour" gets the 121-person demo organization.
- `iam.user.manager_id` and `iam.role.cloned_from` are DEFERRABLE INITIALLY DEFERRED so bulk inserts don't depend on row order.
- BFF: a hand-written OIDC code + PKCE client (Microsoft.IdentityModel.JsonWebTokens validates the id_token) rather than the ASP.NET OIDC handler, because the redirect URI and session are per tenant subdomain and the session lives in Valkey. Kernel extension points `IIdentitySource` (cookie → claim before tenant resolution) and `IRequestGuard` (IP allow-list, CSRF after sign-in).
- Dev Keycloak realm (`deploy/keycloak/realms`): the tenant claim `organization` comes from a user attribute (and a hard-coded IdP mapper for brokered users) instead of Keycloak Organizations membership, so the realm imports cleanly. Production maps the same claim from Organizations. "Okta (test)" is a second realm brokered over OIDC; the SAML test IdP is deferred.
- Keycloak runs with `KC_HOSTNAME=http://localhost:8081` + dynamic back channel, so the issuer is the same for browser and API.
- Saving an IP allow-list that excludes the caller's own IP is refused (`422 ip_lockout`).
- Helm refuses to render with `devAuth: true`, and CI greps every values file.
- Imports: an `IImportAuthorizer` per importer; per-job options (`PUT /kernel/imports/{id}/options`, scoped `ImportContext`) carry importer settings such as user-import assignment rules (department / job title / employment type → roles, default roles, existing users update|skip).
- Roles granted by import or invite get the narrowest default scope.
- Keycloak admin sync (`epms-admin` service account) runs inside the saving transaction: a Keycloak refusal returns 502 `identity_provider_unavailable` and rolls the change back.
- TOTP enrolment is never a realm default; turning on MFA for local accounts puts CONFIGURE_TOTP only on the tenant's local users without OTP (SSO users keep their IdP's MFA).
- D-M01-4: one realm for all tenants, so password length/history and lockout are realm-wide (last saved policy wins). Revisit at M19.
- IdP group claims reach the BFF via an `idp_groups` user attribute + token mapper; realm user profile uses `unmanagedAttributePolicy: ADMIN_EDIT`.
- `/bff/login?lang=` → Keycloak `ui_locales`; saved language/theme apply once per real sign-in.

- D-M02-1: the demo config history starts at v12/v13 (seeded, named actors), so the demo edit creates v14 and its rollback v15. Every seeded object gets a v1 "Initial configuration" so its first edit can be compared and rolled back.
- D-M02-2: metadata fields fl1–fl5 (incl. "Regulatory reference" and "Risk rating") are seeded from metadata.html, so demo step 4 opens them instead of creating them. Metadata labels are unique (case-insensitive).
- D-M02-3: seeded job titles follow the prompt (Accountant, Engineer, …) and don't have to match the free-text titles on seeded users.
- D-M02-4: approval SLA and other reminder defaults are the reminders.html values; the calendar card opens on next year in December (holidays are planned ahead).
- D-M02-5: Config history and Import center stay in the Organization menu for `config.org` (+ `users.import` for import), exactly as the mockup; Policy Admins import through Authoring › Import (M04) and the API importers they hold.
- D-M02-6: rollback restores v(N−1) as a new version; a rollback's summary names the original change only once.
- D-M02-7: SDC-08 is enforced twice: `.semgrep/sdc-08-day-offsets.yml` in the CI Semgrep step and the architecture test `No_numeric_day_offsets_in_scheduler_code` (Semgrep isn't installed locally).
- Kernel fix: import history passes the allowed importer keys as one array parameter (`ANY($1)`).

## Substitutes in use (need real credentials before go-live)
- None yet.

## Known risks
- Low disk space (about 9 GB free after M00). Keycloak, Gotenberg, Tika and OTel-LGTM images are not pulled locally; the CI `stack` job covers them. Prune with `docker builder prune -f` after image builds.
