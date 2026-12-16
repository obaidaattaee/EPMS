# M20 · Integrations & public API: senior QA report

| | |
|---|---|
| Module | M20 (`prompts/M20-integrations-and-public-api.md`) |
| Build | `main`; backend tests in throwaway SDK containers (Testcontainers Postgres, Valkey, OpenSearch 256 MB heap, Gotenberg) on an isolated snapshot of `HEAD` + the M20 files (other agents had uncommitted work in the tree); web checks in the `epms-web-1` dev container |
| Environment | macOS, Docker Desktop (~6 GB shared), .NET 10, Node 22 / pnpm |
| Tester | Senior QA (automated + code review + the security review findings). The browser walk-through of §10 is **pending** (no browser for this run) |
| Verdict | **Pass (automated).** No open Blocker, Critical or Major issue. Eight security findings (2 high, 6 medium) were fixed with tests (§4). Browser walk-through, screenshots and the Playwright run are handed to the QA agent. |

## 1. Automated suite

| Suite | Result |
|---|---|
| `Epms.Modules.Int.Tests` (unit) | **110 / 110 passed** — webhook HMAC sign/verify (tamper, wrong secret, ±5 min replay window, rotation with two `v1`), backoff (1 min doubling, 4 h cap, 24 h window, dead), event patterns with wildcards, scope catalogue and grants, credentials (prefix, SHA-256 compare, PKCE S256 RFC 7636 vector), **SSRF guard** (22 address cases incl. IPv4-mapped / NAT64 / 6to4 / metadata, URL rules, on-prem allow-list, guard handler refuses a rebinding answer before sending), on-prem proxy addresses, SCIM filter parser (10 expressions + 5 malformed), Entra/Okta PATCH shapes, SCIM user input; HR CSV parser, mapping DSL, joiner/mover/leaver diff, idempotent rerun, malformed rows, safety threshold; directory mapping, Entra delta with recorded Graph JSON (second run changes only, removal from the scoped group → deactivate only when the switch is on), Okta and Google mocked; Slack signature + replay window, Teams JWT (good, wrong audience/issuer, expired), content-free cards (Arabic RTL, Acknowledge vs Open to read), RFC 5424 framing, LTI id_token claims + JWKS, ITSM payloads (never the reporter), BI CSV + manifest |
| `IntApiTests` (integration) | **13 / 13 passed** — client secret once / last 4 only, scopes enforced (`insufficient_scope`, `endpoint_not_public`), token bound to its tenant, rotate/revoke end tokens at once, audit; management needs `integrations.manage` (config.org alone refused), SCIM tokens need a provisioning key, **no client can carry grants its creator lacks** (`scope_not_grantable`), custom proxy refused in SaaS; SSRF on subscriptions (10/8, metadata, localhost, http, DNS answer in 10/8); signed delivery verifies with the shown secret, redelivered event adds nothing, 500 → backoff → delivered after recovery, 26 h down → dead → Replay failed (new attempt, same event id), chart; SCIM create/filter/group/PATCH `active=False` → deactivated + `Iam.UserDeactivated`, other tenant / revoked / garbage token 401; **SCIM never adopts on read, never takes over admins, never rewrites a non-SCIM group** (409); **OAuth consent** (GET shows the page and issues nothing, token bound to the user and session, single use, unregistered redirect 400, plain PKCE and unheld scopes refused, delegated token works, audited); no secret in logs or in clear in the database |
| `IntHrTests` (integration) | **3 / 3 passed** — CSV run joiner/mover/leaver with effects, rerun all noop, malformed → partial, > 10 % leavers → `awaiting_confirmation` then confirm, manual override → `overridden` + audit, non-admin 403; source secrets never returned, SSRF on the SFTP host; Okta directory dry run writes nothing, sync provisions with rule roles and publishes `Int.DirectorySyncCompleted` once, `role_not_grantable` |
| `IntAdapterTests` (integration) | **5 / 5 passed** — Slack interactivity approve as the linked approver → M08 decision + card updated, replayed Slack request refused; **chat linking** shows the identity, links nothing on load or without the code, wrong code 422, reuse 410, expired 410, notification raised; ServiceNow ticket on approval + signed callback; LTI launch → authorize → id_token verifies against `/lti/jwks`; SIEM job ships new audit events and keeps the cursor on failure |
| `RlsCoverageTests`, `ImporterCoverageTests`, `TenTests` | **passed** (`RlsCoverageTests`, `ImporterCoverageTests` 13 / 13); `TenTests` 13 / 14 in the last combined run: `At_100_percent_…` asserts `payload LIKE '%80%'`, which also matches a GUID containing "80" (M19 test, flaky, passed in the previous run; O9). The M19 wizard test failure seen once was caused by M20 seeding flags into newly provisioned tenants and is fixed (D-M20-15) — every `int.*` table has forced RLS; importers `int.webhooks`, `int.lms_links` covered by the shared importer test |
| `Epms.Architecture.Tests` | **11 / 11 passed** (module boundaries, five folders, no role-name literals: the SCIM line-manager attribute is spelled from a property name) |
| `packages/permissions` | **58 / 58 passed** (new key `integrations.manage`, template upgrade v4) |
| Web (`tsc`, ESLint, Vitest `src/modules/int` + `src/shell`, i18n parity) | tsc clean, ESLint clean, Vitest **32 / 32** (`int`, `shell` incl. nav), i18n parity **5,323 keys** EN = AR |
| Playwright `e2e/int.spec.ts` | **written and type-checked** (connect Teams, client one-time secret / rotate / revoke, webhook with wildcard group + test + replay, HR run + manual override, SCIM card, EN/AR × light/dark at 1440/375 with axe). **Run pending** with the browser walk-through |

