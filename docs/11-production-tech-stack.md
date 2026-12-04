# 11 — Production Tech Stack (Research)

Status: **proposal for decision**, 4 Dec 2026. This covers the real product, not the mockup (see [01-tech-stack.md](01-tech-stack.md) for the mockup).

The SRS is technology-neutral (C-05), so this document picks the technology. Every choice below traces back to an SRS requirement.

## 1. What drives the choice

These requirements narrow the options more than any others.

| Driver | SRS refs | What it forces |
|---|---|---|
| One codebase for Shared SaaS, Dedicated SaaS **and air-gapped on-prem** | §2.2, NFR-POR-01, COM-03 | Containers on Kubernetes, open-source self-hostable parts only, no cloud-only managed services in the core |
| KSA data residency for data, backups, logs, search and **AI** | C-02, NFR-PRV-02, AI-09 | In-Kingdom hosting on a CST-registered provider, an AI layer that can switch providers per region or run locally |
| Strict tenant isolation (query, file, index, cache, export, AI) | TEN-03, ARC-01, ARC-03 | Tenant context enforced at the data layer (row-level security), with per-tenant search and vector partitions |
| **English first-class (default, LTR)**, with full Arabic support as the second language: RTL mirroring, mixed-direction editor, Arabic search, Arabic PDF, Hijri dates | C-01, LOC-*, LIB-05, NFR-LOC-01 | An LTR-first UI that also mirrors cleanly to RTL (logical CSS), English + Arabic analyzers in search, a Chromium-based PDF engine for correct Arabic shaping, an ICU calendar |
| SSO (SAML + OIDC, many IdPs per tenant), SCIM, MFA, local accounts | IAM-01..03 | A dedicated identity server instead of hand-rolled auth |
| Configurable workflows, SLAs, escalations, scheduled jobs that are tz-aware and idempotent | WF-*, ARC-02, BR-07/08/17 | A durable job and scheduler layer, plus a versioned workflow-template model (WF-11) |
| Rich editor with stable clause IDs, comments and track changes | AUT-01/04/05, LOC-02/03 | A ProseMirror-based editor with custom clause nodes |
| Immutable, hash-chained audit, kept for 7 years | AUD-02, BR-16 | An append-only table plus a WORM anchor |
| Native iOS and Android apps | PRT-06, WF-10 | A cross-platform mobile framework |
| 25k users per tenant, 500 tenants / 1M users platform-wide, publishing to 25k users in 5 minutes | NFR-SCA-01, NFR-PER-04 | Horizontal scaling and bulk background jobs. Modest load, so no microservices needed. |

## 2. Architecture shape

**A modular monolith, plus a background worker, plus a few sidecar services.** The domain modules in SRS §3.2 become modules inside one deployable app, not separate microservices. For a team of this size this is easier to build, test and ship on-prem. Load is modest (NFR-SCA-01). The heavy or specialist jobs run as off-the-shelf sidecars.

```
                ┌───────────── Web (React SPA) · Mobile (Capacitor) · Teams/Slack bots · Public API
                ▼
        Gateway / Ingress (Envoy Gateway, cert-manager for custom domains TEN-07)
                ▼
   ┌──────── EPMS App (modular monolith: LIB AUT LOC VER WF PUB ATT REV EXC CMP VIO TRN RPT AUD TEN IAM) ────────┐
   │   same image, two roles:  api  (HTTP)        worker  (jobs, scheduler, webhooks, notifications, indexing)  │
   └──────────────────────────────────────────────────────────────────────────────────────────────────────────┘
        │            │              │              │                │              │
   PostgreSQL     Valkey       OpenSearch     Object store      Keycloak       AI Gateway (LiteLLM)
   (+RLS,        (cache,       (Arabic full-  (S3 API; Ceph    (SSO, MFA,     → in-region LLM / vLLM
    outbox,       queues,       text + k-NN    RGW on-prem)     SCIM)           → embeddings (TEI)
    audit)        locks)        per tenant)
                          Sidecars: Gotenberg (PDF/Word render) · Apache Tika + Tesseract-ara (extract/OCR) · ClamAV (scan) · Hocuspocus (co-editing)
```

## 3. Research table — layer by layer

Legend: ✅ recommended · ◻️ viable alternative · ❌ rejected

### 3.1 Backend framework

