# M19 · Operator Console and Subscriptions

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase E (Platform & reach) · Depends on: M00, M01, M02 · Blocks: M20 (per-tenant integration flags), M22 (AI plan flags and token metering), M23 (tenant export/purge drills).

---

## 1. Context

**EPMS** is a multi-tenant SaaS platform for the full policy lifecycle, shipped as Shared SaaS, Dedicated SaaS and on-prem (SRS §2.2) from one codebase. The vendor's **Platform Operators** run the platform: create tenants, assign plans, watch health. By design they **cannot see tenant content** without the tenant administrator's time-boxed approval (TEN-09).

This module delivers the **operator console** (`apps/operator`, separate login, separate Keycloak realm) and the tenant-side **subscription** and **onboarding** screens. It also turns the minimal `kernel.tenant` row from M00 into a full tenant lifecycle.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, kernel services, SDC-01…22, auth flow §3.5 (operator realm, TEN-09 grants). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts you consume: `ITenantContext`, `IFeatureFlags`, `IAuditWriter`, `IJobScheduler`, `IFileService`, `IOutbox`. |
| `docs/00-SRS.md` §2.2, §4.1 (TEN-01…10), §4.2 IAM-09, §6.2 Tenant entity, BR-23, NFR-PRV-01/02, NFR-SEC-01, NFR-REC-01 | Requirements this module implements. |
| `docs/DESIGN.md` | Visual language (the operator console uses the same tokens). |
| `mockup/operator/tenants.html`, `tenant.html`, `tenant-new.html`, `plans.html`, `access.html`, `health.html` | Operator screens to port 1:1. |
| `mockup/app/subscription.html`, `mockup/app/onboarding.html`, `mockup/app/security.html` (section `op`), `mockup/app/domains.html` | Tenant-side screens. |
| `mockup/js/shell.js` (`isOp` NAV), `mockup/data/mock.js` (`tenants`, `services`) | Navigation and seed data. |

**All system design constraints SDC-01 … SDC-22 apply.** The most critical here:
- **SDC-01:** operator queries over tenants are metadata only.
- **SDC-03:** every lifecycle action is audited, both in the platform audit log and, for TEN-09, in the tenant's own log.
- **SDC-16:** on-prem builds ship the console disabled by default.
- **SDC-17:** per-tenant keys come from KMS or OpenBao.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Let the vendor **run the platform without ever touching tenant content by default**:
- create tenants in a guided wizard, with the region fixed at creation
- assign editions and plans, which drive feature flags, user limits and storage quotas
- suspend, reactivate and terminate tenants, with full export, purge and a deletion certificate
- meter usage for billing
- see platform health

Tenant administrators get:
- a **guided onboarding** checklist to go live
- a **subscription page** showing their plan, flags and quota consumption with 80/100% warnings
- the **approval queue for operator access requests**

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| TEN-01 | Operator creates, suspends, reactivates and deletes tenants, with name, legal entity, region, edition, plan, primary contact and default language |
| TEN-02, BR-23 | Exactly one region per tenant, immutable. A change only happens through an operator-run migration that writes an audit record (here: a request plus audit record; the actual data migration is a runbook in M23). |
| TEN-04 | Plans define feature flags, user limits and storage quotas. Per-tenant overrides are allowed. |
| TEN-05 | Warnings to tenant admins at 80% and 100% of any quota. At 100% **only new creations** are blocked, never read or attestation. |
| TEN-06 | Tenant onboarding wizard: first admin, languages, branding, SSO, org data import, frameworks |
| TEN-07 | Custom subdomain per tenant. Optional customer-owned domain with a managed TLS certificate (cert-manager). |
| TEN-08 | Termination: full export (documents, versions, attestations, audit log), a configurable retention window, purge, then a **deletion certificate** |
| TEN-09 | Operator access to tenant data needs the tenant admin's time-boxed approval. Fully logged and visible to the tenant. |
| TEN-10 | Per-tenant usage metrics: active users, documents, storage, AI tokens |
| IAM-09 (Could) | A user who belongs to several tenants can switch tenant without re-authenticating to the platform. Each tenant's access rules still apply. |
| NFR-OBS-01 (operator view) | Platform health page: service uptime, latency, incidents |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| SSO connection, SCIM, local accounts, MFA configuration | M01 (wizard step links to it), M20 (SCIM) |
| HR connectors and sync | M20 (wizard step links to it) |
| Framework import | M15 (wizard step links to `framework-import`) |
| Branding editor itself | M02 (wizard step embeds or links it) |
| Billing, invoicing, payments | Outside the SRS (OI-06). M19 only exports usage. |
| Actual cross-region data migration tooling | M23 runbook. M19 records the request and audit trail. |
| Incident management and status page content | M23 (SLO dashboards). M19 reads health from Prometheus. |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `ITenantContext`, `IFeatureFlags`, `IAuditWriter`, `IJobScheduler`, `IFileService`, `IOutbox` | M00 | Core plumbing |
| `IUserProvisioning.CreateOrganization`, `InviteFirstAdmin`, `DisableOrganization` | M01 | Creates the Keycloak Organization and first-admin invite. Disables login on suspension. |
| `IUserDirectory.CountActive(tenantId)` | M01 | User quota and usage |
| `Iam.UserProvisioned` / `Iam.UserDeactivated` | M01 / M20 | Quota recount |
| `IBranding` (branding set, languages set) and `IOrgDirectory` (org units > 0) | M02 | Onboarding checklist progress |
| `IUserProvisioning.GetIdpStatus()` (≥ 1 IdP linked) | M01 | Onboarding step "Single sign-on" |
| `IHrSyncStatus` (last successful run) | M20 | Onboarding step "Organization data" |
| `IFrameworkQuery` (≥ 1 framework) | M15 | Onboarding step "Frameworks" |
| `IExportContributor` (one per module) | All data-owning modules | Builds the TEN-08 full export |
| `IAiGateway.UsageFor(tenant, month)` | M22 (until then 0) | AI token metering |

