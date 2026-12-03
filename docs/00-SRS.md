# Enterprise Policy Management System — Software Requirements Specification

Dec 3, 2026 · @Obaida Attaee

Version 1.0 (draft). Derived from BRD v1.0 (30 Nov 2026) and the market and competitor analysis. Product model: multi-tenant SaaS with a single-tenant / on-premises edition. Technology-neutral.

## 1. Introduction

### 1.1 Purpose

This SRS defines the complete functional and non-functional requirements of the Enterprise Policy Management System (EPMS). It is the binding reference for design, development, testing and acceptance. Every requirement is uniquely identified, testable and traceable to the BRD.

### 1.2 Product scope

EPMS is a multi-tenant SaaS platform that lets organizations author, approve, publish, communicate, attest, review, map and retire policies, standards, procedures and guidelines in Arabic and English. It also covers exceptions, violation reporting, regulatory framework mapping, an AI policy assistant, dashboards and immutable audit evidence. The same codebase is deliverable as a single-tenant cloud or on-premises edition.

**Out of scope:** full ERM/GRC risk registers, LMS course authoring, business-process execution, contract lifecycle management, physical archiving. These are integrated, not replicated.

### 1.3 Definitions and acronyms

| Term | Definition |
| --- | --- |
| Platform | The EPMS service operated by the vendor across all tenants |
| Tenant | One customer organization with isolated data, configuration and users |
| Platform Operator | Vendor staff who manage tenants and plans |
| Document | Any governed item: Policy, Standard, Procedure, Guideline or Form |
| Version | An immutable snapshot of a document's content and metadata |
| Master / Translation | The authoritative language version of a document and its linked translated versions |
| Attestation | A user's recorded acknowledgment of a specific document version |
| Campaign | A grouped attestation request for a set of documents and an audience |
| Exception | Time-bound approved deviation from a document requirement |
| Framework / Control | An external or internal requirement set (e.g. NCA ECC) and its individual requirements |
| Grounded answer | An AI answer generated only from published content the user may access, with citations |
| SoD | Segregation of duties |
| RBAC / ABAC | Role-based / attribute-based access control |
| DSR | Data subject request under PDPL or GDPR |

### 1.4 References

- BRD: Enterprise Policy Management System, v1.0, 30 Nov 2026
- Market and Competitor Analysis for EPMS, 3 Dec 2026
- ISO/IEC/IEEE 29148:2018 Requirements engineering
- NCA Essential Cybersecurity Controls (ECC-2:2024); Saudi PDPL and implementing regulations; CST Cloud Computing Services Provisioning Regulations
- WCAG 2.1; OWASP ASVS 4.0 / Top 10

### 1.5 Conventions

- **IDs:** `<MODULE>-<NN>` for functional requirements (e.g. `ATT-07`), `NFR-<CAT>-<NN>` for non-functional, `BR-<NN>` for business rules, `UC-<NN>` for use cases.
- **Priority:** Must (required for acceptance), Should (expected; deviation needs sponsor approval), Could (desirable). There is no phasing in this document: the whole specification describes the target system.
- **Keywords:** "shall" = mandatory; "should" = recommended; "may" = optional.
- **Configurable** means changeable by a Tenant Administrator through the UI without code or redeployment.

## 2. Overall description

### 2.1 Product perspective

EPMS is a new, self-contained, web-based product. It depends on an external identity provider for authentication, an HR system for organization data, and email and collaboration tools for notifications. It exposes a public REST API and webhooks so customers can connect GRC, ITSM, LMS and BI tools.

### 2.2 Tenancy and deployment model

| Edition | Hosting | Isolation | Typical buyer |
| --- | --- | --- | --- |
| Shared SaaS | Vendor cloud, selectable region (KSA region mandatory option) | Logical: tenant ID on every record, enforced at data-access layer, per-tenant encryption keys | Private enterprise, mid-market |
| Dedicated SaaS | Vendor cloud, dedicated database and compute | Physical database separation | Banks, large enterprises |
| On-premises | Customer data centre, optionally air-gapped | Customer-owned | Government, critical infrastructure |

All editions share one codebase and the same feature set. Features that need internet (cloud AI, Teams/Slack) shall degrade gracefully when unavailable on-premises.

### 2.3 User classes

| User class | Description | Frequency | Key needs |
| --- | --- | --- | --- |
| Platform Operator | Vendor staff managing tenants and catalogue | Daily | Tenant lifecycle, plans, health |
| Tenant Administrator (System Admin) | Customer IT admin | Weekly | SSO, roles, integrations, branding |
| Policy Administrator | Runs the policy program | Daily | Templates, workflows, publishing, campaigns |
| Compliance Officer | Monitors compliance and frameworks | Daily | Dashboards, mapping, exceptions, evidence |
| Policy Owner / Author | Department head or delegate | Monthly | Authoring, reviews, approvals tracking |
| Reviewer / Approver | Legal, SMEs, executives | Weekly, mobile | Fast decision with clear change view |
| Line Manager | Manages a team | Monthly | Team attestation status, reminders |
| Employee | Any staff member | Occasional | Find, read, acknowledge, ask |
| Internal / External Auditor | Assurance | Occasional, read-only | Evidence by policy, control and period |
| Investigator | Handles violation cases | As needed | Restricted case management |
| External User | Vendor or contractor | Occasional | Assigned policies only |

### 2.4 Operating environment

- Browser-based UI: latest two versions of Chrome, Edge, Safari, Firefox; responsive from 360 px.
- Native mobile apps for iOS and Android for employees and approvers.
- Server side: containerized services deployable on any major cloud or Kubernetes on-premises.

### 2.5 Design and implementation constraints

- C-01 Full Arabic and English support with RTL mirroring, in UI and in content.
- C-02 Data residency per tenant region; KSA tenants' data, backups, logs and AI processing stay in-Kingdom.
- C-03 Compliance with Saudi PDPL, NCA ECC and CST cloud regulations for KSA deployments; GDPR for EU tenants.
- C-04 No tenant data shall be used to train shared AI models.
- C-05 Technology-neutral: this SRS prescribes behaviour, not frameworks or languages.

### 2.6 Assumptions and dependencies

- A-01 Tenants use a SAML 2.0 or OIDC identity provider; local accounts are available for small tenants and external users.
- A-02 An HR source (API, SCIM or scheduled file) supplies org units, job titles, managers, locations and status.
- A-03 Existing documents arrive as Word or PDF for migration.
- A-04 Tenant management mandates attestation for designated documents.
- A-05 Email delivery and Teams/Slack apps are approved by tenant IT.

## 3. System context and architecture

### 3.1 Context diagram

EPMS sits between people, the tenant's identity and HR systems, and collaboration and assurance tools.

```mermaid
flowchart LR
    subgraph People
        EMP[Employees and Managers]
        AUTH[Owners, Reviewers, Approvers]
        ADM[Policy and Tenant Admins]
        CMP[Compliance and Auditors]
        EXT[External Users]
        OPS[Platform Operator]
    end
    EPMS((EPMS Platform))
    EMP --> EPMS
    AUTH --> EPMS
    ADM --> EPMS
    CMP --> EPMS
    EXT --> EPMS
    OPS --> EPMS
    IDP[Identity Provider SAML/OIDC/SCIM] <--> EPMS
    HR[HR System] --> EPMS
    EPMS --> MAIL[Email]
    EPMS <--> CHAT[Teams / Slack]
    EPMS --> PUSH[Mobile Push]
    DMS[SharePoint / Google Drive] --> EPMS
    EPMS <--> ESIGN[E-signature]
    EPMS <--> LMS[LMS]
    EPMS <--> ITSM[ITSM / GRC]
    EPMS --> SIEM[SIEM]
    EPMS --> BI[BI Tools]
    EPMS <--> AIM[AI Model in-region]
```

### 3.2 Logical module view

The platform is organized into four layers; every module is tenant-aware and every action passes through access control and audit.

