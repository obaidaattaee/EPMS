# M20 · Integrations and Public API

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **XL** · Phase E (Platform & reach) · Depends on: M00, M01, M02, M07, M09 (and every module whose API is exposed: M03, M05, M10, M14, M15, M16, M17, M18) · Blocks: M21 (push via the integration hub), M23 (pen-test scope).

---

## 1. Context

**EPMS** sits between people, the tenant's identity and HR systems, and their collaboration, ITSM, LMS, SIEM and BI tools (SRS §3.1). This module is the **Integration Hub** from SRS §3.2:
- inbound provisioning (SCIM, HR sync)
- outbound and two-way connectors (Teams, Slack, SharePoint/Drive, LMS, ITSM, SIEM, BI)
- the **public REST API** for customers' own systems, with OAuth clients and signed webhooks

Every connector must also work **on-prem through a configurable proxy** (COM-03) and degrade gracefully when internet is unavailable (§2.2).

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Baseline: §3.4 API conventions, §3.5 auth (API clients via Keycloak), §3.6 events/outbox, SDC-01…22. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` | Kernel: `IOutbox`, `IJobScheduler`, `IFileService`, rate limiting, idempotency, problem details. |
| `docs/00-SRS.md` §8.2 (API-01…06 + webhook catalogue), §8.3 (INT-01…12), §8.4 (COM-01…03), IAM-03, ADM-02, ADM-09, LIB-11, AUD-06, EXC-08, VIO-05, RPT-05, TRN-03, NTF-01, NTF-04/05, BR-18 | The requirements. |
| `docs/11-production-tech-stack.md` §3.10 | Chosen libraries (Teams SDK, Slack Bolt, Vector, Scalar, LTI 1.3). |
| `mockup/app/integrations.html`, `mockup/app/hr-sync.html` | Screens to port 1:1. |
| `docs/DESIGN.md` | Visual language. |

**All SDC-01 … SDC-22 apply.** The most critical here:
- **SDC-05:** every API call is authorized by scope **and** by the same permission checks the UI uses.
- **SDC-13:** chat and push messages carry no confidential content.
- **SDC-07:** every inbound sync and outbound delivery is idempotent.
- **SDC-17:** connector secrets live in the vault.
- **SDC-21:** the public API is additive within `/v1`.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Make EPMS a good citizen of the customer's landscape:
- users and org data **flow in** automatically (SCIM, HR) and joiners/movers/leavers have the right effects
- people **act where they already work** (approve and attest from Teams/Slack)
- documents can be **imported** from SharePoint/Drive
- training **completion comes back** from the LMS
- exceptions and cases can be **pushed to ITSM**
- audit logs **stream to the SIEM**
- BI gets a **data feed**
- customers integrate with a **documented, versioned, rate-limited public API and signed webhooks**

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| IAM-03, INT-01 | SCIM 2.0 server (`/scim/v2/Users`, `/Groups`) per tenant. Deprovisioned users lose access **within 15 minutes**. Works whether Keycloak's SCIM or EPMS's own endpoint is the target (see D-note in §4). |
| ADM-02, INT-02 | HR sync: connectors for REST API (Workday, SAP SuccessFactors, Oracle HCM, Jisr via a generic mapping), SCIM, and **scheduled CSV over SFTP**. Joiner/mover/leaver detection, sync log with errors, manual override of individual records. |
| Directory connectors (decision 4 Dec 2026) | `IDirectoryConnector` sources for user/org import and **scheduled sync**: **LDAP / Active Directory** (LDAPS bind, base DN, user and group filters; optionally also configured as **Keycloak LDAP user federation** so AD users sign in with their AD password), **Microsoft Entra ID** (Microsoft Graph API sync of users/groups, and/or SCIM push), **Okta** (Okta API and/or SCIM), **Google Workspace** (Admin SDK Directory API). Each has: connection test, attribute mapping, **group → role/group mapping rules**, schedule (hourly/daily/manual), **deactivate-on-removal** switch, dry run, sync history. They feed the same wizard as M01's file import. On-prem they work through the COM-03 proxy (LDAP usually direct). |
| ADM-09 | Integration management: API clients (OAuth 2.0 client credentials) with scopes, secret rotation and revocation; webhook subscriptions; connector credentials and keys with rotation |
| API-01…06 | Public REST API `/api/v1` coverage (API-03), OAuth (API-02), rate limits (API-04), pagination/filters/idempotency/error envelope (API-05), webhooks with HMAC-SHA256, 24 h exponential retries and replay (API-06) |
| Webhook catalogue | `document.published`, `document.retired`, `workflow.task.assigned/completed`, `attestation.completed/overdue`, `review.due/overdue`, `exception.approved/expiring/expired`, `violation.created`, `user.provisioned/deprovisioned` |
| INT-04, NTF-01 | Microsoft Teams app and Slack app: task cards, reminders, **approve / reject / return / attest from chat**, deep links (NTF-05). Content-free messages (NTF-04). |
| INT-05, LIB-11 | Import from SharePoint (Microsoft Graph) and Google Drive (Drive API), preserving source metadata, feeding M03's bulk-import pipeline |
| INT-06 (Could) | E-signature connector stub (DocuSign/Adobe Sign/national e-sign) behind a flag, used by M08 when enabled (WF-06 optional) |
| INT-07, TRN-03 | LMS: LTI 1.3 tool launch links per document, plus a completion API/webhook receiver recorded against the user |
| INT-08 (Could) | GRC: control/risk link-out via API (read) |
| INT-09, EXC-08, VIO-05 | ITSM (ServiceNow, Jira): create exceptions via API from external tools; push exceptions and violation cases as tickets; status back-sync |
| INT-10, RPT-05 | BI: scheduled data feed (CSV/Parquet to SFTP/S3) and a read-only reporting export API |
| INT-11, AUD-06 | SIEM streaming: syslog over TLS (RFC 5424) and webhook, via **Vector** |
| COM-01, COM-03 | TLS 1.2+ everywhere. All outbound calls through a configurable HTTP(S) proxy and allow-list. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| SSO login itself (SAML/OIDC brokering, MFA) | M01 |
| Email delivery and templates | M07 (M20 adds Teams/Slack channels to M07's router) |
| Mobile push (FCM/APNs) | M21 |
| Bulk-import validation and dry-run engine | M03 (M20 supplies files and metadata from connectors) |
| The domain logic behind each API resource | Owning module (M20 hosts gateway concerns: scopes, docs, rate limits, webhooks) |
| AI provider integration (INT-12) | M22 |
| Tenant plan flags `api.public`, `siem.streaming` | M19 (M20 checks them) |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `IOutbox`, `IJobScheduler`, `IFileService`, rate limiter, idempotency store | M00 | Delivery, scheduling, files |
| `IUserProvisioning` (`Create`, `Update`, `Deactivate`, `AssignGroups`, plus Keycloak org/client administration) | M01 | SCIM/HR/directory-sync effects; creating OAuth clients in Keycloak; configuring Keycloak LDAP federation. M01 publishes the resulting `Iam.*` events. |
| `IImportPipeline` (dry run, chunked commit, error files, history) | M00 | Directory syncs run as import jobs with source `connector`, so they share dry run, history and error files with file imports |
| `IOrgDirectoryWriter` (org units, locations, job titles, managers) | M02 | HR sync writes org data. M02 publishes the resulting `Adm.*` events (movers = `Adm.OrgMembershipChanged`). |
| `INotificationChannel` registration point | M07 | Plug in `teams` and `slack` channels |
| `IDocumentCommands` (bulk import job: `EnqueueImport(files, metadata, source)`) | M03 | SharePoint/Drive imports |
| `IApprovalEngine.Decide(taskId, decision, comment, actor)` | M08 | Approve from chat |
| M10's attestation API (`/api/v1/att/...`, called on behalf of the chat user) and `IAttestationReader` for the read-proof check | M10 | Attest from chat (only when read-proof is "none"; otherwise deep link) |
| `IExceptionService.CreateFromExternal(...)` | M14 | EXC-08 |
| `ICaseExportService` | M16 | VIO-05 push |
| `IReportDataset` | M17 | RPT-05 |
| `IAuditExportCursor` (tail of the audit chain) | M18 | SIEM shipping |
| `IPlanEntitlements` | M19 | Flags `api.public`, `siem.streaming` |
| Integration events: `Pub.VersionPublished`, `Pub.DocumentRetired`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Att.Completed`, `Att.Overdue`, `Rev.ReviewDue` (stages d90…d0 → `review.due`), `Rev.ReviewEscalated` (→ `review.overdue`), `Exc.Approved`, `Exc.Expiring`, `Exc.Expired`, `Vio.CaseCreated`, `Iam.UserProvisioned`, `Iam.UserDeactivated` | M09, M08, M10, M13, M14, M16, M01 | Mapped 1:1 to the public webhook catalogue |