This is the biggest decision. Scores are a 1–5 judgment against the drivers above. **Team fit is left out on purpose, because it can outweigh everything else (see §5).**

| Criterion (weight) | ✅ ASP.NET Core / .NET 10 LTS | ◻️ Spring Boot 3 (Java 21/25) | ◻️ Laravel 12+ (PHP 8.4) | ◻️ NestJS (Node, TS) |
|---|---|---|---|---|
| Domain modelling and type safety (20%) | 5 | 5 | 3 | 4 |
| Enterprise integrations: SAML, OpenXML Word, PDF, SCIM (15%) | 5 — Sustainsys SAML, OpenXML SDK | 5 — Spring Security SAML, docx4j | 4 — packages exist, less mature | 3 |
| On-prem packaging and ops (15%) | 5 — single container, low memory | 4 — heavier JVM footprint | 4 — PHP-FPM/Octane + Horizon | 4 |
| Jobs, scheduler, long-running work (15%) | 5 — Hangfire / Quartz.NET | 5 — Quartz, Spring Batch | 5 — Horizon queues + scheduler | 4 — BullMQ |
| KSA market: bank/gov acceptance, hiring (15%) | 5 | 5 | 4 | 4 |
| Delivery speed for CRUD-heavy admin screens (20%) | 4 | 3 | 5 | 4 |
| **Weighted score** | **4.80** | **4.45** | **4.15** | **3.85** |

Tenant isolation in each: EF Core global query filters, Hibernate filters, Eloquent global scopes or Prisma middleware. **PostgreSQL RLS sits underneath as the safety net in every option.**

### 3.2 Frontend (web): React

**Decided 4 Dec 2026: the frontend is React.** The remaining question was plain React or Next.js.

| Criterion | ✅ React 19 + Vite (SPA) | ◻️ Next.js 15/16 (App Router) |
|---|---|---|
| Where the app lives | Almost all of it is behind login (My Tasks, editor, admin), so SSR and SEO add nothing | SSR pays off mainly for public pages, and EPMS has only three (PUB-07 public docs, anonymous case follow-up, login) |
| Backend fit | Talks straight to the .NET API, which also acts as the BFF. One server hop. | Adds a Node server between the browser and the .NET API, a second backend to secure, scale and patch |
| On-prem / air-gapped | Static files served by any web server or the API. Nothing extra to run. | A Node runtime per edition. `output: export` removes the server but also most of Next's benefits. |
| Developer speed | Vite starts instantly. TanStack Router gives type-safe routes with URL search-param state (filters, `?state=`, `#modal=` deep links from the mockup) | File routing and server components are powerful but add a learning curve and server/client boundary bugs |
| Verdict | **✅ Chosen** | Revisit only if a public, SEO-heavy portal becomes a priority. It could then be a separate small Next.js app. |

| Layer | Choice | Why |
|---|---|---|
| Framework | **React 19 + TypeScript 5 + Vite** | See above. |
| Routing | **TanStack Router** | Type-safe routes and search params. Code-split per module. |
| Server state | **TanStack Query** | Caching, refetch and optimistic updates for lists and tasks. |
| Client state | **Zustand** (small UI state only) | Theme, language, sidebar. Everything else is server state. |
| UI kit | **shadcn/ui (Radix UI) + Tailwind CSS 4** | You own the component code, so it matches the EPMS design language ([DESIGN.md](DESIGN.md)) and [03-design-system.md](03-design-system.md). Radix's `DirectionProvider` handles RTL, and its primitives are accessible (UI-06). |
| Tables | **TanStack Table** | Sorting, filtering, column visibility and virtualisation for 25k-row lists. |
| Forms | **React Hook Form + Zod** | Zod schemas are generated from the OpenAPI contract, so validation is shared. |
| i18n | **i18next + react-i18next**, ICU `Intl` with `islamic-umalqura` for Hijri | English is the default, Arabic is the second language (LOC-06, ADM-11). |
| Charts | **Apache ECharts** (`echarts-for-react`) | Built-in RTL, heatmaps (CMP-06), radar charts. |
| Workflow designer | **React Flow (@xyflow/react)** | Visual sequential, parallel and conditional steps (WF-01). |
| Editor | **Tiptap 3 (React)** + Yjs | See §3.8. |
| Icons | **lucide-react** | The same icon set as the mockup. |
| API client | **Orval**, generated from OpenAPI 3.1 | Typed hooks and Zod schemas. The contract stays the single source of truth. |
| Mocks / tests | **MSW**, **Vitest + Testing Library**, **Playwright + axe** | Mocked API for frontend-first work. E2E tests in LTR and RTL. |