```mermaid
flowchart TB
    subgraph Channels
        WEB[Web App] --- MOB[Mobile Apps] --- BOT[Teams/Slack Bots] --- API[Public API and Webhooks]
    end
    subgraph Experience
        PRT[Employee Portal] --- WS[Authoring Workspace] --- CON[Compliance Console] --- ADMC[Admin Console] --- OPC[Operator Console]
    end
    subgraph Core[Core Domain Modules]
        LIB[Library] --- AUT[Authoring] --- LOC[Bilingual] --- VER[Versions]
        WF[Workflow] --- PUB[Publishing] --- ATT[Attestation] --- REV[Review]
        EXC[Exceptions] --- CMPM[Frameworks] --- VIO[Violations] --- TRN[Training]
        AI[AI Assistant] --- RPT[Reporting]
    end
    subgraph Platform[Platform Services]
        TEN[Tenancy] --- IAM[Identity and Access] --- NTF[Notifications] --- SRCH[Search Index]
        FILE[File Store and Scan] --- AUD[Audit Log] --- JOB[Scheduler and Jobs] --- INT[Integration Hub]
    end
    Channels --> Experience --> Core --> Platform
```

- ARC-01 Every request is resolved to a tenant before any business logic runs.
- ARC-02 Reminders, escalations, review dates and expiries run on a scheduler that is idempotent and tenant time-zone aware.
- ARC-03 Search indexes and AI retrieval indexes are partitioned per tenant and filtered by the requesting user's permissions at query time.

## 4. Functional requirements

Requirements are grouped by module. "Source" traces each to the BRD (BR, module ID) or to the competitor analysis (CA-Dn).

### 4.1 Tenancy and subscription (TEN)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| TEN-01 | The Platform Operator shall create, suspend, reactivate and delete tenants, recording name, legal entity, region, edition, plan, primary contact and default language. | Must | CA |
| TEN-02 | The system shall assign each tenant to exactly one data region at creation; the region shall be immutable except through an operator-run migration with audit record. | Must | NFR-07 |
| TEN-03 | The system shall isolate all tenant data so that no query, file, search index, cache, export or AI context can return another tenant's data. | Must | CA |
| TEN-04 | The system shall support subscription plans defining feature flags (e.g. AI, exceptions, violations, external portal), user limits and storage quotas. | Must | CA |
| TEN-05 | The system shall warn the tenant admin at 80% and 100% of any quota and shall block only new creations, never read or attestation, when exceeded. | Should | CA |
| TEN-06 | The system shall provide tenant onboarding: create first admin, choose languages, upload branding, connect SSO, import org data, add the tenant's own frameworks. | Must | §20 |
| TEN-07 | The system shall support a custom subdomain per tenant and optionally a customer-owned domain with managed TLS certificate. | Should | CA |
| TEN-08 | On tenant termination the system shall provide a full export (documents, versions, attestations, audit log) and then purge data after a configurable retention window, issuing a deletion certificate. | Must | NFR-07 |
| TEN-09 | Platform Operator access to tenant data shall require the tenant admin's time-boxed approval and shall be fully logged and visible to the tenant. | Must | AUD |
| TEN-10 | The system shall record per-tenant usage metrics (active users, documents, storage, AI tokens) for billing and capacity. | Should | CA |

### 4.2 Identity and access management (IAM)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| IAM-01 | The system shall support SSO per tenant via SAML 2.0 and OpenID Connect, with multiple IdPs per tenant. | Must | UAM-01 |
| IAM-02 | The system shall support local accounts with password policy, MFA (TOTP and email OTP) and lockout, for tenants without SSO and for external users. | Must | UAM-01 |
| IAM-03 | The system shall provision and deprovision users through SCIM 2.0 and through HR sync; a deprovisioned user shall lose access within 15 minutes. | Must | UAM-03 |
| IAM-04 | The system shall enforce RBAC with predefined roles (section 10) and tenant-defined custom roles composed from granular permissions. | Must | UAM-02 |
| IAM-05 | The system shall restrict access by attributes: org unit, location, classification level and explicit audience assignment. | Must | UAM-04, BR-11 |
| IAM-06 | The system shall support time-boxed elevated access (e.g. auditor) requiring approval, with automatic expiry. | Should | UAM-05 |
| IAM-07 | The system shall support configurable session timeout, concurrent session limits and IP allow-listing per tenant. | Must | NFR-06 |
| IAM-08 | The system shall support delegation: a user may delegate review and approval tasks to another eligible user for a date range. | Should | WF-04 |
| IAM-09 | A user may belong to multiple tenants (e.g. consultants) and shall switch tenant without re-authenticating to the platform, but each tenant's access rules apply independently. | Could | CA |

### 4.3 Organization and administration (ADM)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| ADM-01 | The system shall maintain a hierarchy of org units, locations, job titles and employee groups, editable manually and synchronized from HR. | Must | ADM-01 |
| ADM-02 | HR sync shall process joiner, mover and leaver events, show a sync log with errors, and allow manual override of individual records. | Must | INT-02 |
| ADM-03 | Admins shall configure document types, each with ID pattern, template, metadata schema, workflow template, review frequency default and retention period. | Must | ADM-02 |
| ADM-04 | Admins shall define custom metadata fields (text, number, date, single and multi-select, user, org unit) with required flag and bilingual labels. | Must | ADM-02 |
| ADM-05 | Admins shall manage taxonomy: categories, tags, and classification labels (default Public, Internal, Confidential, Restricted). | Must | LIB-06, ADM-06 |
| ADM-06 | Admins shall configure branding: logo, colours, fonts for Latin and Arabic, export header/footer and watermark text. | Should | ADM-05 |
| ADM-07 | Admins shall configure reminders, escalation chains, SLAs, working days, public holidays and time zone, without code. | Must | ADM-03 |
| ADM-08 | Admins shall manage bilingual notification templates with placeholders and preview. | Must | ADM-04 |
| ADM-09 | Admins shall manage integrations, API clients (OAuth 2.0 client credentials), webhooks and keys, with rotation and revocation. | Must | ADM-07 |
| ADM-10 | All configuration changes shall be versioned and auditable, with the ability to compare and roll back configuration. | Should | AUD-01 |
| ADM-11 | Admins shall configure the calendar display: Gregorian, Hijri (Umm al-Qura) or both. | Must | §11.2 |

### 4.4 Document library (LIB)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| LIB-01 | The system shall store Policies, Standards, Procedures, Guidelines and Forms in one repository per tenant, with parent-child hierarchy (Policy > Standard > Procedure > Guideline). | Must | LIB-01, BR-01 |
| LIB-02 | Each document shall carry mandatory metadata: ID, bilingual title, type, category, owner, department, version, status, effective date, next review date, classification, audience, languages, related frameworks. | Must | LIB-02 |
| LIB-03 | The system shall auto-generate unique, never-reused IDs from the document type's pattern (e.g. `POL-IT-0012`). | Must | LIB-03 |
| LIB-04 | Document statuses shall be: Draft, In Review, Approved, Published, Under Revision, Retired, Archived. A version replaced by a newer published version is Superseded (see 6.3). "Overdue" is a derived flag, not a status. | Must | LIB-04 |
| LIB-05 | The system shall provide full-text search across title, body, attachments (Word, PDF incl. OCR) and metadata, in Arabic and English, with Arabic normalization (diacritics, alef/ya/ta-marbuta variants), stemming and relevance snippets. | Must | LIB-05, US-11 |
| LIB-06 | Search shall filter by type, category, department, status, framework, control, owner, language, classification and date ranges, and shall return only documents the user may see. | Must | LIB-05 |
| LIB-07 | Users shall link documents with typed relations: supports, supersedes, references, implements. | Should | LIB-07 |
| LIB-08 | Admins shall bulk import documents with metadata from a spreadsheet template plus files, with validation report and dry-run mode. | Must | LIB-08 |
| LIB-09 | Users shall have favourites, recently viewed and saved searches. | Could | LIB-09 |
| LIB-10 | Classification shall control visibility at document level; Restricted documents are visible only to explicitly assigned users or groups. | Must | LIB-10, RL-11 |
| LIB-11 | The system shall import documents from SharePoint and Google Drive via connector, preserving source metadata. | Should | INT-05 |

