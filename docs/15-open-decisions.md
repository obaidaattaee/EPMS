# 15 — Open Product Decisions

Status: **awaiting product owner**, 4 Dec 2026. Writing the module prompts surfaced gaps between the SRS, the roadmap and the mockup. Each row shows the **default the prompts currently assume**, so work isn't blocked. Mark a row ✅ to accept the default, or write the change and the prompt will be updated.

## A. Rules where the mockup is looser than the SRS (prompts follow the SRS)
| # | Topic | Default in prompts | Module |
|---|---|---|---|
| A1 | Restricted documents are visible in the mockup to manager, policy admin, compliance and auditor | Follow **BR-11**: only explicitly assigned users. The seed assigns the demo personas. | M03 |
| A2 | SoD in the mockup blocks only the author | ✅ **Decided 4 Dec:** permissions are dynamic. Anyone with approve permission can approve. Self-approval of a version you authored or edited is blocked by tenant policy `sod.blockSelfApproval`, **default on**, which a tenant admin can switch off (audited). | M01/M08 |
| A3 | The workflow designer has an "allow authors/editors to approve" switch | ✅ **Decided:** replaced by the tenant-wide SoD policy on the Roles screen (see A2) | M01/M08 |
| A4 | Audience builder allows any targeting for Restricted documents | Only named users or groups for Restricted (BR-11) | M09 |
| A5 | Mobile push shows the policy title on the lock screen | Generic text by default. Optional tenant setting to show titles of Public/Internal documents only (COM-02, NTF-04). | M21 |
| A6 | The mockup's "Demo: skip reading steps" link | Removed in production | M10 |

## B. Behaviour the SRS doesn't define
| # | Topic | Default in prompts | Module |
|---|---|---|---|
| B1 | Version label before first publish (mockup shows `0.1`, `0.3`) | `0.n` is a display label only. `1.0` is the first real version. | M05 |
| B2 | Publishing a translation **after** the master (VER-04 says "per language") | Not supported. One published version holds all languages, and out-of-date translations show a banner. | M05/M06 |
| B3 | Bulk import of legacy documents | ✅ **Decided:** everything is importable (SDC-24), including users from Excel, LDAP/AD and Entra ID. *Still open:* may legacy documents import as **published**? (Default: drafts.) | M03 |
| B4 | Publish when "quiz required" but no quiz is ready | Block publishing until the quiz is ready | M09/M11 |
| B5 | Quiz after publish; extra attempts | The quiz freezes at publish. The owner may grant one extra attempt. | M11 |
| B6 | Reminder or escalation date falls on a non-working day | Move it to the next working day | M10 |
| B7 | Exception renewal (§6.5 says Approved → Pending) | Renewal is a new linked request; the original approval stays unchanged | M14 |
| B8 | Coverage counting | Only Published documents count. Equivalent controls count as covered (tenant can switch this off). | M15 |
| B9 | Compliance index weights 40/25/25/10 (mockup only) | Tenant-configurable, with those as defaults | M17 |
| B10 | Scheduled reports with different recipients | Each recipient's copy is rendered in **their own** data scope | M17 |
| B11 | Who assigns investigators and triages new cases | An "investigator lead" role plus an intake team | M16 |
| B12 | Case **Severity** field and "Case team" (mockup only) | Kept as tenant-configurable fields | M16 |
| B13 | Case events in the audit log | Hidden from Compliance and Tenant Admin by default | M16/M18 |
| B14 | Who may place a legal hold (REV-05) | Compliance (and optionally Tenant Admin). Screen at `/compliance/legal-holds`. | M13 |
| B15 | Who approves time-boxed auditor access (IAM-06) | Configurable: Tenant Admin or Compliance | M18 |
| B16 | Evidence-pack signature | PAdES signature plus an offline `epms-verify` tool | M18 |
| B17 | Tenant termination retention window | Configurable, default 30 days. Purge blocked during legal hold. | M19 |
| B18 | Region change (BR-23) | The request needs two operator approvals. The migration itself is a runbook (M23). | M19 |
| B19 | Anonymous case follow-up while a tenant is suspended | Keeps working | M19 |
| B20 | Tenant status "trial" and plan "Enterprise+" (seed only) | Add `trial`; Enterprise+ = Enterprise plus overrides | M19 |
| B21 | AI insights privacy (AI-08 "in aggregate") | Group similar questions. Hide groups with fewer than 3 askers. Individual logs only via IAM-06 elevated access. | M22 |
| B22 | AI "minimum confidence" slider; AI log retention 2 or 7 years | Kept; default retention **2 years**. Add it to the SRS. | M22 |
| B23 | PDPL/GDPR erasure versus 7-year evidence (BR-16) | Pseudonymise retained records. The audit-chain method needs sign-off. | M23 |

