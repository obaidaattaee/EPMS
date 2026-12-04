# 05 — Screen Inventory

Every screen lists its SRS IDs, its main elements and its states. Every list or page has **empty**, **loading** (skeleton), **error** (retry) and **success** (toast) states (UI-04). Each detail page also has a **not found** state.

## A. Public and login
| Screen | File | SRS | Elements |
|---|---|---|---|
| Login + persona picker | `index.html` | IAM-01/02 | Split screen: dark-teal brand panel with product highlights; SSO button, email + password, MFA code step; "Enter the demo as…" persona grid (11 cards); language toggle |
| Anonymous case follow-up | `report-followup.html` | VIO-02 | Case key input, case status, message thread with the investigator, reply box |
| Design kit | `design-kit.html` | — | Tokens, type, buttons, chips, inputs, table, KPI, charts, states, modal |

## B. Work
| Screen | File | SRS | Elements |
|---|---|---|---|
| **My Tasks** | `app/tasks.html` | PRT-01, UI-02 | Hero (greeting, Gregorian + Hijri date, 4 personal figures, completion ring); task table with type tabs (To read & attest / To approve / To review / Exceptions to decide) showing due date and overdue flag; active campaigns with progress rings; recent updates feed; "Ask the assistant" box with suggested questions. Content changes per role. |
| Approvals inbox | `app/approvals.html` | WF-03/04/07 | Sections: Documents / Exceptions. Table showing SLA countdown, step, change class, fast-track flag. KPI strip: pending, due today, overdue, average turnaround. |
| Approval task | `app/approval.html?id=` | WF-03..10, VER-03, BR-02 | Header with document, version, change class; tabs Change summary / Redline / Full text / Comments; workflow tracker; decision panel (Approve / Reject / Return / Request info, with a comment required for reject and return); SoD warning; delegate |
| My Team | `app/team.html` | ATT-11, RPT-03 | KPIs (team completion ring, overdue, due this week); member table with per-person progress bars; bulk remind modal; completion by document (stacked bars) |

## C. Knowledge
| Screen | File | SRS | Elements |
|---|---|---|---|
| Library | `app/library.html` | LIB-01/02/06/09, PRT-02/03 | Category tiles with counts (icon + count); "For me / All permitted" toggle; table (ID, title, type, owner, version, effective, classification, status, my attestation); filters (type, category, department, framework, classification, language); favourites star |
| Search | `app/search.html?q=` | LIB-05/06 | Query bar with an Arabic normalization hint; facet filters; result rows with highlighted snippets, type, status and clause hits; AI answer preview card at the top; empty "no results" state with suggestions |
| **Document** | `app/document.html?id=` | PRT-02/04, ATT-02..05, LOC-05, VER-06/07, TRN-02, BR-10 | Header (ID, title, status chip, classification, version, effective/next review, owner avatar); action bar by role; language switch with a fallback banner; tabs Content / Summary & FAQ / Versions / Related / Attachments; clause-numbered body; sticky **read-proof panel** (scroll progress, reading timer, attachments opened) → quiz modal → **Acknowledge** modal with the statement text; Decline modal (reason required); Ask owner modal; Request exception and Report concern links; Retired banner (cannot acknowledge) |
| AI Assistant | `app/assistant.html` + drawer | AI-02/03/08/10 | Chat with suggested questions; answer cards with citation chips (document · v · clause) and confidence; "No grounded answer" state with **Ask the policy owner**; history list; AI-generated label |

## D. Me
| Screen | File | SRS | Elements |
|---|---|---|---|
| My Acknowledgments | `app/acknowledgments.html` | PRT-07, ATT-02/10 | Ring (completed vs assigned); sections Pending / History; table (document, version, language, acknowledged at, quiz score); download personal evidence PDF |
| My Requests | `app/requests.html?section=exceptions\|reports` | EXC-01, VIO-01/02 | Exceptions table with status; **request exception modal** (document, clauses, justification, scope, likelihood × impact with live risk score, compensating controls, start date, duration up to 12 months); reports table; **report concern modal** (document, category, description, attachments, anonymous switch) → success state showing the **case key** |
| Notifications | `app/notifications.html?section=` | NTF-01..03 | Inbox (all / unread / mentions); preferences matrix (category × channel: email, in-app, Teams, push; immediate / digest; mandatory locked) |
| Profile | `app/profile.html` | IAM-08/09, LOC-05 | Profile card, preferred language, calendar display, delegation (delegate + date range), tenant switcher, active sessions |