## 2. Demo script (prompt §10) — browser walk-through pending

| Step | Covered by |
|---|---|
| 1. Connect Teams and SIEM (syslog) | Connector save/test API + seed (Teams, SharePoint, ServiceNow, SIEM → compose `vector`, Power BI); probes per kind |
| 2. API client "GRC sync" → curl GET documents → POST 403 `insufficient_scope` | `Api_client_secret_is_shown_once_and_scopes_are_enforced` (the creating admin must hold `doc.view_published`/`cmp.manage_mapping`: a plain Tenant Admin can only create `directory.read` clients, see D-M20-2) |
| 3. Webhook to `webhook-tester`, publish, receiver down, retry | `Webhook_is_signed_retried_…_replayed_with_the_same_event_id`; compose profile `integrations` (`webhook-tester`) |
| 4. SFTP CSV with joiner/mover/leaver, Run sync now | `Hr_runs_apply_joiners_movers_leavers_…`; compose `sftp` |
| 5. Entra SCIM validator, deactivate → logged out | `Scim_provisions_filters_patches_and_deprovisions_…` (sessions revoked inside the same call) |
| 6. Teams approval, author refused | Slack path in `IntAdapterTests`; Teams JWT unit tests; SoD refusal is M08's `403 sod_violation` (unit-tested card text) |
| 7. Tail the SIEM sink | SIEM job integration test; Vector config `deploy/vector/vector.toml` |
| 8. LDAP directory with group → role, LDAP sign-in | LDAP through the `ILdapSearcher` seam (no OpenLDAP container); Keycloak federation is an open item (O3) |

## 3. Non-functional review