### 3.3 Mobile (PRT-06, WF-10)

| Option | Verdict | Why |
|---|---|---|
| **Capacitor 7 wrapping a mobile build of the React app** | ✅ | Ships real store apps, with push (FCM/APNs), deep links (NTF-05) and biometrics through plugins. Reuses components, i18n and RTL. The mobile scope is tasks, reading, attest, approve, search and assistant: content screens, not graphics-heavy. |
| React Native / Expo | ◻️ | Now a natural second choice because the web app is React: shared TypeScript, API client, i18n files and Zod schemas, but separate UI components. Pick it if Capacitor UX tests fail NFR-USA-01. |
| Flutter | ❌ | A second language (Dart) and nothing shared with the React codebase. |

### 3.4 Data and storage

| Layer | ✅ Choice | Alternatives considered | Notes |
|---|---|---|---|
| Primary DB | **PostgreSQL 17+** | ❌ SQL Server (license cost on-prem), ◻️ Oracle (only if a customer mandates it) | One shared schema with `tenant_id` and **Row-Level Security** for Shared SaaS. The Dedicated edition runs the same schema in its own DB (§2.2). JSONB holds custom metadata (ADM-04). Point-in-time restore through pgBackRest / CloudNativePG (NFR-REC-01). |
| Postgres on Kubernetes | **CloudNativePG** operator | Cloud-managed Postgres in SaaS regions | The same operator runs on-prem and in the cloud (NFR-POR-01). |
| Cache, queues, locks | **Valkey 8** | ◻️ Redis 8 (AGPL/RSAL licence) | Valkey is BSD-licensed and simplest to redistribute on-prem. |
| Reliable events and webhooks | **Transactional outbox in Postgres** → worker | ◻️ RabbitMQ, ◻️ NATS | Gives exactly-once publish of `document.published` and the rest. Webhook retries with backoff for 24 h and replay (API-06). No extra broker to run on-prem. |
| Object storage | **S3 API**: native S3 or GCS in cloud, **Ceph RGW (Rook)** on-prem | ◻️ SeaweedFS, ◻️ Garage · ❌ MinIO community edition | MinIO CE went into maintenance mode in Dec 2025 and now steers users to its paid AIStor. Use **S3 Object Lock** for audit anchors and evidence packs. |
| Per-tenant encryption keys (NFR-SEC-01, BYOK) | **Envelope encryption**: per-tenant DEK wrapped by cloud KMS or **OpenBao Transit** on-prem | ❌ HashiCorp Vault (BSL licence for redistribution) | Postgres has no native per-tenant TDE. Encrypt files and sensitive columns at app level with the tenant's DEK, and add volume encryption for the rest. |

### 3.5 Search and AI retrieval (LIB-05/06, ARC-03, AI-02)

| Option | Verdict | Why |
|---|---|---|
| **OpenSearch 3.x** | ✅ | Apache-2.0 licence, fine on-prem. It has a built-in `arabic` analyzer (normalization of alef/ya/ta-marbuta and diacritics, plus a light stemmer) and ICU, highlighting/snippets, and **k-NN vectors in the same engine**, so one store gives hybrid BM25 + semantic retrieval. Per-tenant index (or filtered alias for small tenants) plus a permission filter at query time. |
| Elasticsearch 8/9 | ◻️ | Equal features. Licensing (AGPL/SSPL/Elastic) is harder for on-prem redistribution. |
| Meilisearch / Typesense | ❌ | Weaker Arabic stemming and attachment-scale search, and no mature permission filtering at this scale. |
| pgvector only | ◻️ | Fine for a small AI pilot, but keyword search still needs OpenSearch, so you would run two retrieval stores. |
| Text extraction: **Apache Tika** + **Tesseract** (`ara`+`eng`) | ✅ | Extracts Word/PDF text and OCRs scanned PDFs (LIB-05, AUT-02). |

### 3.6 Identity and access (IAM-*)