## E. Authoring
| Screen | File | SRS | Elements |
|---|---|---|---|
| My Documents | `app/documents.html` | LIB-02/04, REV-01 | KPI strip by status; table with status, overdue-review flag, translation status, next review; row actions (edit, versions, translate, publish, clone) |
| New document wizard | `app/new.html` | AUT-03/09, LIB-03, UC-03 | Stepper: 1 Type (cards per type with template preview) → 2 Metadata (bilingual title, category, owner, department, classification, frameworks, review frequency, generated ID preview) → 3 Content source (blank template / upload Word-PDF / clone / framework template / AI draft) |
| **Editor** | `app/editor.html?id=` | AUT-01..08, AI-04/10, LOC-01, CMP-04, WF-05 | Toolbar (headings, lists, table, image, callout, footnote, track changes); auto-numbered clauses with stable IDs; comment bubbles and @mentions; AI suggestion block (violet "AI suggestion" label, Accept / Reject); autosave indicator ("Saved 12 s ago"); right panel tabs Outline / Mapping / Comments / Attachments; **Submit modal** (change summary, change class major/minor, validation checklist that blocks on missing items) |
| Translation | `app/translate.html?id=` | LOC-02/03/04, BR-19, AI-05 | Two columns EN ⇄ AR aligned by clause ID; out-of-date clause flags; "Confirm unchanged" and "AI translate" (suggestion) per clause; translation progress bar; mark current (blocked until all flags are cleared) |
| Versions & compare | `app/versions.html?id=` | VER-02..07 | Timeline of versions with author, change class and summary; compare selector (A vs B); side-by-side or redline view; "What changed" summary; restore as draft |
| Quiz builder | `app/quiz.html?id=` | TRN-01, ATT-04, AI-06 | Settings (pass mark, retries, randomize); question list (single/multiple/true-false); AI "generate questions" suggestions |

## F. Publishing
| Screen | File | SRS | Elements |
|---|---|---|---|
| **Publish wizard** | `app/publish.html?id=` | PUB-01..04, ATT-01/03/09, BR-14/24, LOC-04 | Stepper: 1 Timing (now / scheduled date, silent minor) → 2 **Audience builder** (include/exclude rules by org unit, role, title, location, group, employment type; **live audience count** with a breakdown donut) → 3 Attestation (required, due days, frequency, read-proof options, quiz) → 4 Review & confirm (summary, translations check, confirmation for more than 500 users) → success |
| Campaigns | `app/campaigns.html` | ATT-07 | KPIs; table (name, documents, audience, due, progress bar, status); new campaign modal |
| Campaign detail | `app/campaign.html?id=` | ATT-07/10/11 | Progress ring; **funnel** (Assigned → Opened → Read → Acknowledged); completion by department (stacked bars); daily completion line; non-completers table; remind/escalate; export evidence |
| Reviews | `app/reviews.html` | REV-01..04, PUB-05 | **Calendar heatmap** of the next 12 months; KPIs (due in 30/60/90 days, overdue); table by owner/department; review outcome modal (No change / Minor / Major / Retire); retire modal → **undo toast for 10 minutes** |
| Bulk import | `app/import.html` | LIB-08/11 | Stepper: upload spreadsheet + files (or SharePoint/Drive connector) → dry-run validation report (rows ok/warn/error) → import → result |

## G. Compliance
| Screen | File | SRS | Elements |
|---|---|---|---|
| **Executive dashboard** | `app/dashboard.html` | RPT-01 (RP-01), RPT-03 | Hero with a **compliance index gauge**; KPI row (documents published, attestation rate, overdue reviews, open exceptions, framework coverage, avg approval days) with sparklines; primary chart: attestation trend vs target (12 months); documents-by-status donut; attestation by department (stacked bars); **framework readiness cards** (rings); approval pipeline funnel; exceptions risk bubble; live activity feed; top overdue table. Role scope: manager = team, author = own docs. |
| Analytics | `app/analytics.html?section=` | RP-02..RP-10 | Section menu: Reviews · Attestation · Approvals · Exceptions · Coverage · Inventory · Violations · Activity. Each has KPIs plus 2–4 charts (heatmaps, radar, polar, leaderboards) and a drill-down table, with export and schedule. |
| Exceptions register | `app/exceptions.html` | EXC-03..07 | KPIs; **5×5 risk matrix** with counts; table (ID, document/clause, requester, risk chip, expiry countdown, status, expired flag) |
| Exception detail | `app/exception.html?id=` | EXC-01..05, BR-09 | Summary, risk matrix position, compensating controls, approval tracker, expiry timeline, actions (renew, close, revoke) |
| Frameworks | `app/frameworks.html` | CMP-01..03 | Framework readiness cards (ring, % mapped, controls, active switch); add framework modal; import button |
| Framework detail | `app/framework.html?id=` | CMP-01/06/07 | Domain tree with per-domain coverage bars; controls table (code, title, mapped documents, coverage chip); version change log section |
| Framework import | `app/framework-import.html` | CMP-02/07 | Stepper: upload CSV/XLSX/OSCAL → field mapping → validation preview (errors) → impact/change log → save |
| Coverage & mapping | `app/coverage.html?section=` | CMP-04..06, AI-07 | Sections: Heatmap (domain × framework), Gaps (controls without documents, documents without mapping), Cross-framework mapping table, AI suggestions (confidence bars, accept/reject) |
| Control evidence | `app/control.html?id=` | CMP-09 | Control text in both languages; mapped documents with approval date, review date and attestation rate; download pack |
| Evidence packs | `app/evidence.html` | AUD-05, ATT-10, UC-12 | Builder (scope: documents / framework / campaign; period; contents checklist) → generating (pending state) → history table with signed PDF/ZIP downloads |
| Audit log | `app/audit.html` | AUD-01..04 | **Hash-chain integrity badge**; activity heatmap (hour × weekday); filters (actor, action, object, date); table with before/after diff drawer; export CSV/PDF |
| Reports | `app/reports.html` | RPT-02/04/05 | Saved reports table; builder modal (source, fields, filters, group by, chart type) with preview; schedules |
| AI insights | `app/ai-insights.html` | AI-08/11 | KPIs (questions, answered %, gauge, low confidence); questions-per-week line; top topics; unanswered questions table → "Create FAQ" / "Notify owner" |