**Exposes**
| Contract / event | Used by |
|---|---|
| Public API gateway concerns: OAuth scopes registry `IApiScopeRegistry`, `[ApiScope("documents.read")]` attribute | All modules exposing endpoints |
| `Int.HrSyncCompleted {joiners, movers, leavers, errors}` (summary only). Joiner/mover/leaver effects are **not** M20 events: they surface as M01's `Iam.UserProvisioned` / `Iam.UserDeactivated` and M02's `Adm.OrgMembershipChanged`, which M09, M10 and M13 consume. | M19 onboarding, admin dashboards |
| `Int.LmsCompletionReceived {userId, courseRef, documentId}` | M11 |
| `Int.ExternalTicketUpdated` | M14, M16 |
| `IHrSyncStatus` | M19 onboarding |
| `IDirectoryConnector` (extension point: `Kind`, `TestConnection`, `ReadUsers(cursor)`, `ReadGroups(cursor)`, `MapAttributes`, capabilities `{delta, groups, photo}`) with built-in implementations `ldap`, `entra`, `okta`, `google` | M01 user-import wizard (as sources), M02 Import center ("Connected directories" card) |
| `Int.DirectorySyncCompleted {connectorId, kind, created, updated, deactivated, errors}` (summary only; per-user effects are M01/M02 events) | M19 onboarding, admin dashboards |
| Teams/Slack channel adapters | M07 router |