**Exposes**
| Contract / event | Used by |
|---|---|
| `ITenantDirectory` (get tenant, region, edition, status, time zone, default language) | All modules (replaces the M00 minimal reader) |
| `IPlanEntitlements` (`IsEnabled(feature)`, `Limit(quota)`, `CheckCanCreate(quotaKind)` → throws `QuotaExceeded`) | Every module with "create" endpoints (users, documents, files, AI) |
| `IOperatorAccessGrant` (`HasActiveGrant(tenantId, operatorId)`) | Kernel request pipeline for operator calls (doc 12 §3.5) |
| `IExportContributor` interface definition | Implemented by data-owning modules |
| Events: `Ten.TenantCreated`, `Ten.TenantSuspended`, `Ten.TenantReactivated`, `Ten.TenantTerminationStarted`, `Ten.TenantPurged`, `Ten.PlanChanged`, `Ten.FeatureFlagChanged`, `Ten.QuotaThresholdReached {kind, pct}`, `Ten.OperatorAccessRequested`, `Ten.OperatorAccessGranted`, `Ten.OperatorAccessRevoked` (denial and expiry are audited, no separate events) | M07 (notify admins), M18 (audit visibility), M20 (webhooks), M17 (usage reports) |

## 5. Domain model (schema `ten`; operator-side tables are **not** tenant-RLS-scoped but readable only by the `operator` realm roles)

