# M01 plan — Identity and access

Source: `prompts/M01-identity-and-access.md`. Builds on M00 (kernel security framework, dev identities, import pipeline, shell).

## Build order (each step ends with green tests and a commit)
A. **Data as code**
   - `docs/srs-permission-matrix.yaml`, transcribed from SRS §10; `role-templates.json` is checked against it
   - permission catalogue with EN/AR labels and allowed scopes
B. **Iam module** (`Epms.Modules.Iam`, schema `iam`)
   - tables: user, role, role_permission, user_role, sod_policy, security_policy, session, idp_connection; role_template is a global seed
   - seed from `mockup/data/mock.js` (users, personas, the 64 external users, 19 leavers) for `nour`, plus a `test-b` admin
   - `IPermissionResolver`: DB-backed union with the broadest-scope rule, cached 60 s in Valkey and invalidated by `Iam.RolesChanged`. It replaces the template lookup in the kernel (dev headers then resolve through real roles).
   - contracts:
     - `IUserDirectory`, `IUserProvisioning`
     - `ISeparationOfDuties` (policy ON/OFF, audited decisions)
     - `IScopeEvaluator` (own/assigned/team/audience/classification; SQL fragment + OpenSearch filter, shared cases)
     - `IPermissionCatalogue`
   - guards: last admin → 409, role in use → 409, scope not allowed → 422, managed by IdP → 422, role not grantable
   - endpoints of §6 (me, preferences, sessions, users, roles, templates, effective permissions, sod-policy, permissions, idps, security-policy, lookup)
   - `iam.users` importer: mapping, rules, the grantable-role guard, chunks of 500
   - events: `Iam.*`
C. **BFF auth**
   - Keycloak realm as code (`deploy/keycloak`: realm `epms`, Organization `nour`, test SAML + OIDC IdPs, EPMS EN/AR login theme)
   - `/bff/login|callback|logout`: OIDC code + PKCE; HttpOnly session cookie, session data in Valkey; CSRF token on mutations
   - session timeout, concurrent-session eviction, IP allow-list (CIDR), JIT provisioning with group→role mapping, tenant mismatch, lockout/MFA from the Keycloak policy sync
   - DevAuth stays for tests and local dev only; CI fails if any Helm values file enables it
D. **Frontend**
   - `/login` (split brand panel, SSO chooser, local → Keycloak theme), session-expired and IP-blocked states
   - Users (KPIs, table, filters, invite/edit, effective-permissions drawer), Import users wizard (6 steps)
   - Roles matrix (editable scope popover, template chip, reset, diff, SoD card), Security (idp/mfa/sess/op), Profile (preferences, sessions)
E. **Verify**
   - unit + Testcontainers (Postgres, Valkey, Keycloak) integration
   - permission sweep over the 10 templates + a custom role
   - audit-count and no-PII tests
   - E2E + axe (EN/AR × light/dark), demo screenshots, QA report, tag `M01-done`

## Contracts exposed
`ICurrentUser` (extended), `IPermissionCatalogue`, `IScopeEvaluator`, `ISeparationOfDuties`, `IUserDirectory`, `IUserProvisioning`, `IImporter iam.users`.
Events: `Iam.UserProvisioned`, `Iam.UserUpdated`, `Iam.UserDeactivated`, `Iam.UserReactivated`, `Iam.RolesChanged`, `Iam.SessionStarted`, `Iam.SessionRevoked`, `Iam.SecurityPolicyChanged`.

## Risks
- Disk (about 9 GB free): Keycloak image ~1.3 GB unpacked; reuse it for Testcontainers.
- Keycloak 26 Organizations + SAML test IdP in Compose: a second Keycloak realm plays "Entra ID (test)" (SAML) and "Okta (test)" (OIDC), so no external IdP is needed.