**Decision note (D-SCIM):** Keycloak 26.8 supports SCIM at realm level only, and organization-scoped SCIM isn't confirmed (doc 11 §6). **Default:** EPMS hosts its own per-tenant SCIM endpoint `/scim/v2` (resolved by tenant subdomain plus a tenant-scoped bearer token). It writes users through `IUserProvisioning`, which then syncs to Keycloak. Revisit if Keycloak gains org-scoped SCIM.

## 5. Domain model (schema `int`, all tables tenant-scoped with RLS)

| Table | Key columns | Rules |
|---|---|---|
| `connector` | `id`, `tenant_id`, `kind` (`teams`/`slack`/`sharepoint`/`gdrive`/`servicenow`/`jira`/`lms_lti`/`docusign`/`siem_syslog`/`siem_webhook`/`bi_feed`/`grc`), `status` (`not_connected`/`connected`/`error`/`disabled`), `config jsonb`, `secret_ref` (vault path), `last_ok_at`, `last_error`, `created_by` | Secrets are never stored in the DB and never returned by the API (SDC-17). `config` is validated per kind. |
| `hr_source` | `id`, `tenant_id`, `kind` (`api`/`scim`/`sftp_csv`), `vendor`, `schedule_cron`, `mapping jsonb` (field → EPMS attribute), `secret_ref`, `enabled` | One active source per tenant (Should: allow more with precedence) |
| `hr_sync_run` | `id`, `tenant_id`, `source_id`, `started_at`, `finished_at`, `status` (`running`/`success`/`partial`/`failed`), `records`, `joiners`, `movers`, `leavers`, `warnings`, `errors` | |
| `hr_sync_item` | `run_id`, `employee_no`, `event` (`join`/`move`/`leave`/`update`/`noop`), `diff jsonb`, `effect_summary_key`, `status` (`success`/`failed`/`overridden`), `error_code`, `override_by`, `override_at`, `override_values jsonb` | Manual override re-applies the record with corrected values (ADM-02) |
| `scim_token` | `id`, `tenant_id`, `name`, `hash`, `last4`, `created_at`, `expires_at`, `revoked_at` | Shown once |
| `api_client` | `id`, `tenant_id`, `name`, `keycloak_client_id`, `scopes text[]`, `secret_last4`, `created_by`, `created_at`, `rotated_at`, `revoked_at`, `calls_30d` | The secret lives in Keycloak. EPMS keeps only the last 4. |
| `webhook_subscription` | `id`, `tenant_id`, `url`, `events text[]` (wildcards like `exception.*`), `secret_ref`, `active`, `created_by` | HTTPS only. Private/internal IPs rejected unless on-prem allow-listed (SSRF guard). |
| `webhook_delivery` | `id`, `subscription_id`, `event_id`, `event_type`, `payload_hash`, `attempt`, `status` (`pending`/`delivered`/`failed`/`dead`), `http_status`, `next_attempt_at`, `last_error`, `delivered_at` | Exponential backoff for 24 h, then `dead`. Replay creates a new attempt. |
| `chat_link` | `tenant_id`, `user_id`, `platform` (`teams`/`slack`), `external_user_id`, `linked_at` | Maps a chat identity to an EPMS user via an OAuth-verified link |
| `external_ticket` | `tenant_id`, `system`, `external_id`, `object_type` (`exception`/`case`), `object_id`, `status`, `last_synced_at` | |
| `lms_link` | `tenant_id`, `document_id`, `course_ref`, `lti_deployment_id`, `launch_url` | |
| `feed_run` | `tenant_id`, `feed` (`bi`/`siem`), `started_at`, `rows`, `status`, `target` | |

**Business rules**
- **JML effects:**
  - **Joiner:** M01 creates the user. M10 assigns onboarding documents (ATT-08, default due in 14 days). M09 re-evaluates audiences.
  - **Mover:** M02 updates the user's org unit. M09 updates audiences. M13 transfers ownership if the person was an owner.
  - **Leaver:** M01 deactivates the user (sessions killed). M10 cancels open attestations (BR-18). M08 reassigns open tasks to the fallback. M13 transfers ownership (BR-12).
- **Deprovision SLA:** from the SCIM DELETE/PATCH `active=false`, or the HR leaver record, to sessions revoked and tokens rejected in **≤ 15 minutes** (IAM-03).
- **Chat payloads:** never include document body or Confidential/Restricted titles the recipient can't see (NTF-04). Actions re-check permission and SoD server-side.

## 6. API

### 6.1 Public API surface (API-03), all under `/api/v1`, OpenAPI 3.1 tagged `public`
| Resource | Methods | Scope | Owner module |
|---|---|---|---|
| `documents`, `documents/{id}/versions` | GET list/detail, POST draft | `documents.read`, `documents.write` | M03/M05 |
| `attestations` | GET, POST offline attestation | `attestations.read`, `attestations.write` | M10 |
| `users`, `org-units` | GET, POST/PATCH (sync) | `directory.read`, `directory.write` | M01/M02 |
| `exceptions` | GET, POST (EXC-08) | `exceptions.read`, `exceptions.write` | M14 |
| `frameworks`, `controls`, `mappings` | GET | `frameworks.read`, `mappings.read` | M15 |
| `reports/{key}/data` | GET | `reports.read` | M17 |
| `audit-events` | GET | `audit.read` | M18 |
| `cases` | POST (ITSM-originated create) | `cases.write` | M16 |