| Area | Finding |
|---|---|
| Authentication (API-02) | Opaque `epat_` tokens (256-bit random) stored only as SHA-256 keys in Valkey with a TTL; the token names its tenant, so another tenant's host refuses it before any query; client secrets / SCIM tokens SHA-256 + last 4, compared in constant time; rotate/revoke bump the generation and delete live tokens |
| Authorization (SDC-05) | Tokens reach only endpoints tagged with one of their scopes (kernel `RequireApiScope`, enforced by an `IRequestGuard`), and the endpoint's own permission checks still apply; client-credentials principals carry exactly the scope grants; delegated tokens carry the user's own permissions; clients can't exceed their creator |
| OAuth consent | Server-rendered consent page outside `/api` (CSP `default-src 'none'`, `frame-ancestors 'none'`, every value HTML-encoded), single-use consent token bound to user + session, exact redirect URI match, PKCE S256 only, code 60 s single use, audited + e-mail/in-app notice |
| Webhooks (API-06) | HMAC-SHA256 over `t.body`, 5-minute tolerance documented with C#/Node/Python verifiers in the OpenAPI guide (Scalar `/docs`); one delivery per (subscription, event) (SDC-07); payloads ids + minimal fields only; response bodies never stored |
| SSRF / egress (COM-03) | HTTPS only, no userinfo, no redirects, static URL rules + resolved-address checks before sending and again in the socket connect callback (rebinding); private targets only on-prem and allow-listed; proxy on-prem only, never loopback/link-local; air-gapped switch hides cloud connectors |
| Secrets (SDC-17) | Connector, webhook, HR and directory secrets sealed with the tenant DEK (vault substitute, D-M20-3), never returned (names only), never logged (log-grep test) |
| SCIM | Tenant from the host, token looked up under RLS; reads side-effect free; adoption opt-in per token and never for local or administrative accounts; groups bound only to EPMS groups SCIM created |
| Chat | Slack v0 signatures + 5-minute window + one-use request ids; Teams Bot Framework JWT (issuer, audience, expiry, serviceUrl); actions re-checked as the linked person through M08/M10 (SoD applies); linking needs the code shown in chat + explicit confirm, notified |
| i18n / a11y | All screen text in EN + AR (`int.*`, parity test), logical CSS only, URLs/IDs/secrets in LTR mono, charts mirrored; cards in Arabic use RTL Adaptive Cards |
| Performance | Not load-tested (k6 600 req/min × 50 clients, 10k webhook fan-out) on the shared 6 GB Docker (O5); token check is one Valkey GET + one indexed row; deliveries indexed by due time |

## 4. Issues found and fixed during QA

| # | Severity | Issue | Fix |
|---|---|---|---|
| 1 | Critical | Live dev API stopped compiling while the adapters were written (missing usings, LDAP attribute API) | Fixed at once; `health/ready` 200 |
| 2 | Critical | `migrate` failed in the M20 seed: EF inserted child rows (usage, attempts, HR items) before their parents (no navigations) | Explicit flushes after parent rows; migrate exits 0 on the dev DB |
| 3 | High | SCIM groups could bind to any EPMS group of the same name and rewrite its members | Bind only to groups SCIM created; other names 409 (test) |
| 4 | High | `config.org` alone managed API clients/SCIM tokens; a client could carry grants its creator lacked | `integrations.manage` required; SCIM tokens/directories need a provisioning key; `scope_not_grantable` (tests) |
| 5 | Medium | SCIM `userName eq` read adopted existing people | Reads side-effect free; adoption only on POST with a per-token opt-in, never local/admin accounts (tests) |
| 6 | Medium | OAuth authorize issued codes without consent | Consent page + session-bound single-use token, exact redirect, S256, scopes the user holds, audit + notice (test) |
| 7 | Medium | Chat account-linking CSRF | Identity shown, code from the chat app, explicit confirm, single use, 410/422, notice (tests) |
| 8 | Medium | Custom proxy exempt from SSRF checks | Proxy on-prem only; address checked at save and at connect (tests) |
| 9 | Medium | SCIM group source `scim` violated the M02 source check | Source `import` |
| 10 | Major | `api.public` came out off for seeded tenants once M19 plans existed (Ten recorded "not available" overrides before Int seeded the flag) | Int seeds before Ten; dev DB flags restored |
| 11 | Major | HR mapping keys were snake_case in the API, camelCase in the screens | camelCase everywhere (directories already were) |
| 12 | Minor | Test-order dependence between two HR tests; SCIM test e-mail truncated | Tests pin their source / build valid e-mails |

## 5. Decisions

D-M20-1 … D-M20-14 in `PROGRESS.md`; D-SCIM in `docs/README.md`.

## 6. Open items

| # | Item |
|---|---|
| O1 | Browser walk-through, screenshots and `e2e/int.spec.ts` run (QA agent) |
| O2 | Real credentials: Teams bot, Slack app, Entra app (Graph), Google service account, Okta token, ServiceNow/Jira, LMS tool, DocuSign — see PROGRESS "Substitutes in use" |
| O3 | "Also use for sign-in" (Keycloak LDAP federation) and role removal on directory group removal need M01 contracts |
| O4 | M11 handler for `Int.LmsCompletionReceived`; M14/M16 timeline note on `Int.ExternalTicketUpdated` |
| O5 | k6: public API at 600 req/min × 50 clients, 10k-event webhook fan-out (M23); per-tenant rate-limit setting |
| O6 | Public write endpoints beyond exceptions/documents (users/org-units POST/PATCH, offline attestations, ITSM-originated cases) and BI Parquet |
| O7 | Entra SCIM validator / Okta SCIM suite / IMS LTI certification runs need the vendors' hosted tools against a public URL |
| O8 | SIEM over TLS to the dev Vector needs its generated certificate pasted into the connector (CA field) |
| O9 | M19's `TenTests.At_100_percent_…` threshold assertion is GUID-sensitive (`LIKE '%80%'`); hand to the M19 owner |
| O10 | M19 onboarding "Organization data" step can now read `IHrSyncStatus` (M19 wiring) |

