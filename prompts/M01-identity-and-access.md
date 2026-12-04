# M01 · Identity and Access (core)

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase A (Foundation) · Depends on: **M00** · Blocks: M02 and every module that checks permissions or shows a user (all of them).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

M00 delivered the kernel: tenancy and RLS, `IPermissionService` (framework only), `IAuditWriter`, outbox, jobs, files, the React shell and a **dev-only fake identity** (`X-Dev-User`). M01 replaces the fake identity with the real thing.

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M00-kernel-and-shell.md` | What already exists. Reuse its kernel services; don't rebuild them. |
| `docs/12-system-architecture.md` §3.2, §3.5, §6 | Kernel services, the **BFF auth flow** (cookie session for web, bearer for mobile/API), constraints SDC-01…22. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` §3.6 | Why Keycloak 26.x with **Organizations** (one realm, one Organization per tenant). Note the SCIM caveat. |
| `docs/00-SRS.md` §4.2 (IAM-01..09), §10 (role/permission matrix), §2.3 (user classes), §6.2 (User entity), BR-02, BR-09 | The requirements. |
| `docs/DESIGN.md` | Visual language. |
| `mockup/index.html`, `mockup/app/users.html`, `mockup/app/roles.html`, `mockup/app/security.html`, `mockup/app/profile.html`, `mockup/app/user-import.html` | Screens to port. |
| `mockup/js/app.js` (`ROLES`, `PERMS`, `me()`), `mockup/js/shell.js` (`NAV`, `EXTRA`) | The mockup's role model, which mirrors SRS §10. |
| `mockup/data/mock.js` (`users`, `personas`, `orgUnits`) | Seed people. |

**All system design constraints SDC-01 … SDC-22 apply.** The most relevant here are SDC-01 (tenant), SDC-03 (audit), SDC-05 (server-side authorization), SDC-06 (SoD), SDC-17 (secrets) and SDC-22 (no PII in logs).

## 2. Module goal

Make **who the user is** and **what they may do** real:
- Users sign in through their company IdP (SAML 2.0 / OIDC) or a local account with MFA, via Keycloak, using the BFF cookie session.
- Each request carries a resolved identity, tenant, roles, permissions and attribute scopes.
- Tenant admins manage users, predefined and custom roles, and the tenant's security policy: password/MFA, session timeout, concurrent sessions, IP allow-list.
- The **permission catalogue** (granular permissions grouped by module, each with allowed scopes), **tenant-editable roles** and the **ABAC scope engine** (org unit, location, classification, explicit audience) become the single source of truth every later module calls.
- Admins **import users** from Excel/CSV through the kernel import pipeline. Directory sources (LDAP/AD, Entra ID, Okta, Google) arrive in M20 and reuse the same wizard.

**Dynamic permissions (binding decision, 4 Dec 2026).** Nothing in the code checks a role *name*. Every check is `permission (+ scope)`. A role is only a tenant-editable bundle of permissions. The predefined roles of SRS §10 are **seed templates**: each tenant gets them as editable roles, can clone them and can reset them to the template. A user may hold any number of roles, and effective permissions are the union. The UI shows and hides everything by permission. An author who also holds `wf.review_approve` or `pub.publish_retire` can approve or publish, subject only to the tenant's separation-of-duties policy (`sod.blockSelfApproval`, default ON).