### 4.5 Authoring and templates (AUT)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| AUT-01 | The system shall provide a rich-text editor with headings, numbered clauses, tables, images, links, callouts and footnotes, supporting mixed RTL/LTR text. | Must | AUT-01 |
| AUT-02 | Authors may upload Word or PDF as the authoritative source; the system shall render an in-browser preview and extract text for search. | Must | AUT-02 |
| AUT-03 | Admins shall define templates per document type with mandatory sections (Purpose, Scope, Roles, Statements, Compliance, Exceptions, Related documents, Revision history) and guidance text. | Must | AUT-03 |
| AUT-04 | The system shall number sections and clauses automatically and keep stable clause identifiers across versions for mapping and citation. | Must | AUT-04 |
| AUT-05 | Co-authors shall edit with inline comments, @mentions and suggestion (track-changes) mode. | Should | AUT-05 |
| AUT-06 | Authors shall attach appendices (forms, diagrams, checklists) up to a configurable size per file (default 50 MB). | Must | AUT-06 |
| AUT-07 | The system shall export documents to PDF and Word with branding, ID, version, status, effective date and watermark ("Draft", "Controlled copy", "Uncontrolled when printed"). | Must | AUT-07 |
| AUT-08 | The editor shall autosave every 30 seconds and recover unsaved drafts after a crash or disconnect. | Must | AUT-08, NFR-14 |
| AUT-09 | Authors shall create a document from an existing one (clone) or from a framework-mapped template in the catalogue. | Should | CA-D2 |

### 4.6 Bilingual content (LOC)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| LOC-01 | Each document shall have one master language and zero or more translation versions linked to the same master version. | Must | AUT-10, CA-D1 |
| LOC-02 | The editor shall offer a side-by-side view of master and translation, aligned by clause ID. | Must | CA-D1 |
| LOC-03 | When a master changes, linked translations shall be flagged "Out of date" per changed clause until updated or confirmed. | Must | CA-D1 |
| LOC-04 | Publication rules shall be configurable per document type: publish only when all required translations are current, or allow master-only publication with a banner. | Must | CA-D1 |
| LOC-05 | Users shall view the document in their preferred language, falling back to the master with a notice. | Must | BR-12 |
| LOC-06 | The UI shall be fully localized in Arabic and English with RTL mirroring of layout, icons, charts and tables; additional UI languages shall be addable via resource files. | Must | NFR-09 |
| LOC-07 | Attestation shall record the language version the user read. | Must | ATT-02 |

### 4.7 Version control (VER)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| VER-01 | The system shall support major and minor versions; document-type rules define which change class requires full approval and re-attestation. | Must | VER-01, RL-03 |
| VER-02 | Each version shall store author, timestamps, status, mandatory change summary, change class and approval record; published versions are immutable. | Must | VER-02 |
| VER-03 | Users shall compare any two versions side by side and as redline, in either language. | Must | VER-03 |
| VER-04 | Only one version per document and language may be Published; publishing a new version supersedes the previous automatically. | Must | VER-04, RL-04 |
| VER-05 | Authors shall restore a prior version as a new draft. | Should | VER-05 |
| VER-06 | Employees shall view prior versions only when the document type permits. | Could | VER-06 |
| VER-07 | The system shall show a plain-language "What changed" summary for each version, authored or AI-suggested and approved. | Should | CA-D4 |

### 4.8 Workflow and approval (WF)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| WF-01 | Admins shall design workflows visually per document type and risk level with sequential, parallel (all/any/quorum) and conditional steps (by metadata, change class, classification). | Must | WF-01, US-12 |
| WF-02 | Step assignees may be named users, roles, org-unit heads (resolved from hierarchy) or groups. | Must | WF-01 |
| WF-03 | Task actions shall be Approve, Reject, Return for changes, and Request information; Reject and Return require a comment. | Must | WF-02 |
| WF-04 | Each step shall have an SLA; the system shall remind 3 days before and on the due date and escalate per configured chain when overdue (default 2 days). | Must | WF-03, §7.2 |
| WF-05 | Submission shall be blocked until mandatory metadata, change summary and change class are complete. | Must | US-02, RL-01 |
| WF-06 | Each approval shall record user, role, timestamp, version hash, decision and comment; e-signature integration may be enabled as an optional extra (nice to have, not required). | Must | WF-05 |
| WF-07 | A visual tracker shall show current step, pending assignees, completed steps and history. | Must | WF-06 |
| WF-08 | A fast-track path for urgent or regulatory changes shall require justification and executive approval and be flagged in reports. | Should | WF-07 |
| WF-09 | The system shall prevent the author of a version, and anyone who edited it, from approving it. | Must | WF-08, RL-02 |
| WF-10 | Approvers shall act from mobile with change summary, redline and one-tap decision, and from email/Teams deep links. | Must | WF-09 |
| WF-11 | Changes to a workflow template shall apply to new submissions only; in-flight instances continue on their original template version. | Must | US-12 |
| WF-12 | Admins shall reassign or cancel in-flight tasks with a mandatory reason. | Should | WF-04 |

### 4.9 Publishing and distribution (PUB)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| PUB-01 | Policy Admins shall publish approved versions immediately or on a scheduled effective date. | Must | PUB-01 |
| PUB-02 | An audience builder shall target by org unit, role, job title, location, group, employment type, individuals, or all, with include/exclude rules, and display the resulting audience count before publishing. | Must | PUB-02, US-04 |
| PUB-03 | Audiences shall be dynamic: joiners and movers matching the rules are added automatically. | Must | ATT-06 |
| PUB-04 | Publishing shall notify the audience by configured channels; minor versions may publish silently if configured. | Must | PUB-04 |
| PUB-05 | Policy Admins shall withdraw or retire a document with reason and effective date; retiring requires confirmation and offers undo for 10 minutes. | Must | PUB-05, §18.3 |
| PUB-06 | An external portal shall expose assigned documents to external users (vendors, contractors) with separate branding. | Should | PUB-06 |
| PUB-07 | Documents approved for public release shall be available at a public URL or embeddable widget, without authentication. | Could | PUB-07 |

### 4.10 Attestation and acknowledgment (ATT)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| ATT-01 | Documents may require attestation with due date and frequency: once, on each major version, or periodic (e.g. annually). | Must | ATT-01 |
| ATT-02 | Acknowledgment shall record user, document version, language, timestamp, IP, device/user agent, attestation statement text and quiz result. | Must | ATT-02 |
| ATT-03 | Admins may configure read-proof conditions before the Acknowledge button enables: scroll to end, minimum reading time, opening each attachment. | Must | CA-D5 |
| ATT-04 | Admins may attach a quiz with pass mark and retry limit; acknowledgment is accepted only after passing. | Must | ATT-03 |
| ATT-05 | Users may decline to attest with a mandatory reason, which notifies the owner and compliance. | Should | CA |
| ATT-06 | Reminders shall follow BR-07; escalation shall go to line manager then department head. | Must | ATT-04 |
| ATT-07 | Campaigns shall group multiple documents for an audience with one due date and progress tracking (e.g. annual code of conduct). | Must | ATT-05 |
| ATT-08 | New joiners shall be assigned applicable documents automatically, with a configurable onboarding due date (default 14 days). | Must | ATT-06 |
| ATT-09 | Publishing a major version shall create new attestation requests for the audience. | Must | ATT-07 |
| ATT-10 | Evidence shall be exportable by document, version, campaign, org unit or user in PDF and CSV. | Must | ATT-08 |
| ATT-11 | Managers shall view team status and send reminders in bulk. | Must | US-06 |
| ATT-12 | Admins may record offline attestation (e.g. signed paper) with uploaded evidence, flagged as offline. | Should | CA |
| ATT-13 | Tenant admins may optionally enable an HR disciplinary link: when an attestation passes a configurable overdue threshold or is declined, the system sends a case to HR (notification, webhook or HR-system integration). Disabled by default; configurable per document type. | Should | BRD Q8 |

