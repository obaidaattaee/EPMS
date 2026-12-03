# 02 — Personas and Roles

The mockup has one demo persona per user class. The **role switcher** in the header changes persona instantly. The sidebar, the in-page buttons and the data scope then follow the permission matrix in SRS §10.

## User classes, jobs and demo personas
| Role key | User class | Top jobs (what they come to do) | Demo persona | Lands on |
|---|---|---|---|---|
| `employee` | Employee | Find a policy; read and acknowledge; ask a question; request an exception; report a concern | **Sara Al-Qahtani / سارة القحطاني**, Accountant, Finance | My Tasks |
| `manager` | Line Manager | See team attestation status; send reminders; acknowledge own items | **Khalid Al-Otaibi / خالد العتيبي**, Finance Manager | My Tasks |
| `author` | Policy Owner / Author | Draft and revise documents; manage translations; map clauses; submit; run periodic reviews | **Noura Al-Harbi / نورة الحربي**, IT Governance Lead | My Tasks |
| `approver` | Reviewer / Approver | Review the change summary and redline; approve, reject or return; decide exceptions | **Dr. Faisal Al-Shehri / د. فيصل الشهري**, Legal Counsel | My Tasks → Approvals |
| `policy_admin` | Policy Administrator | Configure types, templates and workflows; publish; build audiences; run campaigns; import | **Reem Al-Dosari / ريم الدوسري**, Policy Program Manager | My Tasks |
| `compliance` | Compliance Officer | Monitor dashboards; manage frameworks and coverage; register exceptions; export evidence | **Omar Al-Zahrani / عمر الزهراني**, Head of Compliance | Dashboard |
| `auditor` | Internal / External Auditor | Read evidence by document, control and period; read the audit log (read-only) | **Lina Haddad / لينا حداد**, Internal Auditor | Dashboard |
| `investigator` | Investigator | Triage and investigate violation cases; message anonymous reporters | **Majed Al-Ghamdi / ماجد الغامدي**, Ethics Investigator | Cases |
| `tenant_admin` | Tenant Administrator | Set up SSO, users and roles, HR sync, integrations and branding; approve operator access | **Abdullah Al-Mutairi / عبدالله المطيري**, IT Systems Admin | Organization |
| `external` | External User | Read and acknowledge assigned documents; report a concern | **John Carter / جون كارتر**, Vendor (CloudServ Ltd.) | My Tasks (external branding) |
| `operator` | Platform Operator *(separate console)* | Create and suspend tenants; manage plans; watch platform health; request access | **Ops Team / فريق التشغيل** | Tenants |

## Permission-driven views
- **Menu**: a section appears only if the role has at least one permission in it. Empty groups are hidden completely.
- **In-page actions**: buttons follow permissions. On the document page, for example:
  - Employee: Acknowledge, Ask owner, Request exception, Report
  - Author (own document): Edit, New version, Translations, Map controls
  - Policy Admin: Publish, Retire
  - Auditor: read-only, with no action buttons
- **Data scope**:
  - Line Manager: team-only statistics
  - Author: own documents
  - External: assigned documents only
  - Investigator: cases only
- **No-access state**: opening a page the current role cannot use shows a clear "Not available for your role" state with a link back to My Tasks.
- **Segregation of duties**: the approval page warns and disables decisions when the current user authored or edited the version (BR-02).

## Menu by role (summary of SRS §10)
✓ = full · 👁 = read-only · ◐ = limited scope · — = hidden

| Section | Emp | Mgr | Author | Approver | Pol.Admin | Compl. | Auditor | Invest. | Ten.Admin | External |
|---|---|---|---|---|---|---|---|---|---|---|
| My Tasks | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Library & Search | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | 👁 | — | — | ◐ assigned |
| AI Assistant | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | — | ◐ assigned |
| My Acknowledgments | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | — | ✓ | — | ✓ |
| My Requests | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | — | — | — | ◐ report only |
| My Team | — | ✓ | — | — | — | — | — | — | — | — |
| Authoring | — | — | ✓ | — | ✓ | ✓ | 👁 | — | — | — |
| Approvals | — | — | ◐ exceptions | ✓ | — | ✓ | — | — | — | — |
| Publishing (campaigns, reviews, import) | — | — | ◐ reviews | — | ✓ | ◐ campaigns | — | — | — | — |
| Dashboards & Reports | — | ◐ team | ◐ own docs | — | ✓ | ✓ | ✓ | ◐ cases | — | — |
| Exceptions register | — | — | — | — | ✓ | ✓ | 👁 | — | — | — |
| Frameworks & Coverage | — | — | ◐ map own | — | — | ✓ | 👁 | — | — | — |
| Evidence & Audit | — | — | — | — | ✓ | ✓ | ✓ | — | ◐ config events | — |
| Violation Cases | — | — | — | — | — | — | — | ✓ | — | — |
| Document Setup | — | — | — | — | ✓ | — | — | — | — | — |
| Organization Settings | — | — | — | — | — | — | — | — | ✓ | — |