- All responses follow doc 12 §3.4: cursor pagination, filters, `Idempotency-Key` on POST, `ETag`, RFC 9457 errors, `429 Retry-After` at 600 req/min per client (configurable per tenant).
- OAuth: client-credentials tokens (system) and auth code + PKCE (user-delegated). Delegated calls also apply the user's permissions (SDC-05).

### 6.2 Management API (tenant admin, permission `config.org`)
| Method & path | Purpose |
|---|---|
| `GET /int/connectors` · `PUT /int/connectors/{kind}` · `POST /int/connectors/{kind}/test` · `DELETE /int/connectors/{kind}` | Connected apps |
| `GET/POST /int/api-clients` · `POST /int/api-clients/{id}/rotate` · `POST /int/api-clients/{id}/revoke` | API clients. The secret is returned **once** on create/rotate. |
| `GET/POST /int/webhooks` · `PATCH/DELETE /int/webhooks/{id}` · `GET /int/webhooks/{id}/deliveries` · `POST /int/webhooks/{id}/replay?status=failed&since=` · `POST /int/webhooks/{id}/test` | Webhooks |
| `GET /int/webhooks/stats?days=14` | Delivered/failed per day (chart) |
| `GET/PUT /int/hr-source` · `POST /int/hr-sync/run` · `GET /int/hr-sync/runs` · `GET /int/hr-sync/runs/{id}/items` · `POST /int/hr-sync/items/{id}/override` | HR sync |
| `GET/POST /int/scim-tokens` · `POST /int/scim-tokens/{id}/revoke` | SCIM tokens |
| `GET /int/proxy` · `PUT /int/proxy` (on-prem) | Outbound proxy and allow-list (COM-03) |
| `GET/POST /int/directories` · `PUT/DELETE /int/directories/{id}` · `POST /int/directories/{id}/test` · `POST /int/directories/{id}/dry-run` · `POST /int/directories/{id}/sync` · `GET /int/directories/{id}/runs` | Directory connectors (LDAP/AD, Entra ID, Okta, Google). Bind passwords and client secrets go to the vault and are never returned. Permission `integrations.manage` + `users.import`. |

### 6.3 Inbound endpoints
| Path | Purpose |
|---|---|
| `/scim/v2/Users`, `/scim/v2/Groups`, `/scim/v2/ServiceProviderConfig`, `/scim/v2/Schemas` | SCIM 2.0 (RFC 7643/7644), filtering `userName eq`, PATCH ops, pagination |
| `/hooks/teams/messages`, `/hooks/slack/events`, `/hooks/slack/interactivity` | Bot messages and card actions (signature-verified) |
| `/hooks/lms/completion`, `/lti/launch`, `/lti/jwks` | LTI 1.3 and completion |
| `/hooks/itsm/{system}` | Ticket status callbacks (HMAC or OAuth verified) |

**Webhook payload envelope:** `{ id, type, occurredAt, tenant, data: { ids + minimal fields } }`. Headers: `EPMS-Signature: t=…,v1=HMAC_SHA256(secret, t + "." + body)`, `EPMS-Event-Id`, `EPMS-Delivery-Attempt`.

**Events published:** see §4 "Exposes". **Consumed:** the catalogue mapping in §4.

## 7. Screens (tenant admin; nav group "Organization")

### 7.1 Integrations: `/admin/integrations` (mockup `app/integrations.html`)
- Page header: "Integrations", sub "Connect collaboration, document, HR, ITSM and BI tools — plus your own API clients and webhooks".
- Two-column layout: **section menu** (`secmenu`, 250 px; chips on mobile) and content. `?section=apps|api|hooks` is deep-linkable.
  - **Connected apps** ("Ready-made connectors", count `connected/total`)
  - **API clients** ("OAuth 2.0 credentials", count)
  - **Webhooks** ("Signed event delivery", count)

**a) Connected apps:** a grid of cards (2 columns on sm, 3 on 2xl). Each card has a tile icon, name, one-line description, a status chip (Connected green / Not connected grey / Error red) and a button (Configure ghost / Connect secondary).

| App | Icon | Description |
|---|---|---|
| Microsoft Teams | `message-square` | Tasks, reminders, approve in chat |
| Slack | `hash` | Notifications & approvals |
| SharePoint | `share-2` | Import documents |
| Google Drive | `hard-drive` | Import documents |
| ServiceNow | `life-buoy` | Exceptions & cases |
| LMS (LTI 1.3) | `graduation-cap` | Course links & completion |
| DocuSign | `pen-tool` | Formal signatures (optional) |
| SIEM (syslog) | `radar` | Audit log streaming |
| Power BI | `bar-chart-3` | Analytics feed |

Jira appears as a second ITSM card. Connect/Configure opens a **drawer** with:
- the kind-specific form (tenant/site URL, OAuth consent button, syslog host/port/TLS CA, SFTP target, …)
- **Test connection**
- last OK and last error
- Disconnect (danger, confirm)

