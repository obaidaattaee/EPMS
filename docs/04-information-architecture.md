# 04 — Information Architecture

## 1. Surfaces
| Surface | Folder | Who | Login |
|---|---|---|---|
| **Tenant platform (one app)** | `mockup/app/` | All tenant roles. The view depends on permissions. | Tenant SSO / local + MFA |
| **Platform Operator console** | `mockup/operator/` | Vendor staff only | Separate operator login |
| **Mobile app** (phone frames) | `mockup/mobile/` | Employees and approvers | Same as the tenant |
| Public pages | `mockup/` root | Anyone | None: anonymous case follow-up, login |

## 2. App shell
```
┌────────────┬──────────────────────────────────────────────────────────────┐
│ [logo] EPMS│  Page title            [⌘K Search…]  ✨AI  🔔3  EN/ع  ☾  [Role ▾] (SA) │
│ Nour Hold. ├──────────────────────────────────────────────────────────────┤
│            │                                                              │
│ WORK       │                    page content (#content)                   │
│  My Tasks  │                                                              │
│  Approvals │                                                              │
│ KNOWLEDGE  │                                                              │
│  Library   │                                                              │
│  Assistant │                                                              │
│ …          │                                                              │
│            │                                                              │
│ [persona]  │                                                              │
└────────────┴──────────────────────────────────────────────────────────────┘
```
- **Sidebar**: dark navy, grouped by job. Only items the role may use are shown, and empty groups are hidden. Under 1024 px it becomes an off-canvas drawer opened from a ☰ button.
- **Header**:
  - page title
  - global search, which goes to `search.html?q=`
  - AI assistant drawer
  - notifications dropdown
  - language toggle
  - theme toggle
  - **role switcher** (mockup only)
  - avatar menu (profile, sign out)
- **No breadcrumbs.**

## 3. Unified sitemap (tenant platform)
| Group | Page | File | Roles |
|---|---|---|---|
| **Work** | My Tasks (home) | `app/tasks.html` | all |
| | Approvals | `app/approvals.html` → `approval.html?id=` | approver, compliance, author (exceptions) |
| | My Team | `app/team.html` | manager |
| **Knowledge** | Library | `app/library.html` | all except tenant_admin, investigator |
| | Search | `app/search.html?q=` | same as Library |
| | Document | `app/document.html?id=` | same as Library |
| | AI Assistant | `app/assistant.html` (+ drawer) | all except tenant_admin |
| **Me** | My Acknowledgments | `app/acknowledgments.html` | all attesting roles |
| | My Requests (exceptions · reports) | `app/requests.html?section=` | employee-type roles |
| | Notifications | `app/notifications.html` | all |
| | Profile & delegation | `app/profile.html` | all |
| **Authoring** | My Documents | `app/documents.html` | author, policy_admin, compliance, auditor (read) |
| | New document | `app/new.html` | author, policy_admin, compliance |
| | Editor | `app/editor.html?id=` | author, policy_admin, compliance |
| | Translation | `app/translate.html?id=` | author, policy_admin |
| | Versions & compare | `app/versions.html?id=` | author, policy_admin, compliance, auditor, approver |
| **Publishing** | Publish wizard | `app/publish.html?id=` | policy_admin |
| | Campaigns | `app/campaigns.html` → `campaign.html?id=` | policy_admin, compliance |
| | Reviews | `app/reviews.html` | author, policy_admin |
| | Quiz builder | `app/quiz.html?id=` | author, policy_admin |
| | Bulk import | `app/import.html` | policy_admin |
| **Compliance** | Dashboard | `app/dashboard.html` | policy_admin, compliance, auditor, manager (team), author (own) |
| | Analytics (RP-02..10) | `app/analytics.html?section=` | policy_admin, compliance, auditor |
| | Exceptions register | `app/exceptions.html` → `exception.html?id=` | policy_admin, compliance, auditor |
| | Frameworks | `app/frameworks.html` → `framework.html?id=` · `framework-import.html` | compliance, auditor (read) |
| | Coverage & mapping | `app/coverage.html?section=` → `control.html?id=` | compliance, auditor |
| | Evidence packs | `app/evidence.html` | policy_admin, compliance, auditor |
| | Audit log | `app/audit.html` | compliance, auditor, tenant_admin (config) |
| | Reports | `app/reports.html` | policy_admin, compliance, auditor |
| | AI insights | `app/ai-insights.html` | policy_admin, compliance |
| **Cases** | Violation cases | `app/cases.html` → `case.html?id=` | investigator |
| **Document setup** | Document types | `app/doc-types.html` | policy_admin |
| | Metadata & taxonomy | `app/metadata.html?section=` | policy_admin |
| | Workflows | `app/workflows.html` → `workflow.html?id=` | policy_admin |
| | Reminders & calendar | `app/reminders.html` | policy_admin |
| | Notification templates | `app/templates.html` | policy_admin |
| **Organization** | Onboarding wizard | `app/onboarding.html` | tenant_admin |
| | Org structure | `app/org.html?section=` | tenant_admin |
| | Users | `app/users.html` | tenant_admin |
| | Roles & permissions | `app/roles.html` | tenant_admin |
| | Security & SSO | `app/security.html?section=` | tenant_admin |
| | HR sync | `app/hr-sync.html` | tenant_admin |
| | Branding | `app/branding.html` | tenant_admin |
| | Integrations & API | `app/integrations.html?section=` | tenant_admin |
| | AI settings | `app/ai-settings.html` | tenant_admin |
| | Config history | `app/config-history.html` | tenant_admin |
| | Subscription & usage | `app/subscription.html` | tenant_admin |

**Operator console**

| Page | File |
|---|---|
| Tenants | `operator/tenants.html` |
| New tenant | `operator/tenant-new.html` |
| Tenant detail | `operator/tenant.html?id=` |
| Plans & features | `operator/plans.html` |
| Platform health | `operator/health.html` |
| Access requests | `operator/access.html` |

**Public pages**

| Page | File |
|---|---|
| Login + persona picker | `index.html` |
| Anonymous case follow-up | `report-followup.html` |
| Design kit | `design-kit.html` |

**Mobile:** `mobile/index.html`, a gallery of phone frames.

## 4. Landing page per role
| Role | Lands on |
|---|---|
| employee, manager, author, approver, policy_admin, external | `app/tasks.html` |
| compliance, auditor | `app/dashboard.html` |
| investigator | `app/cases.html` |
| tenant_admin | `app/org.html` |
| operator | `operator/tenants.html` |

## 5. URL conventions
- **Detail pages** take `?id=` (`document.html?id=POL-IT-0012`).
- **Multi-table pages** take `?section=` (`analytics.html?section=attestation`).
- **Modals and drawers** can be opened by hash (`document.html?id=POL-IT-0012#modal=decline`), so every state is reachable and shareable.
- **Persona choice** is stored in `localStorage` (`epms.role`). Language is `epms.lang`, theme is `epms.theme`.
- **No access**: opening a page the current role may not use shows a "Not available for your role" state with a button back to the role's home.