### 4.11 Review and lifecycle (REV)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| REV-01 | Each document shall have a review frequency (e.g. 12, 24, 36 months) defaulted from its type; next review date is computed from the effective date. | Must | REV-01 |
| REV-02 | The system shall remind owners at 90, 60 and 30 days before and on the review date, and escalate per BR-08. | Must | REV-02 |
| REV-03 | Owners shall record the outcome: No change (resets review date), Minor update, Major revision, or Retire; outcomes are recordable from the reminder link. | Must | REV-03, US-07 |
| REV-04 | A review calendar and overdue dashboard shall show items by department and owner with bulk actions. | Must | REV-04 |
| REV-05 | Retention rules per document type shall archive and later purge versions; legal hold shall suspend purging. | Must | REV-05, NFR-16 |
| REV-06 | When an owner leaves or moves (HR event), ownership shall transfer to the department head per BR-12 and both parties are notified. | Must | REV-06 |

### 4.12 Exceptions and waivers (EXC)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| EXC-01 | Users shall request an exception selecting document and clause(s), with justification, scope (users, systems, units), risk rating (likelihood × impact), compensating controls, start date and requested duration. | Must | EXC-01 |
| EXC-02 | Approval routing shall be configurable by risk rating and document type. | Must | EXC-02 |
| EXC-03 | Exception statuses: Draft, Pending, Approved, Rejected, Expired, Closed, Revoked. | Must | EXC-03 |
| EXC-04 | Expiry date is mandatory; maximum duration is configurable (default 12 months) per BR-09. | Must | EXC-04 |
| EXC-05 | The system shall remind 30 days before expiry and offer a renewal that re-runs approval. | Must | EXC-05 |
| EXC-06 | Expired exceptions shall be flagged and listed in the register until closed. | Must | §7.4 |
| EXC-07 | Reports shall show exceptions by document, department, risk and age. | Must | EXC-06 |
| EXC-08 | Exceptions may be raised from external tools (ITSM, vulnerability management) via API. | Should | INT-09 |

### 4.13 Frameworks and control mapping (CMP)

Frameworks belong to each tenant. Every customer acquires the regulations and standards that apply to it (e.g. NCA ECC, SAMA CSF, PDPL, ISO 27001) and adds them to the system itself. The platform provides the framework structure, editor and import tools, not regulatory content.

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| CMP-01 | Tenant admins shall create frameworks with name, version, issuing authority, domains and controls, and requirement text in Arabic, English or both. | Must | CMP-01 |
| CMP-02 | Tenant admins shall import frameworks from a spreadsheet template, CSV or OSCAL file, with validation report and preview before saving. | Must | CA-D2 |
| CMP-03 | Tenant admins shall create internal control sets and activate or deactivate any framework without losing its mappings. | Must | CMP-02 |
| CMP-04 | Users shall map documents and individual clauses to one or many controls (many-to-many) with optional coverage level (full, partial). | Must | CMP-03 |
| CMP-05 | A cross-framework mapping table shall let one control satisfy equivalent controls in other frameworks. | Should | CA |
| CMP-06 | A coverage view shall show per framework: % controls mapped, controls with no document, documents with no mapping, and heatmap by domain. | Must | CMP-04, US-09 |
| CMP-07 | When a tenant imports a new version of an existing framework, the system shall show a change log of added, changed and removed controls and the documents impacted. | Should | CMP-05 |
| CMP-08 | Documents may reference risk-register entries in external GRC tools by ID or link. | Could | CMP-06 |
| CMP-09 | A control-level evidence pack shall list, for each control, mapped documents, their approval, review date and attestation rate. | Must | CA-D6 |

### 4.14 Violation and concern reporting (VIO)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| VIO-01 | Users and, if enabled, anonymous reporters shall report suspected violations linked to a document. | Must | VIO-01, BR-14 |
| VIO-02 | Anonymous reporters shall receive a case key to follow up and exchange messages without revealing identity. | Must | VIO-01 |
| VIO-03 | Cases shall have status (New, Triage, Investigating, Closed-Substantiated, Closed-Unsubstantiated), assigned investigator, notes and evidence, visible only to the case team. | Must | VIO-02 |
| VIO-04 | Case outcomes linked to documents shall feed trend reports. | Must | VIO-03 |
| VIO-05 | Cases may be pushed to an ITSM or case-management tool via integration. | Could | INT-09 |

### 4.15 Training and awareness (TRN)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| TRN-01 | Authors shall build quizzes (single, multiple choice, true/false) per document version, with question bank and randomization. | Must | TRN-01 |
| TRN-02 | Each document may carry a summary, one-page highlights and FAQs in both languages. | Must | TRN-03 |
| TRN-03 | Documents may link to external LMS courses (LTI 1.3 or URL); completion may be received via API and recorded. | Should | TRN-02 |

### 4.16 AI policy assistant (AI)

The AI scope will be refined in a dedicated design step when the project reaches it. The requirements below are the baseline to keep the architecture ready.

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| AI-01 | AI features shall be enabled per tenant and per feature by the tenant admin and governed by plan. | Must | AUT-09 |
| AI-02 | Employees shall ask questions in Arabic or English and receive answers grounded only in published documents they may access, with citations to document, version and clause. | Must | CA-D4 |
| AI-03 | When no grounded answer exists, the assistant shall say so and offer "Ask the policy owner" (PRT-04). | Must | CA-D4 |
| AI-04 | Authors shall request AI drafting from a template and prompt, rewrite to plain language, shorten, and check against mapped controls; output is inserted as a suggestion requiring human acceptance. | Must | AUT-09 |
| AI-05 | The system shall generate draft summaries, "What changed" notes and translations; each requires human approval before publication. | Must | CA-D1 |
| AI-06 | The system shall generate draft quiz questions from a version for author review. | Should | CA-D5 |
| AI-07 | The system shall suggest control mappings for clauses, shown with confidence, for user confirmation. | Should | CA |
| AI-08 | Every AI interaction shall be logged (user, prompt, sources retrieved, output, model, timestamp) and retained per tenant policy; employees' Q&A logs are visible to compliance in aggregate. | Must | AUD-01 |
| AI-09 | AI processing shall run in the tenant's data region; for on-premises the model shall be deployable locally. No tenant data shall train shared models. | Must | C-02, C-04 |
| AI-10 | AI-generated content shall be visibly labelled until a human accepts it. | Must | CA |
| AI-11 | Admins shall view unanswered and low-confidence questions to identify policy gaps. | Should | RP-10 |

### 4.17 Notifications (NTF)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| NTF-01 | The system shall send notifications for the events in BRD §14 via email, in-app, Microsoft Teams, Slack and mobile push. | Must | §14 |
| NTF-02 | Templates shall be bilingual; each recipient receives their preferred language. | Must | ADM-04 |
| NTF-03 | Users may choose immediate or daily digest per notification category, except mandatory items. | Must | §14 |
| NTF-04 | Emails shall carry no Confidential or Restricted content, only titles permitted for the recipient and deep links. | Must | §14 |
| NTF-05 | Deep links shall open the exact screen after authentication on web or mobile. | Must | §14 |
| NTF-06 | The system shall track delivery status and bounces and surface failures to admins. | Should | CA |
| NTF-07 | SMS or WhatsApp nudges may be configured for users without corporate email. | Could | CA |

### 4.18 Reporting and dashboards (RPT)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| RPT-01 | The system shall provide the dashboards RP-01 to RP-10 of the BRD (executive, review, attestation, approval performance, exceptions, control coverage, inventory, evidence pack, violation trends, user activity). | Must | §13 |
| RPT-02 | All reports shall filter, drill down, export (PDF, Excel, CSV) and schedule email delivery. | Must | §13 |
| RPT-03 | Dashboards shall respect the viewer's data scope (e.g. managers see their team only). | Must | BR-11 |
| RPT-04 | Users with permission shall build saved custom reports from available fields. | Should | CA |
| RPT-05 | Data shall be available to BI tools through an export API or scheduled data feed. | Should | INT-10 |