## H. Cases (restricted)
| Screen | File | SRS | Elements |
|---|---|---|---|
| Cases | `app/cases.html` | VIO-03/04 | KPIs; status donut; table (key, category, document, anonymous flag, investigator, age, status) |
| Case detail | `app/case.html?id=` | VIO-02..05 | Status stepper; details; evidence list; private notes; anonymous message thread; outcome form; push to ITSM |

## I. Document setup (Policy Admin)
| Screen | File | SRS | Elements |
|---|---|---|---|
| Document types | `app/doc-types.html` | ADM-03, LOC-04, ATT-13 | Table (type, ID pattern, template, workflow, review frequency, retention); edit modal |
| Metadata & taxonomy | `app/metadata.html?section=` | ADM-04/05 | Sections: Custom fields / Categories / Tags / Classifications |
| Workflows | `app/workflows.html` | WF-01/11 | Table (name, applies to, steps, version, in-flight count) |
| **Workflow designer** | `app/workflow.html?id=` | WF-01/02/04/08 | Visual canvas of steps (sequential, parallel all/any/quorum, conditional branch); step inspector (assignee type, SLA, escalation); version badge |
| Reminders & calendar | `app/reminders.html` | ADM-07/11, BR-07/08/17 | Rule cards for attestation, review, workflow and exception reminders; working days; holidays; time zone; Gregorian/Hijri |
| Notification templates | `app/templates.html` | ADM-08, NTF-02/04 | Table of events; editor modal with EN/AR tabs, placeholders, live preview |

## J. Organization (Tenant Admin)
| Screen | File | SRS | Elements |
|---|---|---|---|
| Onboarding wizard | `app/onboarding.html` | TEN-06 | 6 steps: admin → languages → branding → SSO → org import → frameworks. Checklist progress ring. |
| Org structure | `app/org.html?section=` | ADM-01 | Sections: Units (tree + table) / Locations / Job titles / Groups |
| Users | `app/users.html` | IAM-03/04, ADM-02 | KPIs; table (avatar, name, unit, roles, source SSO/SCIM/local, status, last active); edit modal |
| Roles & permissions | `app/roles.html` | IAM-04/06 | Role list + permission matrix with switches; custom role clone; time-boxed elevated access |
| Security & SSO | `app/security.html?section=` | IAM-01/02/07, TEN-09 | Sections: Identity providers / Password & MFA / Sessions & IP / Operator access requests |
| HR sync | `app/hr-sync.html` | ADM-02, IAM-03 | Last-sync card; joiners/movers/leavers bar chart; sync log table with errors; manual override |
| Branding | `app/branding.html` | ADM-06 | Logo, colours, Latin/Arabic fonts, watermark text, live preview |
| Integrations & API | `app/integrations.html?section=` | ADM-09, INT-* | Sections: Connected apps (cards) / API clients (masked secret, last 4) / Webhooks (deliveries chart, replay) |
| AI settings | `app/ai-settings.html` | AI-01/09 | Feature switches, region notice, retention, usage meter |
| Config history | `app/config-history.html` | ADM-10 | Timeline of configuration versions; compare drawer; roll back |
| Subscription & usage | `app/subscription.html` | TEN-04/05/10 | Plan card; quota bars (users, storage, AI tokens) with 80/100% warnings; usage trend |

