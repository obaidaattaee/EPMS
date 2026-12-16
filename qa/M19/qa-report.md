# M19 · Operator console & subscriptions: senior QA report

| | |
|---|---|
| Module | M19 (`prompts/M19-operator-console-and-subscriptions.md`) |
| Build | `main`. Backend tests ran in throwaway SDK containers (Testcontainers Postgres, Valkey, OpenSearch with a 256 MB heap, Gotenberg), on a snapshot of `HEAD` plus the M19 files. Other agents' uncommitted, non-compiling files were replaced by their `HEAD` version in that snapshot. Web checks ran in the `epms-web-1` dev container. |
| Environment | macOS, Docker Desktop (~6 GB shared), .NET 10, Node 22 / pnpm |
| Tester | Senior QA (automated tests + code review). The browser walk-through of §10 is **pending**: another agent owns Chrome, and the operator realm needs a Keycloak restart to import (O1). |
| Verdict | **Pass (automated).** No Blocker, Critical or Major issue is open. Everything found during the run was fixed and retested (§4). The browser walk-through, screenshots and Playwright runs are handed to the QA agent. |

## 1. Automated suite

| Suite | Result |
|---|---|
| `Epms.Modules.Ten.Tests` (unit) | **87 / 87 passed**, covering: subdomain rules incl. the reserved words `www`, `api`, `admin`, `operator`; custom-domain rules; quota thresholds 80/100 with open-alert de-duplication and clearing; create blocking at the limit; plan vs override resolution; grant windows (start inclusive, end exclusive, only 2/4/8 h, remaining minutes, expired); exact confirm name, case and whitespace included; platform audit hash covers every field; canonical JSON; termination tracker; deletion certificate signature and PDF; open-redirect guard for operator and tenant return URLs (`//evil`, `/\evil`, `/\t/evil`, `/%09/evil`, `/%0d%0a/evil`, `https://evil`, `javascript:`, unknown console paths); custom domains canonicalised (case, trailing dot, IDN → punycode); DNS TXT wire format (answer parsing, mismatched id, NXDOMAIN) |
| `TenTests` (integration) | **17 / 17 passed**. Covered: operator-plane auth (401 without an operator, 403 `mfa_required`, tenant identities refused on `/operator/*`, platform keys per operator); list/stats/detail/CSV are metadata only, use keyset paging and match the latest snapshot; IDOR with a made-up id returns 404; region trigger (`region_immutable`) and the tenant plane can't write `kernel.tenant` (`platform_only`); a region migration needs two distinct operators; wizard (taken / reserved / bad region / bad email); provisioning saga: key, dedicated DB reference, baselines, invited first admin without dev identities, invitation, active, plan flags, `Ten.TenantCreated`, platform `tenant.created`; flag override hides the feature in `/me`, is audited in both logs and emits the event, and setting it back to the plan value removes the override; plan versions (tenants keep theirs, an old version can't be edited or assigned); suspension returns `403 tenant_suspended` and skips recurring jobs, reactivation resumes them, running twice on the same day keeps one snapshot row; quotas: 402 `quota_exceeded` on user invite and on upload, while reads, the acknowledgments list and the subscription page still work, each threshold raises one alert/event however often it runs, subscription numbers equal today's `usage_snapshot`, `config.org` required; TEN-09: validation, no access before approval (refusal in both logs), approver permission, exact window, another operator can't use the grant, one-time link → cookie, reads audited as `operator.read` with actor_type operator and the request id, writes refused (`operator_read_only`), cookie refused on another tenant (`tenant_mismatch`), revoke cuts off the next request, expiry job; onboarding (skip needs a reason, SSO auto-done on Nour); custom domain (canonical form, TXT proof + ingress target, issuing → active only after the certificate, resolves on the domain with the tenant check, another tenant 409, remove, permission); switcher; health (6 services × 90 days, incident turns the banner amber); **termination**: name mismatch (case, trailing space), DB refuses an early/tenant-plane/legal-hold purge, export ZIP (manifest, per-table JSONL with only this tenant's rows), retention window, legal hold, purge leaves **zero rows in all 100+ tenant tables**, no object under `t/<id>/`, status purged, host 404, certificate PDF, RLS forced again; platform audit chain verifies and is immutable; the tenant plane can't see platform tables |
| `Epms.Modules.Iam.Tests` (unit) | **41 / 41 passed** |
| Regression (`RlsCoverageTests`, `TenancyAndApiTests`, `BffTests`, `PipelineTests`) | **31 / 31 passed** together with `TenTests` (RLS coverage over 100+ tenant tables incl. every `ten.*` table, tenancy/API pipeline, BFF incl. return URLs). `IamTests` and `LibTests` were also run: Iam green; five `LibTests` that need the OpenSearch container failed with "Network is unreachable" on the shared Docker (known environment limit, see M18 O9), unrelated to M19 |
| `Epms.Architecture.Tests` | **11 / 11 passed** (module boundaries, SDC-23 no role-name literals, pure domain) |
| Operator app (`apps/operator`) | tsc and ESLint clean, Vitest **21 / 21** |
| Web (`apps/web`) | tsc clean, ESLint clean on the M19 files, Vitest **157 / 157** (23 files, incl. `ten.test.tsx`), i18n parity 4,842 keys EN = AR |
| Playwright `e2e/ten.spec.ts`, `e2e/operator.spec.ts` | **written**, run pending (§2). Covers: subscription at 80/100 %, onboarding, approve/revoke, domains; wizard happy path + taken subdomain; flag toggle; access request; EN/AR × light/dark at 1440 and 375 px with axe. |

## 2. Demo script (prompt §10): browser walk-through pending

| Step | Covered by |
|---|---|
| 1. Operator sign-in with MFA, 8 tenants, charts, hero stats | `Operator_plane_needs_an_operator_with_mfa_and_platform_keys`, `Tenant_list_stats_detail_and_csv_are_metadata_only`. Realm `epms-operator` requires OTP on every sign-in (O1: needs a Keycloak restart to import). |
| 2. New tenant Acme → KSA → Shared + Enterprise → `acme` → admin → create, provisioning, invitation | `Wizard_validates_subdomains_and_provisions_a_tenant` (invitation through `IIdentityAdmin.InviteAsync`, i.e. the Keycloak set-up e-mail in Mailpit) |
| 3. Acme admin onboarding 2/6 → link an IdP → SSO done | `Onboarding_checklist_computes_and_records_steps` (SSO auto-done once an IdP is active, shown on Nour) |
| 4. Switch off AI assistant → Ask AI disappears | `Flag_override_hides_a_feature_in_the_tenant_and_is_audited` (`/me` flags) |
| 5. User limit 3 → 100 % banner, invite 402, acknowledgments still work | `At_100_percent_only_creations_are_refused_and_each_threshold_alerts_once` (limit 2 with 2 users) |
| 6. 2 h access "ticket #4471" → approve → read-only → audit tagged operator → revoke | `Operator_access_is_approved_time_boxed_read_only_audited_and_revocable` |
| 7. Terminate Acme, export, retention 0, purge, certificate, nothing left | `Termination_exports_purges_everything_and_issues_a_certificate`; manual check in `docs/runbooks/tenant-purge.md` |

## 3. Non-functional review

| Area | Finding |
|---|---|
| Plane separation (SDC-01, doc 12 §3.5) | Operator routes (`/api/v1/operator/*`, `/operator-bff/*`) are tenantless. Only an operator session (realm `epms-operator`, own cookie, SameSite=Strict) or, in Development + DevAuth only, `X-Dev-Operator` is accepted there. Tenant cookies and `X-Dev-User` are ignored. Permission keys are `platform.*` and stored in `ten.operator`, never in tenant role templates (SDC-23). |
| Data isolation | Operator queries run on a separate pool with `app.plane = 'platform'`. Platform-only tables (`operator`, `termination`, `platform_audit_event`, `region_migration_request`, `service_day`, `incident`) have a platform-only RLS policy. Shared tables have tenant + platform policies. Plans are readable by everyone. `kernel.tenant` can only be written by the platform plane or the migrator (trigger). Tested: the tenant plane sees 0 platform rows and only its own profile. |
| TEN-09 | A grant is checked on **every** request through the kernel `PrincipalRefKind.Operator` hook, so revoke and expiry apply immediately. The principal holds view keys only, and the guard refuses every non-GET API call. Each read is audited with the request id; refusals go to both logs. The link is one-time (2 min) and the cookie is host-only, tied to the tenant (`tenant_mismatch` elsewhere) and expires with the window. |
| Region (BR-23) | DB trigger on `kernel.tenant` (bypassed only by `app.region_migration_id` in the M23 job). No API edits region. The migration request is record-only, needs two distinct operators (DB check too), and both steps are audited. |
| Termination (TEN-08) | The `ten.purge_tenant` SECURITY DEFINER function checks its own preconditions. It lifts RLS and triggers only inside its transaction and restores both (tested). Files, search indices, cache keys and tenant keys are deleted (crypto-shredding). The certificate is signed over tenant id, subdomain, purge time, export hash and row count. |
| Open redirect | Return URLs are validated when stored and again on redirect (`LocalUrl`): no scheme-relative URLs, backslashes, control/whitespace characters (raw or percent-encoded), or absolute URLs. The operator console also allowlists its page prefixes and uses `LocalRedirect`. The tenant BFF uses the same helper. |
| Quotas (TEN-05) | `IPlanEntitlements.CheckCanCreateAsync` is called only from create paths (user invite, upload begin, document create). Generated files (exports, receipts, evidence) and anonymous speak-up uploads are never blocked. Alerts are idempotent (unique open-alert index). |
| Audit | Platform log is hash-chained and append-only (trigger), with a verifier. Every lifecycle action is written to both logs (platform + tenant mirror with actor_type `operator`). |
| Performance | Tenant list uses keyset paging with a LATERAL latest snapshot. The k6 runs (500 tenants p95 < 500 ms; snapshot job for 500 tenants < 10 min) were **not run** on the shared 6 GB Docker (O4). The usage job is per tenant and uses three count queries through contracts. |
| i18n / a11y | All UI text is in `op.*` / `ten.*` EN + AR. Subdomains, e-mails and URLs are LTR isolates. Logical CSS. Axe checks are in the E2E specs (pending). |
| On-prem (SDC-16) | `values-onprem.yaml` turns the console off (`Epms__Ten__OperatorConsoleEnabled=false` → operator routes 404). |

## 4. Issues found and fixed during QA

| # | Severity | Issue | Fix |
|---|---|---|---|
| 1 | Critical | Open redirect: return URLs with tab/encoded control characters could leave the origin (security review) | Shared `LocalUrl` guard, validated when stored, `LocalRedirect`, console allowlist; tenant BFF fixed too; tests for every listed vector |
| 2 | Major | Circular DI: document create → entitlements → usage → document catalogue | Usage reader resolves contracts lazily |
| 3 | Major | Seed: today's demo snapshot didn't equal the mockup figures | Last daily row is the mockup value |
| 4 | Minor | Tests counted with a superuser (RLS bypassed), so other tenants' rows were included | Tenant-scoped checks run through the app role |
| 5 | Critical (security review, HIGH) | Custom-domain takeover: verification passed when a domain merely pointed at the shared ingress, so a tenant could claim another tenant's domain | Proof of control: per-tenant random token in TXT `_epms-challenge.<domain>` (real DNS lookup behind `IDnsResolver`) **and** the domain reaching the ingress; claims by other tenants refused (canonical, case-insensitive, IDN-normalised; unique indexes); `active` only once the certificate is issued (`ICertificateIssuer`); the dev verification list is ignored outside Development. Tests: no TXT, wrong token, right token not pointing, issuing → active only after issue, resolves on the domain with the tenant check, another tenant 409 |
| 6 | Blocker (dev stack) | Keycloak crash loop: the operator realm's seeded passwords were shorter than its 14-character policy | Dev password `Dev-Operator-2026!` (README), realm `sslRequired: none` for local HTTP like the tenant realm; Keycloak recreated, `epms`, `epms-operator` and `okta-test` imported and healthy |

## 5. Open items

| # | Item |
|---|---|
| O1 | Browser walk-through and both Playwright specs are pending. The `epms-operator` realm needs a Keycloak restart (`docker compose restart keycloak`) to import; the `operator` compose service starts with `--profile operator`. |
| O2 | Export bundle: generic per-table JSONL + original files + `IExportContributor` hook. Per-module readable PDF/CSV contributors are TODO for each data-owning module (owner: each module's maintainer, tracked in D-M19-6). |
| O3 | Custom domains: the cert-manager status adapter (Certificate per host) arrives with M23; until then only Development's stub reports a certificate as issued, so a domain stays "issuing" elsewhere. |
| O4 | k6 load (500 tenants) not run on the shared box. |
| O5 | AI token metering reads 0 until M22 (`IAiUsage`). HR sync status for onboarding "Organization data" comes with M20 (manual tick or skip until then). |
| O6 | Production compose (`compose.prod.yaml`) and the production realm don't include the operator realm yet. On Helm it is configured through `operatorConsole.*`. |
| O7 | `Ten.TenantPurged` is recorded in the platform audit log only: the tenant outbox is purged with the tenant. |

## 6. Post-tag security fixes

| # | Severity | Issue | Fix |
|---|---|---|---|
| P1 | High (security review) | The UDP TXT lookup behind custom-domain verification accepted any packet with the matching transaction id. An off-path attacker could race a forged answer and verify a domain they don't control. | `UdpDnsResolver` now accepts a packet only if it comes from the queried server on port 53 and is a non-truncated response to exactly the question asked (name, TXT, IN). Only records owned by the queried name or by a name in its CNAME chain within the same answer count. Mismatched or malformed packets are ignored and the resolver keeps waiting until the 3 s timeout. Two independent lookups (each with a fresh socket, source port and id) must agree before a TXT answer counts; otherwise the domain is not verified. Unit tests use crafted packets: wrong id, not a response, truncated, other question name, type A, cut short, NXDOMAIN, foreign owner name, CNAME chain followed, record not reached by the chain, wrong class, spoofed source address and wrong port, and inconsistent lookups. |