### 4.19 Audit trail (AUD)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| AUD-01 | The system shall log every create, read of Confidential/Restricted content, edit, approve, publish, attest, export, permission and configuration event with actor, timestamp, IP, object and before/after values. | Must | AUD-01 |
| AUD-02 | Logs shall be append-only and tamper-evident (hash chaining) and retained at least 7 years (configurable). | Must | NFR-12 |
| AUD-03 | Authorized users shall search and export logs in CSV and PDF. | Must | AUD-02 |
| AUD-04 | A read-only Auditor role shall see scoped content, records and logs; all auditor access is logged. | Must | AUD-03 |
| AUD-05 | An evidence pack generator shall bundle, for selected documents and period, versions, approvals, attestations, exceptions and mappings into a signed PDF/ZIP. | Must | AUD-04, US-10 |
| AUD-06 | Logs shall stream to the tenant's SIEM via syslog or webhook. | Should | NFR-15 |

### 4.20 Employee portal (PRT)

| ID | Requirement | Priority | Source |
| --- | --- | --- | --- |
| PRT-01 | The home page shall show My Tasks (to read, attest, review, approve) with due dates, recent updates, search and the AI assistant. | Must | PRT-01 |
| PRT-02 | Users shall browse by category, department and framework; each document page shows summary, owner, version, effective date, attachments, related documents and Acknowledge button. | Must | PRT-02 |
| PRT-03 | By default users see documents applicable to them, with a toggle to browse all permitted documents. | Must | PRT-03 |
| PRT-04 | Users shall ask the owner a question from the document page; answered questions may be promoted to the FAQ. | Should | PRT-04 |
| PRT-05 | The web experience shall be responsive from 360 px. | Must | PRT-05 |
| PRT-06 | Native iOS and Android apps shall support tasks, reading, attestation, approvals, search, assistant and push. | Must | PRT-06 |
| PRT-07 | My Acknowledgments shall list history and pending items and allow download of personal evidence. | Must | §18.1 |

## 5. Use case model

### 5.1 Use case overview

```mermaid
flowchart LR
    OP([Platform Operator])
    TA([Tenant Admin])
    PA([Policy Admin])
    OW([Owner / Author])
    RA([Reviewer / Approver])
    EM([Employee])
    LM([Line Manager])
    CO([Compliance Officer])
    AU([Auditor])
    IN([Investigator])
    UC01[UC-01 Onboard and configure tenant]
    UC02[UC-02 Import documents]
    UC03[UC-03 Create and submit document]
    UC04[UC-04 Review and approve]
    UC05[UC-05 Manage translations and versions]
    UC06[UC-06 Publish and attest]
    UC07[UC-07 Periodic review]
    UC08[UC-08 Request and approve exception]
    UC09[UC-09 Map documents to frameworks]
    UC10[UC-10 Search and ask the assistant]
    UC11[UC-11 Monitor and escalate]
    UC12[UC-12 Export evidence pack]
    UC13[UC-13 Report and investigate violation]
    OP --> UC01
    TA --> UC01
    PA --> UC02
    OW --> UC03
    OW --> UC05
    RA --> UC04
    PA --> UC06
    EM --> UC06
    OW --> UC07
    EM --> UC08
    CO --> UC08
    CO --> UC09
    EM --> UC10
    LM --> UC11
    CO --> UC11
    AU --> UC12
    EM --> UC13
    IN --> UC13
```

### 5.2 Detailed use cases

**UC-03 Create and submit document**

| Field | Detail |
| --- | --- |
| Actor | Owner / Author |
| Preconditions | User has author permission for the department; document type exists |
| Trigger | Author selects New document, or Revise on a published document |
| Main flow | 1. Select type; system loads template and metadata schema. 2. Enter metadata; system generates ID. 3. Write content (or upload Word/PDF); autosave runs. 4. Optionally use AI drafting; suggestions inserted as tracked changes. 5. Map clauses to controls. 6. Click Submit, enter change summary and change class. 7. System validates (BR-01, WF-05), selects workflow by rules and assigns step 1. |
| Alternate flows | 6a. Validation fails: system lists missing items and blocks submit. 1a. Revise: system creates a new draft version from the published one, status Under Revision. |
| Postconditions | Version status In Review; tasks created; audit entries written |
| Requirements | AUT-01..09, LIB-02..03, WF-01, WF-05, AI-04 |

**UC-04 Review and approve**

| Field | Detail |
| --- | --- |
| Actor | Reviewer / Approver |
| Preconditions | Task assigned; user is not author or editor of the version (BR-02) |
| Trigger | Notification, My Tasks, Teams/Slack, or mobile push |
| Main flow | 1. Open task; see change summary, redline vs current published version, comments. 2. Add comments. 3. Approve. 4. System records decision, timestamp, version hash; advances workflow. 5. On final approval status becomes Approved; author and Policy Admin notified. |
| Alternate flows | 3a. Reject or Return: comment required; draft returns to author; workflow restarts per configuration (BR-05). 3b. Request information: task paused, author notified. 3c. Delegate: task moves to delegate, logged. |
| Postconditions | Decision immutable in audit log |
| Requirements | WF-03..10, VER-03, IAM-08 |

**UC-06 Publish and attest**

```mermaid
sequenceDiagram
    actor PA as Policy Admin
    participant S as EPMS
    participant HR as HR / Org data
    actor E as Employee
    actor M as Line Manager
    PA->>S: Choose approved version, effective date, audience, attestation settings
    S->>HR: Resolve audience rules
    S-->>PA: Show audience count and confirm (BR-24)
    PA->>S: Publish
    S->>S: Supersede previous version, create attestation tasks
    S->>E: Notify (email, in-app, Teams, push)
    E->>S: Open document, meet read-proof conditions, pass quiz
    E->>S: Acknowledge
    S->>S: Record user, version, language, time, IP, device
    S->>E: Reminder if not done (BR-07)
    S->>M: Escalate at 7 days overdue
```

| Field | Detail |
| --- | --- |
| Actors | Policy Admin, Employee, Line Manager |
| Preconditions | Version Approved; audience defined if attestation required (BR-14); translations current if rule requires (LOC-04) |
| Postconditions | Version Published; attestation records and evidence available |
| Alternate flows | Scheduled publish: system publishes at effective date. Employee declines: reason captured, owner notified (ATT-05). |
| Requirements | PUB-01..05, ATT-01..12, NTF-01..05 |

**UC-08 Request and approve exception**

| Field | Detail |
| --- | --- |
| Actors | Requester (any employee), Owner, Compliance Officer, Approver |
| Main flow | 1. Requester selects document and clauses, fills justification, scope, risk, compensating controls, duration. 2. System routes by risk rating. 3. Approvers decide. 4. If approved, exception is registered with expiry. 5. Reminder 30 days before expiry; renewal re-runs approval. |
| Alternate flows | Rejected: requester notified with reason. Expired without renewal: status Expired, flagged in register. |
| Business rules | BR-09, BR-22 |
| Requirements | EXC-01..08 |

**UC-10 Search and ask the assistant**

| Field | Detail |
| --- | --- |
| Actor | Any authenticated user |
| Main flow | 1. User types a query or question in Arabic or English. 2. System searches only permitted, published content. 3. Search returns ranked results with snippets; the assistant returns a grounded answer with citations. 4. User opens a cited clause. |
| Alternate flows | No grounded answer: assistant says so and offers Ask the owner. AI disabled for tenant: only search shown. |
| Requirements | LIB-05..06, AI-02..03, AI-08, PRT-04 |

**UC-12 Export evidence pack**

| Field | Detail |
| --- | --- |
| Actor | Auditor or Compliance Officer |
| Main flow | 1. Choose documents or a framework control set and a date range. 2. System compiles versions, approvals, attestation statistics and records, exceptions and mappings. 3. System produces a signed PDF and ZIP with CSVs; the export is logged. |
| Requirements | AUD-04..05, CMP-09, ATT-10 |

### 5.3 Other use cases (summary)

