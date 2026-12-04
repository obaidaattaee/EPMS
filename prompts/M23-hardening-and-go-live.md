# M23 · Hardening and Go-Live

> **Implementation prompt.** Hand this whole file to the engineer or team running release readiness. It is self-contained, but you **must** also read the files in "Required reading" before starting.
> Size: **L** · Phase G (Release readiness) · Depends on: all modules M00–M22 · Blocks: the first production tenant.

---

## 1. Context

**EPMS** is ready feature-wise when M00–M22 are done. M23 proves it is ready **to run real customers' compliance programs**:
- every non-functional requirement in SRS §9 has a passing, reproducible **verification record**
- the platform can be operated, recovered, audited and installed on-prem without its builders in the room

M23 is mostly **testing, tooling, evidence and runbooks**. It adds very little product UI: only the data-subject-request (DSR) tooling the SRS requires (NFR-PRV-01) and the operational dashboards.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/00-SRS.md` §9 (all NFR-*), §2.2, §2.4, C-01…C-05, §8.4, §11.1 | The targets you verify. |
| `docs/12-system-architecture.md` | SDC-01…22, environments and delivery (§7), the libraries baseline. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` | Platform components to harden (Kubernetes, Postgres/CloudNativePG, OpenSearch, Keycloak, OpenBao, Harbor, Zarf, OTel stack). |
| `docs/13-implementation-roadmap.md` | The "Done when" line of every module, which becomes part of the release checklist. |
| `prompts/M00…M22` (§12 Test plan and §13 DoD of each) | Every module's tests roll up into the release gates defined here. |
| `docs/DESIGN.md`, `docs/10-verification-checklist.md` | Accessibility and visual acceptance baselines. |

**All SDC-01 … SDC-22 apply.** M23 is where each one gets a final, independent check (§6.2).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Turn "it works on staging" into **"it's certifiably ready"**:
- load and performance at BRD scale
- OWASP ASVS L2 and a third-party pen test
- WCAG 2.1 AA in English **and** Arabic
- disaster recovery with measured RPO/RTO and per-tenant restore
- an air-gapped on-prem install from a single offline bundle
- privacy tooling for PDPL/GDPR data-subject requests
- SLOs with alerting and on-call runbooks
- a repeatable release process