| Option | Verdict | Why |
|---|---|---|
| **Keycloak 26.x** with **Organizations** (one realm per platform, one Organization per tenant) | ✅ | SAML 2.0 + OIDC brokering with several IdPs per tenant, TOTP and email-OTP MFA, password policy and lockout, session limits. The **SCIM API became fully supported in 26.8**, but it is realm-scoped. Check organization-scoped SCIM before relying on it. Fallback: the Metatavu SCIM extension, or receive SCIM in the EPMS app. Dedicated and on-prem editions get their own Keycloak. |
| Realm-per-tenant | ◻️ | Stronger isolation, but performance degrades with hundreds of realms. Reserve it for Dedicated editions. |
| Zitadel | ◻️ | Natively multi-tenant and a good alternative, but a smaller ecosystem in the region. |
| Auth0 / Entra External ID | ❌ | Not deployable on-prem or air-gapped, and has no guaranteed KSA residency. |
| **Authorization** (RBAC + ABAC + SoD, §10) | ✅ In-app policy module | Rules such as "author can't approve" (BR-02) and audience/classification scoping are domain logic. Keep them in code, close to the data, and use RLS as the backstop. ◻️ Cerbos if a policy-as-code engine is wanted later. |

### 3.7 Workflow, jobs and scheduling (WF-*, ARC-02)

| Option | Verdict | Why |
|---|---|---|
| **In-house workflow engine on Postgres** (versioned templates, instances and tasks as tables) + framework job scheduler | ✅ | The approvals are human-paced and well bounded: sequential, parallel all/any/quorum, and conditional steps, plus SLA timers. Versioned template rows give WF-11 for free. The scheduler runs per-tenant, tz-aware and idempotent, with keys derived from the object and due date. |
| Temporal | ◻️ | Excellent durability, but a heavy cluster to run on-prem for a workload this simple. Revisit if workflows grow to long multi-system sagas. |
| Camunda 8 / BPMN engines | ❌ | Production use needs a commercial licence since 8.6. BPMN is also more than tenant admins need. |

### 3.8 Authoring, documents and files

