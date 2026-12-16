# Epms.Modules.Int — Integrations and public API (M20)

Schema `int` (RLS on every table). Management API under `/api/v1/int` (`integrations.manage` or `config.org`; directory connectors need
`integrations.manage` + `users.import`).

| Area | Where |
|---|---|
| Public API auth | `POST /api/v1/oauth/token` (client credentials; authorization code + PKCE), `GET /api/v1/oauth/authorize`. Opaque `epat_` tokens in Valkey (hash keyed, TTL), `ApiTokenIdentitySource` → `ApiClientPrincipalResolver` (wraps M01's resolver) → `ApiScopeGuard` (`IRequestGuard`). |
| Scopes | `Domain/ApiAccess.cs` (`ApiScopeCatalogue`); endpoints opt in with the kernel `.RequireApiScope("documents.read")`; `Infrastructure/PublicApiDocs.cs` adds the `public` tag, `x-epms-scopes`, the OAuth2 scheme and the guide to the OpenAPI document (Scalar at `/docs`). |
| Webhooks | `Application/Webhooks.cs`, `WebhookEvents.cs`: one delivery per (subscription, event); `EPMS-Signature: t=…,v1=HMAC-SHA256(secret, t.body)`; backoff 1 min doubling, cap 4 h, 24 h window then `dead`; replay keeps the event id. |
| Outbound | `Application/Support.cs`: every call through `IOutboundHttp` — tenant proxy + allow-list (COM-03), SSRF guard before sending and again at connect time, no redirects, TLS 1.2+. `Integrations:OnPrem`, `Integrations:AirGapped`. |
| SCIM 2.0 | `/scim/v2/{Users,Groups,ServiceProviderConfig,ResourceTypes,Schemas}` with tenant SCIM tokens (`epscim_`, hash only); writes through `IUserProvisioning` / `IOrgDirectoryWriter`. |
| Secrets | Connector, webhook and HR secrets sealed with the tenant DEK (`SecretBox`); API client secrets and SCIM tokens stored as SHA-256 + last 4. Never returned, never logged. |
| HR sync, directories, adapters | `HrArea`, `DirectoryArea`, `AdapterArea` (each an `IIntArea`). |
| Importers (SDC-24) | `int.webhooks`, `int.lms_links`. Credentials are minted, not imported. |