Every result is stored as a **verification record** that an auditor (or a customer's due-diligence team) can read.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| NFR-PER-01…04 | Page p95 < 3 s; API read p95 < 500 ms; search < 2 s at 10k docs / 100k attachment pages; AI first token < 3 s, full answer < 15 s (p90); publish to 25k users creates tasks < 5 min and notifications < 15 min |
| NFR-SCA-01 | Per tenant: 25k users, 5k concurrent portal sessions, 200 concurrent approvals. Platform: scale-out path to 500 tenants / 1M users (architecture review + extrapolated test). |
| NFR-AVL-01 | 99.9% monthly SaaS uptime. Maintenance ≤ 4 h/month outside tenant business hours. |
| NFR-REC-01 | RPO 4 h, RTO 8 h. Encrypted daily backups in-region. Quarterly restore test. **Per-tenant point-in-time restore.** |
| NFR-SEC-01…05 | TLS 1.2+/AES-256; per-tenant keys + BYOK for dedicated; ASVS L2; OWASP Top 10; annual third-party pen test; vulnerability SLA (critical 7 d, high 30 d); malware scanning; secrets in vault; alignment with NCA ECC + CCC; ISO 27001 / SOC 2 Type II readiness |
| NFR-PRV-01, NFR-PRV-02 | Data minimization; DSR tooling (access, correction, deletion with pseudonymization of legally retained evidence); residency of data, backups, logs, indexes, AI |
| NFR-ACC-01, UI-06 | WCAG 2.1 AA in both languages |
| NFR-LOC-01 | Native-speaker review of Arabic UI, bilingual search, Hijri display, Arabic PDFs |
| NFR-CMP-01 | Browser/OS matrix: latest two Chrome, Edge, Safari, Firefox; iOS and Android latest two; 360 px |
| NFR-USA-01 | Usability tests: attestation < 2 min, 90% task success, 8+ users per persona |
| NFR-AUD-01, NFR-RET-01 | Audit completeness sweep; 7-year retention configuration; legal hold drill |
| NFR-REL-01 | No data loss on submit; autosave; idempotent retries (chaos tests) |
| NFR-MNT-01 | Zero-downtime deploy rehearsal; feature flags; release notes per release |
| NFR-OBS-01 | SLO dashboards, alerting, distributed tracing, per-tenant metrics, on-call runbooks |
| NFR-POR-01 | Same build on two clouds + on-prem Kubernetes; full tenant export in open formats |
| NFR-AI-01 | Final evaluation and red-team record (from M22 suites) |
| C-03, COM-01…03 | KSA regulatory mapping (PDPL, NCA ECC, CST), TLS config, proxy operation on-prem |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Fixing functional defects found | The owning module's team (M23 triages and tracks) |
| Formal ISO 27001 / SOC 2 Type II **certification audits** | Company compliance program (M23 produces the readiness evidence pack) |
| Commercial SLA wording, pricing | Sales/legal (OI-01, OI-06) |
| New features | Not allowed during M23 except DSR tooling and ops dashboards |

## 4. Dependencies

**Consumes**
| Contract / asset | From | Use |
|---|---|---|
| All module test suites, OpenAPI, Helm chart, Compose, seeders | M00–M22 | Release gates |
| `IExportContributor` set and the termination pipeline | M19 | NFR-POR-01 export test, DSR access exports |
| Audit chain verifier | M00/M18 | Audit completeness and tamper drill |
| AI evaluation + red-team suites | M22 | NFR-AI-01 record |
| HR/SCIM deprovision path | M20 | 15-minute deprovision verification (IAM-03) |
| Mobile device E2E | M21 | Compatibility matrix |

**Exposes**
| Asset | Used by |
|---|---|
| `IDataSubjectService` (`Locate(subject)`, `Export(subject)`, `Correct(subject, fields)`, `Erase(subject)` → pseudonymize where retention applies) plus per-module `IDsrContributor` | All modules holding personal data implement `IDsrContributor` (users, attestations, workflow, AI interactions, cases, notifications, audit) |
| `Ops.*` alerts and SLO definitions (Prometheus rules), runbooks in `docs/runbooks/` | Operations, operator console health (M19) |
| `docs/verification/` records + release checklist | Product owner, auditors, customers' due diligence |

## 5. Deliverables (replaces "Domain model" for this module)

| # | Deliverable | Location | Notes |
|---|---|---|---|
| D1 | **k6 load suite** at BRD scale: portal browse/search/attest mix, approvals, publish-to-25k, AI Q&A, public API | `tests/load/` | A synthetic tenant with 25k users, 5k documents and 100k attachment pages, generated by a seeder (`seed --scale=brd`) |
| D2 | **Chaos suite:** kill API/worker pods mid-request, Postgres failover, OpenSearch node loss, Valkey loss, S3 latency (Litmus or Toxiproxy) | `tests/chaos/` | Proves NFR-REL-01 and the outbox/idempotency guarantees |
| D3 | **ASVS L2 checklist** with evidence links per control, plus a **threat model** (STRIDE per module boundary, tenancy, AI, integrations) | `docs/security/asvs-l2.md`, `docs/security/threat-model.md` | |
| D4 | **Third-party pen test** scope letter, report, and fix verification | `docs/security/pentest-2027/` | Scope covers web, mobile, public API, SCIM, webhooks, operator console, AI prompt injection |
| D5 | **WCAG 2.1 AA audit** in EN and AR (automated axe on every route plus manual screen-reader passes: NVDA/JAWS on Windows, VoiceOver on macOS/iOS, TalkBack) | `docs/verification/accessibility.md` | |
| D6 | **DR runbooks + drill records:** cluster loss, region outage, Postgres PITR (whole and **per tenant**), OpenSearch rebuild from the source of truth, object-store restore, Keycloak realm restore, KMS key recovery | `docs/runbooks/dr-*.md`, `docs/verification/dr-YYYY-Qn.md` | Per-tenant PITR = restore to a side cluster at time T, extract the tenant via the `tenant_id` + export contributors, then re-import (documented and timed) |
| D7 | **On-prem offline bundle:** Harbor-compatible image set, Helm chart, Zarf package, SBOMs (CycloneDX), checksums, signatures (cosign), install and upgrade guide, proxy configuration, "no-internet" feature matrix | `deploy/onprem/` | |
| D8 | **DSR tooling** (`IDataSubjectService` + admin screen, §7) | backend `Epms.Modules.Privacy` + web | NFR-PRV-01 |
| D9 | **SLOs, alerts, dashboards:** availability, latency, error budget per service; job lag, outbox lag, deprovision lag, notification delivery, webhook dead letters, AI latency/cost, quota alerts | `deploy/observability/` | Feeds the operator Health page (M19) |
| D10 | **Release process:** versioning (SemVer), changelog and release notes per release (EN/AR highlights), migration review, feature-flag review, rollback plan, go/no-go checklist | `docs/release/` | |
| D11 | **Compliance evidence pack:** NCA ECC / CCC control mapping, PDPL article mapping, CST hosting attestation, ISO 27001 Annex A + SOC 2 TSC readiness matrix | `docs/compliance/` | Dog-food it: import these as frameworks into an internal EPMS tenant and map them (CMP) |
| D12 | **Browser/device compatibility matrix** run on BrowserStack (or a device lab), plus 360 px checks | `docs/verification/compatibility.md` | |
| D13 | **Usability study** reports per persona | `docs/verification/usability.md` | NFR-USA-01 |
| D14 | **Arabic language QA** report by native speakers (UI strings, mirrored layouts, Hijri, PDF export, search relevance) | `docs/verification/arabic-qa.md` | NFR-LOC-01 |

## 6. Verification records and tooling interfaces (replaces "API" for this module)

### 6.1 Verification record format
One markdown file per NFR (or group) in `docs/verification/`, with:
- NFR ID and target
- method
- environment (cluster size, data scale, version/commit)
- date and executor
- raw results (attached JSON/CSV, Grafana snapshot links)
- pass/fail
- deviations and the follow-up ticket

The **release checklist** (`docs/release/checklist.md`) links every NFR to its latest passing record. CI fails the release pipeline if any record is older than its validity window, or failing:
- load and DR: 90 days
- pen test: 12 months
- accessibility: per major release

### 6.2 SDC final audit
| SDC | Independent check |
|---|---|
| SDC-01 | Cross-tenant sweep over **all** endpoints, files, search, cache, exports and AI (extends the M00 sweep); manual tenant-isolation pen-test cases |
| SDC-02 | Architecture tests green; dependency graph published |
| SDC-03, SDC-04 | Audit completeness: script performs every action type and asserts one audit event each; immutability triggers verified; chain verify on the full staging DB |
| SDC-05, SDC-06 | Permission matrix test generated from SRS §10 (every role × permission: allowed and denied); SoD tests |
| SDC-07 | Chaos suite D2 (duplicate deliveries, crashes) shows no duplicates |
| SDC-08 | Time-zone tests (Asia/Riyadh, Europe/Berlin, DST edge), Hijri display |
| SDC-09…11 | i18n parity, logical CSS lint, a11y audit D5, every route's four states screenshot-tested |
| SDC-12 | EICAR upload on every upload surface; expired URL test |
| SDC-13 | Captured email/push/chat payloads for Confidential/Restricted documents contain no content |
| SDC-14, SDC-15 | M22 red-team record; gateway region assertions |
| SDC-16 | Air-gapped install D7 with network egress blocked |
| SDC-17 | gitleaks on full history; image scan for secrets; vault-only config review |
| SDC-18 | Zero-downtime rehearsal: upgrade N-1 → N under load with no 5xx spike > 0.1% |
| SDC-19 | Load suite D1 budgets; Lighthouse/route bundle budgets |
| SDC-20 | Mass-action confirmations (> 500 users) in publish, retire, campaign |
| SDC-21 | oasdiff against the last released spec |
| SDC-22 | Log sampling for PII/document text (sentinel strings); trace coverage report |

### 6.3 DSR API (tenant admin, permission `config.org`; auditor read-only for the register)
| Method & path | Purpose |
|---|---|
| `POST /api/v1/privacy/dsr` | Create a request `{type: access/correction/erasure, subject: userId or email or employee_no, reference, dueDate}` (PDPL/GDPR clocks) |
| `GET /api/v1/privacy/dsr` · `GET /privacy/dsr/{id}` | Register and detail (status, contributors' results) |
| `POST /api/v1/privacy/dsr/{id}/locate` | Each `IDsrContributor` reports which records hold personal data |
| `POST /api/v1/privacy/dsr/{id}/export` | Generates a JSON/PDF bundle (signed link, scanned) |
| `POST /api/v1/privacy/dsr/{id}/erase` | Two-person approval. Erases where allowed. **Pseudonymizes** legally retained evidence (attestations, approvals, audit events keep a stable pseudonym; BR-16). Writes a completion certificate. |

## 7. Screens

### 7.1 Privacy requests: `/admin/privacy`. Mockup: `mockup/app/privacy.html`
Nav: Organization group → "Privacy requests" (`user-x` icon), tenant admin only. It follows the standard list → detail pattern of the mockup (`requests.html` table style, `exception.html` detail with timeline).
- **List card:** toolbar (search, filters: type, status, due), primary **New request**.
  - Columns: Reference · Subject (name + masked email) · Type chip (Access sky / Correction amber / Erasure red) · Received · Due (red flag when overdue) · Status chip (New, Locating, Ready, Awaiting approval, Completed, Rejected).
- **New request modal:** type (radio cards), subject lookup (user picker or email/employee no.), external reference, due date (defaults to 30 days, the PDPL default; editable).
- **Detail page:**
  - header with subject, type and status
  - **Locate** results table (module, record type, count, action: export/erase/pseudonymize/retain with legal basis)
  - action buttons: **Generate export** (secondary), **Request erasure** (danger, needs a second approver)
  - a timeline of actions
  - a **completion certificate** download
  - a callout: "Attestation, approval and audit records are kept for 7 years by law (BR-16). They will be pseudonymized, not deleted."
- States: loading/empty ("No privacy requests yet")/error. EN/AR and light/dark like all screens.

### 7.2 Operations dashboards (Grafana, not product UI)
- **Platform SLOs:** availability per service, error budget burn, p95 per module.
- **Tenancy:** top tenants by load, quota alerts.
- **Pipelines:** outbox lag, Hangfire queues, notification delivery, webhook dead letters, HR sync failures, deprovision lag.
- **AI:** TTFT/total latency, tokens, cost per region.
- **Security:** auth failures, rate-limit hits, operator access grants.

Panels the operator Health page (M19) reads are tagged `public-health`.

### 7.3 Status and maintenance messaging
A maintenance banner in the app shell, driven by an operator flag (`platform.maintenance` with start/end), shown in the user's language and time zone, at least 72 h ahead (NFR-AVL-01 announced maintenance).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M23-US-01 | As the **product owner**, I want every NFR backed by a current verification record so that we can prove readiness to customers and auditors. | §9 all |
| M23-US-02 | As a **platform operator**, I want load-tested capacity at BRD scale so that the first large tenant doesn't find our limits. | NFR-PER-01…04, NFR-SCA-01 |
| M23-US-03 | As a **CISO at a customer**, I want an ASVS L2 assessment and a third-party pen test with fixes verified so that we can approve EPMS. | NFR-SEC-02 |
| M23-US-04 | As an **accessibility lead**, I want WCAG 2.1 AA verified in English and Arabic so that every employee can attest. | NFR-ACC-01 |
| M23-US-05 | As a **platform operator**, I want rehearsed DR with measured RPO/RTO and per-tenant restore so that one tenant's mistake doesn't force a platform rollback. | NFR-REC-01 |
| M23-US-06 | As a **government customer**, I want to install EPMS air-gapped from one signed offline bundle so that we can run it in our data centre. | §2.2, NFR-POR-01, COM-03 |
| M23-US-07 | As a **tenant admin (DPO)**, I want to handle access, correction and erasure requests with evidence so that we meet PDPL/GDPR. | NFR-PRV-01 |
| M23-US-08 | As a **platform operator**, I want SLOs, alerts and runbooks so that incidents are caught and handled consistently. | NFR-OBS-01, NFR-AVL-01 |
| M23-US-09 | As a **release manager**, I want zero-downtime upgrades and a go/no-go checklist so that releases are routine. | NFR-MNT-01 |
| M23-US-10 | As a **compliance manager at the vendor**, I want NCA ECC/CCC, PDPL and ISO/SOC 2 readiness evidence so that certification audits can start. | NFR-SEC-05, C-03 |
| M23-US-11 | As a **native Arabic speaker**, I want the Arabic experience reviewed end to end so that it reads naturally and correctly. | NFR-LOC-01 |
| M23-US-12 | As the **product owner**, I want usability and compatibility proven so that the product works for every persona on their devices. | NFR-USA-01, NFR-CMP-01 |

## 9. Acceptance criteria

**M23-US-01: verification records**
- **Given** the release pipeline, **then** it reads `docs/release/checklist.md`, and every NFR in SRS §9 links to a record that passed and is within its validity window. Otherwise the pipeline fails with the list of missing or stale records.

**M23-US-02: load**
- **Given** a production-sized staging cluster (documented node sizes) and the BRD-scale tenant, **when** the D1 mix runs for 60 minutes at 5,000 concurrent portal sessions + 200 concurrent approvals, **then**:
  - page p95 < 3 s (RUM / Playwright synthetic), API read p95 < 500 ms, error rate < 0.1%
  - search p95 < 2 s
  - AI TTFT p90 < 3 s and total p90 < 15 s (reference model)
- **Given** publish to 25,000 users, **then** all attestation tasks exist within 5 minutes and all notifications are dispatched within 15 minutes (NFR-PER-04).
- **Given** 3 such tenants concurrently plus 50 small tenants, **then** no tenant's p95 degrades more than 20% (noisy-neighbour check). The scale-out model to 500 tenants / 1M users is documented with the measured per-node capacity.

**M23-US-03: security**
- **Given** the ASVS L2 checklist, **then** 100% of applicable controls are "met" with evidence, or "accepted risk" signed by the product owner.
- **Given** the pen-test report, **then** there are zero open critical/high findings at go-live. Medium findings have tickets with dates. Re-test evidence is attached.
- **Given** the vulnerability SLA, **then** the dependency/image scan dashboard shows no critical > 7 days or high > 30 days.
- **And** the TLS scan (testssl.sh) shows TLS 1.2+ only, no weak ciphers, HSTS on.

**M23-US-04: accessibility**
- **Given** every route (web) in EN and AR, light and dark, **then** axe shows zero serious or critical issues.
- **Given** manual testing of the 10 core flows (login, My Tasks, read & attest, quiz, approve, search, assistant, publish wizard, exception request, evidence export) with NVDA and VoiceOver in both languages, **then** each flow is completable, with findings fixed or ticketed.

**M23-US-05: DR**
- **Given** a full cluster loss drill, **then** service is restored in the same region from backups within **8 h**, with data loss ≤ **4 h** (measured from the last committed transaction to the restore point).
- **Given** a request to restore tenant X to 10:00 yesterday, **then** the runbook completes without affecting other tenants, and the restored tenant's audit chain verifies.
- **And** backups are confirmed encrypted and stored **in-region** (bucket policy + location evidence). Restore drills are scheduled quarterly.

**M23-US-06: air-gapped install**
- **Given** a fresh on-prem Kubernetes cluster with **no egress**, **when** the operator follows `deploy/onprem/INSTALL.md` with the offline bundle, **then** EPMS is running with a seeded demo tenant within 2 hours.
  - Image signatures verify (cosign), SBOMs are included.
  - Internet-dependent features show their "unavailable in this deployment" states.
  - An upgrade N-1 → N with the next bundle succeeds without data loss.

**M23-US-07: DSR**
- **Given** an access request for an employee, **then** the export contains their profile, attestations, workflow decisions, exceptions they requested, AI interactions and notifications, in JSON + PDF, within 1 hour for a 25k-user tenant.
- **Given** an erasure request, **then** after two-person approval:
  - profile data is deleted
  - legally retained records (attestations, approvals, audit) keep a pseudonym instead of the name, email and IP
  - search, AI logs and caches are purged of the identity
  - a certificate is produced
  - the audit chain still verifies (pseudonymization is an appended event, not a mutation; the design is documented)
- **Negative:** one admin can't both request and approve an erasure (SoD). A user with view-only privacy permissions (e.g. via the Auditor template) can view the register but not act.

**M23-US-08: observability**
- **Given** an induced fault (worker stopped), **then** the outbox-lag alert fires within 5 minutes to the on-call channel with a runbook link, and the runbook resolves it.
- **And** every alert has a runbook. Dashboards exist for each panel group in §7.2, and per-tenant labels are present.

**M23-US-09: zero downtime**
- **Given** an upgrade under the D1 load, **then** no request fails because of the deploy (5xx spike < 0.1%), and migrations follow expand/contract (reviewed).
- **And** the rollback rehearsal returns to N-1 within 15 minutes without data loss.

**M23-US-10: compliance evidence**
- **Given** the internal EPMS tenant, **then** NCA ECC, CCC, PDPL and ISO 27001 Annex A are imported as frameworks and the vendor's own policies are mapped, and coverage and evidence packs export (dog-fooding CMP and AUD-05).

**M23-US-11: Arabic QA**
- **Given** two native-speaker reviewers, **then** all UI strings, emails, PDFs and push texts are reviewed, terminology is consistent (glossary in `docs/i18n/glossary.md`), the Hijri dates are correct across a year boundary, and Arabic search relevance is rated ≥ 4/5 on 50 benchmark queries.

**M23-US-12: usability and compatibility**
- **Given** 8+ users per persona (employee, approver, author, policy admin, compliance officer), **then** task success ≥ 90%, and an employee attestation takes < 2 min median.
- **Given** the compatibility matrix, **then** all core flows pass on each browser and OS version listed, and at 360 px with no horizontal scroll.

## 10. Expected result (demo / go-live review)
1. Open `docs/release/checklist.md`. Every SRS NFR row is green, with a dated link to its verification record.
2. Grafana: show the 60-minute BRD-scale run meeting the p95 targets, the publish-to-25k timing, and the noisy-neighbour comparison.
3. Show the pen-test letter: zero open critical/high. Show the ASVS L2 sheet.
4. Replay the DR drill timeline: cluster lost at 09:00, service back at 14:10 (RTO met), data loss 2 h 40 m (RPO met). Show the per-tenant PITR of a test tenant.
5. On an isolated laptop cluster with egress blocked, install from the offline bundle and log in to the demo tenant.
6. Run a DSR erasure for a test employee, show the certificate, then show their attestations now carry a pseudonym and the audit chain verifies.
7. Trigger an alert, follow the runbook link, resolve it.
8. Go/no-go meeting: sign the release checklist.

## 11. Seed data
- `seed --scale=brd`: one tenant with 25,000 users (realistic org tree of 400 units), 5,000 documents (60% bilingual), 100,000 attachment pages (synthetic PDFs, some scanned for OCR), 12 months of attestations, workflows, exceptions, mappings and AI interactions.
- `seed --scale=platform`: 50 small and 3 large tenants for the noisy-neighbour test.
- DSR test subjects with data in every module.
- The internal vendor tenant with the regulatory frameworks for M23-US-10 (the customer supplies regulatory texts per OI-05; the vendor uses its own licensed copies).

## 12. Test plan
| Level | Must include |
|---|---|
| Load / performance | D1 scenarios; publish-to-25k; search at scale; AI concurrency; noisy neighbour; soak test of 8 h for memory leaks |
| Resilience / chaos | D2: pod kills, DB failover, OpenSearch node loss, cache loss, S3 latency; verify no duplicates or lost submits |
| Security | Threat model review; ASVS L2; DAST (ZAP full scan) on staging; pen test; SAST/SCA trend; secrets scan; TLS scan; Keycloak hardening review; operator-access abuse cases; mobile MASVS |
| Privacy | DSR locate/export/erase across all contributors; residency evidence for every data store, backup, log sink, index and AI route |
| Accessibility | Automated axe on all routes × 4 combinations; manual screen-reader flows |
| Compatibility | Browser/device matrix; 360 px; font scaling |
| DR | Full restore drill; per-tenant PITR; OpenSearch rebuild; KMS key recovery; Keycloak restore |
| Deployment | Zero-downtime upgrade under load; rollback; air-gapped install and upgrade; two-cloud deploy of the same Helm chart |
| Usability | Moderated studies per persona |
| Regression | Full E2E suite of all modules on the release candidate, EN/AR × light/dark |

## 13. Definition of done
- [ ] Every SRS §9 NFR has a passing, in-window verification record linked from the release checklist
- [ ] SDC-01…22 final audit (§6.2) complete, with evidence
- [ ] Zero open critical/high security findings. Pen-test re-test letter attached.
- [ ] DR drill and per-tenant PITR records within the last 90 days
- [ ] Air-gapped bundle installs and upgrades cleanly. SBOMs and signatures published.
- [ ] DSR tooling shipped (screen + API + contributors in every personal-data module)
- [ ] SLOs, alerts, dashboards and runbooks live. On-call rota and escalation documented.
- [ ] Release notes (EN/AR) and the go/no-go checklist signed by the product owner, security lead and operations lead