| ID | Use case | Actor | Key requirements |
| --- | --- | --- | --- |
| UC-01 | Onboard tenant, connect SSO and HR, add frameworks, configure types and workflows | Platform Operator, Tenant Admin | TEN-01..07, IAM-01..03, ADM-01..11, CMP-02 |
| UC-02 | Bulk import existing documents with metadata | Policy Admin | LIB-08, LIB-11 |
| UC-05 | Create and maintain translations; compare and restore versions | Owner / Author | LOC-01..07, VER-01..07 |
| UC-07 | Receive review reminders and record outcome | Owner | REV-01..06 |
| UC-09 | Activate frameworks, map clauses, view coverage and gaps | Compliance Officer | CMP-01..09, AI-07 |
| UC-11 | Monitor dashboards, drill into overdue items, send reminders and escalations | Compliance Officer, Line Manager | RPT-01..03, ATT-11 |
| UC-13 | Report a violation (optionally anonymous) and investigate the case | Employee, Investigator | VIO-01..05 |

## 6. Data model

### 6.1 Entity relationship diagram

Every tenant-owned entity carries `tenant_id`; it is omitted below for readability. Frameworks and controls are tenant-owned and added by each customer.

```mermaid
erDiagram
    TENANT ||--o{ USER : has
    TENANT ||--o{ ORG_UNIT : has
    TENANT ||--o{ DOCUMENT_TYPE : configures
    TENANT ||--o{ TENANT_FRAMEWORK : activates
    ORG_UNIT ||--o{ ORG_UNIT : parent_of
    ORG_UNIT ||--o{ USER : contains
    USER }o--o{ ROLE : holds
    DOCUMENT_TYPE ||--o{ DOCUMENT : classifies
    DOCUMENT_TYPE }o--|| WORKFLOW_TEMPLATE : uses
    DOCUMENT ||--o{ DOCUMENT_VERSION : has
    DOCUMENT ||--o{ DOCUMENT_RELATION : links
    DOCUMENT }o--|| USER : owned_by
    DOCUMENT_VERSION ||--o{ LANGUAGE_VARIANT : has
    LANGUAGE_VARIANT ||--o{ CLAUSE : contains
    DOCUMENT_VERSION ||--o{ ATTACHMENT : has
    DOCUMENT_VERSION ||--o{ WORKFLOW_INSTANCE : routed_by
    WORKFLOW_TEMPLATE ||--o{ WORKFLOW_STEP : defines
    WORKFLOW_INSTANCE ||--o{ WORKFLOW_TASK : creates
    WORKFLOW_TASK }o--|| USER : assigned_to
    DOCUMENT_VERSION ||--o{ PUBLICATION : published_as
    PUBLICATION ||--|| AUDIENCE_RULE : targets
    CAMPAIGN }o--o{ DOCUMENT_VERSION : includes
    CAMPAIGN ||--o{ ATTESTATION : generates
    PUBLICATION ||--o{ ATTESTATION : generates
    ATTESTATION }o--|| USER : by
    DOCUMENT_VERSION ||--o| QUIZ : has
    ATTESTATION ||--o{ QUIZ_ATTEMPT : records
    DOCUMENT ||--o{ EXCEPTION : waived_by
    EXCEPTION }o--|| USER : requested_by
    TENANT_FRAMEWORK ||--o{ CONTROL : contains
    CLAUSE }o--o{ CONTROL : mapped_to
    DOCUMENT ||--o{ VIOLATION_CASE : concerns
    DOCUMENT ||--o{ REVIEW_CYCLE : reviewed_in
    USER ||--o{ AI_INTERACTION : asks
    USER ||--o{ NOTIFICATION : receives
    TENANT ||--o{ AUDIT_EVENT : logs
```

### 6.2 Data dictionary (key entities)

| Entity | Key attributes | Notes |
| --- | --- | --- |
| Tenant | id, name, legal\_entity, region, edition, plan, status, default\_language, calendar, time\_zone, kms\_key\_ref | Region immutable (BR-23) |
| User | id, employee\_no, name\_ar, name\_en, email, org\_unit\_id, manager\_id, job\_title, location, employment\_type, status, preferred\_language, auth\_source | Synced from HR/SCIM |
| Document | id, code (e.g. POL-IT-0012), type\_id, category, owner\_id, department\_id, classification, master\_language, review\_frequency\_months, next\_review\_date, attestation\_required, status, current\_published\_version\_id | Code never reused (BR-15) |
| Document Version | id, document\_id, number (major.minor), change\_class, change\_summary, status, author\_id, editors\[\], created\_at, approved\_at, effective\_date, content\_hash | Immutable once Published |
| Language Variant | id, version\_id, language, is\_master, body, source\_file\_id, translation\_status | Out-of-date flag per clause |
| Clause | id, variant\_id, stable\_key, number, text | stable\_key persists across versions |
| Workflow Task | id, instance\_id, step\_id, assignee\_id, delegated\_from, status, due\_at, decision, comment, decided\_at, version\_hash | Immutable after decision |
| Publication | id, version\_id, effective\_at, audience\_rule\_id, attestation\_due\_days, frequency, read\_proof\_settings | Dynamic audience |
| Attestation | id, user\_id, version\_id, language, campaign\_id, status, assigned\_at, due\_at, acknowledged\_at, ip, user\_agent, statement\_text, quiz\_score, offline\_evidence\_id | Immutable after completion; retained 7+ years |
| Exception | id, document\_id, clauses\[\], requester\_id, justification, scope, likelihood, impact, risk\_rating, compensating\_controls, start\_date, expiry\_date, status, approvers\[\] | Max 12 months |
| Framework / Control | framework\_id, version, authority, control\_code, domain, title\_ar, title\_en, text\_ar, text\_en | Added by the tenant |
| Mapping | clause\_id or document\_id, control\_id, coverage (full/partial), mapped\_by, mapped\_at, ai\_suggested | Many-to-many |
| Violation Case | id, document\_id, reporter\_id (nullable), anonymous\_key\_hash, description, status, investigator\_id, outcome | Restricted access |
| AI Interaction | id, user\_id, feature, prompt, retrieved\_sources\[\], output, model, tokens, created\_at, accepted\_by | Retention per tenant |
| Audit Event | id, actor\_id, action, object\_type, object\_id, before, after, ip, at, prev\_hash, hash | Append-only, hash-chained |

### 6.3 State machine: document version

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> InReview: Submit (validated)
    InReview --> Draft: Return or Reject
    InReview --> Approved: Final approval
    Approved --> Published: Publish or effective date reached
    Approved --> Draft: Withdrawn before publish
    Published --> UnderRevision: New draft started
    UnderRevision --> Published: New version published (this one superseded)
    Published --> Superseded: Newer version published
    Published --> Retired: Retire
    Retired --> Archived: Retention period reached
    Superseded --> Archived: Retention period reached
    Archived --> [*]: Purge (unless legal hold)
```

### 6.4 State machine: attestation

```mermaid
stateDiagram-v2
    [*] --> Assigned
    Assigned --> InProgress: Opened
    InProgress --> Completed: Read-proof met, quiz passed, acknowledged
    InProgress --> Declined: Declined with reason
    Assigned --> Overdue: Due date passed
    InProgress --> Overdue: Due date passed
    Overdue --> Completed: Acknowledged late
    Assigned --> Cancelled: User left or document retired
    Overdue --> Cancelled: User left or document retired
    Completed --> [*]
    Declined --> [*]
    Cancelled --> [*]
```

### 6.5 State machine: exception

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Pending: Submit
    Pending --> Approved: All approvers approve
    Pending --> Rejected: Any approver rejects
    Approved --> Expired: Expiry date reached
    Approved --> Pending: Renewal requested
    Approved --> Closed: Closed early or document retired
    Approved --> Revoked: Revoked by compliance
    Expired --> Closed: Remediated
    Rejected --> [*]
    Closed --> [*]
    Revoked --> [*]
```

## 7. Business rules

BR-01 to BR-14 keep the numbering of BRD RL-01 to RL-14; BR-15 onwards are new. All durations are tenant-configurable defaults.

