# M01 · Identity and access: senior QA report

| | |
|---|---|
| Module | M01 (`prompts/M01-identity-and-access.md`) |
| Build | branch `build`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Keycloak 26), 5 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10.0.100, Node 26 / pnpm 12.26, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. QA found and fixed 11 Major and 3 Minor issues (§4). Three items depend on later modules and are listed in §6. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **139 / 139 passed** (`-warnaserror` build clean) |
| Frontend Vitest: permissions 38, ui 35, web 18, api-client 5, operator 1 | **97 / 97 passed** |
| Typecheck and ESLint (incl. `epms/no-role-checks`, `epms/no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 662 keys, EN = AR |
| Playwright + axe against the dev stack (real Keycloak) | **37 / 37 passed** (16 of them new in M01) |
| Helm `lint` | pass |

New M01 acceptance tests (`M01AcceptanceTests.cs`):
- **Permission sweep:** every one of the 10 templates against all 26 M01 endpoints. A probe returns 403 if and only if the template lacks the required key; it never returns 500.
- **Custom role:** a role with only `security.manage` opens exactly the security endpoints.
- **Audit counts:** exactly one event per action, for invite, suspend, MFA reset, role create/update/delete, security policy, IdP create/disable, sign-in, failed sign-in, session revoke and sign-out.
- **No PII in logs:** sign-in logs contain neither the email nor the name.
- **Guards:** `managed_by_idp` returns 422.
- **Templates:** the API's template roles equal `packages/permissions/role-templates.json`. The TS test ties that file to `docs/srs-permission-matrix.yaml`.
- **Keycloak sync:** a policy change and an IdP change both reach Keycloak, and a Keycloak refusal (502) rolls back the database change.

## 2. Demo script walk-through (prompt §10)

Screenshots are in `qa/M01/screens/` and can be reproduced with `node qa/M01/capture.mjs`. The audit evidence is in `qa/M01/api-demo.txt`.

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Sign-in page: dark-teal brand panel, "Continue with company SSO" | Pass (EN light, AR dark) | `01`, `02` |
| 2 | Sara (employee) signs in: Work / Knowledge / Me only | Pass. A real Keycloak sign-in returns to the requested page; the cookie is HttpOnly and no token is in web storage (E2E). | `04` |
| 3 | External vendor, local account: password, then 6-digit TOTP; restricted menu | Pass. Turning on "MFA for local accounts" asks only the tenant's local users to enrol (John Carter); SSO users are not asked. Enrolment works, then the six-box code page (LTR inside the Arabic page), and a wrong code shows an error. | `05`, `23`–`26` |
| 4 | Nasser: invite a user, suspend another, that user's browser is signed out | Pass. Invite and suspend in the UI (E2E). Suspend revokes sessions (`Suspended_user_…` in BffTests). | `06`–`10` |
| 5 | Roles: matrix vs SRS §10, clone Policy Admin, SoD off with a reason and back on | Pass for the matrix, clone, assignment, API 403 and SoD. The Publish button and Approvals screen come with M08/M09 (see §6 D1). | `11`–`14` |
| 6 | Import users: upload, map, rule "Department = Finance → Line manager", dry run, import, error file | Pass. The rule gave the Finance rows the Line Manager role; the invalid row went to the error file. | `15`, `16`, `16b` |
| 7 | Security: add a second OIDC provider, IP allow-list, blocked screen | Pass. The provider is created **in Keycloak** with the tenant's organization mapper, appears on the sign-in options, and disabling it disables it in Keycloak. The self-lockout warning and the blocked screen work. | `17`–`20`, `03` |
| 8 | Profile: العربية (instant RTL), Hijri, revoke an old session | Pass. The saved language now also applies at the next sign-in on any device (QA-09). | `21`, `22` |
| 9 | `kernel.audit_event` has every action and `audit/verify` returns `ok: true` | Pass: 145 events checked, chain intact | `api-demo.txt` |

Also checked:
- A real brokered SSO sign-in through the `okta-test` IdP: the user is provisioned just in time, the tenant claim is kept, and the user lands on `/profile` as SSO.
- Keycloak sign-in continues in the language picked in the app.
- The 375 px Users table scrolls only inside its card.

## 3. Acceptance criteria coverage

| Area | Covered by |
|---|---|
| IAM-01 SSO, several IdPs per tenant | IdP wizard; `KeycloakIdentityAdmin` (import-config, instance, organization and group mappers); `Sso_users_are_provisioned_just_in_time_with_mapped_roles`; live check through okta-test |
| IAM-02 local accounts + MFA | Policy sync (password length/history, lockout, TOTP for local users only); six-box TOTP theme page; live enrolment |
| IAM-03/04 roles, templates, custom roles | Roles page E2E (clone); `Role_changes_take_effect_on_the_next_request`; template-vs-matrix test; sweep |
| IAM-05 scopes | `ScopeEvaluator` unit tests (memory, SQL and OpenSearch forms); `scope_not_allowed` |
| IAM-06 SoD | `Sod_policy_off_needs_reason_and_confirmation`; SoD unit tests; audit count |
| Users and import (US-05) | Users E2E; `User_import_commits_in_the_background_…`; `User_import_assignment_rules_…`; `role_not_grantable` |
| Sessions and BFF | BffTests: PKCE, CSRF, eviction, tenant mismatch, lockout, IP block, logout; revoke audit test |
| SDC-23 permissions only | Architecture test `No_role_name_checks_in_backend_code`; ESLint `epms/no-role-checks`; 10-template sweep |
| SDC-24 importable | `iam.users` importer with options (rules), template, dry run, error file |
| Accessibility | axe (0 serious or critical) on sign-in, Users, Roles editor, Compare matrix, Security and Profile in EN/AR × light/dark, and on the Keycloak password page in EN/AR |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Functional | Import "assignment rules" (wizard step 4, demo step 6) were static text; rules could not be set. | Kernel import options (`PUT /imports/{id}/options`, scoped `ImportContext`). The users importer applies default role(s), rules (department / job title / employment type) and existing-user handling (update/skip). Rules UI added. | `User_import_assignment_rules_…`; demo `15`–`16b` |
| QA-02 | Major | Integration | `IIdentityAdmin` only had a no-op. Security policy and IdPs never reached Keycloak, so a new IdP couldn't sign anyone in. | `KeycloakIdentityAdmin` over the admin REST API with an `epms-admin` service account (realm seed, Compose, Helm secret). | Unit tests ×3; live checks |
| QA-03 | Major | Data integrity | The Keycloak sync ran after the database commit, so a Keycloak failure left the two out of step. | The sync runs inside the transaction; a refusal returns `502 identity_provider_unavailable` and nothing is saved. | `Policy_and_idp_changes_reach_keycloak_and_roll_back_…` |
| QA-04 | Major | Security / UX | TOTP enrolment as a realm default also forced brokered SSO users to enrol in Keycloak (found in a live sign-in). | The realm default is never set. Turning on MFA for local accounts enrols only the tenant's local users without OTP. | Unit test; live: only the local vendor was asked |
| QA-05 | Major | Integration | Keycloak 26's user profile had no unmanaged-attribute policy, which puts the `organization` attribute set by IdP mappers at risk for brokered users. | `unmanagedAttributePolicy: ADMIN_EDIT` in the realm as code (and live). | Live brokered sign-in passes the tenant check |
| QA-06 | Major | Functional | IdP group claims never reached the BFF, so group→role mapping only worked with the fake IdP. | IdP `groups` mapper → `idp_groups` user attribute → token claim; the BFF unions it with `groups`. | Unit test; realm seed |
| QA-07 | Major | UI (spec) | The TOTP step used Keycloak's single field, not the spec'd six single-digit boxes (LTR, auto-advance, paste). | `login-otp.ftl` in the EPMS theme, with EN/AR strings and styles. | Screens `24`–`26` |
| QA-08 | Major | Localisation | Choosing Arabic on `/login` then continuing showed Keycloak in English (the browser's Accept-Language won). | The SPA passes `lang`, and the BFF sends it as `ui_locales`. | `Keycloak_continues_in_the_language_…`; E2E axe AR |
| QA-09 | Major | Functional | The saved language and theme were never applied at sign-in; a choice made on one device didn't follow the user. | Applied once per real sign-in; header toggles still win for the rest of the session. | E2E real sign-in (Arabic applied) |
| QA-10 | Major | Responsive | The Users page scrolled sideways at 375 px: the table pager rendered every page number. | The pager shows first/last/current ±1 with gaps, and wraps. | E2E 375 px; `pageWindow` unit test |
| QA-11 | Major | Functional | A tenant whose users had only department codes listed the same department twice ("FIN" and "Finance"), so the rule picker and invite dropdown showed duplicate codes. | Org units are grouped by code, preferring the named row. | Assertion in the import rules test |
| QA-12 | Minor | UI | The certificate expiry didn't turn red within 14 days. | Red under 14 days. | Visual |
| QA-13 | Minor | Docs (DoD) | `backend/README.md` didn't document `IScopeEvaluator`, `ISeparationOfDuties` and `IUserDirectory`. | Section with examples added. | Review |
| QA-14 | Minor | Test | The profile E2E depended on state left by an earlier run. | It resets to a known language first. | 37/37 E2E |

## 5. Non-functional review

- **Security:**
  - The browser holds no tokens (HttpOnly cookie, checked by E2E). CSRF is required on cookie mutations.
  - Return URLs are restricted to the same origin.
  - IdP secrets go to Keycloak only and are never stored or returned.
  - The Keycloak service account has only realm-management roles (view/manage realm, identity providers and users).
  - Permission-only checks are proven by the 10-template sweep. Audit counts are exact and the chain verifies.
  - Sign-in logs hold no email or name.
- **Accessibility:** axe shows 0 serious or critical issues across all M01 screens in EN/AR × light/dark, and on the Keycloak password page. The OTP boxes have per-digit labels. Icon buttons have names.
- **Localisation:**
  - 662 keys at parity, with no hard-coded UI text (lint).
  - Arabic is RTL in Almarai on both the React app and the Keycloak theme; the OTP boxes stay LTR.
  - Server messages are bilingual.
  - English plurals are avoided with neutral wording (no plural support yet).
- **Performance:** Users list is cursor-paged with server filters. Effective permissions are cached (60 s, invalidated on role change). The import runs in the background in chunks of 500.
- **Reliability:** The Keycloak sync is transactional with the database. The import commit runs as a resumable background job, and the UI keeps polling through short outages.
- **Maintainability:**
  - Architecture tests guard module boundaries.
  - Import options are a generic kernel feature any importer can use.
  - The realm, theme and clients are configuration as code.

## 6. Open items (none Blocker, Critical or Major)

| ID | Item | Why | Where |
|---|---|---|---|
| D1 | Demo step 5: "Publish button disappears" and "author opens Approvals" | Those screens belong to M09 / M08. The permission model and API 403 are proven now (sweep + custom role). | Re-walk in M08/M09 demos |
| D2 | One realm serves every tenant, so password length and lockout are realm-wide (the last saved policy applies to all tenants). MFA and IdPs are per tenant. | Keycloak password and brute-force policies are realm-level. | Decision recorded in PROGRESS; revisit with Keycloak Organizations' per-org policies or realm-per-tenant at M19 |
| D3 | Invitation e-mails | Notification delivery is M07 | M07 |
| L1 | Compose images not rebuilt in this pass | Disk (≈ 9 GB free). Changes were run from source against the Compose infrastructure. | Rebuild before M02 work starts |