| Table | Key columns | Rules |
|---|---|---|
| `tenant` (extends `kernel.tenant`) | + `legal_entity`, `primary_contact_email`, `plan_id`, `subdomain`, `custom_domain`, `custom_domain_status` (`pending_dns`/`issuing`/`active`/`failed`), `kms_key_ref`, `status` (`provisioning`/`active`/`trial`/`suspended`/`terminating`/`purged`), `trial_ends_at`, `created_by_operator`, `languages text[]`, `calendar` | `region` is **immutable**: a DB trigger rejects UPDATE unless `app.region_migration_id` is set by the migration job (BR-23). `subdomain` is unique, lowercase, `[a-z0-9-]{3,30}`, with a reserved-word list. |
| `plan` | `id`, `code` (`business`/`enterprise`/`government`), `name_en/ar`, `description_en/ar`, `user_limit` (null = unlimited), `storage_gb`, `ai_tokens_month`, `max_frameworks`, `is_active` | Plans are versioned: a change creates a new row. Tenants keep theirs until moved. |
| `plan_feature` | `plan_id`, `feature_key`, `enabled` | Keys: `ai.assistant`, `ai.authoring`, `exceptions`, `violations`, `portal.external`, `docs.public`, `siem.streaming`, `api.public`, `hosting.dedicated`, `byok` (from the mockup's plans and tenant pages) |
| `tenant_feature_override` | `tenant_id`, `feature_key`, `enabled`, `reason`, `set_by`, `set_at` | Overrides the plan. Writes to `kernel.feature_flag` with `source='override'`. |
| `usage_snapshot` | `tenant_id`, `day`, `active_users`, `documents`, `storage_bytes`, `ai_tokens` | Daily job. Monthly rollups are derived. |
| `quota_alert` | `tenant_id`, `kind` (`users`/`storage`/`ai_tokens`/`documents`), `threshold` (80/100), `raised_at`, `cleared_at` | One open alert per kind and threshold (idempotent, SDC-07) |
| `operator_access_request` | `id`, `tenant_id`, `operator_id`, `reason`, `ticket_ref`, `window_hours` (2/4/8), `status` (`pending`/`approved`/`denied`/`expired`/`revoked`), `decided_by` (tenant admin), `decided_at`, `starts_at`, `ends_at` | Only an approved request with `now() between starts_at and ends_at` is a grant. Tenant admins can revoke early. |
| `tenant_onboarding_step` | `tenant_id`, `step` (`admin`/`languages`/`branding`/`sso`/`org_data`/`frameworks`), `status` (`pending`/`done`/`skipped`), `completed_by`, `completed_at` | `done` is computed from source-module status where possible; manual "skip" needs a reason |
| `termination` | `tenant_id`, `requested_by`, `confirmed_name`, `export_file_id`, `retention_days` (default 30), `purge_after`, `purged_at`, `certificate_file_id`, `legal_hold` | Purge is blocked while `legal_hold` is true (REV-05 alignment) |
| `region_migration_request` | `tenant_id`, `from_region`, `to_region`, `reason`, `requested_by`, `approved_by`, `status` | Record only. Execution follows the M23 runbook. |
| `platform_audit_event` | Same shape as `kernel.audit_event` but tenant-less, hash-chained | Operator actions (create, suspend, plan change, access request). For TEN-09 events, a **mirror** row also goes into the tenant's own `kernel.audit_event` with `actor_type='operator'`. |

**Business rules**
- BR-23: region is immutable.
- TEN-05: at 100% only creations are blocked. `IPlanEntitlements.CheckCanCreate` is called by **create** handlers only, never read or attest handlers.
- Suspension: tenant users get a localized "Tenant suspended" page, API calls get `403 tenant_suspended`, and scheduled jobs for the tenant pause (no reminders sent). Data is untouched.
- Operator data access without a grant returns `403 operator_access_required` and writes an audit event to both logs.

## 6. API

Operator endpoints live under `/api/v1/operator/*` and need an **operator-realm** token with MFA (`acr` ≥ mfa). Tenant endpoints use the normal tenant session.

| Method & path | Auth | Purpose |
|---|---|---|
| `GET /operator/tenants?q=&region=&edition=&status=&cursor=` | operator | List with metadata and usage (no content) |
| `GET /operator/stats` | operator | Hero stats: tenants, users, uptime 30 d, AI tokens this month. Charts: users by region, tenants by edition, platform users over 12 months. |
| `POST /operator/tenants` | operator | Create (wizard payload). Provisions KMS key in-region, Keycloak org, DB tenant row (or a dedicated DB for `dedicated`), search index prefix, first-admin invite. Returns `202` + provisioning status. |
| `GET /operator/tenants/{id}` | operator | Detail: KPIs (active users, documents, storage, AI tokens), 30-day DAU, flags |
| `GET /operator/subdomains/{name}/availability` | operator | Live check for the wizard |
| `PATCH /operator/tenants/{id}/plan` | operator | Change plan (audited, `Ten.PlanChanged`) |
| `PUT /operator/tenants/{id}/features/{key}` | operator | Override flag `{enabled, reason}` |
| `POST /operator/tenants/{id}/suspend` · `/reactivate` | operator | Lifecycle (reason required) |
| `POST /operator/tenants/{id}/terminate` | operator | Body `{confirmName}` must equal the tenant name exactly. Starts the TEN-08 pipeline. |
| `POST /operator/tenants/{id}/region-migration` | operator (2 approvers) | Record the request (BR-23) |
| `GET/POST /operator/plans` · `PUT /operator/plans/{id}` | operator admin | Plan catalogue |
| `GET /operator/access-requests` · `POST /operator/access-requests` | operator | List, and create `{tenantId, reason, ticketRef, windowHours}` |
| `GET /operator/health` | operator | Services (Web app, Public API, Search, AI assistant, Notifications, File scan): 90 daily bars, p95, uptime %. API and Search p95 over 24 h. Recent incidents. |
| `GET /tenant/subscription` | tenant admin (`config.org`) | Plan, flags, quotas `{kind, used, limit, pct}`, 12-month trend, region (read-only), renewal date |
| `GET /tenant/onboarding` · `PUT /tenant/onboarding/{step}` | tenant admin | Checklist state. Mark done/skip. |
| `GET /tenant/operator-access` · `POST /tenant/operator-access/{id}/approve` · `/deny` · `/revoke` | tenant admin | TEN-09 decisions |
| `PUT /tenant/custom-domain` | tenant admin | `{domain}` → returns the DNS TXT/CNAME records to create. Status is polled. |
| `GET /me/tenants` · `POST /me/switch-tenant` | user | IAM-09 (Could). Lists only tenants where the same IdP identity has membership. |

**Integration events published:** see §4 "Exposes".
**Consumed:** `Iam.UserProvisioned`, `Iam.UserDeactivated` (recount), `Kernel.FileScanned` (export ready).

## 7. Screens

### 7.1 Operator console (`apps/operator`)
The shell is the same component as M00 but with `console="operator"`. The sidebar has one group, **Platform**: Tenants (`building-2`, also active for tenant/tenant-new), Plans (`layers`), Health (`activity`), Operator access (`key-round`, badge = pending count). The header has **no** tenant name, assistant or notifications for tenant content. The avatar is "Platform Ops".

**a) Tenants: `/tenants` (mockup `operator/tenants.html`)**
- **Hero band** (dark teal): eyebrow "Platform Operator" in green, title "Platform overview", subtitle "All tenants across regions and editions — no tenant content is visible here". Four `hero-stat` tiles: Tenants, Users, Uptime (30 d), AI tokens (month).
- **Three chart cards** in a row (stack below xl):
  - Users by region: donut, legend on the end side, KSA/UAE/EU
  - Tenants by edition: bar, Shared/Dedicated/On-prem
  - Platform users: 12-month area line