| ID | Rule | Enforced by |
| --- | --- | --- |
| BR-01 | A document cannot be published without owner, classification, effective date, review date and a completed approval workflow. | WF-05, PUB-01 |
| BR-02 | The author or any editor of a version cannot approve that version. | WF-09 |
| BR-03 | Major changes require full approval and trigger re-attestation; minor changes follow the lighter workflow of the document type. | VER-01, ATT-09 |
| BR-04 | Only one version per document and language may be Published at a time. | VER-04 |
| BR-05 | Rejected or returned drafts keep comments and history; the workflow restarts from the configured step. | WF-03 |
| BR-06 | Default attestation due date is 14 days after publication or assignment. | ATT-01 |
| BR-07 | Attestation reminders: 3 days before due, on due date, then every 3 days; escalate to line manager at 7 days overdue and to department head at 14 days. | ATT-06 |
| BR-08 | Review reminders at 90, 60 and 30 days before the review date; escalate to department head at 15 days overdue. | REV-02 |
| BR-09 | Exceptions cannot exceed 12 months and cannot be approved by the requester or their direct manager alone. | EXC-02, EXC-04 |
| BR-10 | Retired documents stay searchable by authorized users with a Retired label and cannot be acknowledged. | PUB-05 |
| BR-11 | Restricted documents are visible only to explicitly assigned audiences. | LIB-10 |
| BR-12 | When an owner leaves, ownership moves to the department head within 5 working days. | REV-06 |
| BR-13 | Documents cannot be deleted after first approval; only retired and archived. Drafts never approved may be deleted by the author. | LIB-04 |
| BR-14 | Documents requiring attestation must have a defined audience before publication. | PUB-02 |
| BR-15 | Document IDs are unique per tenant and never reused. | LIB-03 |
| BR-16 | Attestation, approval and audit records are immutable and retained at least 7 years, overriding document retention. | AUD-02 |
| BR-17 | Workflow tasks escalate 2 days after SLA breach to the assignee's manager. | WF-04 |
| BR-18 | A user who leaves has open attestations cancelled (kept in history) and open tasks reassigned to the step's fallback assignee. | ADM-02 |
| BR-19 | A translation cannot be marked current unless every clause flagged out of date has been updated or confirmed. | LOC-03 |
| BR-20 | AI output cannot become part of a published version without an identified human acceptance. | AI-04, AI-05 |
| BR-21 | A quiz pass is valid only for the version it was taken on. | ATT-04 |
| BR-22 | Exceptions on a retired document close automatically when the document is retired. | EXC-03 |
| BR-23 | The tenant's data region cannot change without an audited operator migration. | TEN-02 |
| BR-24 | Mass actions affecting more than 500 users (publish, retire, campaign) require a confirmation step showing affected counts. | PUB-02, PUB-05 |

## 8. External interface requirements

### 8.1 User interface

- UI-01 The screen inventory of BRD §18.1 is in scope, plus: Platform Operator console, tenant onboarding wizard, framework catalogue, AI assistant panel, translation side-by-side editor.
- UI-02 Task-first navigation: users land on My Tasks, not on a document list.
- UI-03 Status chips use the colour model of BRD §18.4; Overdue is shown as a red flag overlay.
- UI-04 Every screen defines empty, loading, error and success states.
- UI-05 Language toggle switches UI and content without losing context; layout mirrors in Arabic.
- UI-06 Keyboard navigation, visible focus, screen-reader labels and AA contrast on all screens.

### 8.2 Public API

- API-01 RESTful JSON API over HTTPS, versioned in the path (`/api/v1`), documented with OpenAPI 3.
- API-02 Authentication via OAuth 2.0 client credentials (system) and authorization code with PKCE (user-delegated); scopes per resource.
- API-03 Coverage: documents and versions (read, create draft), attestations (read, create offline), users and org units (sync), exceptions, frameworks and mappings, reports data, audit log (read).
- API-04 Rate limits per tenant and client (default 600 requests/minute), with `429` and `Retry-After`.
- API-05 Cursor pagination, filtering, idempotency keys on POST, and standard error envelope.
- API-06 Webhooks with HMAC-SHA256 signatures, retries with exponential backoff for 24 hours, and replay from the admin console.

**Webhook event catalogue**

| Event | Trigger |
| --- | --- |
| `document.published` | A version becomes Published |
| `document.retired` | A document is retired |
| `workflow.task.assigned` / `.completed` | Review or approval task changes |
| `attestation.completed` / `.overdue` | User attests or passes due date |
| `review.due` / `.overdue` | Review milestones |
| `exception.approved` / `.expiring` / `.expired` | Exception lifecycle |
| `violation.created` | New violation case |
| `user.provisioned` / `.deprovisioned` | IAM changes |

### 8.3 Integrations

| ID | System | Purpose | Method | Priority |
| --- | --- | --- | --- | --- |
| INT-01 | Identity provider (Entra ID, Okta, others) | SSO, MFA, groups, provisioning | SAML 2.0, OIDC, SCIM 2.0 | Must |
| INT-02 | HR (Workday, SAP SuccessFactors, Oracle HCM, Jisr, others) | Org structure, joiner/mover/leaver | API, SCIM, scheduled CSV/SFTP | Must |
| INT-03 | Email | Notifications, digests | SMTP or provider API, tenant-custom sender domain (SPF/DKIM) | Must |
| INT-04 | Microsoft Teams, Slack | Tasks, reminders, approve and attest from chat | Bot/app | Must |
| INT-05 | SharePoint, Google Drive | Import documents | Graph API, Drive API | Should |
| INT-06 | E-signature (DocuSign, Adobe Sign, national e-sign) | Formal approval signatures | API | Could |
| INT-07 | LMS | Course links, completion | LTI 1.3, API | Should |
| INT-08 | GRC and risk tools | Link controls and risks | API | Could |
| INT-09 | ITSM (ServiceNow, Jira) | Exceptions, violation cases | API, webhooks | Should |
| INT-10 | BI tools | Analytics | Data export API, scheduled feed | Should |
| INT-11 | SIEM | Audit log streaming | Syslog (TLS), webhook | Should |
| INT-12 | AI model provider | Assistant features | In-region API or self-hosted model | Must |

### 8.4 Communication interfaces

- COM-01 All external traffic over TLS 1.2+ (TLS 1.3 preferred).
- COM-02 Mobile push via APNs and FCM carrying no document content.
- COM-03 Outbound integrations from on-premises editions shall work through a configurable proxy.

## 9. Non-functional requirements

Targets apply per tenant at the BRD scale (25,000 users, 5,000 documents) unless stated as platform-wide.