## C. Ownership splits between modules
| # | Topic | Default |
|---|---|---|
| C1 | Retire action | M09 owns retire. The M13 review outcome "Retire" calls it. |
| C2 | Documents list | M03 owns it. M13 adds next-review data and the overdue filter. |
| C3 | My Acknowledgments page (PRT-07) | Built in M10; M12 links to it |
| C4 | Library browse | M03 owns data and search. M12 owns "Applicable to me", favourites and the acknowledgment column. |
| C5 | Summary / highlights / FAQ authoring | A "Learning" panel in the M04 editor, owned by M11 |
| C6 | Versions table early | M04 builds draft versions; M05 completes the model |
| C7 | Screens that hold other modules' controls (Security → operator access, Profile → delegation, Roles → elevated access, Branding → domains) | Shown as placeholders until the owning module ships |
| C8 | Notification preference columns for Teams/Push | Hidden until M20/M21 enable those channels |
| C9 | Exceptions tab in Approvals | Hidden until M14 ships (extension point) |

## D. Screens with no mockup (specified from the design system)
| # | Screen | Module |
|---|---|---|
| D1 | Document template editor `/setup/templates` (AUT-03) | M04 |
| D2 | Legal holds `/compliance/legal-holds` | M13 |
| D3 | Exception routing rules and max duration (Document setup tab) | M14 |
| D4 | Speak-up settings: anonymity, categories | M16 |
| D5 | Elevated access requests and audit anchors | M18 |
| D6 | Custom domain setup (TEN-07); tenant switcher (IAM-09) | M19 |
| D7 | Privacy requests `/admin/privacy` (NFR-PRV-01) | M23 |

✅ **Decided 4 Dec:** added to the mockup as `doc-templates`, `legal-holds`, `exception-rules`, `speakup-settings`, `elevated-access` (with the anchors tab), `domains` (with the tenant switcher demo) and `privacy`. Also new: `import-center`, `user-import`, and dynamic roles plus effective permissions on `roles`/`users`.

## E. Design limits
| # | Topic | Default |
|---|---|---|
| E1 | Tenant branding colour | The tenant colour applies only to the logo tile, PDF and email accents. App buttons stay EPMS green. |
| E2 | Bilingual inputs the mockup shows as single fields (workflow step names, quiz questions) | Add EN/AR fields |
| E3 | Clause selection in the exception form (mockup: free text) | Clause picker |

## F. Decisions from the gap audit (`qa/gap-audit.md`)
| # | Topic | Decision | Module |
|---|---|---|---|
| F1 | SDC-24 importer for legacy **version history** (G-X-1) | ✅ **Won't fix.** Published versions are immutable, hash-sealed and carry an EPMS approval record (BR-01, M05). Importing earlier versions would create approval evidence EPMS never saw. Legacy documents arrive as drafts with their current file (`lib.documents`, B3); an older file that must be kept is attached to that draft in the editor, where it stays with the document's history. | M05 |
| F2 | SDC-24 importer for **scheduled publications** (G-X-1) | ✅ **Won't fix.** A publication can only be scheduled for a version EPMS approved (BR-01), with an audience and attestation settings chosen in the publish wizard; a legacy system has no such versions. The effective date of a legacy document is imported with it (`lib.documents`), and the review schedule with `rev.schedules`. | M09 |
| F3 | Workflow templates import (G-X-1) | Imported templates land as **drafts** (`wf.templates`): an administrator simulates and publishes them, so an import never changes the route of approvals in flight (WF-11). | M08 |
| F4 | Loc consuming `Pub.VersionPublished` and `Lib.DocumentMetadataChanged` (G-M06-4) | ✅ **Won't fix.** Translation state belongs to a version; publishing already passed the BR-19 gate and freezes the version, so there is nothing left to update. Titles and metadata live in Lib and Loc never copies them. | M06 |
| F5 | E-mail provider per region (G-M07-5) | ✅ **Won't fix.** Each deployment serves one data-residency region (SDC-16: SaaS stack per region, on-prem per customer), so the provider configured per deployment is already per region. | M07 |
| F6 | Workflow reacting to movers (`Adm.OrgMembershipChanged`, G-M08-4) | ✅ **Won't fix.** Assignees are resolved when a step starts and in-flight routes don't change (WF-11); a person who moves keeps a task they already hold. Leavers are reassigned (BR-18); anything else is a manual reassign or delegation. | M08 |
| F7 | Pub consuming `Wf.InstanceApproved` (G-M09-5) | Not needed: publishing reads the version's status (approved) when the wizard opens and when it publishes, and the "Ready to publish" task source reads approved versions directly. | M09 |