Apps whose plan flag is off show a lock and "Not in your plan".

**b) API clients:** card header `key-square` tile, title, sub "Secrets are shown once at creation — only the last 4 characters are kept visible", and a **New client** primary button (sm).
- Table columns: Name · Client ID (mono, LTR) · Secret (`••••••••` + last 4, mono) · Scopes (md+, tags, LTR) · Calls (30 d) (lg+, num) · actions (Rotate secret `refresh-ccw`, Revoke `ban` danger).
- Footer info: "Rate limit: 600 requests/minute per client · cursor pagination · idempotency keys on POST".
- The **New client modal** has Name and a scopes multi-select grouped by resource. On success, a one-time secret panel appears with a copy button and the warning "Copy the secret now — it won't be shown again." Rotate asks for confirmation and shows the new secret once. Revoke asks for confirmation, and the client stops working immediately.

**c) Webhooks:** card header `webhook` tile, sub "HMAC-SHA256 signed · retries with backoff for 24 h · replay any delivery".
- Stacked bar chart of Delivered (green) vs Failed (red) per day over 14 days.
- Table: URL (mono, LTR) · Events (tags) · Success % chip (green > 98, amber otherwise) · actions (Replay failed `rotate-ccw`, Edit, Delete).
- **Add webhook** modal: URL, events (checkbox tree from the catalogue + wildcard), and a secret that's generated and shown once.
- A row click opens the **deliveries drawer**: time, event, attempt, HTTP status, latency, and per-row replay.

### 7.2 HR sync: `/admin/hr-sync` (mockup `app/hr-sync.html`)
- Page header "HR sync", sub "Joiners, movers and leavers from your HR system keep audiences and ownership correct", and a **Run sync now** primary button (`refresh-cw`). It shows a toast "Sync started" and is disabled while a run is in progress.
- Row 1 (xl: 360 px + rest):
  - **Last run card:** large status tile (green check / amber warning / red x), "Last sync succeeded", "Today 06:00 · 2,480 records · 1 warning". Three mini tiles: Joiners (success-soft), Movers (info-soft), Leavers (danger-soft). Source line (`plug`): "Source: SFTP CSV (Workday export) · daily 06:00", with a **Configure source** link opening the source drawer (kind, vendor, schedule, mapping editor with a preview of the first 5 rows, test).
  - **Changes per week:** stacked bar chart (joiners green, movers blue, leavers red) over 10 weeks.
- **Sync log card** (`list` tile): sub "Errors can be fixed with a manual override".
  - Columns: Date · Event chip (Joiner green / Mover sky / Leaver red) · User · Effect in EPMS (md+), for example:
    - "14 onboarding documents assigned (due in 14 days)"
    - "Audience updated: +3 IT documents"
    - "Access removed; 2 open attestations cancelled"
    - "Ownership of 3 documents → department head"
    - "Manager not found in directory"
  - Then Status chip, and actions: **Manual override** (`wrench`) only on failed rows. It opens a modal with the HR record diff, editable fields (manager, org unit, job title, location), and Apply.
- Filters: run, event, status, date range.