| ID | Category | Requirement | Verification |
| --- | --- | --- | --- |
| NFR-PER-01 | Performance | 95th percentile page load under 3 s; API p95 under 500 ms for reads. | Load test |
| NFR-PER-02 | Performance | Search results under 2 s at 10,000 documents and 100,000 attachment pages. | Load test |
| NFR-PER-03 | Performance | AI assistant first token under 3 s, full answer under 15 s (p90). | Load test |
| NFR-PER-04 | Performance | Publishing to 25,000 users creates all attestation tasks within 5 minutes; notifications dispatched within 15 minutes. | Load test |
| NFR-SCA-01 | Scalability | Per tenant: 25,000 users, 5,000 concurrent portal sessions, 200 concurrent approvals. Platform: horizontally scalable to 500 tenants and 1M users without redesign. | Load test, architecture review |
| NFR-AVL-01 | Availability | 99.9% monthly uptime for SaaS, excluding announced maintenance (max 4 h/month, outside tenant business hours). | Monitoring |
| NFR-REC-01 | Recovery | RPO 4 h, RTO 8 h; encrypted daily backups stored in-region; restore tested quarterly; per-tenant point-in-time restore. | DR test |
| NFR-SEC-01 | Security | TLS 1.2+ in transit; AES-256 at rest; per-tenant data encryption keys; optional customer-managed keys (BYOK) for dedicated editions. | Pen test, config review |
| NFR-SEC-02 | Security | OWASP ASVS Level 2 controls; OWASP Top 10 mitigated; annual third-party penetration test; vulnerability SLA: critical fixed in 7 days, high in 30. | Pen test |
| NFR-SEC-03 | Security | Malware scanning of every uploaded file before it becomes available. | Test |
| NFR-SEC-04 | Security | Secrets in a managed vault; no secrets in code or logs. | Code review |
| NFR-SEC-05 | Security | Platform aligned with NCA ECC and CCC; ISO 27001 and SOC 2 Type II certification targeted for the SaaS operation. | Audit |
| NFR-PRV-01 | Privacy | Data minimization; PDPL and GDPR support: data subject access, correction and deletion requests handled through admin tools, with deletion exempting legally retained evidence (pseudonymized). | Test, legal review |
| NFR-PRV-02 | Residency | Tenant data, backups, logs, search indexes and AI processing remain in the tenant's region; KSA region on a CST-registered provider. | Architecture review |
| NFR-ACC-01 | Accessibility | WCAG 2.1 AA in both languages. | Accessibility audit |
| NFR-LOC-01 | Localization | Full Arabic/English UI, RTL, bilingual search, locale-aware numbers and dates, Gregorian and Hijri display; Arabic fonts render correctly in PDF exports. | Test with native speakers |
| NFR-CMP-01 | Compatibility | Latest two versions of Chrome, Edge, Safari, Firefox; iOS and Android latest two major versions; responsive from 360 px. | Test matrix |
| NFR-USA-01 | Usability | A new employee completes an attestation in under 2 minutes without training; 90% task success in usability tests with 8+ users per persona. | Usability test |
| NFR-AUD-01 | Auditability | All actions logged; logs tamper-evident and retained 7+ years. | Test |
| NFR-REL-01 | Reliability | No data loss on submit; autosave every 30 s; idempotent operations for retries. | Test |
| NFR-MNT-01 | Maintainability | Configuration over code; documented APIs; zero-downtime deployments; release notes per release; feature flags per tenant. | Review |
| NFR-OBS-01 | Observability | Health, error, performance and security monitoring with alerting; per-tenant metrics; distributed tracing. | Review |
| NFR-RET-01 | Retention | Configurable retention per document type; legal hold. | Test |
| NFR-POR-01 | Portability | Same build deployable to any major cloud or on-premises Kubernetes; full tenant data export in open formats (JSON, CSV, PDF, original files). | Deployment test |
| NFR-AI-01 | AI quality | Grounded answers achieve 90% or higher citation correctness on a tenant-agnostic test set in both languages; zero cross-tenant or cross-permission leakage in red-team tests. | Evaluation suite |

## 10. Roles and permission matrix

Predefined roles below; tenants may clone and adjust them as custom roles (IAM-04). A user can hold several roles; permissions are additive, but SoD rules (BR-02, BR-09) always apply. Platform Operator has no tenant content access without TEN-09 approval.

Key: **Y** = allowed · **Own** = own items · **Asg** = assigned items · **Team** = own reports · **Aud** = documents targeted to them · **–** = no access.

| Permission | Tenant Admin | Policy Admin | Compliance Officer | Owner / Author | Reviewer / Approver | Line Manager | Employee | Auditor | Investigator | External User |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| View published documents | – | Y | Y | Y | Y | Y | Aud | Y | – | Asg |
| View drafts | – | Y | Y | Own | Asg | – | – | Y (read-only) | – | – |
| Create / edit drafts | – | Y | Y | Own | – | – | – | – | – | – |
| Submit for approval | – | Y | Y | Own | – | – | – | – | – | – |
| Review / approve | – | – | Asg | – | Asg | – | – | – | – | – |
| Publish, withdraw, retire | – | Y | – | – | – | – | – | – | – | – |
| Manage campaigns | – | Y | Y | – | – | – | – | – | – | – |
| Attest | – | Aud | Aud | Aud | Aud | Aud | Aud | – | Aud | Asg |
| View attestation status | – | Y | Y | Own docs | – | Team | Own | Y | – | Own |
| Request exception | – | Y | Y | Y | Y | Y | Y | – | – | – |
| Approve exception | – | – | Asg | Asg (own docs) | Asg | – | – | – | – | – |
| Manage frameworks and mapping | – | – | Y | Own docs (map) | – | – | – | View | – | – |
| Report violation | – | Y | Y | Y | Y | Y | Y | – | – | Y |
| Manage violation cases | – | – | – | – | – | – | – | – | Asg | – |
| Use AI assistant (Q&A) | – | Y | Y | Y | Y | Y | Y | Y | Y | Asg docs |
| Use AI authoring | – | Y | Y | Own | – | – | – | – | – | – |
| View reports and dashboards | – | Y | Y | Own docs | – | Team | Own | Y | Cases | – |
| Export evidence packs | – | Y | Y | – | – | – | Own | Y | – | – |
| View audit log | Config events | – | Y | – | – | – | – | Y | – | – |
| Configure templates, types, workflows, notifications | – | Y | – | – | – | – | – | – | – | – |
| Configure users, roles, SSO, integrations, branding | Y | – | – | – | – | – | – | – | – | – |
| Approve operator access (TEN-09) | Y | – | – | – | – | – | – | – | – | – |

## 11. Traceability and open issues

### 11.1 Traceability matrix

Every BRD business requirement maps to at least one SRS requirement, use case and acceptance test.

| BRD requirement | KPI | SRS requirements | Use cases | Acceptance (BRD) |
| --- | --- | --- | --- | --- |
| BR-01 Single repository | O1 | LIB-01..11, TEN-03 | UC-02 | – |
| BR-02 Owner, reviewer, frequency | O2, O6 | LIB-02, REV-01, REV-06 | UC-07 | US-07 |
| BR-03 Tracked approval | O3 | WF-01..12 | UC-03, UC-04 | US-02, US-03, US-12 |
| BR-04 One active version | O1 | VER-01..07, LOC-01 | UC-05 | – |
| BR-05 Find, read, acknowledge | O4, O7 | PRT-01..07, PUB-02, ATT-01..04, LIB-05 | UC-06, UC-10 | US-05, US-11 |
| BR-06 Prove acknowledgment | O4 | ATT-02, ATT-10, AUD-05 | UC-06, UC-12 | US-10 |
| BR-07 Overdue visibility | O2, O4 | WF-04, ATT-06, REV-02, RPT-01 | UC-07, UC-11 | US-06 |
| BR-08 Exceptions | O8 | EXC-01..08 | UC-08 | US-08 |
| BR-09 Control mapping | O5 | CMP-01..09 | UC-09 | US-09 |
| BR-10 Dashboards, evidence | O5 | RPT-01..05, AUD-05 | UC-11, UC-12 | US-10 |
| BR-11 Access rules | – | IAM-04..05, LIB-10 | All | – |
| BR-12 Arabic and English | O9 | LOC-01..07, NFR-LOC-01 | UC-05, UC-10 | US-11 |
| BR-13 Identity and HR | – | IAM-01..03, ADM-02 | UC-01 | – |
| BR-14 Violation reporting | – | VIO-01..05 | UC-13 | – |
| BR-15 Configurable without code | – | ADM-03..11, WF-01, CMP-02..03 | UC-01 | US-12 |
| New: multi-tenant SaaS | – | TEN-01..10 | UC-01 | – |
| New: AI assistant | O7 | AI-01..11 | UC-10 | – |

### 11.2 Open issues

- [x] OI-01 Target customer segment: handled by the sales and management team; outside the SRS.
- [x] OI-02 E-signature: nice to have, not required (WF-06, INT-06 set to optional).
- [x] OI-03 HR disciplinary link: optional per tenant, off by default (ATT-13).
- [ ] OI-04 AI design (model, hosting, cost): deferred until the project reaches the AI module; section 4.16 is the baseline.
- [x] OI-05 Framework content: each customer acquires its own regulations and adds them to the system; the platform ships no regulatory text (section 4.13).
- [x] OI-06 Pricing model: handled by the sales team; outside the SRS.