- **Tenants table card**: header tile `building-2`, title "Tenants · {n}", sub "Usage metrics only. Tenant data needs the tenant's approval." Toolbar has search and an **"New tenant"** primary button (no filter panel).
  - Columns: Tenant (initial tile + name in the UI language + `subdomain.epms.<domain>` in LTR), Region (tag), Edition (md+), Plan (md+), Users (num), Storage (lg+, "N GB"), Health (lg+, green %, "—" if 0), Status chip (active/trial/suspended/terminating).
  - The whole row is clickable to the detail page.

**b) Tenant detail: `/tenants/:id` (mockup `operator/tenant.html`)**
- Header card: large initial tile, name + status chip, meta line (subdomain LTR · region · edition · plan · "Customer since {date}"). Actions:
  - **Request data access** (secondary, `key-round`): opens the access-request modal pre-filled with the tenant
  - **Suspend / Reactivate** (secondary / success, `pause`/`play`): confirm dialog with a reason
  - **Terminate** (danger, `power`)
- KPI row: Active users (with sparkline), Documents, Storage, AI tokens (month).
- Grid: "Daily active users (30 days)" area chart (xl: 2 columns), and a **Feature flags** card with switches: AI assistant, AI authoring, Exceptions, Violation reporting, External portal, Public documents, SIEM streaming. A switch differing from the plan shows an "Override" tag. Toggling asks for a reason.
- **Terminate modal** (`?modal=term`, danger tile): title "Terminate tenant", sub "Full export, retention window, purge and deletion certificate". A **tracker** with 4 steps: Full export (documents, versions, attestations, audit log) → Retention window — 30 days → Purge all tenant data → Issue deletion certificate. Required field "Type the tenant name to confirm". Buttons: Cancel (ghost) and **Start termination** (danger, disabled until the name matches exactly). On a terminating tenant, the tracker shows live progress and download links for the export and certificate.