### 7.2b Directory connectors: `/admin/integrations?section=directories` (cards also reachable from M01's user-import wizard step 1 and M02's Import center)
**Mockup:** the source cards in `mockup/app/user-import.html` (step 1) and the "Connected directories" card in `mockup/app/import-center.html`; settings use the Integrations connector drawer pattern.
- **One card per kind** (LDAP / Active Directory, Microsoft Entra ID, Okta, Google Workspace): status chip (Not connected / Connected / Error), last sync time and counts, **Configure** and **Sync now**.
- **Configure drawer (wizard):** 1 Connection (LDAP: host, port, LDAPS, bind DN, password, base DN, user filter, group filter; "Also use for sign-in (Keycloak federation)" switch · Entra: tenant ID, client ID, secret or certificate, Graph permissions checklist · Okta: org URL, API token · Google: service account JSON, admin email, domain) → **Test connection** → 2 Attribute mapping (same field list as M01's import) → 3 Rules (group → role, group → EPMS group, default role, deactivate users removed from the directory, scope filter OU/group) → 4 Schedule (manual / hourly / daily at HH:mm tenant time) → 5 Dry run summary → Save.
- **Sync history:** runs table (started, trigger, created, updated, deactivated, errors, status) with error file download; reuses M00 import history.
- **States:** connection errors show the server message safely (no secrets), air-gapped deployments show "Unavailable in this deployment" for cloud directories.

### 7.3 Security › SCIM (extends M01's security page, section `idp`)
A "SCIM provisioning" card shows the base URL (LTR, copy), tokens (name, last4, created, expires) with Create (shows once) and Revoke, and the last SCIM call time.

### 7.4 Chat experiences (Teams and Slack)
- **Approval card:** doc ID, title (only if the user may see it), step, due, change class, "What changed" summary (if not confidential). Buttons: Approve · Return · Reject (comment required for Return/Reject, collected in a dialog) · Open in EPMS (deep link). Results update the card in place, e.g. "Approved by you · 10:42".
- **Attestation card:** title, due date. If the document has read-proof or a quiz, there's **Open to read** only. Otherwise, **Acknowledge** + statement text + Open.
- **Reminder digest:** list of items with deep links.
- **Linking:** the first interaction asks the user to link their account (OAuth to EPMS), then confirms.
- All cards are localized to the user's preferred language, and Arabic cards use RTL Adaptive Card text direction.

**States:** loading/empty/error for every list. Empty states: "No webhooks yet — add one to receive events", "No sync has run yet". Arabic layout mirrors. URLs, IDs and secrets stay LTR.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M20-US-01 | As a **tenant admin**, I want users provisioned and deprovisioned from our IdP via SCIM so that access always matches HR reality. | IAM-03, INT-01 |
| M20-US-02 | As a **tenant admin**, I want HR joiners, movers and leavers synced daily from API, SCIM or SFTP CSV so that audiences, attestations and ownership stay correct. | ADM-02, INT-02, BR-12, BR-18 |
| M20-US-03 | As a **tenant admin**, I want to see every sync result and fix failed records manually so that one bad row doesn't block a person. | ADM-02 |
| M20-US-04 | As an **integration developer**, I want OAuth clients with scopes, rotation and revocation so that my systems can call EPMS safely. | ADM-09, API-02 |
| M20-US-05 | As an **integration developer**, I want a documented, versioned API with pagination, idempotency, rate limits and a standard error format so that integrations are robust. | API-01, API-03…05 |
| M20-US-06 | As an **integration developer**, I want signed webhooks with retries and replay so that I never miss an event. | API-06 |
| M20-US-07 | As an **approver**, I want to approve, return or reject from Teams or Slack so that I can decide without opening the app. | INT-04, WF-10 |
| M20-US-08 | As an **employee**, I want attestation reminders in Teams/Slack with a link straight to the document so that I finish on time. | INT-04, NTF-05 |
| M20-US-09 | As a **policy admin**, I want to import documents from SharePoint or Google Drive with their metadata so that migration is fast. | INT-05, LIB-11 |
| M20-US-10 | As a **training manager**, I want documents linked to LMS courses and completions recorded so that training and attestation evidence align. | INT-07, TRN-03 |
| M20-US-11 | As a **compliance officer**, I want exceptions and violation cases pushed to ServiceNow/Jira, and exceptions created from them, so that work stays in one queue. | INT-09, EXC-08, VIO-05 |
| M20-US-12 | As a **security team member**, I want the audit log streamed to our SIEM so that EPMS activity is monitored with everything else. | INT-11, AUD-06 |
| M20-US-13 | As a **BI analyst**, I want a scheduled data feed so that I can build our own dashboards. | INT-10, RPT-05 |
| M20-US-15 | As a **tenant admin**, I want to import and keep users in sync from LDAP/Active Directory, Entra ID, Okta or Google Workspace, with group-to-role rules and deactivation of removed users, so that EPMS always mirrors our directory. | IAM-03, INT-01, decision 4 Dec 2026 |
| M20-US-14 | As an **on-prem admin**, I want all outbound integrations through our proxy and allow-list so that we pass our network controls. | COM-03 |

## 9. Acceptance criteria

**M20-US-01: SCIM**
- **Given** Microsoft Entra ID's SCIM validator and Okta's SCIM test suite pointed at `/scim/v2` with a tenant token, **then** both pass: create, filter, patch, deactivate, groups.
- **Given** a user is PATCHed `active=false`, **then** within **15 minutes** (target 1 minute) their sessions are revoked in Keycloak, API tokens are rejected, and `Iam.UserDeactivated` and the `user.deprovisioned` webhook fire.
- **Negative:** a SCIM token from tenant A used on `b.<domain>` gets `401`. A revoked token gets `401`. The token value never appears in logs.

**M20-US-02: HR sync**
- **Given** a CSV with 2,480 rows over SFTP, **when** the 06:00 job runs, **then** joiners, movers and leavers are detected by comparing to the last snapshot by `employee_no`, and a run row with counts is created.
- **Given** a **joiner** matching an onboarding audience, **then** 14 documents are assigned with a due date 14 days later (ATT-08 default from tenant config).
- **Given** a **leaver** who owns 3 documents, **then** open attestations are cancelled (kept in history, BR-18), open tasks are reassigned to fallback assignees, and ownership moves to the department head (BR-12). Each effect appears in the log row's "Effect" text.
- **Given** the same file is processed twice, **then** the second run is all `noop` (SDC-07).
- **Given** malformed rows, **then** the run is `partial`, valid rows apply, and invalid rows are `failed` with an error code.
- **Given** a run would deactivate more than 10% of users (a configurable safety threshold), **then** it stops for admin confirmation (protects against truncated files).

**M20-US-03: override**
- **Given** a failed row "Manager not found in directory", **when** the admin selects a manager and applies, **then** the row status becomes `overridden`, the effect applies, and an audit event records the admin and the values.
- **Negative:** a non-admin gets `403`, and the override button is hidden.

**M20-US-04: API clients**
- **Given** I create a client with `documents.read`, **then** the secret shows once, and later list calls show only the last 4.
- **Given** that client calls `POST /documents`, **then** `403 insufficient_scope`.
- **Given** I rotate, **then** the old secret stops working within 60 s and the new one works. Given I revoke, **then** all its tokens are rejected immediately.

**M20-US-05: API conventions**
- **Given** the OpenAPI document, **then** every public endpoint has a tag, scopes, examples, error schemas and pagination parameters, and Scalar renders at `/docs`.
- **Given** a breaking change to a `public` endpoint in a PR, **then** oasdiff fails CI (SDC-21).
- **Given** a delegated token for an employee, **when** listing documents, **then** only documents that employee can see are returned (the same scope filter as the UI).

**M20-US-06: webhooks**
- **Given** a subscription to `exception.*`, **when** an exception is approved, **then** one delivery is POSTed with a valid `EPMS-Signature` that verifies with the shown secret (a test verifier is provided in docs).
- **Given** the receiver returns `500` for 2 hours, **then** attempts follow exponential backoff, and delivery succeeds once it recovers. Total retry window 24 h, then `dead`.
- **Given** I click Replay failed, **then** dead/failed deliveries since the chosen time are re-queued with new attempt numbers and the same event id (idempotent on the receiver side).
- **Negative:** a URL resolving to `10.0.0.0/8`, `169.254.0.0/16` or `localhost` is rejected in SaaS (SSRF), unless explicitly allow-listed on-prem.

**M20-US-07: approve from chat**
- **Given** a Teams-linked approver has a task, **then** they receive an Adaptive Card within 1 minute of assignment.
- **When** they press Approve, **then** M08 records the decision with `channel=teams`, the version hash and the actor. The card updates, and the web tracker shows the step complete.
- **Given** the tenant SoD policy is ON and the approver is the version's author or editor, **then** the action is refused with "You can't approve your own change" (BR-02, SDC-06).
- **Given** Return or Reject, **then** a comment is required in the card dialog (WF-03).
- **Given** a Confidential document, **then** the card shows only the ID, the permitted title and the deep link, with no change summary (NTF-04).

**M20-US-08: attest from chat**
- **Given** a document with no read-proof or quiz, **then** Acknowledge in Slack records the attestation with `channel=slack`, the user agent "Slack", and the statement text.
- **Given** read-proof or a quiz is required, **then** the card shows only "Open to read", and the deep link opens the exact document page after auth (NTF-05).

**M20-US-09: SharePoint/Drive import**
- **Given** a SharePoint library with 50 files and metadata columns, **when** the admin selects a folder and maps columns, **then** the files enter M03's import as a dry run with a validation report, and source metadata (author, modified date, path, source URL) is preserved on the created documents.

**M20-US-10: LMS**
- **Given** a document linked to an LTI 1.3 course, **then** the document page shows "Open course". The launch passes the user identity, and the completion callback records completion and appears in the user's training evidence.

**M20-US-11: ITSM**
- **Given** ServiceNow is connected, **when** an exception is approved, **then** a ticket is created with the link stored. A ticket closure callback updates `external_ticket.status` and adds a note on the exception timeline.
- **Given** a ServiceNow client calls `POST /api/v1/exceptions` with `exceptions.write`, **then** an exception is created in Draft/Pending per M14 rules (EXC-08), with the ticket as its source.
- **Given** a violation case pushed to ITSM, **then** only fields allowed by the case-team policy are sent (VIO-03 restricted). The reporter identity is never sent for anonymous cases.

**M20-US-12: SIEM**
- **Given** syslog over TLS is configured, **then** every new audit event arrives as RFC 5424 JSON within 60 s, carrying tenant, actor, action, object, time, hash, and **no** document body.
- **Given** the SIEM is down, **then** Vector buffers to disk and delivers in order when it returns. The gap is visible in `feed_run`.

**M20-US-13: BI feed**
- **Given** a daily feed to SFTP, **then** CSV/Parquet files per dataset (documents, attestations, exceptions, coverage) arrive with a manifest and row counts. Datasets respect the data scope configured for the feed's service account.

**M20-US-14: proxy**
- **Given** `HTTPS_PROXY` and the allow-list are set on-prem, **then** every outbound connector call goes through the proxy, and calls to non-allow-listed hosts fail with a clear error in the connector status.
- **Given** no internet (air-gapped), **then** Teams/Slack/Graph connectors show "Unavailable in this deployment", and the rest of the product works (§2.2).

**M20-US-15: directory connectors**
- **Given** an LDAP (OpenLDAP test container) connector with base DN `ou=people`, group filter and the rule "group `cn=finance-managers` → Line Manager template role", **when** I run the dry run, **then** it reports creates/updates/deactivations without writing; **when** I sync, **then** users are provisioned through `IUserProvisioning`, roles assigned per rules, `Int.DirectorySyncCompleted` is published once, and the run appears in import history.
- **Given** "Also use for sign-in" is on, **then** a directory user can sign in with their LDAP password via Keycloak federation, and wrong passwords follow the tenant lockout policy.
- **Given** an Entra ID connector (Graph mocked with recorded fixtures), **then** delta sync only fetches changes after the first run, and a user removed from the scoped group is **deactivated** within one sync cycle when "deactivate on removal" is on (and left untouched when off).
- **Given** Okta and Google connectors (mocked APIs), **then** the same mapping/rules/dry-run flow works.
- **Negative:** a rule that would grant a role with permissions the configuring admin doesn't hold is rejected (`422 role_not_grantable`). Secrets are never returned by the API or written to logs. A user without `integrations.manage` gets `403`.
- **On-prem:** cloud connectors use the COM-03 proxy; in air-gapped mode they show "Unavailable in this deployment" while LDAP keeps working.

**RTL / a11y:** the Integrations and HR sync pages pass axe in EN/AR × light/dark. Secrets, URLs and client IDs render LTR. Charts mirror axes in RTL.

## 10. Expected result (demo script)
1. As the Nour tenant admin, open Integrations. Connect **Microsoft Teams** (the dev tenant uses the Bot Framework emulator) and **SIEM (syslog)** pointing to the Compose `vector-sink`.
2. Create an API client "GRC sync" with `documents.read` and `mappings.read`. Copy the secret, then call `GET /api/v1/documents` with curl. Call `POST`, which returns `403 insufficient_scope`.
3. Add a webhook to the Compose `webhook-tester` for `document.published`. Publish a policy (M09). The delivery arrives signed. Stop the tester, publish again, restart it 10 minutes later, and the delivery succeeds on retry.
4. Upload a CSV to the Compose SFTP with 1 joiner, 1 mover and 1 leaver, and click **Run sync now**. The log shows three rows with effects. The leaver's open attestations are cancelled, and their documents move to the department head.
5. Run Entra's SCIM validator against `/scim/v2`. It passes. Deactivate a user, and they're logged out within a minute.
6. In the Teams emulator, the approver gets a card and approves. The web tracker updates. The author trying to approve via chat is refused.
7. Tail the SIEM sink and watch audit events stream in.
8. Integrations › Directories: connect the Compose OpenLDAP, map `memberOf=finance-managers` → Line Manager, dry-run, sync, then sign in as an LDAP user with their directory password. Remove them from the group, sync again, and see the role removed (or the user deactivated when out of scope).

## 11. Seed data
- Connectors per the mockup: Teams, SharePoint, ServiceNow, SIEM (syslog) and Power BI connected (pointing to Compose fakes). Slack, Google Drive, LMS and DocuSign not connected.
- API clients: "GRC sync" (`cl_7f3a92c1`, `documents.read`, `mappings.read`), "ServiceNow" (`exceptions.write`, `cases.write`), "BI feed" (`reports.read`), with synthetic 30-day call counts.
- Webhooks: `https://grc.nour.example/epms` (`document.published`, `exception.*`) and `https://hooks.servicenow.example/epms` (`violation.created`), with 14 days of delivery history.
- HR source: SFTP CSV "Workday export", daily 06:00. Five sync-log rows from the mockup, including the failed "Manager not found".
- Compose additions: `sftp` (atmoz/sftp), `webhook-tester`, `vector` + `syslog-sink`, Bot Framework emulator config, a Slack app manifest for dev.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | HMAC signing and verification; backoff schedule (24 h window); JML diff engine (join/move/leave/noop); mapping DSL; scope matcher with wildcards; SSRF URL guard; SCIM filter parser |
| Integration | SCIM create/patch/deactivate → Keycloak session revoked; deprovision SLA timer; HR CSV run idempotency; 10% safety stop; webhook delivery/retry/dead/replay with a fake receiver; API client rotate/revoke via Keycloak Testcontainer; proxy enforcement (Toxiproxy); Vector syslog delivery and buffering |
| Contract | Public API OpenAPI snapshot + oasdiff; webhook payload JSON Schemas published in docs; consumer tests against M08/M10/M14 action contracts |
| Conformance | Microsoft Entra SCIM validator; Okta SCIM spec tests; IMS LTI 1.3 certification suite (tool side); Teams/Slack signature verification tests |
| E2E (Playwright) | Integrations page (connect, create client, one-time secret, rotate, add webhook, replay); HR sync run + manual override; EN/AR × light/dark at 1440/375 |
| Security | Scope bypass attempts; cross-tenant token on SCIM and public API; secret never in logs (log grep); chat action replay attack (Slack timestamp check) |
| Load (k6) | Public API list at 600 req/min/client with 50 clients: p95 < 500 ms and correct 429s; webhook fan-out of 10k events < 5 min |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI. SCIM and LTI conformance suites are green.
- [ ] Public API docs (Scalar) published with auth guide, scopes table, webhook verification sample (C#, Node, Python) and the event catalogue
- [ ] Every connector works through the proxy and has a "disabled in air-gapped" state
- [ ] Integration secrets in the vault only. Rotation is documented and tested.
- [ ] D-SCIM decision recorded in the docs/README.md decision log
- [ ] Screens reviewed against `integrations.html` and `hr-sync.html` by the product owner, and the directory sources against `user-import.html` / `import-center.html`
- [ ] LDAP (OpenLDAP container), Entra (recorded Graph fixtures), Okta and Google (mocked) connectors covered by integration tests, including delta sync and deactivate-on-removal