The result is that users holding the seed templates see exactly the menu and actions in SRS §10, and any custom combination of permissions works without code. Every denied path returns `403` and is tested.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| IAM-01 | SSO per tenant via SAML 2.0 and OIDC, **multiple IdPs per tenant** (Keycloak identity-provider brokering linked to the tenant's Organization). IdP list + add/edit/disable in the Security screen. |
| IAM-02 | Local accounts: password policy (min length, reuse block of last 10), MFA (TOTP **and** email OTP), lockout after N failed attempts with 15-min auto-unlock, forgot-password, new-device sign-in notice. |
| IAM-04 | **Dynamic RBAC.** A granular permission catalogue grouped by module; each permission has allowed scopes (All / Own / Assigned / Team / Audience). Roles are tenant-editable bundles. The 10 SRS §10 roles (Tenant Admin, Policy Admin, Compliance Officer, Owner/Author, Reviewer/Approver, Line Manager, Employee, Auditor, Investigator, External User) are **seed templates**: editable, cloneable and resettable. Custom roles: create, clone, edit, delete. Users hold several roles, and permissions are the union. **No role-name checks anywhere.** |
| SoD policy | Tenant policy `sod.blockSelfApproval` (default **ON**). It blocks approving a version you authored or edited (BR-02) and self-approving an exception (BR-09). A tenant admin can turn it OFF with a confirmation; the change is audited and flagged in reports (M17). |
| User import | Excel/CSV user import wizard (source → config → field mapping → role/group assignment rules → dry run → confirm), implemented as an `IImporter` on M00's `IImportPipeline`. |
| Effective permissions | The Users screen shows each user's effective permissions: the union of their roles, with the role each one comes from. |
| IAM-05 | ABAC: restrict by org unit, location, classification level and explicit audience assignment. M01 provides the **scope engine and contracts**. Org/location data arrives in M02, audiences in M09. |
| IAM-07 | Per-tenant session timeout, concurrent-session limit, IP allow-list (CIDR). Users see their active sessions and can revoke them. |
| TEN-03 | Identity is tenant-bound: the token's Organization must equal the subdomain tenant (already enforced by M00; M01 supplies the real claim). |
| §10 | Full permission matrix, encoded as data + tests |
| BR-02, BR-09 primitives | `ISeparationOfDuties` service (rules evaluated by WF/EXC later). M01 owns the rule engine and the "editor of version" / "requester or direct manager" predicates via contracts. |
| TEN-01 (minimal) | Tenant + first admin created by seed/CLI (`epms tenant create`). The full operator flow is M19. |
| Profile | Personal info (read-only from HR/IdP), preferred language, calendar display preference, theme, active sessions |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| SCIM 2.0 provisioning, HR sync, deprovision within 15 min (IAM-03) | **M20**. M01 exposes `IUserProvisioning` so M20 plugs in. |
| Directory sources for user import and scheduled sync (LDAP/Active Directory, Microsoft Entra ID, Okta, Google Workspace) | **M20** (`IDirectoryConnector`), shown as extra sources in M01's import wizard |
| Time-boxed elevated access requests (IAM-06) | **M18**. The roles page shows the card read-only, data from M18. |
| Delegation of review/approval tasks (IAM-08) | **M08**. The profile "Delegation" card is rendered by M08 via a slot. |
| Multi-tenant user switching (IAM-09) | **M19** |
| Operator access approvals (TEN-09), "Operator access" section of the Security screen | **M19**. M01 renders the section container; content comes from M19. |
| Org units, locations, job titles, groups (data) | **M02** |
| Audience rules | **M09** |
| Notification delivery of security emails (new device, MFA reset) | **M07**. Until then, use M00's `INotifier` log implementation. |

## 4. Dependencies

**Consumes (from M00):** `ITenantContext`, `IPermissionService` framework, `IAuditWriter`, `IOutbox`, `IFeatureFlags`, `INotifier`, `IClock`, `IImportPipeline`, shell `<Can>`/`can()`, `<ScreenState>`, `packages/ui`. **From M02 (when present):** `IOrgDirectory`, to resolve departments and groups during import.

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `ICurrentUser` (`UserId`, `TenantId`, `Permissions` (key → scope), `Scopes`, `RoleIds` (display only, never used for checks), `PreferredLanguage`, `CalendarPref`, `IsExternal`, `AuthMethod`) | Contract | All |
| `IPermissionCatalogue` + `Permission` constants (see §5.3) | Contract | All |
| `IScopeEvaluator` (`CanSee(user, ResourceScope)` → bool; `BuildFilter(user, resourceType)` → SQL/OpenSearch filter fragment) | Contract | M03, M10, M15, M17, M22 |
| `ISeparationOfDuties` (`CheckCanApprove(userId, versionEditors[])`, `CheckCanApproveException(userId, requesterId)`, `PolicyEnabled`). Honours the tenant policy `sod.blockSelfApproval`. | Contract | M08, M14, M17 (flag in reports) |
| `IUserDirectory` (`Get`, `Find`, `GetManager`, `ListByRole`, `ListByOrgUnit`, display names EN/AR, avatar colour/initials) | Contract | All |
| `IUserProvisioning` (`Upsert`, `Deactivate`, `Reactivate`) | Contract | M20 (SCIM/HR/directory sync), M01's own user importer |
| `IImporter` implementation `iam.users` | Extension point (M00) | M02 Import center, M20 directory sources |
| `Iam.UserProvisioned`, `Iam.UserUpdated`, `Iam.UserDeactivated`, `Iam.UserReactivated`, `Iam.RolesChanged`, `Iam.SessionStarted` (login; feeds M17's user-activity report), `Iam.SessionRevoked`, `Iam.SecurityPolicyChanged` | Integration events | M02 (ownership), M07 (notify), M10 (cancel attestations, BR-18), M08 (reassign tasks, BR-18), M18 (audit views) |
| `GET /api/v1/me` | API | Shell, every screen |

## 5. Domain model (schema `iam`)

### 5.1 Tables
| Table | Key columns | Rules |
|---|---|---|
| `user` | `id uuid v7`, `tenant_id`, `keycloak_sub`, `employee_no`, `name_en`, `name_ar`, `email` (citext, unique per tenant), `org_unit_id` (nullable until M02), `manager_id`, `job_title`, `location_id`, `employment_type` (`employee`/`contractor`/`external`), `status` (`invited`/`active`/`suspended`/`deactivated`), `preferred_language` (`en`/`ar`), `calendar_pref` (`gregorian`/`hijri`/`both`), `theme_pref`, `auth_source` (`sso`/`scim`/`hr`/`local`), `last_active_at`, `created_at`, `deactivated_at` | Matches SRS §6.2. Never hard-deleted (audit references). PII columns are encrypted with the tenant DEK where they aren't needed for search (`employee_no`). |
| `role_template` | `key`, `name_en/ar`, `description_en/ar`, `permissions jsonb` (key → scope), `version` | **Global seed templates** from SRS §10. Read-only, shipped with the release. |
| `role` | `id`, `tenant_id`, `key`, `name_en`, `name_ar`, `description_en/ar`, `template_key` (nullable), `template_version`, `cloned_from`, `version`, `updated_at` | **All roles are tenant-owned and editable.** Roles created from a template show a "Template" chip and can be **reset to template**. |
| `role_permission` | `role_id`, `permission_key`, `scope` (`all`/`own`/`assigned`/`team`/`audience`/`config_only`/`view_only`) | The scope values mirror SRS §10 cell values: Y, Own, Asg, Team, Aud, "Config events", "View". |
| `user_role` | `user_id`, `role_id`, `granted_by`, `granted_at`, `source` (`manual`/`idp_group`/`scim`) | A user may hold several roles. Permissions are the union of their roles. |
| `idp_connection` | `id`, `tenant_id`, `kind` (`saml`/`oidc`), `display_name`, `keycloak_alias`, `status` (`active`/`disabled`), `cert_expires_at`, `group_role_mappings jsonb`, `created_at` | The source of truth stays in Keycloak; this mirrors it for UI and expiry warnings. |
| `sod_policy` | `tenant_id` pk, `block_self_approval` (default **true**), `changed_by`, `changed_at`, `reason`, `version` | Turning it OFF needs a confirmation and a reason. It's audited, publishes `Iam.SecurityPolicyChanged`, and M17 shows a "SoD disabled" flag on approval reports. |
| `security_policy` | `tenant_id` pk, `pw_min_length` (default 12), `pw_history` (10), `lockout_attempts` (5), `lockout_minutes` (15), `mfa_required_local` (true), `mfa_required_external` (true), `notify_new_device` (true), `session_timeout_min` (30), `max_concurrent_sessions` (3), `ip_allowlist cidr[]`, `version`, `updated_by`, `updated_at` | Pushed to Keycloak realm/Organization settings on save. Versioned (ADM-10 history comes from M02's config history via the event). |
| `session` | `id`, `tenant_id`, `user_id`, `created_at`, `last_seen_at`, `ip`, `user_agent`, `device_label`, `city` (geo-IP, optional), `revoked_at`, `revoked_by` | The BFF session store is Valkey; this table is the audit and UI mirror. |

### 5.2 Rules
- **No role-name checks.** Backend code, SQL, React and tests check permissions (+ scope) only. An architecture test (backend) and an ESLint rule (frontend) fail the build on role-key literals such as `"policy_admin"` outside seed/template files.
- **Effective permissions** are the union over the user's roles. When two roles grant the same permission with different scopes, the **broadest** scope wins (All > Team / Audience / Assigned > Own).
- **First login (SSO):** a user is created just-in-time if the IdP is active for the tenant. Roles come from `group_role_mappings` or default to `employee`. `Iam.UserProvisioned` is published.
- **Deactivated or suspended users** are refused at login and all their sessions are revoked. `Iam.UserDeactivated` is published. Downstream modules apply BR-18.
- **Local accounts** may only be created by invitation (the Users screen). External users default to the role `external` and `employment_type=external`.
- **Last admin protection:** the system refuses any change (role edit, role removal, deactivation) that would leave the tenant with no active user holding both `roles.manage` and `users.manage` (`409 last_admin`).
- **Concurrent sessions:** when the limit is exceeded, the oldest session is revoked, and the user sees "signed out elsewhere" on that device.
- **IP allow-list:** checked at the BFF on every request. Outside the list → `403 ip_not_allowed`. Mobile apps are exempt when device trust applies (noted in the mockup; implemented in M21).
- **Role changes take effect at the next request.** Permissions are cached in Valkey per user for 60 s and invalidated by `Iam.RolesChanged`.

### 5.3 Permission catalogue
Modules register their permissions through `IPermissionCatalogue`: key, module group, EN/AR label and description, and allowed scopes. The UI groups the catalogue by module. Seed keys are the SRS §10 rows plus the administration keys that dynamic roles need:

`doc.view_published`, `doc.view_drafts`, `doc.edit`, `doc.submit`, `wf.review_approve`, `pub.publish_retire`, `att.manage_campaigns`, `att.attest`, `att.view_status`, `exc.request`, `exc.approve`, `cmp.manage_mapping`, `vio.report`, `vio.manage_cases`, `ai.qa`, `ai.authoring`, `rpt.view`, `evidence.export`, `audit.view`, `config.documents` (templates, types, workflows, notifications), `config.org` (users, roles, SSO, integrations, branding), `operator_access.approve`, `users.manage`, `users.import`, `roles.manage`, `sod.policy.manage`, `security.manage`, `import.run`, plus `audit.verify` (from M00). `config.org` remains as a coarse key held by the Tenant Admin template. The granular keys let tenants split it.

The **template → permission + scope** matrix is seeded **exactly** from SRS §10 (`role_template`) and copied into each new tenant as editable roles. A test asserts that the templates equal a checked-in YAML copy of SRS §10.

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /bff/login?returnUrl=` | none | Starts OIDC auth-code + PKCE with Keycloak. `kc_idp_hint` is set when the tenant has exactly one IdP, or when the user picked "Continue with company SSO". |
| `GET /bff/callback` | none | Completes login, creates the session cookie (HttpOnly, Secure, SameSite=Lax), records `session`, audits `auth.login` |
| `POST /bff/logout` | user | Ends the session, revokes refresh tokens, audits `auth.logout` |
| `GET /api/v1/me` | user | `{ user, tenant, roles[], permissions{key:scope}, flags, preferences, csrfToken }`, used by the shell for nav and `can()` |
| `PATCH /api/v1/me/preferences` | user | `preferredLanguage`, `calendarPref`, `themePref` |
| `GET /api/v1/me/sessions` · `DELETE /api/v1/me/sessions/{id}` | user | List and revoke own sessions |
| `GET /api/v1/iam/users?q=&orgUnit=&status=&source=&role=&cursor=` | `config.org` | Users list (search name/email; filters as in the mockup) |
| `GET /api/v1/iam/users/{id}` | `config.org` or self | Detail |
| `POST /api/v1/iam/users/invitations` | `config.org` | Invite a local or external user: `nameEn*`, `nameAr`, `email*`, `orgUnitId*`, `roles[]` |
| `PATCH /api/v1/iam/users/{id}` | `config.org` | Edit roles, org unit (manual override), status |
| `POST /api/v1/iam/users/{id}/suspend` · `/reactivate` · `/reset-mfa` | `config.org` | Admin actions. Each is audited and triggers a notification. |
| `GET /api/v1/iam/roles` · `GET /api/v1/iam/roles/{id}` | `roles.manage` | Roles with permission+scope grid |
| `POST /api/v1/iam/roles` (body: `cloneFrom?`, names, permissions) · `PUT /api/v1/iam/roles/{id}` · `DELETE /api/v1/iam/roles/{id}` · `POST /api/v1/iam/roles/{id}/reset-to-template` | `roles.manage` | Any role is editable, templates included. Deleting a role that is still assigned → `409 role_in_use`. |
| `GET /api/v1/iam/role-templates` | `roles.manage` | The SRS §10 templates |
| `GET /api/v1/iam/users/{id}/effective-permissions` | `users.manage` or self | Union of roles; each permission with its scope and source role(s) |
| `GET /api/v1/iam/sod-policy` · `PUT` | `sod.policy.manage` | `{ blockSelfApproval, reason }`. Turning it OFF requires `reason` and `confirm: true`. |
| User import | `users.import` | Runs through M00's `/api/v1/kernel/imports` with importer key `iam.users`: template download, upload, mapping, dry run, commit, error file. |
| `GET /api/v1/iam/permissions` | `config.org` | Catalogue with EN/AR labels and allowed scopes |
| `GET /api/v1/iam/idps` · `POST` · `PUT /{id}` · `POST /{id}/disable` | `config.org` | Identity providers. SAML metadata URL or XML upload; OIDC discovery URL + client credentials (stored in the vault, never returned). |
| `GET /api/v1/iam/security-policy` · `PUT` | `config.org` | Password/MFA/session/IP policy (`If-Match` required) |
| `GET /api/v1/iam/users/lookup?q=` | user | Lightweight people picker (name, avatar, unit) for other modules. Respects scope rules; external users can't enumerate. |

**Integration events published:** see §4. **Consumed:** `Adm.OrgUnitChanged` (to refresh cached unit names), and later `Hr.*` from M20 via `IUserProvisioning`.

## 7. Screens

All screens use the shell from M00. Routes mirror the mockup. Only users with `config.org` see the Organization group, matching the mockup's `tenant_admin` nav.

### 7.1 Sign-in (`/login`). Mockup: `mockup/index.html`
- **Layout:** split screen.
  - **Start panel** (hidden under 1024 px): flat `teal-deep` brand panel with the logo tile, "EPMS · Enterprise Policy Management", headline "Every policy. Every approval. Every acknowledgment — in one place.", sub-paragraph, four feature rows (icon + title + description: Bilingual by design, Proof not promises, Framework mapping, Grounded AI assistant). Footer chips: "Data hosted in KSA region" (actual region from tenant), "TLS 1.3 · AES-256", "English · العربية".
  - **End panel:** language and theme toggles at the top. A tenant card (logo initial, "Welcome to", tenant name from the subdomain).
- **Step 1 `login`:** "Sign in" heading and subtitle. A primary pill **"Continue with company SSO"** (hidden if the tenant has no active IdP). Divider "or use a local account" (hidden if local accounts are disabled for the tenant). Email + password fields, "Forgot password?" link, "Continue" button.
  - **Implementation:** the React page is a thin launcher. SSO calls `/bff/login?idp=`. Local credentials are entered on **Keycloak's themed login page** (`deploy/keycloak/themes/epms`, EN/AR, same DESIGN.md tokens) so passwords never touch the SPA. The React screen and the Keycloak theme must look like one flow.
- **Step 2 `mfa`:** "Two-step verification", 6 single-digit inputs (`dir="ltr"` even in Arabic, auto-advance, paste fills all), "Verify and sign in". A back link. Implemented in the Keycloak theme (TOTP / email OTP authenticators).
- **The persona picker step in the mockup is demo-only. Do not build it.** The demo links (mobile, design kit, anonymous follow-up) are also mockup-only, except "Follow up an anonymous report", which M16 adds to the public login footer.
- **States:**
  - tenant not found → `notFound`
  - IdP error returned to the callback → error banner with retry and traceId
  - locked account → "Too many attempts — try again in 15 minutes"
  - IP not allowed → dedicated `forbidden` variant with the IP shown
- **RTL:** the panels swap sides; all copy is from i18n, and the Keycloak theme ships `messages_ar.properties`.

### 7.2 Users (`/admin/users`). Mockup: `mockup/app/users.html`
- **Header:** title "Users", subtitle "People provisioned by SSO, SCIM, HR sync or local accounts".
- **KPI row (4 tiles):**
  - Active users (sparkline)
  - External users
  - MFA coverage (% with a progress bar)
  - Leavers in the last 30 days
- **Card:** title "Users · {total}", sub "Deprovisioned users lose access within 15 minutes".
- **Toolbar:** search ("name or email"), Filter button with an active-count badge, Saved views, Export (CSV), secondary **"Import users"** (→ `/admin/users/import`), primary **"Invite user"**.
- **Effective permissions drawer:** a row action (`key-round`) opens a drawer listing the user's effective permissions grouped by module. Each has its scope chip and the role(s) it comes from.
- **Filter panel:** Department (org units), Status (active/invited/suspended), Source (SSO/SCIM/Local).
- **Table columns:**
  - Name (avatar + EN/AR name per UI language + email in mono LTR)
  - Department
  - Roles (up to 2 chips, excluding the Employee template role; "+n" for more)
  - Source (tag)
  - Last active ("Today" / "{n} days ago")
  - Status (chip: active=green, invited=sky, suspended=red)
  - Row actions (icon buttons with tooltips): Edit, Reset MFA (toast "MFA reset — user will re-enrol"), Suspend/Reactivate
- **Pagination footer:** cursor-based ("1–25 of 2,480").
- **Invite / Edit modal:**
  - Name (English)* (LTR input), Name (Arabic) (RTL input), Email*, Department*
  - Roles as a checkbox grid of all roles, with Employee pre-checked
  - Footer: Cancel / **Send invitation**, or **Save** in edit mode
  - SSO-sourced users: name/email/department are read-only with the note "Managed by your identity provider"
- **States:** skeleton table, empty ("No users match" + clear filters), error.

### 7.2b Import users (`/admin/users/import`). Mockup: `mockup/app/user-import.html`
Opened from the Users toolbar (**Import users**, permission `users.import`) and from M02's Import center.
- **Stepper (6 steps):**
  1. **Source.** Option cards: Excel/CSV upload · LDAP/Active Directory · Microsoft Entra ID · Okta · Google Workspace. The directory cards are disabled with "Available when M20 is enabled" until M20 ships.
  2. **Configuration.** File upload with a template download, or the connection, OU and filter for a directory.
  3. **Field mapping.** Source column → EPMS field: email*, name EN*, name AR, employee no., department, manager email, job title, location, employment type. Columns are auto-matched; unmapped columns are ignored.
  4. **Assignment rules.** Default role(s); rules such as "if department/group = X then role Y"; groups; what to do with existing users (update / skip); deactivate users missing from the source (directory sources only).
  5. **Dry run.** Counts of create / update / unchanged / errors, a preview of the first 50 rows, and an error-file download.
  6. **Confirm.** Summary and an **Import** primary button, then progress, then the result with a link to import history.
- Imported SSO users are matched by email. Local accounts get invitations only if "Send invitations" is ticked.
- **States:** upload error, validation errors (row + column), partial success, empty file.

### 7.3 Roles (`/admin/roles`). Mockup: `mockup/app/roles.html`
- **Header:** title "Roles & permissions", subtitle "Roles are bundles of permissions — start from a template or build your own", secondary button **"New role"** (blank, or cloned from any role or template, with EN/AR names).
- **Permission matrix card:**
  - **Rows** = permissions (EN/AR labels).
  - **Columns** = the 10 roles in this order: Tenant admin, Policy admin, Compliance, Owner/Author, Approver, Line manager, Employee, Auditor, Investigator, External, then custom roles.
  - **Cells:** ✓ (green check) for Y, or a scope chip: `Own`, `Asg`, `Team`, `Aud`, `View`, `Cfg`, or "–".
  - **Legend chips** in the header.
  - **Sticky first column and header.** The table scrolls horizontally inside the card (no page scroll).
- **Editing:** clicking any cell opens a popover to pick a scope allowed for that permission (none/all/own/assigned/team/audience). Every role is editable. Template-based roles show a "Template" chip in the column header, with **Reset to template** in its menu. Rows are grouped by module (collapsible). Saving shows a diff and the number of users affected.
- **Side cards (2-column grid below):**
  - "Time-boxed elevated access": list of active grants from M18. Empty here until M18, showing "No elevated access granted".
  - **"Separation of duties" policy card** (permission `sod.policy.manage`). A switch **"Block self-approval"** (default ON) explains both rules: "Authors and editors cannot approve their own version" and "Requesters and their direct manager cannot approve an exception alone". Turning it OFF opens a danger confirmation modal with a required reason and the warning "This will be recorded in the audit log and flagged in approval reports". A third, non-editable row reads "Operator access to tenant data needs tenant approval".

### 7.4 Security (`/admin/security`). Mockup: `mockup/app/security.html`
- **Layout:** a section menu on the start side (`secmenu`; chips under 1024 px), content on the end side. `?section=` deep-links each section.
- **`idp` Identity providers ("SAML · OIDC · SCIM"):**
  - Card header "Multiple IdPs per tenant are supported" + **"Add provider"**.
  - Each provider is a card with icon, name (e.g. "Microsoft Entra ID"), protocol line ("SAML 2.0 + SCIM 2.0"), status chip, "Users" count and "Certificate expires" (amber at under 60 days, red at under 14).
  - The add/edit drawer is a wizard: protocol → metadata/discovery → attribute mapping (email, names EN/AR, employee no., groups) → group→role mapping → test login.
- **`mfa` Password & MFA ("Local accounts"):**
  - Minimum password length (number, 8–64), Lock after failed attempts (number) with help text "Unlocks after 15 minutes".
  - Checkboxes: Require MFA for all local accounts (TOTP or email OTP), Require MFA for external users, Block reused passwords (last 10), Notify user on new device sign-in.
  - Sticky save bar.
- **`sess` Sessions & IP ("Timeouts, allow-list"):**
  - Session timeout select (15/30/60/120 min), concurrent sessions per user (1–10).
  - IP allow-list textarea (one CIDR per line, validated, LTR), help text "Leave empty to allow all. Mobile apps use device trust instead."
  - Saving a list that excludes the admin's own current IP shows a confirm warning.
- **`op` Operator access:** a container rendered by M19. Before M19 it shows the note "Operator actions appear in your audit log tagged 'operator'." and an empty state.
- Each save is audited and publishes `Iam.SecurityPolicyChanged`, and M02's config history records it.

### 7.5 Profile (`/profile`). Mockup: `mockup/app/profile.html`
- **Header card:** a plain `surface-2` band (no gradient), XL avatar, name, title · unit, chips for primary role and "Signed in with SSO · MFA" (or "Local account · MFA").
- **Sections** (one card, separated by hairlines), each with icon tile + title + description:
  1. **Personal information** ("Synced from HR — contact HR to change"): Name (English), Name (Arabic, RTL), Email, Line manager. All are disabled inputs for SSO/HR users. The note reads "These fields come from the HR system and update automatically."
  2. **Language & display:** Preferred language (English/العربية; changing it switches the UI immediately and persists), Calendar (Gregorian + Hijri / Gregorian only / Hijri only), Dark mode switch.
  3. **Delegation:** a slot rendered by M08. Hidden until M08 ships.
  4. **Active sessions** ("Devices signed in to your account"): rows with device icon, "Chrome · Windows", "Riyadh · now", a "This device" chip on the current one, and a **Sign out** ghost button on the others.
- **Footer:** Cancel / Save changes.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M01-US-01 | As an **employee**, I want to sign in with my company account (SSO) so that I don't need another password. | IAM-01 |
| M01-US-02 | As a **tenant admin**, I want to connect more than one IdP (e.g. Entra ID for staff, Okta for a subsidiary) so that every population can sign in. | IAM-01 |
| M01-US-03 | As an **external user** without SSO, I want a local account protected by MFA so that I can access only the policies assigned to me. | IAM-02 |
| M01-US-04 | As a **tenant admin**, I want to set password, lockout and MFA rules for local accounts so that they meet our security policy. | IAM-02, NFR-SEC-02 |
| M01-US-05 | As a **tenant admin**, I want to invite, edit, suspend and reactivate users and reset their MFA so that I can manage access without code. | IAM-02, IAM-04 |
| M01-US-06 | As a **tenant admin**, I want to see every role's permissions in a matrix so that I can explain who can do what to auditors. | IAM-04, §10 |
| M01-US-07 | As a **tenant admin**, I want to clone a predefined role into a custom role and change its permission scopes so that I can fit our organisation. | IAM-04 |
| M01-US-08 | As any **user with several roles**, I want my permissions to combine so that I see everything I'm entitled to in one place. | §10, doc README "one platform" |
| M01-US-09 | As a **module developer**, I want a scope evaluator (Own/Asg/Team/Aud + org unit, location, classification) so that every list query filters data the same way. | IAM-05, RPT-03 |
| M01-US-10 | As a **tenant admin**, I want session timeout, concurrent-session limits and an IP allow-list so that access matches our risk appetite. | IAM-07 |
| M01-US-11 | As a **user**, I want to see and sign out my other sessions so that I can secure a lost device. | IAM-07 |
| M01-US-12 | As a **user**, I want to set my language, calendar and theme once so that EPMS always speaks to me my way. | LOC-05, ADM-11 |
| M01-US-13 | As the **platform**, I need SoD rules available as a service so that workflows and exceptions can't be self-approved while the tenant policy is ON. | BR-02, BR-09 |
| M01-US-14 | As a **user administrator**, I want to import users from Excel/CSV with field mapping, role rules and a dry run so that I can onboard thousands of people at once. | IAM-03 (adjacent), decision 4 Dec 2026 |
| M01-US-15 | As a **tenant admin**, I want to switch the self-approval block off (with a reason) for small teams so that the process fits our size, knowing it's audited and flagged. | BR-02, BR-09, decision 4 Dec 2026 |
| M01-US-16 | As a **user administrator**, I want to see a user's effective permissions and where each one comes from so that I can answer "why can she do this?". | IAM-04 |

## 9. Acceptance criteria

**M01-US-01: SSO**
- **Given** tenant `nour` with Entra ID (SAML) active, **when** I open `nour.<domain>` and press "Continue with company SSO", **then** I'm redirected to the IdP and back, and land on My Tasks (`/tasks`) with a session cookie that is HttpOnly + Secure + SameSite=Lax. No token is visible in JS (`document.cookie` and `localStorage` checked in E2E).
- **And** a first-time user is created with `auth_source=sso`, roles from group mapping (or `employee`), and `Iam.UserProvisioned` + an audit event `auth.login` (with IP and user agent) are written.
- **Negative:** a valid IdP assertion for a user whose email domain or Organization belongs to tenant B, arriving at `nour`, is rejected (`403 tenant_mismatch`) and audited as a failed login.

**M01-US-02: multiple IdPs**
- **Given** two active IdPs, **then** the sign-in page shows an IdP chooser (one button per IdP), and both flows work.
- **Given** an IdP certificate expiring in under 14 days, **then** the Security screen shows a red "Certificate expires" value, and a daily job raises an admin notification.
- **Given** I disable an IdP, **then** new logins through it fail with a friendly message, and existing sessions from it are revoked.

**M01-US-03: external user, local account + MFA**
- **Given** an invited external user, **when** they accept the invite, **then** they must set a password meeting policy and enrol TOTP or email OTP before reaching the app.
- **And** their `/me` contains only the `external` role. They can't see the Organization or Compliance nav, and `GET /api/v1/iam/users/lookup` returns `403`.

**M01-US-04: password and MFA policy**
- **Given** minimum length 12 and history 10, **when** a local user sets an 11-char password or one of their last 10, **then** it's rejected with a localized reason.
- **Given** lockout 5, **when** 5 wrong passwords are entered, **then** the 6th attempt (even correct) is refused for 15 minutes, and the audit has `auth.lockout`.
- **Given** "Notify on new device" is on, **when** I sign in from a new browser, **then** a notification event is raised (delivered by M07 later).

**M01-US-05: user administration**
- **Given** I'm a tenant admin, **when** I invite "Ahmed Al-Salem" with Department=IT and roles Employee+Author, **then** the user appears with status `invited`, and the audit has before/after.
- **When** I suspend a user, **then** all their sessions end within 60 s (the next request returns `401`), `Iam.UserDeactivated` is published, and the row shows a red "Suspended" chip.
- **Negative:** suspending or removing `tenant_admin` from the last active tenant admin returns `409 last_admin` with a clear message.
- **Negative:** a Policy Admin (no `config.org`) calling any `/iam/users` write endpoint gets `403`. The Users nav item is hidden for them.
- **Negative:** for an SSO user, editing name or email via the API returns `422 managed_by_idp`.

**M01-US-06: permission matrix**
- **Given** a new tenant, **then** its template-based roles equal SRS §10 cell by cell. An automated test compares the API output against `docs/srs-permission-matrix.yaml` (a checked-in transcription).
- **And** the matrix renders in Arabic with role and permission labels in Arabic, and the sticky first column is on the right.

**M01-US-07: editable and custom roles**
- **When** I clone the Policy Administrator template as "Regional Policy Admin" and change `pub.publish_retire` to "none", **then** users with only that role can't see Publish or Retire buttons, and the publish API returns `403`.
- **When** I edit the template-based "Owner / Author" role to add `wf.review_approve` (scope Assigned), **then** every author can open Approvals and decide tasks assigned to them, with no code change. **When** I press Reset to template, **then** the permission is removed and the change is audited.
- **Negative:** deleting a role in use returns `409 role_in_use` with the user count. Setting a scope that a permission doesn't allow returns `422 scope_not_allowed`.
- **Static check:** the build fails if any backend or frontend file outside seed/template data compares against a role key (architecture test + ESLint rule).

**M01-US-08: additive roles**
- **Given** Noura holds Author + Approver, **then** her nav shows both Approvals and Documents (union), and the effective-permissions drawer lists each permission with its source role.
- **Given** two roles grant `att.view_status` with scopes Own and Team, **then** her effective scope is Team.
- **And** with `sod.blockSelfApproval` ON, she is still blocked from approving a version she edited. With it OFF, she may. This is verified with M08 later, and here via the `ISeparationOfDuties` unit tests.

**M01-US-09: scope evaluator**
- **Given** a Line Manager, **when** a module asks `BuildFilter(user, "attestation")`, **then** the filter restricts to the user's direct and indirect reports (team scope).
- **Given** a document with classification `restricted`, **then** `CanSee` is true only when the user is explicitly in its audience assignment. **Holding a role is not enough** (BR-11, LIB-10).
- **And** the same predicates are available as a Postgres SQL fragment and as an OpenSearch filter, and both are covered by identical test cases.

**M01-US-10: session and IP policy**
- **Given** a 30-min timeout, **when** I'm idle for 31 minutes, **then** the next request returns `401` and the SPA shows "Your session expired" with a sign-in button, preserving the return URL.
- **Given** max 3 sessions, **when** I sign in on a 4th device, **then** the oldest session is revoked.
- **Given** the allow-list `10.20.0.0/16`, **when** I connect from `185.1.1.1`, **then** I get `403 ip_not_allowed` with the IP-blocked screen. The API returns the same for bearer calls.
- **Negative:** saving an invalid CIDR returns `400` with the offending line number.

**M01-US-11: own sessions**
- **Given** 3 sessions, **then** Profile lists them, with "This device" on the current one. **When** I sign out another, **then** it's revoked, and that device's next request returns `401`.

**M01-US-12: preferences**
- **When** I change Preferred language to العربية on Profile, **then** the UI switches to RTL immediately, the preference persists (`PATCH /me/preferences`), and after logout and login I land in Arabic.
- **And** later modules use `preferred_language` for notifications (M07) and the document reading language (M03/M06).

**M01-US-13: SoD service**
- **Given** the policy is ON and version editors `[u03, u19]`, **then** `CheckCanApprove(u03)` and `CheckCanApprove(u19)` return `denied: author_or_editor`, and `CheckCanApprove(u04)` returns allowed.
- **Given** the policy is ON and an exception requested by u01 whose manager is u02, **then** u01 is denied, and u02 is allowed only when another approver exists in the chain (`denied_alone` otherwise).
- **Given** the policy is OFF, **then** both calls return allowed with `reason: sod_disabled`, and the decision is still audited with that flag.

**M01-US-14: user import**
- **Given** an XLSX with 2,000 rows (1,950 valid, 30 existing users, 20 with an invalid email), **when** I map columns and run the dry run, **then** it reports 1,950 create · 30 update · 20 errors with row numbers, and nothing is written.
- **When** I confirm, **then** users are created in chunks of 500, roles are assigned by the rules, `Iam.UserProvisioned` is published per new user and `Kernel.ImportCompleted` once, and the error file downloads as XLSX with an error column.
- **Given** I run the same file again, **then** it's idempotent: 0 created, and only changed rows update.
- **Negative:** a user without `users.import` gets `403` on every import endpoint, and the button is hidden.
- **Negative:** an import row can't grant a role whose permissions exceed the importing user's own. This privilege-escalation guard returns the row error `role_not_grantable`.
- **RTL:** the wizard mirrors. Email, employee no. and file names stay LTR-isolated. Arabic names import correctly from UTF-8 CSV and XLSX.

**M01-US-15: SoD policy**
- **Given** I turn the policy OFF, **then** a confirmation modal requires a reason. On save, the audit records before/after and the reason, `Iam.SecurityPolicyChanged` is published, and the Roles card shows an amber "Self-approval allowed" chip.
- **Negative:** a user without `sod.policy.manage` sees the switch read-only, and `PUT /sod-policy` returns `403`.

**M01-US-16: effective permissions**
- **Given** a user with Employee + Line Manager, **then** the drawer lists the union with the source roles, and it matches what `/me` returns for that user.

**Cross-cutting**
- **Permission sweep (SDC-05):** for each of the 10 seed templates, plus one custom role with a single permission, an automated test calls every M01 endpoint and asserts the expected `200`/`403` from the permissions held, never from role names.
- **Audit (SDC-03):** login, logout, failed login, lockout, invite, role change, suspend, MFA reset, policy change, IdP change and session revoke each produce exactly one audit event with before/after.
- **No PII in logs (SDC-22):** a test signs in a seeded user and greps the logs for their email and name. There must be no hits.

## 10. Expected result (demo script)
1. Open `nour.localhost`. The sign-in page shows the dark-teal brand panel and "Continue with company SSO" (a Keycloak test IdP plays Entra ID in Compose).
2. Sign in as **Sara (Employee)** via SSO. You land on My Tasks, and the sidebar shows only Work / Knowledge / Me, like the mockup.
3. Sign out, then sign in as an **external vendor** with a local account. Enter the password, then the 6-digit TOTP. The menu is restricted to assigned items.
4. Sign in as **Nasser (Tenant Admin)** → Organization › Users. Invite a user, suspend another, and watch that user's open browser get logged out on the next click.
5. Organization › Roles: show the matrix against SRS §10. Clone Policy Admin, remove publish rights, assign the clone to a test user, and show the Publish button disappears and the API returns 403. Then add approve rights to the Owner/Author role and show that an author can now open Approvals. Toggle **Block self-approval** off (a reason is required) and back on.
6. Organization › Users › **Import users**: upload the sample XLSX, map columns, add the rule "Department = Finance → Line manager", run the dry run, import, and download the error file.
7. Organization › Security: add a second OIDC provider, set the IP allow-list, and show the blocked screen from a non-listed IP (simulated with an `X-Forwarded-For` test proxy in Compose).
8. Profile: switch to العربية (instant RTL), set the calendar to Hijri, and revoke an old session.
9. Open the audit table (`kernel.audit_event`). Every action above is there, and `audit/verify` is still `ok: true`.

## 11. Seed data
- Keycloak realm `epms` with Organization `nour`, a test SAML IdP "Microsoft Entra ID (test)" and a test OIDC IdP, plus EPMS theme EN/AR.
- Users from `mockup/data/mock.js` (`M.users`), with their units, managers and statuses. The 10 personas (`M.personas`) get their mockup roles. u09 = Tenant Admin, and a few users hold several roles (Noura u03: Author + Approver).
- 64 external/local users (matches the "External users" KPI), 19 deactivated in the last 30 days.
- Security policy defaults as in §5.1.
- The tenant `test-b` with its own admin, for isolation tests.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Permission union and the broadest-scope rule; SoD ON/OFF; import row validation and the grantable-role guard; the no-role-name static check; scope evaluator (Own/Asg/Team/Aud/classification/restricted) in both SQL and OpenSearch forms; SoD predicates; CIDR parsing; last-admin guard; session-limit eviction |
| Integration (Testcontainers + Keycloak) | Full BFF login with SAML and OIDC test IdPs; JIT provisioning; group→role mapping; tenant-mismatch rejection; lockout; TOTP enrolment; session timeout; IP block; suspend → sessions revoked; policy sync to Keycloak |
| Contract | `GET /me` schema; seeded matrix equals `srs-permission-matrix.yaml` |
| Security | No tokens in browser storage; CSRF required on BFF-backed mutations; secrets never returned by `/idps`; rate limiting on login (via Keycloak brute-force detection) |
| E2E (Playwright) | Sign-in EN and AR; 10 role nav snapshots vs the mockup; invite/edit/suspend; clone role; security save; profile language switch; 375 px Users table (horizontal scroll inside card only) |
| Accessibility | axe on Sign-in (React + Keycloak theme), Users, Roles matrix (table headers, scope chips have text), Security, Profile, in EN/AR × light/dark |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI, including the template permission sweep
- [ ] No role-name checks anywhere (architecture test and ESLint rule green)
- [ ] The user import wizard matches `mockup/app/user-import.html`. The Roles screen matches the updated `mockup/app/roles.html` (editable templates, SoD policy card).
- [ ] M00's dev identity (`X-Dev-User`) is removed from non-test builds. The CI check fails if `EPMS__DevAuth` is enabled in any Helm values file.
- [ ] The Keycloak realm, Organization and theme are **configuration as code** (`deploy/keycloak/`) and are imported on Compose start and in Helm
- [ ] `docs/srs-permission-matrix.yaml` is checked in and referenced by tests
- [ ] The `IScopeEvaluator`, `ISeparationOfDuties` and `IUserDirectory` contracts are documented with examples in `backend/README.md`
- [ ] Screens reviewed against `index.html`, `users.html`, `roles.html`, `security.html` and `profile.html` in EN/AR × light/dark