| Need | ✅ Choice | Alternatives | Notes |
|---|---|---|---|
| Rich editor (AUT-01, mixed RTL/LTR) | **Tiptap 3** (ProseMirror, MIT core) | ◻️ CKEditor 5 (GPL core, premium features commercial) | Custom `clause` node with a `stable_key` attribute gives AUT-04 / LOC-02 / LOC-03 clause alignment. |
| Real-time co-editing, autosave and recovery (AUT-05, AUT-08) | **Yjs + Hocuspocus** (self-hosted, MIT) | — | Gives offline-safe autosave with no extra work. |
| Comments, @mentions, **track changes** (AUT-05, Should) | **Decision needed:** Tiptap paid add-on **or** CKEditor 5 commercial | ◻️ community `tiptap-track-changes` (v0.x, risky) | Neither vendor's official track changes is open source. Comments can be built in-house cheaply. Suggestion mode is the costly part. |
| Redline compare (VER-03) | Server-side **clause-level diff** (diff-match-patch per clause) | — | Clause keys make redlines stable across versions and languages. |
| PDF/Word export with branding and watermark (AUT-07) | **Gotenberg** (Chromium HTML→PDF, LibreOffice DOCX→PDF) + OpenXML SDK (or the backend's DOCX library) | ❌ wkhtmltopdf (abandoned), ❌ iText-style libraries (weak Arabic shaping) | Chromium shapes Arabic correctly (NFR-LOC-01). |
| In-browser preview (AUT-02) | **PDF.js**. Word is converted to PDF via Gotenberg first. | — | |
| Malware scan (NFR-SEC-03) | **ClamAV** (clamd sidecar). Files are quarantined until clean. | ◻️ commercial ICAP scanner for banks | |
| Signed evidence packs (AUD-05) | PDF signing + ZIP with a manifest hash | — | |

### 3.9 AI layer (AI-*; scope deferred by OI-04, so this is architecture-ready only)

| Component | ✅ Choice | Notes |
|---|---|---|
| Provider abstraction | **LiteLLM proxy** (MIT) as an internal AI gateway | One API for every provider. Per-tenant routing, token metering (TEN-10), logging (AI-08) and kill switch (AI-01). |
| KSA in-region model | **HUMAIN ALLaM API** (hosted in-Kingdom) **or self-hosted vLLM** with an open-weight Arabic-capable model; **AWS Bedrock KSA** once that region is live (announced for Dec 2026) | Vertex AI in Dammam appears to offer embeddings only, not Gemini serving. Frontier models on hyperscalers often route globally, which breaks C-02. Verify per provider. |
| EU tenants | Azure OpenAI EU Data Zone or Bedrock EU | |
| On-prem / air-gapped | **vLLM** on customer GPUs with the same gateway | AI-09. Features degrade gracefully when no GPU is present (§2.2). |
| Embeddings | **bge-m3** or **multilingual-e5-large**, self-hosted via **TEI** | Strong Arabic and English, and runs in-region everywhere. |
| Retrieval | OpenSearch hybrid search, tenant partition + **permission filter before the LLM** | Prevents cross-permission leakage (NFR-AI-01). |
| Evaluation | **promptfoo** or **Ragas** in CI on a bilingual test set | Measures the 90% citation-correctness target and runs red-team leakage tests. |

### 3.10 Notifications and integrations

| Need | ✅ Choice |
|---|---|
| Email (INT-03) | SMTP or a provider API, chosen per region. Tenant sender domains (SPF/DKIM). Templates in **MJML**, bilingual. Bounce webhooks for NTF-06. |
| Teams / Slack (INT-04) | **Microsoft Teams SDK (Bot Framework)** + **Slack Bolt**, with Adaptive Cards for approve/attest actions. |
| Push (COM-02) | FCM + APNs straight from the worker. Payloads carry IDs only, no content. |
| Public API (API-*) | REST `/api/v1`, **OpenAPI 3.1**, docs via Scalar. OAuth2 client credentials + PKCE through Keycloak. Rate limits in Valkey. |
| HR sync (INT-02) | Connector framework in the worker: SCIM, REST and SFTP-CSV adapters, with a sync log (ADM-02). |
| LMS (INT-07) | LTI 1.3 library for the chosen backend. |
| SIEM (AUD-06) | **Vector** (log shipper) → syslog over TLS or webhook. |

### 3.11 Platform, delivery and operations

| Area | ✅ Choice | Notes |
|---|---|---|
| Runtime | **Kubernetes** + **Helm** charts, one chart for every edition | NFR-POR-01. |
| Ingress / TLS | **Gateway API with Envoy Gateway** + **cert-manager** | The community `ingress-nginx` controller has been retired, so don't build on it. cert-manager issues certificates for customer-owned domains (TEN-07). |
| GitOps / IaC | **Argo CD** + **OpenTofu** | OpenTofu is the MPL fork of Terraform. |
| Air-gapped delivery | **Harbor** registry + **Zarf** (or a bundled Helm + image tarball) | COM-03, on-prem. |
| KSA hosting (SaaS) | **Google Cloud Dammam** (live, CST-registered) or **Oracle Jeddah/Riyadh**. Re-evaluate **AWS KSA** (Dec 2026) and **Azure Saudi Arabia East** (Q4 2026) once they are GA. | Data, backups, logs and AI must all stay in-Kingdom (NFR-PRV-02). |
| Observability (NFR-OBS-01) | **OpenTelemetry** → Prometheus, Grafana, Loki, Tempo. **GlitchTip** or self-hosted Sentry for errors. | Per-tenant labels on metrics. |
| Audit (AUD-02) | Append-only Postgres table (INSERT-only grants), `prev_hash`/`hash` chain, daily anchor hash written to an Object Lock bucket | Tamper-evident and verifiable by auditors. |
| CI security (NFR-SEC-02) | **Semgrep** (SAST), **Trivy** (images, IaC), **OWASP ZAP** (DAST), **Renovate** (dependencies) | Meets the 7-day critical-fix SLA. |
| Testing | Unit/integration in the backend framework, **Playwright** (+ axe for WCAG in LTR and RTL), **k6** for NFR-PER load tests | |

## 4. Recommended stack at a glance

| Layer | Pick |
|---|---|
| Backend | ASP.NET Core on .NET 10 LTS, modular monolith (api + worker roles), Hangfire |
| Web | React 19 + TypeScript + Vite, TanStack Router/Query/Table, shadcn/ui (Radix) + Tailwind 4, React Hook Form + Zod, i18next, ECharts, React Flow, Orval |
| Mobile | Capacitor 7 (iOS/Android) on the React codebase |
| Editor | Tiptap 3 + Yjs/Hocuspocus; track changes via a licence (decision) |
| Data | PostgreSQL 17+ with RLS (CloudNativePG), Valkey 8, transactional outbox |
| Search / RAG | OpenSearch 3.x (Arabic analyzer + k-NN), Tika + Tesseract-ara |
| Files | S3 API (Ceph RGW on-prem), ClamAV, Gotenberg, PDF.js |
| Identity | Keycloak 26.x (Organizations, SAML/OIDC, MFA, SCIM) + in-app RBAC/ABAC/SoD |
| AI | LiteLLM gateway → ALLaM / vLLM / Bedrock-KSA per region; bge-m3 embeddings via TEI |
| Platform | Kubernetes, Helm, Envoy Gateway, cert-manager, Argo CD, OpenTofu, OpenBao, Harbor |
| Observability | OpenTelemetry, Prometheus, Grafana, Loki, Tempo |

## 5. Decisions the team must make

| # | Decision | Recommendation | What changes it |
|---|---|---|---|
| D-0 | Frontend framework | **Decided: React 19 + Vite SPA** (4 Dec 2026). Next.js was considered and set aside (§3.2). | — |
| D-1 | Backend framework | .NET 10 | **If the build team is already strong in Laravel, choose Laravel 12+.** Team fit beats a 0.65-point score gap. The rest of the stack (Postgres, OpenSearch, Keycloak, sidecars, React frontend) stays the same. |
| D-2 | Track-changes licence (AUT-05) | Tiptap paid add-on, if the budget allows. Otherwise ship comments first and add suggestion mode later. | A customer contract that makes track changes a must-have. |
| D-3 | Mobile | Capacitor | Flutter, if usability tests on Capacitor miss NFR-USA-01. |
| D-4 | First KSA cloud | Google Cloud Dammam | Re-check AWS KSA and Azure KSA once they are GA and their AI services are in-region. |
| D-5 | AI model (OI-04) | Keep the gateway now, choose the model later | AI design step. |

## 6. Risks to watch

- **Keycloak organization-scoped SCIM**: confirm it in the 26.8 docs before planning around IAM-03 per tenant.
- **In-region AI**: provider availability in KSA is still changing (AWS and Azure regions are going live around now). Re-verify before the AI module starts.
- **Arabic search quality**: OpenSearch's light stemmer is good but not perfect. Budget time to tune synonyms and normalization with native speakers (NFR-LOC-01).
- **Licence drift**: MinIO, Redis, Vault and Camunda all changed licences recently. Re-check every component's licence before each on-prem release.

## Sources
- AWS KSA region timing: [KSA Today](https://ksatoday.net/aws-to-launch-first-cloud-infrastructure-region-in-the-kingdom-of-saudi-arabia-by-december-2026/), [AWS Builder](https://builder.aws.com/content/3JYWGEZ8wa6SraEB59GQp89MIc3/aws-is-coming-to-saudi-arabia-what-the-dollar53-billion-cloud-region-means-for-developers), [providers running in-Kingdom](https://burhanhumayun.com/blog/cloud-providers-saudi-arabia/)
- In-Kingdom AI: [AI data residency in KSA/UAE](https://www.invisom.com/insights/data-residency-sovereign-cloud-ai-saudi-uae/), [ALLaM vs Jais](https://oai.sa/blog/arabic-ai-models-allam-jais), [Humain](https://en.wikipedia.org/wiki/Humain)
- MinIO status: [InfoQ](https://infoq.com/news/2025/12/minio-s3-api-alternatives/), [Linuxiac](https://linuxiac.com/minio-ends-active-development/)
- Keycloak: [Organizations announcement](https://www.keycloak.org/2024/06/announcement-keycloak-organizations), [Keycloak 26.8.0 release](https://www.keycloak.org/2026/10/keycloak-2680-released.html), [SCIM survey feedback](https://www.keycloak.org/2026/02/scim-support-survey-feedback), [Metatavu SCIM extension](https://github.com/Metatavu/keycloak-scim-server/)
- Editors: [Tiptap tracked changes](https://tiptap.dev/docs/tracked-changes/getting-started/overview), [Tiptap pricing](https://tiptap.dev/pricing), [CKEditor licensing](https://ckeditor.com/legal/ckeditor-oss-license)