**c) New tenant wizard: `/tenants/new` (mockup `operator/tenant-new.html`)**
Stepper with 5 steps: Organization → Data region → Edition & plan → Domain & admin → Confirm. A sticky bar has Back/Cancel (ghost) and Next/**Create tenant** (primary).
1. **Organization:** Tenant name\*, Legal entity\*, Primary contact (email, LTR), Default language (English/العربية).
2. **Data region:** three `option-card`s (🇸🇦 Saudi Arabia "Riyadh · CST-registered", 🇦🇪 UAE "Dubai", 🇪🇺 European Union "Frankfurt · GDPR"), plus a warning callout with a lock icon: "The data region cannot be changed later except by an audited operator migration." Only regions configured in this deployment appear.
3. **Edition & plan:** three edition cards (Shared SaaS "Logical isolation, per-tenant keys" / Dedicated "Own database & compute" / On-premises "Customer data centre") and three plan cards (Business ≤ 1,000 users / Enterprise ≤ 25,000 / Government unlimited · on-prem) loaded from the catalogue.
4. **Domain & admin:** Subdomain\* (LTR input + `.epms.<domain>` suffix, live availability: green "Available ✓" or red "Taken"), first administrator email ("They receive the onboarding wizard link").
5. **Confirm:** summary tiles (Tenant, Region, Edition, Plan).

**Success state:** `done` illustration, "Tenant created", "Encryption keys provisioned in-region. Invitation sent to the first administrator.", and a button to Tenants. If provisioning is still running, show a progress list (KMS key, identity org, database, search index, invitation) that updates live.

**d) Plans: `/plans` (mockup `operator/plans.html`)**
- Three plan cards; the featured one (most tenants) has a dark-teal header and a green "Most tenants" chip.
- Each card shows name, description, three mini stats (users, storage, tenants on the plan), and a feature checklist: Authoring, approval & attestation · Frameworks & coverage · Exceptions & violations · AI assistant & authoring · External partner portal · Dedicated or on-prem hosting · Customer-managed keys (BYOK). Included items get a `circle-check` (success); excluded ones get `circle-minus`, muted and struck through.
- Operator admins see an **Edit** action that opens a form, which saves as a new plan version.

**e) Operator access: `/access` (mockup `operator/access.html`)**
- Page header with "New access request" primary button.
- Table: Tenant, Reason (truncate), Window (md+), Requested by (md+), Status chip (pending/approved/rejected/expired/revoked). Info callout (`shield-check`): "Every operator action during an approved window is logged in the tenant's audit log and visible to them."
- **Modal "New access request":** Tenant\* (select), Reason\* (textarea, placeholder "e.g. Support ticket #4471 — slow search"), Window (2 h / 4 h / 8 h). Buttons: Cancel and Send request.
- An **approved, active** row shows the remaining time and an **"Open tenant (read-only)"** action that starts a scoped session.

**f) Health: `/health` (mockup `operator/health.html`)**
- Status banner card (feature-mint background): pulsing dot, "All systems operational", "KSA, UAE and EU regions · last check 30 s ago", chip "99.97% · 90 d". It turns warning or danger when any service is degraded or down.
- **Service uptime card:** legend (Up/Degraded/Outage). For each of the 6 services: name, "p95 N ms · uptime %", and 90 daily bars (green/amber/red).
- **API latency p95 (24 h):** API and Search lines with a red dashed "SLO 500 ms" target line.
- **Recent incidents timeline:** icon tile, title, date and duration.

### 7.2 Tenant side (`apps/web`, tenant admin only, permission `config.org`)
**g) Subscription: `/admin/subscription` (mockup `app/subscription.html`)**
- Hero card (spans 2 rows on lg): eyebrow "Current plan", plan name (30 px), "Shared SaaS · KSA region", included-feature checklist with green check icons, and a footer "Data region: KSA (Riyadh) — fixed" · "Renews {date}".
- Four quota cards (Users, Storage, AI tokens (month), Documents). Each has a tile icon, `used / limit`, a large % (warning colour ≥ 80, danger ≥ 100), a thick progress bar with 0/80%/100% ticks, and a status line ("Within quota" muted, or "Above 80% — consider upgrading" in warning).
- "Active users & storage (12 months)" dual-axis line chart.
- Callout: "At 100% only new creations are blocked — reading and acknowledging always keep working."

**h) Onboarding: `/admin/onboarding` (mockup `app/onboarding.html`)**
- Hero with a progress ring ("N% set up"), "Welcome to EPMS, {tenant}", "{a} of {b} setup steps complete — finish the rest to go live."
- Two columns: a step nav (300 px) and a step card.
  - **Step nav:** numbered circle (green check when done, brand fill when current), title and sub. The steps are First administrator · Languages · Branding · Single sign-on · Organization data · Frameworks.
  - **Step card:** header with icon tile and a status chip (Completed/Pending). The body per step:
    - Admin: name and email
    - Languages: English (locked, "Default") and العربية with an RTL tag
    - Branding: logo preview and Upload button, "SVG or PNG, at least 256 px"
    - SSO: option cards for Microsoft Entra ID / Okta / Google Workspace ("SAML 2.0 · OIDC · SCIM"), which deep-link into the M01 IdP setup
    - Organization data: Workday / SAP SuccessFactors / CSV / SFTP, which deep-link into M20
    - Frameworks: help text ("EPMS ships the structure, not regulatory content") and an "Import a framework" button to M15
  - Sticky bar: Back and **Save & continue**. When everything is done, a toast "Setup complete — you are live!"

**i) Operator access approvals: `/admin/security?section=op` (mockup `app/security.html`, section `op`)**
- Card header `headset` tile, "Operator access", sub "Vendor staff can only see your data with your time-boxed approval — every action is logged and visible to you".
- Each row: "OP" avatar, reason, requested time · window, status chip. Pending rows have **Approve** (success) and **Deny** (ghost danger). Active grants have **Revoke**.
- Footer note (`eye`): "Operator actions appear in your audit log tagged 'operator'."

**j) Domains & tenant switcher: `/admin/domains` (mockup `app/domains.html`)**
- **Subdomain card:** current `{slug}.epms.<domain>` (read-only; changes go through the operator).
- **Custom domain card (TEN-07):** enter domain → shows the CNAME and TXT records to add (copy buttons) → **Verify** → status chips *Pending DNS* / *Verifying* / *Certificate issued* (cert-manager) / *Failed* with reason; **Remove** (danger, confirm).
- **Tenant switcher demo (IAM-09):** the avatar-menu "Switch organization" list (tenants where the same IdP identity has membership, current one checked). Switching keeps the platform session; each tenant's permissions apply.

**j2) Quota banner (global):** when any quota is ≥ 80%, tenant admins see a dismissible warning banner in the shell. At 100%, create buttons for that kind show a disabled tooltip "Quota reached — contact your administrator", and the API returns `402 quota_exceeded`.

**k) Suspended tenant page:** all tenant users see a full-page state "This organization's access is suspended — contact your administrator", EN/AR. Public anonymous case follow-up (VIO-02) stays available (gap noted).

**States:** every list has loading/empty/error (SDC-11). Operator pages respect EN/AR and light/dark like the tenant app.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M19-US-01 | As a **platform operator**, I want to create a tenant through a 5-step wizard so that a new customer is provisioned correctly in their region. | TEN-01, TEN-02, TEN-07 |
| M19-US-02 | As a **platform operator**, I want the tenant's region locked after creation so that residency commitments can't be broken by mistake. | TEN-02, BR-23, C-02 |
| M19-US-03 | As a **platform operator**, I want to suspend and reactivate a tenant so that I can handle non-payment or security events without losing data. | TEN-01 |
| M19-US-04 | As a **platform operator**, I want to terminate a tenant with full export, retention, purge and a deletion certificate so that we meet contractual and PDPL obligations. | TEN-08, NFR-PRV-01 |
| M19-US-05 | As a **platform operator**, I want plans that switch features and set limits so that commercial packages are enforced by the product. | TEN-04 |
| M19-US-06 | As a **tenant admin**, I want warnings at 80% and 100% of quotas, with reads and attestations never blocked, so that compliance work continues while we upgrade. | TEN-05 |
| M19-US-07 | As a **tenant admin**, I want a guided onboarding checklist so that we can go live without vendor help. | TEN-06 |
| M19-US-08 | As a **platform operator**, I want to request time-boxed access to a tenant's data so that I can resolve support tickets. | TEN-09 |
| M19-US-09 | As a **tenant admin**, I want to approve, deny or revoke operator access and see everything they did so that we keep control of our data. | TEN-09, AUD-01 |
| M19-US-10 | As a **tenant admin**, I want our own domain with a managed certificate so that the platform carries our brand. | TEN-07 |
| M19-US-11 | As a **platform operator**, I want per-tenant usage metrics so that billing and capacity planning are accurate. | TEN-10 |
| M19-US-12 | As a **platform operator**, I want a health page per service so that I can spot degradations early. | NFR-OBS-01, NFR-AVL-01 |
| M19-US-13 | As a **consultant** in several tenants, I want to switch tenant without signing in again so that I can work efficiently while each tenant's rules still apply. | IAM-09 |

## 9. Acceptance criteria

**M19-US-01: create tenant**
- **Given** the wizard is complete, **when** I click Create tenant, **then** within 2 minutes:
  - a KMS/OpenBao key exists **in the chosen region**
  - a Keycloak Organization exists
  - the tenant row has status `active`
  - search index prefix `t_{id}_*` exists
  - the first admin receives an invitation email
  - the tenant appears in the list
  - a platform audit event `tenant.created` exists
- **Given** the subdomain `nour` is taken, **then** step 4 shows "Taken" and Next is disabled. Reserved words (`www`, `api`, `admin`, `operator`) are rejected.
- **Given** edition `dedicated`, **then** provisioning creates a separate database (or schema-instance per the Helm values) and the tenant row records it.
- **Negative:** a tenant-realm user calling `POST /operator/tenants` gets `401/403`. An operator without MFA gets `403 mfa_required`.

**M19-US-02: region immutability**
- **Given** a tenant in KSA, **when** anyone runs `UPDATE ten.tenant SET region='eu'` as `epms_app`, **then** the trigger raises an error.
- **And** no API exposes region editing. `region-migration` only creates a request needing **two distinct operators**, and both actions are audited.

**M19-US-03: suspend / reactivate**
- **Given** an active tenant, **when** I suspend it with a reason, **then** tenant users see the suspended page on the next request, API calls return `403 tenant_suspended`, per-tenant recurring jobs are skipped (no reminders sent), and `Ten.TenantSuspended` is published.
- **When** I reactivate it, **then** access returns. Missed reminder jobs **do not** fire in bulk; the next scheduled run continues (SDC-07).

**M19-US-04: termination**
- **Given** I type a name that isn't exact (including case), **then** Start termination stays disabled and the API returns `422 confirm_name_mismatch`.
- **Given** a correct name, **then**:
  - status becomes `terminating`
  - every `IExportContributor` writes its part
  - a ZIP of JSON/CSV/PDF plus original files (NFR-POR-01) is produced and scanned clean, with a signed link to the primary contact
  - after `retention_days`, the purge job deletes DB rows, files, search indices, cache keys and the KMS key (crypto-shredding)
  - a **deletion certificate PDF** (tenant, date, scope, hash of the export manifest, operator, signature) is stored in the platform store
  - status becomes `purged`
- **Given** `legal_hold = true`, **then** purge doesn't run and the operator sees "Blocked by legal hold".
- **And** after purge, a test querying any table, bucket prefix or index for the tenant id returns nothing.

**M19-US-05: plans and flags**
- **Given** plan Business (AI off), **then** `IFeatureFlags.IsEnabled("ai.assistant")` is false for that tenant, the Ask AI pill is hidden, and AI endpoints return `403 feature_disabled`.
- **Given** an override with a reason, **then** the tenant detail shows an "Override" tag, the change is audited, and `Ten.FeatureFlagChanged` is published.
- **And** changing a plan definition creates a new version. Existing tenants stay on the old version until explicitly moved.

**M19-US-06: quotas**
- **Given** users reach 80% of the limit, **then** exactly one `Ten.QuotaThresholdReached {users, 80}` fires (not repeated daily), tenant admins get a notification, and the banner shows.
- **Given** storage is at 100%, **when** an author uploads an attachment, **then** the response is `402 quota_exceeded`. **But** an employee can still open documents and complete attestations, and an auditor can still export evidence (regression test per module).
- **And** the subscription page numbers match `usage_snapshot` for that day.

**M19-US-07: onboarding**
- **Given** a new tenant, **then** the checklist shows 6 steps. "First administrator" and "Languages" are done once the admin activates.
- **Given** an IdP is linked in M01, **then** "Single sign-on" turns done automatically, without a manual tick.
- **Given** all steps are done or skipped (skips need a reason), **then** the ring shows 100% and the "Setup complete" toast appears once.
- **RTL:** in Arabic the step nav is on the right, numbers use Arabic UI digits per locale setting, and the "RTL" tag shows next to العربية.

**M19-US-08 / 09: operator access (TEN-09)**
- **Given** an operator submits a request (reason ≥ 10 chars, window 2/4/8 h), **then** tenant admins are notified (email + in-app, M07) and the request shows as pending in both consoles.
- **Given** a tenant admin approves, **then** a grant is active for exactly the window. The operator can open the tenant read-only, and **every** read is audited in the tenant's own log with `actor_type='operator'` and the request id.
- **Given** the window ends or the admin revokes, **then** the next operator request returns `403 operator_access_required` within 60 s.
- **Negative:** an operator calling any tenant data endpoint without a grant gets `403`. Writes are always refused, even with a grant (read-only).
- **Negative:** a tenant user without `config.org` can't approve (`403`), and the section is hidden.

**M19-US-10: custom domain**
- **Given** the admin enters `policies.nour.example`, **then** the UI shows the CNAME and TXT records. Status goes `pending_dns → issuing → active` once DNS validates, and cert-manager issues a certificate. The tenant resolves on both hostnames, and the token/tenant match check (SDC-01) still holds.

**M19-US-11: usage**
- **Given** the daily job runs twice for the same day, **then** one snapshot row exists (idempotent).
- **And** the operator tenant list and detail KPIs equal the latest snapshot.
- **And** `GET /operator/tenants?format=csv` exports monthly usage for billing.

**M19-US-12: health**
- **Given** Prometheus reports the AI service p95 above SLO for 15 minutes, **then** the banner turns amber "Degraded", that day's bar is amber, and an incident entry can be added.

**M19-US-13: tenant switch (Could)**
- **Given** a user with the same IdP subject in tenants A and B, **then** the avatar menu lists both. Switching goes to `b.<domain>` without a password prompt. In B, the user's roles are B's roles only. A cross-check proves A's permissions don't leak into B.

**General RTL / a11y:** all operator and tenant screens pass axe (zero serious) in EN/AR × light/dark. The wizard stepper and trackers mirror in RTL. Subdomains, emails and URLs render LTR inside RTL text.

## 10. Expected result (demo script)
1. Sign in to `operator.localhost` with an operator account (MFA). The Tenants page shows 8 seeded tenants, the region/edition/growth charts, and hero stats.
2. Click **New tenant**: Acme Industries → KSA → Shared + Enterprise → `acme` (Available ✓) → admin email → Create. Watch provisioning finish. The admin receives the invitation in Mailpit.
3. Log in as the Acme admin. The onboarding page shows 2 of 6 done. Connect the dev Keycloak IdP, and SSO turns done.
4. Back in the operator console, open Acme and switch off **AI assistant**. In Acme, Ask AI disappears.
5. Lower Acme's user limit to 3 with 3 users. The admin sees the 100% banner. Inviting a 4th user returns 402, but an employee still acknowledges a policy.
6. The operator requests 2 h access for "ticket #4471". The Acme admin approves under Security › Operator access. The operator opens the tenant read-only. Acme's audit log shows the operator's reads tagged "operator". The admin revokes, and the operator is cut off.
7. Terminate Acme: type the name exactly and start. The export ZIP is produced. With a test retention of 0 days, purge runs and a deletion certificate is issued. Verify the tenant leaves no data anywhere.

## 11. Seed data
- Plans Business / Enterprise / Government with the feature matrix from `operator/plans.html`. "Enterprise+" in mock data maps to Enterprise plus overrides (see gaps).
- The 8 tenants from `mockup/data/mock.js` (`nour`, `gnb`, `mosa`, `desertlog`, `alwaha`, `erg`, `nordic`, `horizon`) with region, edition, plan and status, and 12 months of `usage_snapshot` matching the mock values.
- Operator users: "Ops · Faris", "Ops · Lama", "Ops · Sami". Access requests as in `operator/access.html` (one pending for Nour).
- Onboarding state for Nour: 3 of 6 done (admin, languages, branding).
- Health: 90 days of synthetic uptime bars and 3 incidents from the mockup.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Subdomain validator and reserved list; quota threshold calculator (no duplicate alerts); plan-vs-override flag resolution; grant window logic (start/end/revoke); confirm-name exact match |
| Integration | Region trigger rejects updates; provisioning saga (KMS, Keycloak, DB, index) with compensation on failure; suspend pauses jobs; quota 402 on create but **200 on read/attest** for every module's create endpoints (parameterized); TEN-09 grant enforced for operator calls and dual audit rows written; termination export contains all contributors; purge leaves zero rows/objects/index docs/keys; legal hold blocks purge |
| Contract | `IPlanEntitlements` and `IOperatorAccessGrant` consumed by other modules (consumer tests) |
| E2E (Playwright) | Operator wizard happy path + taken subdomain; flag toggle hides Ask AI in tenant; access request → approve → read → revoke; subscription page at 80% and 100%; onboarding auto-completion; all in EN/AR, light/dark, 1440 and 375 px |
| Security | Operator realm can't call tenant APIs without a grant; tenant token can't call `/operator/*`; MFA enforced; IDOR on `/operator/tenants/{id}` with a tampered id |
| Load (k6) | Tenant list with 500 tenants p95 < 500 ms; usage snapshot job for 500 tenants < 10 min |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] Operator console disabled by default in the `onprem` Helm values. When enabled on-prem, it manages only the local tenant(s).
- [ ] Termination pipeline produces a verifiable export and certificate. A runbook for manual purge verification is added to `docs/`.
- [ ] Every data-owning module (M01–M18) has an `IExportContributor`, or a tracked TODO with an owner
- [ ] Quota "never block read/attest" regression test registered as a shared CI step
- [ ] Screens reviewed against the mockup pages listed in §1 by the product owner
