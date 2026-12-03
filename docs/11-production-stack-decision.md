# 11 — Production Stack Decision

**Status:** Proposed, waiting for owner approval · **Date:** 3 Dec 2026 · **Inputs:** [00-SRS.md](00-SRS.md), the mockup in `mockup/`, [01-tech-stack.md](01-tech-stack.md)

This document picks the stack for the real product. The SRS stays technology-neutral (C-05), so this decision lives here and not in the SRS. Nothing in this document is application code.

## 1. Summary

**Recommended stack: ASP.NET Core on .NET 10 LTS + React (TypeScript), with PostgreSQL, OpenSearch and Keycloak. Build it as one modular monolith plus a background worker, shipped as containers with a Helm chart.**

| Layer | Choice |
|---|---|
| Backend | ASP.NET Core (.NET 10 LTS), C#, EF Core + Npgsql |
| Frontend (web) | React + TypeScript + Vite, Tailwind CSS (the mockup's tokens carry over), Radix UI primitives, react-i18next |
| Mobile | React Native (Expo), sharing TypeScript types, the API client and i18n strings with the web app |
| Database | PostgreSQL 18 with row-level security (RLS) for shared SaaS, a database per tenant for dedicated SaaS |
| Search | OpenSearch with the Arabic analyzer chain (normalization + stemming) and English analyzers |
| Identity | Keycloak 26.x for login (SAML, OIDC, local accounts, TOTP and email OTP). EPMS runs its own SCIM 2.0 endpoint. |
| Jobs and scheduler | Background worker host with Quartz.NET (calendar and time-zone aware triggers) on PostgreSQL storage. No Redis needed. |
| PDF | Gotenberg (headless Chromium) rendering the same HTML/CSS and Arabic fonts as the UI |
| Files | S3-compatible object storage, with ClamAV scanning before a file is released |
| Secrets and keys | Cloud KMS in SaaS, OpenBao on-premises (envelope encryption with per-tenant data keys) |
| Deploy | Containers, one Helm chart for every edition, Zarf package for air-gapped sites, CloudNativePG operator for PostgreSQL |

**Why, in one paragraph.** The three options tie on the hardest Arabic problems (search, PDF, RTL UI), because those are solved by components that sit outside the web framework. The decision therefore comes down to multi-tenancy support, on-premises packaging, long-term maintainability and hiring in KSA. .NET wins on all four: it has a 3-year LTS release, strong static typing for a large rules-heavy domain (workflow, SoD, audit chain), a self-contained container with no extra runtime services, built-in Umm al-Qura calendar support, and the deepest enterprise and government hiring pool in KSA. Laravel is a close second and the simpler, faster tool. It becomes the better choice if the team that will build EPMS is already strong in PHP (see section 4.3).

## 2. Criteria

Each option gets a score from 1 (poor) to 5 (excellent) per criterion. The weighted total is out of 100.

| # | Criterion | Weight | What "5" looks like | SRS links |
|---|---|---|---|---|
| 1 | Arabic/RTL UI | 5 | Mature component library with native RTL, logical CSS, bidi text in the editor | C-01, LOC-06, UI-05 |
| 2 | Arabic full-text search | 5 | Normalization (diacritics, alef/ya/ta-marbuta), stemming, snippets, OCR'd attachments | LIB-05, NFR-PER-02 |
| 3 | Multi-tenancy and isolation | 15 | Proven library for tenant resolution, row filters and DB-per-tenant in one codebase | TEN-03, ARC-01, §2.2 |
| 4 | Identity (SAML, OIDC, SCIM, MFA) | 10 | First-class OIDC/JWT support in the framework, clean fit with an external IdP | IAM-01..03, IAM-07 |
| 5 | On-premises and air-gapped Kubernetes | 15 | Small, self-contained images, few moving parts, no internet at runtime | §2.2, NFR-POR-01, COM-03 |
| 6 | Background jobs and scheduler | 10 | Durable queue, retries, idempotency, tenant time-zone aware schedules | ARC-02, WF-04, NFR-PER-04 |
| 7 | PDF export with Arabic fonts | 5 | Correct Arabic shaping, branding, watermarks, signed evidence packs | AUT-07, AUD-05, NFR-LOC-01 |
| 8 | Hiring market in KSA | 10 | Large local pool, common in enterprise and government projects | — |
| 9 | Long-term maintainability | 15 | Long support windows, static typing, stable ecosystem, low upgrade churn | NFR-MNT-01 |
| 10 | Delivery speed and simplicity | 10 | Small team ships fast with first-party tooling; owner prefers simple tools | — |
| | **Total** | **100** | | |

## 3. Options compared

All three options share the same outer components: PostgreSQL, OpenSearch, Keycloak, Gotenberg, S3-compatible storage and Kubernetes. Only the application framework and frontend change.

| | A. Laravel + Vue | B. .NET + React | C. NestJS + React |
|---|---|---|---|
| Backend | Laravel 13 on PHP 8.3+ | ASP.NET Core on .NET 10 LTS | NestJS 11 on Node.js LTS |
| Frontend | Vue 3 + PrimeVue (or Inertia) | React + Radix / Ant Design | React + Radix / Ant Design |
| Tenancy | stancl/tenancy or spatie/laravel-multitenancy | Finbuckle.MultiTenant + EF Core query filters + RLS | Hand-built on Prisma/TypeORM + RLS |
| Jobs | Laravel queues + Horizon (Redis) + scheduler | Quartz.NET or Hangfire on PostgreSQL | BullMQ (Redis) Job Schedulers |
| Support window | ~18 months bug fixes, ~2 years security per major | 3 years per LTS | Node LTS ~30 months; NestJS majors roughly yearly |

### 3.1 Scored comparison

| # | Criterion (weight) | A. Laravel + Vue | B. .NET + React | C. NestJS + React |
|---|---|---|---|---|
| 1 | Arabic/RTL UI (5) | **4** PrimeVue has native RTL through logical CSS | **4** Radix has a direction provider; Ant Design has `direction="rtl"`; MUI needs an RTL plugin | **4** Same as B |
| 2 | Arabic search (5) | **4** OpenSearch (shared). Laravel Scout has no first-party OpenSearch driver, so a client is needed | **4** OpenSearch (shared) via the official .NET client | **4** OpenSearch (shared) via the official JS client |
| 3 | Multi-tenancy (15) | **4** Mature packages; stancl v4 adds a PostgreSQL RLS mode but v3 is still the stable tag | **4** Finbuckle supports shared DB and DB per tenant; EF Core 10 named query filters; RLS underneath | **3** No dominant library; tenancy, filters and pooling safety are hand-built |
| 4 | Identity (10) | **3** OIDC resource-server and SAML support come from community packages | **5** OIDC, JWT bearer and policy-based authorization are built into ASP.NET Core | **4** Passport strategies are solid but community maintained |
| 5 | On-prem / air-gapped (15) | **4** php-fpm + nginx (or Octane/FrankenPHP) plus Redis for Horizon | **5** One self-contained container per role; jobs store in PostgreSQL, so no Redis | **4** Small Node image, but BullMQ requires Redis |
| 6 | Jobs and scheduler (10) | **5** First-party queues, Horizon dashboard and scheduler with `onOneServer` locks | **4** Quartz.NET has calendars, time zones and misfire rules; Hangfire has a dashboard. Both are third-party | **4** BullMQ Job Schedulers are idempotent and multi-instance safe; Redis dependency |
| 7 | PDF with Arabic (5) | **4** Gotenberg (shared) | **5** Gotenberg (shared), plus QuestPDF as a native fallback with RTL content direction | **4** Gotenberg (shared) |
| 8 | KSA hiring (10) | **4** Large PHP/Laravel pool in the region, weaker in enterprise and government listings | **5** C#/.NET is consistently listed among the most demanded enterprise skills in KSA | **3** Large JavaScript pool, but NestJS specialists are fewer |
| 9 | Maintainability (15) | **3** Yearly major upgrades, shorter support window, typing depends on PHPStan discipline | **5** 3-year LTS, compiler-checked C#, stable first-party libraries | **3** TypeScript helps, but npm dependency churn and many small packages |
| 10 | Speed and simplicity (10) | **5** Fastest to build CRUD, auth scaffolding, mail, queues, all first-party | **4** Productive, more ceremony than Laravel | **4** Productive, more assembly than Laravel |
| | **Weighted total (/100)** | **79** | **91** | **72** |

Weighted total = Σ(score × weight) ÷ 5.

### 3.2 Reading the scores

- **Rows 1, 2 and 7 barely separate the options.** Arabic search lives in OpenSearch, Arabic PDF lives in Chromium (Gotenberg), and RTL lives in CSS logical properties and the component library. Choosing any framework does not fix or break Arabic support. Testing with native speakers does (see the spike plan).
- **B leads on the criteria that weigh most for an on-prem, regulated product:** packaging (row 5), maintainability (row 9) and hiring (row 8).
- **A leads on speed (row 10) and jobs (row 6).** If speed to first customer matters more than the 5-year view, A is a defensible choice.
- **C has no clear edge** over B on any heavy criterion. Its main plus, one language end to end, B and A also get on the frontend and mobile side.

### 3.3 Sensitivity

Changing the weights alone does not flip the ranking. Doubling "speed and simplicity" (to 20) and halving "maintainability" (to 7.5) still leaves B about 7 points ahead. The gap shrinks to about 4 points if the build team is already PHP-first: hiring becomes easier for A (A 5, B 3) and so does speed (A 5, B 3). At that point the cost of retraining or hiring a new team decides it, and the table does not capture that cost. This is the real decision point for the owner: **who will build it?**

## 4. Recommendation and rationale

### 4.1 Backend: ASP.NET Core on .NET 10 LTS

- **Support window.** .NET 10 is an LTS release, supported until 14 Nov 2028. The next LTS (.NET 12) is expected in Nov 2027, so upgrades happen every two years on a known calendar.
- **Domain fit.** EPMS has many rules that must never be wrong: separation of duties (WF-09), one published version per language (VER-04), immutable versions, hash-chained audit (AUD-02), workflow template versioning (WF-11). Static typing and compile-time checks reduce mistakes here.
- **Tenancy.** Finbuckle.MultiTenant resolves the tenant per request (subdomain or custom domain, TEN-07) and supports both a shared database and a database per tenant. EF Core global query filters add the tenant filter in the app, and PostgreSQL RLS enforces it again in the database.
- **Bilingual and calendar.** .NET ships `UmAlQuraCalendar` for Hijri display (ADM-11) and full ICU culture data for Arabic numbers and dates.
- **API.** ASP.NET Core generates OpenAPI documents, which matches API-01. A typed TypeScript client is generated from that spec for web and mobile.
- **On-prem.** One container image per role (api, worker), no extra runtime services, low memory use.

### 4.2 Frontend: React + TypeScript

- **Mockup carry-over.** The mockup uses Tailwind with logical classes (`ms-`, `pe-`, `start-`) and CSS tokens. Those classes and tokens move into React components almost as they are.
- **RTL.** Radix primitives take a direction setting; Ant Design's `ConfigProvider` takes `direction="rtl"`. Pick one component base in the spike. Charts must also mirror (LOC-06).
- **Mobile.** The SRS asks for native iOS and Android apps for employees and approvers. React Native (Expo) shares types, the API client and i18n files with the web app. This is the main reason to prefer React over Vue here.
- **Editor.** AUT-01 and AUT-05 need mixed RTL/LTR text, stable clause IDs and track changes. TipTap (ProseMirror) and CKEditor 5 both work with React. Track changes is a paid add-on in both, so this is a cost and licence decision for the spike.

### 4.3 When to choose Laravel + Vue instead

Choose option A if most of the build team already ships Laravel, or if the owner values the simplest possible tooling over a 3-year support window. The rest of this document (architecture, tenancy, search, identity, PDF, deployment) applies unchanged. Only the app framework and the job runner change (Horizon and Redis instead of Quartz.NET).

## 5. Proposed high-level architecture

### 5.1 Shape: modular monolith plus worker

One codebase, split into modules that follow the SRS (TEN, IAM, LIB, AUT, LOC, VER, WF, PUB, ATT, REV, EXC, CMP, VIO, TRN, AI, NTF, RPT, AUD). It is deployed as two roles. Microservices would multiply the on-prem install and support cost without helping a 500-tenant target.

```mermaid
flowchart LR
    subgraph Clients
        WEB[Web app<br/>React SPA]
        MOB[Mobile<br/>React Native]
        BOT[Teams / Slack apps]
        EXT[Public API clients]
    end
    subgraph Edge
        ING[Ingress + TLS<br/>tenant subdomains]
    end
    subgraph App[EPMS application]
        API[api<br/>ASP.NET Core modular monolith]
        WRK[worker<br/>jobs, scheduler, outbox,<br/>indexing, notifications]
    end
    subgraph Platform services
        KC[Keycloak<br/>SAML, OIDC, local, MFA]
        PG[(PostgreSQL<br/>catalog + tenant data)]
        OS[(OpenSearch<br/>per-tenant indexes)]
        S3[(Object storage<br/>S3-compatible)]
        AV[ClamAV]
        PDF[Gotenberg<br/>HTML to PDF]
        KMS[KMS / OpenBao<br/>tenant keys]
        AIG[AI gateway<br/>in-region or local model]
    end
    WEB & MOB & BOT & EXT --> ING --> API
    ING --> KC
    API --> PG & OS & S3 & KMS
    API -->|OIDC tokens| KC
    WRK --> PG & OS & S3 & AV & PDF & AIG
    WRK --> MAIL[SMTP / mail API]
    WRK --> PUSH[APNs / FCM]
    WRK --> SIEM[SIEM syslog / webhook]
    HR[HR / IdP SCIM] --> API
```

| Component | Role | Notes |
|---|---|---|
| `api` | All HTTP traffic: web, mobile, public API v1, SCIM 2.0, webhooks admin | Stateless, scales horizontally |
| `worker` | Scheduler (reminders, escalations, review dates, expiries), outbox dispatch, search indexing, text extraction and OCR, PDF and evidence packs, notifications, HR sync, SIEM stream | Same codebase, different entry point; idempotent jobs keyed by tenant + business key |
| PostgreSQL | Tenant catalog database, tenant data, job store, transactional outbox, audit log | CloudNativePG operator on Kubernetes; managed PostgreSQL where a CST-registered provider offers it |
| OpenSearch | Full-text and AI retrieval (vector) indexes | Rebuildable from PostgreSQL, so it is never the source of truth |
| Keycloak | Authentication only. EPMS owns roles, permissions and audiences | Organizations feature, one IdP set per tenant |
| Object storage | Originals, attachments, exports, evidence packs | Per-tenant prefix and per-tenant data key |
| Gotenberg | PDF rendering | Private network only, private IPs denied, no internet |
| ClamAV | Malware scan before a file becomes visible (NFR-SEC-03) | Signature updates are mirrored for air-gapped sites |
| AI gateway | One internal interface to the model (cloud in-region or local vLLM/Ollama-style server) | Deferred per OI-04; architecture only reserves the slot |
| Observability | OpenTelemetry collector → Prometheus/Grafana/Loki or the customer's stack | Per-tenant metrics (NFR-OBS-01) |

### 5.2 Tenancy model

| Edition | Data isolation | How it runs |
|---|---|---|
| Shared SaaS | One database per region. Every tenant table has `tenant_id`, with `ENABLE` + `FORCE ROW LEVEL SECURITY` and a policy on `current_setting('app.tenant_id')` | The app connects as a non-owner role and sets the tenant with `set_config(..., true)` (transaction-local) at the start of every transaction. EF Core query filters add the same condition in the app. |
| Dedicated SaaS | A database (or cluster) per tenant, same schema | The tenant catalog stores the connection string; RLS stays on as a second layer |
| On-premises | One installation, one tenant | Same build and Helm chart; operator console disabled |

Rules that apply to every edition:

- **Tenant resolution first** (ARC-01): host name → tenant catalog → tenant context, before any module code runs. A request with no tenant is rejected.
- **Search:** one index (or alias with routing) per tenant, plus document ACL fields filtered at query time, so search and AI never cross tenant or permission lines (ARC-03, TEN-03).
- **Files and caches:** per-tenant key prefixes; no shared cache entries without the tenant in the key.
- **Encryption:** envelope encryption. Each tenant has its own data key, wrapped by the region KMS (or OpenBao on-prem). BYOK for dedicated tenants swaps the wrapping key.
- **Audit:** append-only table per tenant partition, each row stores the hash of the previous row (AUD-02); a daily anchor hash is written outside the database.
- **Tests:** a cross-tenant leak test suite runs in CI against every endpoint and every search query (NFR-AI-01's "zero leakage" applies to the whole product).

### 5.3 Identity

- **Keycloak handles login:** SAML 2.0 and OIDC brokering with several IdPs per tenant (IAM-01), local accounts with password policy, TOTP and email OTP, and lockout (IAM-02). One realm per deployment with the Organizations feature in shared SaaS; dedicated and on-prem editions get their own Keycloak.
- **EPMS implements SCIM 2.0 itself**, with one endpoint and token per tenant (IAM-03). Keycloak's built-in SCIM API became supported in 26.8 but is realm-scoped, so it does not give one endpoint per tenant inside a shared realm. EPMS needs users, groups and org data in its own tables anyway for audiences (PUB-02).
- **15-minute deprovisioning:** a SCIM or HR "leaver" event disables the user in EPMS, revokes their Keycloak sessions through the admin API, and access tokens live 5 minutes.
- **Authorization stays in EPMS:** RBAC, custom roles, attribute rules (org unit, location, classification) and SoD are checked in the api, not in Keycloak.

### 5.4 Search (Arabic and English)

- One index per tenant with two text fields per language: an Arabic field using `arabic_normalization` + Arabic stemmer (plus a stem-exclusion list for policy terms), and an English field with the English analyzer.
- Mixed-language documents index both fields; the query searches both and boosts the user's language.
- Attachments: text from Word/PDF is extracted in the worker; scanned PDFs go through OCR with Arabic and English language packs.
- PostgreSQL full-text search is not used for the main search. Its built-in Arabic Snowball stemmer is basic, and OpenSearch gives better snippets, relevance and vector retrieval for the AI assistant.

### 5.5 PDF

- Documents, reports and evidence packs are rendered from HTML templates with the tenant's Latin and Arabic fonts (ADM-06) through Gotenberg. Chromium shapes Arabic text correctly, and the same CSS as the UI is reused.
- Watermarks, headers and footers are CSS `@page` rules. Hijri and Gregorian dates are formatted in the app before rendering.
- Evidence packs (AUD-05) are signed after rendering. The signing library and certificate source are picked in the spike.

### 5.6 Deployment

- **One Helm chart** for all editions, with values files per edition. Images are signed and come with an SBOM.
- **Air-gapped sites:** a Zarf package bundles images, charts, the ClamAV signature mirror and optional local AI model weights into one archive, installed with no internet access.
- **PostgreSQL** runs under the CloudNativePG operator (backups to object storage, point-in-time restore for NFR-REC-01).
- **Zero-downtime upgrades** (NFR-MNT-01): expand-then-contract database migrations run as a Helm pre-upgrade job; the api rolls with readiness probes.
- **Outbound traffic** from on-prem (mail, Teams, push) goes through a configurable proxy (COM-03); features that need internet degrade gracefully.

## 6. Risks

| # | Risk | Impact | Mitigation |
|---|---|---|---|
| R1 | An RLS mistake or a pooled connection that keeps another tenant's setting leaks data | Critical | Transaction-local `set_config`, `FORCE RLS`, non-owner app role, app-level query filters as a second layer, leak test suite in CI, pen test |
| R2 | Keycloak Organizations or realm count does not scale to 500 tenants with many IdPs | High | Load test in spike S2; fall back to realm-per-tenant for large tenants; keep authorization in EPMS so the IdP can be swapped |
| R3 | Arabic search relevance is weak (stemming errors, mixed-script queries) | High | Native-speaker relevance test set; stem-exclusion and synonym lists per tenant; keep an unstemmed field for exact matches |
| R4 | Editor with track changes and mixed RTL/LTR needs a paid licence | Medium | Price TipTap and CKEditor 5 in spike S7; track changes is "Should" (AUT-05), so it can come in a later release |
| R5 | OpenSearch adds operating weight for on-prem customers | Medium | Small single-node profile for small sites; index is rebuildable, so it can be backed up less often |
| R6 | Team skills do not match .NET | Medium | Decide with section 3.3 before hiring; option A keeps the same architecture |
| R7 | Third-party licences change (job runner, PDF library, object storage) | Medium | Prefer Apache/MIT components; Gotenberg is the main PDF path so QuestPDF is optional; object store choice for on-prem confirmed in the spike, since the community distribution of some S3 servers changed in 2025 |
| R8 | On-prem AI needs GPUs that customers do not have | Medium | AI is per-tenant optional (AI-01); the gateway allows a CPU-sized model or AI off; design deferred per OI-04 |
| R9 | NFR-PER-04 (25,000 attestation tasks in 5 minutes) is missed | Medium | Set-based inserts and batched notification jobs; measured in spike S6 |

## 7. Spike plan (top choice)

Three weeks, two developers. Each spike ends with a short written result and a go/no-go. No spike code goes to production as is.

| # | Spike | Days | Exit criteria |
|---|---|---|---|
| S1 | Tenancy: Finbuckle + EF Core + PostgreSQL RLS with connection pooling | 3 | Two tenants; automated test proves zero cross-tenant reads/writes under concurrent load; RLS overhead under 10% on p95 |
| S2 | Identity: Keycloak 26.x Organizations, SAML + OIDC test IdPs, local + TOTP, EPMS SCIM endpoint | 3 | Login per tenant with its own IdP; SCIM passes an Entra ID or Okta provisioning test; deprovisioned user loses access in under 15 minutes; 500 organizations load test |
| S3 | Arabic search: OpenSearch analyzers, OCR of an Arabic PDF, permission filtering | 3 | Native speaker rates top-5 results relevant on 30 Arabic queries; diacritic and alef/ya/ta-marbuta variants match; under 2 s on 10,000 documents |
| S4 | PDF: Gotenberg bilingual policy with tenant fonts, watermark, Hijri date; signed evidence pack | 2 | Arabic shaping correct as checked by a native reader; PDF signature validates in Adobe Reader |
| S5 | Air-gapped install: Helm + Zarf on a k3s or RKE2 cluster with no internet | 2 | Full install, backup and restore with the network cable out |
| S6 | Jobs: publish to 25,000 users, tenant time-zone reminders | 1 | Attestation tasks created in under 5 minutes; rerunning a job creates no duplicates |
| S7 | Editor: TipTap vs CKEditor 5 for mixed RTL/LTR, clause IDs, track changes | 1 | Choice made with licence cost; clause IDs survive copy, paste and re-numbering |

After the spikes: confirm or change this decision, then write the backend module plan and the database schema.

## 8. Sources

Checked on 3 Dec 2026.

**Framework support windows**
- .NET support policy (.NET 10 LTS until 14 Nov 2028): https://dotnet.microsoft.com/platform/support/policy/dotnet-core
- Laravel 13 release notes (PHP 8.3 minimum, support policy): https://laravel.com/docs/13.x/releases
- Laravel end-of-life dates: https://endoflife.date/laravel

**Multi-tenancy**
- PostgreSQL row security policies: https://www.postgresql.org/docs/current/ddl-rowsecurity.html
- AWS Prescriptive Guidance, RLS for multi-tenant PostgreSQL: https://docs.aws.amazon.com/prescriptive-guidance/latest/saas-multitenant-managed-postgresql/rls.html
- AWS Database Blog, multi-tenant isolation with RLS: https://aws.amazon.com/blogs/database/multi-tenant-data-isolation-with-postgresql-row-level-security/
- EF Core multi-tenancy: https://learn.microsoft.com/ef/core/miscellaneous/multitenancy
- EF Core global query filters: https://learn.microsoft.com/ef/core/querying/filters
- Finbuckle.MultiTenant: https://www.finbuckle.com/MultiTenant
- Tenancy for Laravel v4 (incl. PostgreSQL RLS mode): https://v4.tenancyforlaravel.com/version-4
- stancl/tenancy on Packagist: https://packagist.org/packages/stancl/tenancy
- Spatie laravel-multitenancy: https://spatie.be/docs/laravel-multitenancy/v4/installation-setup

**Arabic search**
- OpenSearch Arabic analyzer: https://docs.opensearch.org/latest/analyzers/language-analyzers/arabic/
- Lucene ArabicAnalyzer (normalization and light stemmer): https://lucene.apache.org/core/7_4_0/analyzers-common/org/apache/lucene/analysis/ar/ArabicAnalyzer.html
- PostgreSQL text search dictionaries (Snowball Arabic): https://www.postgresql.org/docs/current/textsearch-dictionaries.html

**Identity**
- Keycloak 26.8.0 release (SCIM API supported): https://www.keycloak.org/2026/10/keycloak-2680-released
- Keycloak SCIM as experimental feature: https://www.keycloak.org/2026/04/scim-as-experimental-feature
- Red Hat build of Keycloak, managing organizations: https://docs.redhat.com/en/documentation/red_hat_build_of_keycloak/26.0/html/server_administration_guide/managing_organizations
- WorkOS analysis of Keycloak SCIM (realm-scoped limits): https://workos.com/blog/keycloak-experimental-scim-api-vs-workos-directory-sync

**Jobs**
- Laravel task scheduling: https://laravel.com/docs/13.x/scheduling
- Laravel Horizon: https://laravel.com/docs/13.x/horizon
- NestJS queues: https://docs.nestjs.com/techniques/queues
- BullMQ Job Schedulers: https://docs.bullmq.io/guide/job-schedulers/
- Quartz.NET vs Hangfire comparison (Code Maze): https://code-maze.com/chsarp-the-differences-between-quartz-net-and-hangfire/

**PDF**
- Gotenberg: https://github.com/gotenberg/gotenberg
- QuestPDF content direction (RTL): https://www.questpdf.com/api-reference/content-direction.html

**RTL UI**
- PrimeVue RTL: https://primevue.org/guides/rtl
- Ant Design ConfigProvider (`direction`): https://ant.design/components/config-provider
- MUI right-to-left: https://mui.com/material-ui/customization/right-to-left/

**Deployment**
- Zarf (air-gapped Kubernetes delivery): https://github.com/zarf-dev/zarf
- CloudNativePG: https://cloudnative-pg.io/
- Air-gapped Helm install with CloudNativePG (Anchore): https://docs.anchore.com/current/docs/deployment/helm/air_gapped/

**Hiring market** (directional only; no official framework-level statistics for KSA were found)
- Stack Overflow Developer Survey 2025, technology: https://survey.stackoverflow.co/2025/technology/
- Visual Studio Magazine on the 2025 survey (ASP.NET Core 19.7%): https://visualstudiomagazine.com/articles/2025/08/01/stack-overflow-dev-survey-visual-studio-vs-code-hold-of-ai-ides-to-remain-on-top.aspx
- Qureos, in-demand tech jobs in Saudi Arabia: https://www.qureos.com/career-guide/in-demand-tech-jobs-in-saudi-arabia
- Bayt, Java developer jobs in Saudi Arabia: https://www.bayt.com/en/saudi-arabia/jobs/java-developer-jobs/
- Bayt, Laravel jobs in Saudi Arabia: https://www.bayt.com/en/saudi-arabia/jobs/laravel-software-engineer-jobs/
- JetBrains State of PHP 2025: https://blog.jetbrains.com/phpstorm/2025/10/state-of-php-2025/