## 7. Post-tag security fixes (review of 421e922)

| # | Severity | Finding | Fix | Test |
|---|---|---|---|---|
| P1 | High | HR source, runs, confirm and override needed only `integrations.manage`; HR could rename, move or deactivate administrators and local accounts | Every HR endpoint needs `integrations.manage` + `users.manage`/`users.import` (`RequireProvisioning`); `ProtectedAccounts` (shared with SCIM) fails rows for local or administrative accounts with `protected_account` | `Hr_needs_a_provisioning_key_and_never_changes_admin_or_local_accounts` |
| P2 | Medium | SFTP host checked as a URL, then resolved again by SSH.NET | `IOutboundHttp.ResolveVettedAsync`: host name (`ConnectorSpec.HostName`) or IP literal, resolved once, every address through `SsrfRules`; HR and BI SFTP connect to that vetted address (host-key pin still identifies the server); S3 endpoints URL-checked | `Post_tag_review_…` (invalid name, private answer, metadata IP, public OK) |
| P3 | Medium | Directory group → EPMS group rules could take over any group of that name | New `int.directory_group` ownership (migration `0005`): a connector writes only groups it created; other names `422 group_not_owned` at rule save and an error at sync | `Post_tag_review_…` (seeded "Finance approvers" refused) |
| P4 | Medium | BI feed `runAsUserId` could export another account's wider reporting scope | At save the admin must hold the run-as account's `rpt.view` scopes (or be that account), `422 run_as_not_grantable`; the setter is stored server-side (`runAsSetBy`) and re-checked before every run (`run_as_not_authorized`) | `Post_tag_review_…`, `Bi_run_as_needs_the_setters_reporting_scope` |
| P5 | Medium | Chat link wrong-code counter was a read-modify-write | `INCR` on a separate key expiring with the token; the fifth wrong code deletes both; the token is never written back | `Five_wrong_chat_link_codes_burn_the_token` (concurrent guesses) |
| P6 | Medium | Teams token cache keyed by app id only (shared across tenants) | Key = tenant id + app id + hash of the app password | `Teams_token_cache_is_per_tenant_and_secret` |
| P7 | Medium | SharePoint/Drive downloads trusted Content-Length and built the ZIP in memory | Length-limited copy to temp files (50 MB per file, skipped above), 200 MB cap for the whole import (`422 import_too_large`), ZIP streamed to a temp file; only downloaded files go into the import sheet | `Limited_copy_stops_at_the_limit_whatever_the_length_header_says` |

Also found while fixing: deleting a directory connector needed `DELETE` on `int.directory_run` (granted in `0005`).

Retest after the fixes (isolated snapshot of `HEAD` + M20): `Epms.Modules.Int.Tests` **113 / 113**, `IntApiTests` 14 / 14, `IntAdapterTests` 6 / 6, `IntHrTests` 4 / 4, `RlsCoverageTests` (incl. `int.directory_group`) and `Epms.Architecture.Tests` 11 / 11 passed; `migrate` applied `int:0004`/`0005` on the dev DB and `health/ready` is 200.

### Second post-tag review (fixes after 35bce5d)
| # | Finding | Fix |
|---|---|---|
| R2-1 | BI feed S3 upload: the endpoint was checked once, then the AWS SDK opened its own unguarded connections (DNS rebinding) | The S3 client uses the tenant's guarded HttpClient (`GuardedS3HttpClientFactory`), which re-checks every connected address |
| R2-2 | Directory group sync: the ownership check and the group upsert matched names differently | The upsert's own result is judged too: a first sync must have created the group, a later one must land on the owned group; otherwise 422 `group_not_owned` and the transaction rolls back. Names normalised with ToLowerInvariant |

Retest: Epms.Modules.Int.Tests 113/113; IntApiTests + IntAdapterTests + IntHrTests 24/24.
