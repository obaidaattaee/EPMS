# 13 — Implementation Roadmap

Status: **plan**, 4 Dec 2026. How the real EPMS gets built, module by module. The technical baseline is in [12-system-architecture.md](12-system-architecture.md). Each module below will get its own implementation prompt in [`/prompts`](../prompts). Those prompts are **not written yet**; §4 defines what each one must contain.

## 1. Approach
- **Build order follows dependencies.** The kernel comes first, then the document lifecycle (the product's spine), then everything that hangs off a published document.
- **Each module is shippable vertically.** Its backend, API, React screens, EN/AR strings, tests and seed data are finished together, behind a feature flag, before the next module starts depending on it.
- **The mockup is the UI spec.** Every module ports its mockup pages to React with the same layout and behaviour, now wired to the real API.
- **Size** is relative (S < M < L < XL), not calendar time. Turn it into dates once team size is known.

## 2. Phases and milestones

| Phase | Modules | Milestone at the end (demoable) |
|---|---|---|
| **A. Foundation** | M00 Kernel & shell · M01 Identity & access · M02 Organization & configuration | A user logs in via SSO or local + MFA into a seeded tenant, sees a role-filtered shell in EN/AR, and an admin manages org units, document types and metadata. Every action appears in the audit table. |
| **B. Document lifecycle** | M03 Library & search · M04 Authoring · M05 Versions · M06 Bilingual · M07 Notifications · M08 Workflow · M09 Publishing | A policy is drafted in the editor, translated, routed through a multi-step approval with SLA reminders, and published to a dynamic audience. It is searchable in EN/AR. |
| **C. Engagement** | M10 Attestation & campaigns · M11 Training & quizzes · M12 Employee portal · M13 Review & lifecycle | An employee lands on My Tasks, reads with read-proof, passes a quiz and acknowledges. Managers chase their team. Owners get review reminders and record outcomes. |
| **D. Compliance** | M14 Exceptions · M15 Frameworks & mapping · M16 Violations · M17 Reporting · M18 Audit & evidence | A compliance officer imports a framework, maps clauses, sees coverage, manages exceptions and cases, and exports a signed evidence pack. |
| **E. Platform & reach** | M19 Operator console & subscriptions · M20 Integrations & public API · M21 Mobile apps | The vendor onboards a new tenant end-to-end. SCIM/HR sync, Teams/Slack and webhooks work. iOS/Android apps are in TestFlight / internal track. |
| **F. Intelligence** | M22 AI assistant | Grounded Q&A with citations, AI drafting and translation as suggestions, all logged, all off by default. |
| **G. Release readiness** | M23 Hardening & go-live | Load, security, accessibility, DR and on-prem install tests pass against the NFRs. Ready for the first production tenant. |

## 3. Module roadmap

### Dependency map
```
M00 ─► M01 ─► M02 ─┬─► M03 ─► M04 ─► M05 ─► M06 ─┐
                   │                              ├─► M08 ─► M09 ─┬─► M10 ─► M11
                   └─► M07 ───────────────────────┘               ├─► M12 (needs M10)
                                                                  ├─► M13
                                                                  ├─► M14 ─┐
                                                                  ├─► M15 ─┤
                                                                  ├─► M16 ─┼─► M17 ─► M18
                                                                  │        │
M19 (needs M01, M02)   M20 (needs M01, M02, M07, M09)   M21 (needs M12, M08)   M22 (needs M03, M04, M06, M15)
M23 runs across everything and closes last
```

---

### Phase A — Foundation

#### M00 · Kernel, platform skeleton and app shell — **XL**
| | |
|---|---|
| **SRS** | ARC-01..03, AUD-01..02 (writer + hash chain), NFR-SEC-03/04, NFR-OBS-01, NFR-MNT-01, UI-04..06, LOC-06 (UI i18n), API-01, API-04, API-05 |
| **Depends on** | — |
| **Mockup** | `js/shell.js` (sidebar, header, toggles), `design-kit.html`, `css/app.css` tokens |
| **Backend** | Monorepo + solution, Host with api/worker roles, all kernel services (§3.2 of doc 12) incl. **`IImportPipeline`** (generic import), RLS middleware, outbox + dispatcher, Hangfire, file pipeline (S3 + ClamAV), OpenSearch bootstrap, problem-details errors, rate limiting, OpenAPI + Scalar, architecture tests |
| **Frontend** | `apps/web` scaffold, `packages/ui` (design-kit components ported to shadcn/ui), `packages/i18n`, `packages/api-client` (Orval), app shell (sidebar groups by permission, header, language EN/ع, theme), the four screen states, error boundary |
| **Platform** | Docker Compose full stack, CI pipeline (build, test, Semgrep, Trivy, oasdiff), Helm chart skeleton, OpenTelemetry → Grafana stack, seed tenant from `mock.js` |
| **Done when** | `docker compose up` boots everything offline. A hello-world module passes all SDC checks. The shell renders in EN/LTR and AR/RTL, light and dark. CI is green. |
| **Prompt** | `prompts/M00-kernel-and-shell.md` |

#### M01 · Identity and access (core) — **L**
| | |
|---|---|
| **SRS** | IAM-01, IAM-02, IAM-04, IAM-05, IAM-07, TEN-03; §10 permission matrix; minimal TEN-01 (tenant created via seed/CLI) |
| **Depends on** | M00 |
| **Mockup** | `index.html` (login / persona), `users` (+ effective permissions), `roles` (dynamic + SoD policy), `user-import`, `security`, `profile` |
| **Backend** | Keycloak realm + Organizations config as code, BFF login/session, `/me` endpoint, users, **dynamic permission catalogue** (roles = editable bundles; SRS §10 roles are templates; multi-role users; SoD tenant policy), **user import from Excel/CSV** (`IImporter`), permission catalogue, ABAC scopes (org/location/classification/audience), session timeout / concurrency / IP allow-list, SoD primitives |
| **Frontend** | Login handoff, users list/detail, role editor (permission matrix), security settings, profile (language, notification prefs placeholder) |
| **Done when** | Each of the 11 user classes logs in and sees exactly the menu and actions in SRS §10. Denied paths return 403 and are tested. |
| **Prompt** | `prompts/M01-identity-and-access.md` |

#### M02 · Organization and configuration — **L**
| | |
|---|---|
| **SRS** | ADM-01, ADM-03..07, ADM-10, ADM-11, LIB-02/03 (code patterns), BR-15 |
| **Depends on** | M01 |
| **Mockup** | `org`, `doc-types`, `metadata`, `reminders`, `branding`, `config-history`, `import-center` |
| **Backend** | Org units / locations / job titles / groups (manual; HR sync arrives in M20), document types (ID pattern, template link, metadata schema, review default, retention), custom metadata fields (bilingual labels), taxonomy and classification labels, calendar (Gregorian/Hijri), working days, holidays, time zone, reminder/escalation/SLA defaults, branding, versioned config with compare + rollback |
| **Frontend** | All six screens, with a config diff viewer |
| **Done when** | An admin configures a new document type with custom metadata and a Hijri calendar without code, and can roll the change back. |
| **Prompt** | `prompts/M02-organization-and-configuration.md` |

### Phase B — Document lifecycle

#### M03 · Library and search — **L**
| | |
|---|---|
| **SRS** | LIB-01..10, BR-10, BR-11, BR-13, NFR-PER-02 |
| **Depends on** | M02 |
| **Mockup** | `library`, `search`, `document` (read view), `documents`, `import` |
| **Backend** | Document aggregate + hierarchy, metadata, auto IDs, typed relations, classification visibility, OpenSearch indexing (EN + AR analyzers, Tika + OCR for attachments), faceted search with permission filter, favourites / recent / saved searches, bulk import (spreadsheet + files, dry run, validation report) |
| **Frontend** | Library browse (category, department, framework), ⌘K + full search page with facets and snippets, document page shell, import wizard |
| **Done when** | Search across 10k seeded docs returns permitted results in under 2 s. Arabic queries match diacritic and alef/ya/ta-marbuta variants. Restricted docs never leak. |
| **Prompt** | `prompts/M03-library-and-search.md` |

#### M04 · Authoring and templates — **XL**
| | |
|---|---|
| **SRS** | AUT-01..09, ADM-03 (templates) |
| **Depends on** | M03 |
| **Mockup** | `new`, `editor` |
| **Backend** | Draft content model (Tiptap JSON + clause nodes with `stable_key`), templates with mandatory sections, auto-numbering, Word/PDF as authoritative source + preview, attachments (size limit), PDF/DOCX export with branding and watermark (Gotenberg, OpenXML), clone, Hocuspocus co-editing + autosave/recovery, comments + @mentions (track changes per D-2) |
| **Frontend** | New-document wizard, full editor (mixed RTL/LTR, tables, callouts, footnotes), comments panel, export dialog |
| **Done when** | Two authors co-edit a bilingual draft. A browser crash loses under 30 s of work. The PDF export renders Arabic correctly with branding and watermark. Clause keys survive edits. |
| **Prompt** | `prompts/M04-authoring-and-templates.md` |

#### M05 · Version control — **M**
| | |
|---|---|
| **SRS** | VER-01..06, VER-07 (manual summary; AI suggestion in M22), BR-03, BR-04 |
| **Depends on** | M04 |
| **Mockup** | `versions`, redline panel in `approval` |
| **Backend** | Major/minor versions, change class rules per type, immutable published versions (DB-enforced), content hash, compare (side-by-side + clause-level redline), restore as new draft, prior-version visibility rule |
| **Frontend** | Version history, compare view (either language), "What changed" summary |
| **Done when** | Any two versions compare correctly in EN and AR. A published version can't be modified, even by direct SQL as the app role. |
| **Prompt** | `prompts/M05-version-control.md` |

#### M06 · Bilingual content — **M**
| | |
|---|---|
| **SRS** | LOC-01..05, BR-19 |
| **Depends on** | M05 |
| **Mockup** | `translate`, language switch in `document` |
| **Backend** | Master + translation variants, clause alignment by `stable_key`, per-clause out-of-date flags, publish rule per type (all current vs master-only + banner), reader language fallback |
| **Frontend** | Side-by-side translation editor, out-of-date markers, "confirm unchanged" action, fallback notice |
| **Done when** | Editing one master clause flags exactly that clause in the translation, and publication follows the type's rule. |
| **Prompt** | `prompts/M06-bilingual-content.md` |

#### M07 · Notifications — **M**
| | |
|---|---|
| **SRS** | NTF-01 (email + in-app; Teams/Slack in M20, push in M21), NTF-02..06, ADM-08, NTF-07 (Could) |
| **Depends on** | M02 (can run in parallel with M03–M06) |
| **Mockup** | `notifications`, `templates` |
| **Backend** | Notification event catalogue, channel router, per-user language, bilingual MJML templates with placeholders + preview, immediate vs daily digest, mandatory categories, delivery/bounce tracking, deep-link builder |
| **Frontend** | Bell dropdown + notification centre, template editor (EN/AR tabs, live preview), user preferences |
| **Done when** | One event produces correctly localized emails and in-app items for mixed-language recipients, digests batch correctly, and no confidential content appears in email bodies. |
| **Prompt** | `prompts/M07-notifications.md` |

#### M08 · Workflow and approval — **XL**
| | |
|---|---|
| **SRS** | WF-01..12, IAM-08 (delegation), BR-02, BR-05, BR-17 |
| **Depends on** | M06, M07 |
| **Mockup** | `workflows`, `workflow` (designer), `approvals`, `approval` |
| **Backend** | Versioned workflow templates (in-flight instances keep their version), sequential/parallel (all, any, quorum)/conditional steps, assignee resolution (user, role, org-unit head, group), task actions, SLA + reminders + escalation chain, submit validation, SoD, approval record with version hash, fast-track, reassign/cancel, delegation |
| **Frontend** | Visual designer (React Flow), approvals inbox, approval screen (redline, change summary, one-click decision), progress tracker |
| **Done when** | A conditional 3-step workflow with a quorum step runs end-to-end, escalates on SLA breach in tenant time, and blocks the author from approving. |
| **Prompt** | `prompts/M08-workflow-and-approval.md` |

#### M09 · Publishing and distribution — **L**
| | |
|---|---|
| **SRS** | PUB-01..07, BR-01, BR-14, BR-24, NFR-PER-04 |
| **Depends on** | M08 |
| **Mockup** | `publish`, retire flow in `reviews`, external branding |
| **Backend** | Publish now / scheduled, audience rule engine (include/exclude, live count), dynamic audiences (re-evaluated on HR events), supersede previous version, silent minor publish, withdraw/retire with 10-min undo, external portal access, public URL / widget (Could), mass-action confirmation |
| **Frontend** | Publish wizard with audience builder and live count, retire dialog with undo toast, external portal theme |
| **Done when** | Publishing to 25k users completes its fan-out in under 5 minutes, and a new joiner matching the rule is added automatically. |
| **Prompt** | `prompts/M09-publishing-and-distribution.md` |

### Phase C — Engagement

#### M10 · Attestation and campaigns — **L**
| | |
|---|---|
| **SRS** | ATT-01..13, LOC-07, BR-06, BR-07, BR-18 |
| **Depends on** | M09 |
| **Mockup** | acknowledge panel in `document`, `acknowledgments`, `campaigns`, `campaign`, `team` |
| **Backend** | Attestation state machine (§6.4), frequency (once / per major / periodic), read-proof rules, decline with reason, reminders + escalation (BR-07), campaigns, joiner auto-assignment, re-attestation on major version, offline attestation with evidence, evidence export (PDF/CSV), optional HR disciplinary link |
| **Frontend** | Reading view with read-proof gating, acknowledge/decline, my acknowledgments, campaign builder + progress, manager team view with bulk remind |
| **Done when** | An acknowledgment stores user, version, language, time, IP, agent, statement and quiz result immutably, and the overdue chain escalates on the configured days. |
| **Prompt** | `prompts/M10-attestation-and-campaigns.md` |

#### M11 · Training and quizzes — **S**
| | |
|---|---|
| **SRS** | TRN-01..03, ATT-04, BR-21 |
| **Depends on** | M10 |
| **Mockup** | `quiz`, summary/FAQ tabs in `document` |
| **Backend** | Question bank per version (single, multi, true/false), randomization, pass mark, retry limit, summary / highlights / FAQ (bilingual), LMS link (LTI in M20) |
| **Frontend** | Quiz builder, quiz taking, summary and FAQ tabs |
| **Done when** | A failed quiz blocks acknowledgment, and a pass is valid only for that version. |
| **Prompt** | `prompts/M11-training-and-quizzes.md` |

#### M12 · Employee portal — **M**
| | |
|---|---|
| **SRS** | PRT-01..05, PRT-07, UI-02, NFR-USA-01 |
| **Depends on** | M10 (M11 nice to have) |
| **Mockup** | `tasks` (My Tasks home), `library` (applicable toggle), `document`, `acknowledgments` |
| **Backend** | Unified My Tasks feed (read, attest, review, approve, exceptions), "applicable to me" vs all, ask-the-owner Q&A, promote to FAQ, personal evidence download |
| **Frontend** | Task-first home, document page polish, ask-owner, fully responsive from 360 px |
| **Done when** | A new employee finishes an attestation in under 2 minutes in a usability check, on a 360 px screen, in both languages. |
| **Prompt** | `prompts/M12-employee-portal.md` |

#### M13 · Review and lifecycle — **M**
| | |
|---|---|
| **SRS** | REV-01..06, BR-08, BR-12, BR-13, NFR-RET-01 |
| **Depends on** | M09 |
| **Mockup** | `reviews`, `documents` (overdue view) |
| **Backend** | Review frequency + next date, reminders at 90/60/30 days + escalation, outcomes (no change, minor, major, retire) from the reminder link, ownership transfer on leaver/mover, retention archive/purge, legal hold |
| **Frontend** | Review calendar, overdue dashboard with bulk actions, record-outcome dialog |
| **Done when** | Review reminders fire on tenant-calendar dates, an owner leaving moves ownership within 5 working days, and legal hold blocks purge. |
| **Prompt** | `prompts/M13-review-and-lifecycle.md` |

### Phase D — Compliance

#### M14 · Exceptions and waivers — **M**
| | |
|---|---|
| **SRS** | EXC-01..07 (EXC-08 API in M20), BR-09, BR-22 |
| **Depends on** | M08, M09 |
| **Mockup** | `requests`, `exceptions`, `exception`, exception tasks in `approvals` |
| **Backend** | Exception state machine (§6.5), clause selection, risk matrix, routing by risk/type (reuses the M08 engine), max duration, expiry reminders + renewal, auto-close on retire, register reports |
| **Frontend** | Request form, register with filters, exception detail with timeline |
| **Done when** | A high-risk exception routes to the right approvers, can't be self-approved, and expires and flags automatically. |
| **Prompt** | `prompts/M14-exceptions-and-waivers.md` |

#### M15 · Frameworks and control mapping — **L**
| | |
|---|---|
| **SRS** | CMP-01..09 |
| **Depends on** | M09 |
| **Mockup** | `frameworks`, `framework`, `framework-import`, `coverage`, `control` |
| **Backend** | Tenant-owned frameworks / domains / controls (bilingual), import from spreadsheet / CSV / OSCAL with preview, internal control sets, activate/deactivate, clause↔control many-to-many with coverage level, cross-framework equivalence, version change log with impact, control evidence pack |
| **Frontend** | Framework editor, import wizard, mapping UI from both directions, coverage heatmap (ECharts), control page |
| **Done when** | An OSCAL import shows a valid preview, and coverage % and gaps match the mappings exactly. |
| **Prompt** | `prompts/M15-frameworks-and-mapping.md` |

#### M16 · Violation and concern reporting — **M**
| | |
|---|---|
| **SRS** | VIO-01..04 (VIO-05 in M20), BR-14 (BRD) |
| **Depends on** | M03 |
| **Mockup** | report form in `requests`, `report-followup` (anonymous), `cases`, `case` |
| **Backend** | Named + anonymous reports, case key (only its hash is stored), anonymous two-way messaging, case state machine, investigator-only visibility (separate permission scope), evidence files, outcome → trend data |
| **Frontend** | Report form, public anonymous follow-up page, case list and case workspace |
| **Done when** | An anonymous reporter can follow up with only the key, and no one outside the case team can see a case, including tenant admins. |
| **Prompt** | `prompts/M16-violation-reporting.md` |

#### M17 · Reporting and dashboards — **L**
| | |
|---|---|
| **SRS** | RPT-01..04 (RPT-05 feed in M20), RP-01..RP-10 (BRD) |
| **Depends on** | M10, M13, M14, M15, M16 |
| **Mockup** | `dashboard`, `analytics`, `reports` |
| **Backend** | Reporting read models (materialized views refreshed by events), scope-aware queries, the 10 standard dashboards, drill-down, exports (PDF/Excel/CSV), scheduled email delivery, saved custom reports |
| **Frontend** | Role-aware dashboard, analytics with drill-down, report builder, schedule dialog |
| **Done when** | Each RP-01..10 dashboard matches source data, and a manager only ever sees their own team. |
| **Prompt** | `prompts/M17-reporting-and-dashboards.md` |

#### M18 · Audit trail and evidence — **M**
| | |
|---|---|
| **SRS** | AUD-03..05, AUD-06 (SIEM shipping in M20), ATT-10, IAM-06 (time-boxed auditor access) |
| **Depends on** | M17 (and the M00 audit writer) |
| **Mockup** | `audit`, `evidence` |
| **Backend** | Audit search/export, chain verification endpoint, daily anchor to Object Lock, Auditor role scoping, elevated-access requests with expiry, evidence pack generator (versions, approvals, attestations, exceptions, mappings → signed PDF/ZIP) |
| **Frontend** | Audit log explorer, chain-verify badge, evidence pack builder |
| **Done when** | Tampering with any audit row is detected by verification, and an evidence pack for a period can be opened and verified offline. |
| **Prompt** | `prompts/M18-audit-and-evidence.md` |

### Phase E — Platform and reach

#### M19 · Operator console and subscriptions — **L**
| | |
|---|---|
| **SRS** | TEN-01..10, IAM-09 |
| **Depends on** | M01, M02 |
| **Mockup** | `operator/*` (tenants, tenant, tenant-new, plans, access, health), `subscription`, `onboarding` |
| **Backend** | Tenant lifecycle (create, suspend, reactivate, delete), immutable region, plans + feature flags + quotas (80/100% warnings, block creates only), onboarding wizard API, custom subdomain / own domain (cert-manager), operator access approvals (TEN-09), usage metering, full export + purge + deletion certificate, multi-tenant user switching |
| **Frontend** | `apps/operator` (separate login), tenant onboarding wizard, subscription page in tenant admin |
| **Done when** | A new tenant goes from operator creation to the first admin logged in with SSO in one guided flow, and operator access without an approval grant is refused and logged. |
| **Prompt** | `prompts/M19-operator-console-and-subscriptions.md` |

#### M20 · Integrations and public API — **XL**
| | |
|---|---|
| **SRS** | IAM-03, ADM-02, ADM-09, LIB-11, API-01..06, INT-01..11, NTF-01 (Teams/Slack), AUD-06, EXC-08, VIO-05, RPT-05, TRN-03 |
| **Depends on** | M01, M02, M07, M09 (plus the modules whose APIs are exposed) |
| **Mockup** | `integrations`, `hr-sync` |
| **Backend** | **Directory connectors** (`IDirectoryConnector`): LDAP/Active Directory (and Keycloak LDAP federation for login), Microsoft Entra ID (Graph/SCIM), Okta, Google Workspace, with scheduled sync and group→role rules. SCIM 2.0 (deprovision within 15 min), HR connectors (API / SCIM / SFTP-CSV) with JML events + sync log + overrides, API clients (OAuth2) + key rotation, webhook subscriptions + delivery log + replay, Teams and Slack apps (approve/attest via Adaptive Cards), SharePoint/Drive import, LTI 1.3, SIEM stream, ITSM push, BI data feed |
| **Frontend** | Integrations hub, HR sync log and overrides, API client and webhook management |
| **Done when** | An Entra ID SCIM test suite passes, a Teams user approves a task from chat, and a webhook delivery survives a 2-hour outage of the receiver. |
| **Prompt** | `prompts/M20-integrations-and-public-api.md` |

#### M21 · Mobile apps — **L**
| | |
|---|---|
| **SRS** | PRT-06, WF-10, NTF-05, COM-02, NFR-CMP-01 |
| **Depends on** | M12, M08 |
| **Mockup** | `mobile/index.html` |
| **Backend** | Mobile OIDC client, push token registry, FCM/APNs sender (IDs only), universal / app links |
| **Frontend** | Capacitor shell, mobile layouts for tasks, reading, attest, approve, search, assistant; biometric unlock; deep links from push and email |
| **Done when** | Both store builds pass review checklists, and an approver goes from a push notification to the decision screen in one tap. |
| **Prompt** | `prompts/M21-mobile-apps.md` |

### Phase F — Intelligence

#### M22 · AI policy assistant — **XL**
| | |
|---|---|
| **SRS** | AI-01..11, VER-07 (AI suggestion), NFR-PER-03, NFR-AI-01, BR-20 |
| **Depends on** | M03, M04, M06, M15 (and the D-5 model decision) |
| **Mockup** | `assistant`, AI panel in `editor`, `translate` (AI), `coverage` (AI suggestions), `ai-insights`, `ai-settings` |
| **Backend** | LiteLLM gateway per region, embeddings pipeline (bge-m3 / e5 via TEI) into per-tenant k-NN index, permission-filtered hybrid retrieval, grounded answers with clause citations + "no answer" path, drafting / rewrite / summary / what-changed / translation / quiz / mapping suggestions, AI labelling + acceptance, full interaction log, gap analytics, evaluation suite in CI |
| **Frontend** | Assistant drawer + full page with citations, editor AI actions as suggestions, AI insights, AI settings per feature |
| **Done when** | Citation correctness is at least 90% on the bilingual test set, red-team tests show zero cross-tenant or cross-permission leakage, and first token arrives in under 3 s. |
| **Prompt** | `prompts/M22-ai-assistant.md` |

### Phase G — Release readiness

#### M23 · Hardening and go-live — **L**
| | |
|---|---|
| **SRS** | All NFR-* (PER, SCA, AVL, REC, SEC, PRV, ACC, CMP, USA, OBS, POR) |
| **Depends on** | All modules |
| **Deliverables** | k6 load suite at BRD scale, OWASP ASVS L2 checklist + third-party pen test, WCAG audit in EN and AR, DR drill (RPO 4 h / RTO 8 h, per-tenant PITR), on-prem air-gapped install test, DSR tooling (PDPL/GDPR), SLO dashboards and alerts, runbooks, release notes process |
| **Done when** | Every NFR has a passing verification record. |
| **Prompt** | `prompts/M23-hardening-and-go-live.md` |

## 4. Module prompt format (for `/prompts`, to be written next)

Every file in `prompts/` will be self-contained enough for one engineer or one coding agent to build the module. All of them follow the same template:

| # | Section | Content |
|---|---|---|
| 1 | **Context** | One paragraph on the product. Links to doc 12 (baseline) and doc 11 (stack). Says "all SDC-xx constraints apply". |
| 2 | **Module goal** | What this module does and for whom, in plain words. |
| 3 | **Scope** | SRS IDs in scope, and **explicitly out of scope** (with the module that owns it). |
| 4 | **Dependencies** | Contracts and events it consumes from earlier modules. Contracts and events it must expose. |
| 5 | **Domain model** | Entities, fields, state machines, business rules (BR-xx) for this module, and the Postgres schema name. |
| 6 | **API** | Endpoint list (method, path, permission, request/response summary), events published and consumed. |
| 7 | **Screens** | Each screen: route, mockup file to port, layout notes, components, the four states, role variations, EN/AR notes. |
| 8 | **User stories** | `As a <role> I want <goal> so that <benefit>`, each with an ID (`<MOD>-US-nn`) and SRS trace. |
| 9 | **Acceptance criteria** | Given/When/Then per story, including **negative** (permission denied, SoD, validation) and RTL cases. |
| 10 | **Expected result** | What can be demoed when the module is finished: the end-state walkthrough, step by step. |
| 11 | **Seed data** | What to add to the seed tenant (from `mock.js`) so the demo works. |
| 12 | **Test plan** | Unit, integration, E2E and load tests required, with the specific cases. |
| 13 | **Definition of done** | The checklist from doc 12 §7 plus module-specific items. |

Planned files: `M00-kernel-and-shell.md` … `M23-hardening-and-go-live.md` (24 prompts, one per module above).