## K. Operator console
| Screen | File | SRS | Elements |
|---|---|---|---|
| Tenants | `operator/tenants.html` | TEN-01/10 | KPIs (tenants, users, MRR-free usage, health); tenants by region/edition; table (tenant, region, edition, plan, users, storage, status) |
| New tenant | `operator/tenant-new.html` | TEN-01/02/06/07 | Stepper: organization → region (immutable warning) → edition & plan → subdomain → first admin → confirm |
| Tenant detail | `operator/tenant.html?id=` | TEN-04/05/08/10 | Usage charts; quotas; feature flags; status actions (suspend/reactivate); terminate → export → deletion certificate |
| Plans | `operator/plans.html` | TEN-04 | Plan cards and feature matrix |
| Platform health | `operator/health.html` | NFR-AVL/OBS | Uptime bars per service (90 days); latency p95 line; error rate; incidents feed |
| Access requests | `operator/access.html` | TEN-09 | Requests table (tenant, reason, window, tenant approval status) |

## L. Mobile (phone frames)
| Screen | File | SRS | Elements |
|---|---|---|---|
| Gallery | `mobile/index.html` | PRT-06, WF-10, NTF-05 | 5 phones: Tasks · Read & attest · One-tap approval with redline · Assistant · Push notification / lock screen |

## M. Key ASCII layouts

**My Tasks**
```
┌─ HERO (dark teal band) ──────────────────────────────────────────────┐
│ Good morning, Sara 👋   Wed 3 Dec 2026 · 12 Jumada II 1448     ( 78% )│
│ [ 4 to attest ] [ 1 overdue ] [ 2 campaigns ] [ 12 done this year ] ring│
└──────────────────────────────────────────────────────────────────────┘
┌─ My tasks ─────────────── tabs: Attest | Approve | Review | Exceptions ┐ ┌─ Campaigns ─┐
│ POL-HR-0003 Code of Conduct      Attest   due in 3d          [Open]   │ │ (ring) 64%  │
│ POL-IT-0012 Acceptable Use  🚩   Attest   overdue 2d         [Open]   │ │ (ring) 30%  │
└──────────────────────────────────────────────────────────────────────┘ └─────────────┘
┌─ Recent updates (feed) ──────────────┐ ┌─ Ask the assistant ✨ ─────────────────┐
└──────────────────────────────────────┘ └──────────────────────────────────────┘
```

**Executive dashboard**
```
┌─ HERO: Compliance index (gauge 82) · period filter · export ─────────────────┐
├ KPI ┬ KPI ┬ KPI ┬ KPI ┬ KPI ┬ KPI ┤  (sparklines, ▲/▼ vs last period)
┌─ Attestation trend vs target (12 mo, primary) ───────────┐ ┌─ Docs by status ─┐
└───────────────────────────────────────────────────────────┘ └── donut ─────────┘
┌─ Attestation by department (stacked) ─┐ ┌─ Framework readiness (rings) ───────┐
┌─ Approval pipeline (funnel) ┐ ┌─ Exceptions risk (bubble) ┐ ┌─ Live activity ──┐
┌─ Top overdue items (table) ─────────────────────────────────────────────────┐
```

**Document page**
```
┌ POL-IT-0012 · Acceptable Use Policy  [Published] [Internal]  v3.1  EN|ع ┐
│ Owner (avatar) · Effective 01 Oct 2026 · Next review 01 Oct 2027        │
│ [Acknowledge] [Ask owner] [Request exception] [Report]   (by role)       │
├ tabs: Content | Summary & FAQ | Versions | Related | Attachments ───────┤
│ 1. Purpose …                                     ┌ Read-proof ────────┐ │
│ 2. Scope …                                       │ ▓▓▓▓▓░░ 70% read   │ │
│ 3. Statements 3.1 … 3.2 …                        │ ⏱ 2:10 / 3:00      │ │
│                                                  │ 📎 1/2 opened      │ │
│                                                  │ [Acknowledge] (off)│ │
└──────────────────────────────────────────────────┴────────────────────┘
```

## N. Traceability (module → screens)
| Module | Screens |
|---|---|
| TEN | operator/*, subscription, onboarding |
| IAM | index, users, roles, security, profile |
| ADM | org, doc-types, metadata, reminders, templates, branding, integrations, config-history, hr-sync |
| LIB | library, search, document, import |
| AUT | new, editor |
| LOC | translate, document (language switch), header toggle |
| VER | versions, approval (redline) |
| WF | approvals, approval, workflows, workflow |
| PUB | publish, reviews (retire), external branding |
| ATT | document, acknowledgments, campaigns, campaign, team |
| REV | reviews, documents |
| EXC | requests, exceptions, exception, approvals |
| CMP | frameworks, framework, framework-import, coverage, control |
| VIO | requests (report), report-followup, cases, case |
| TRN | quiz, document (summary/FAQ) |
| AI | assistant, editor (AI), translate, coverage (AI), ai-insights, ai-settings |
| NTF | notifications, templates |
| RPT | dashboard, analytics, reports |
| AUD | audit, evidence |
| PRT | tasks, library, document, acknowledgments, mobile |
