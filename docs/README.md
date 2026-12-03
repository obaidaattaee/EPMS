# EPMS — Mockup Plan

Planning documents for a **clickable, frontend-only HTML mockup** of the Enterprise Policy Management System (EPMS). It is based on the SRS v1.0 draft dated 3 Dec 2026.

## Product in one paragraph
EPMS is a bilingual (Arabic and English) multi-tenant SaaS platform. Organizations use it to author, approve, publish, communicate, attest, review, map and retire policies, standards, procedures and guidelines. It also covers exceptions, violation reporting, regulatory framework mapping, an AI policy assistant, dashboards and immutable audit evidence. The mockup shows **what the finished product will look and feel like** for every role, using fake data only.

## Core design decision: one platform, permission-driven views
The tenant side is **one platform**. It has one login, one sidebar and one "My Tasks" inbox. What a user sees depends on their roles: the menu sections, the buttons inside each page, and the scope of the data. A user with several roles (for example Author and Approver) sees everything in one place.

The only separate surface is the **Platform Operator console**. It is for vendor staff, has its own login, and gives no access to tenant content without the tenant's approval (TEN-09).

## What the mockup is and is not
| Is | Is not |
|---|---|
| Static HTML pages you can click through, with each screen at its own URL | A working application |
| Realistic fake data from local JS files | A database or API |
| Bilingual EN/AR with RTL, plus light and dark themes | Production code |
| A role switcher to see the platform as each user class | Security. Permissions are simulated in the UI only. |

## Decision log
| Date | Decision |
|---|---|
| 2026-12-03 | Stack: plain HTML + Tailwind CSS (Play CDN) + Alpine.js + Chart.js + Lucide icons. No build step, no Node. |
| 2026-12-03 | Scope: the full tenant platform, the Platform Operator console and mobile phone-frame screens. |
| 2026-12-03 | Default language is English. A full Arabic/RTL toggle sits in the header. |
| 2026-12-03 | Brand colour is navy blue. |
| 2026-12-03 | No backend or database code. Frontend mockup only. |
| 2026-12-03 | **One platform**: the tenant side is a single app with permission-driven navigation and actions. Only the Operator console is separate. |

## Documents
| # | File | What it covers |
|---|---|---|
| 00 | [00-SRS.md](00-SRS.md) | Source requirements: Software Requirements Specification v1.0 |
| 01 | [01-tech-stack.md](01-tech-stack.md) | Tools, versions, why each was chosen, how to run the mockup |
| 02 | [02-personas-and-roles.md](02-personas-and-roles.md) | 11 user classes, their jobs, demo personas, permission-driven navigation |
| 03 | [03-design-system.md](03-design-system.md) | Colour tokens, type, spacing, status chips, component catalogue |
| 04 | [04-information-architecture.md](04-information-architecture.md) | Unified sitemap, menu-by-role matrix, URLs, deep links |
| 05 | [05-screen-inventory.md](05-screen-inventory.md) | Every screen with its SRS IDs, elements, states and key ASCII layouts |
| 06 | [06-mock-data.md](06-mock-data.md) | Fictional tenant and its full dataset |
| 07 | [07-folder-structure.md](07-folder-structure.md) | Mockup file tree and naming rules |
| 08 | [08-build-roadmap.md](08-build-roadmap.md) | Milestones M0–M7 with review gates |
| 09 | [09-inspiration-references.md](09-inspiration-references.md) | Reference products and design systems, and what we take from each |
| 10 | [10-verification-checklist.md](10-verification-checklist.md) | Definition of done for each mockup screen |
| 11 | [11-production-stack-decision.md](11-production-stack-decision.md) | Production stack: criteria, scored comparison, recommended stack, architecture, risks, spike plan (proposed) |

## Status (3 Dec 2026)
The mockup is **built**: 65 HTML pages.

| Part | Pages |
|---|---|
| Tenant platform | 55 |
| Operator console | 6 |
| Mobile gallery | 1 |
| Login, anonymous follow-up, design kit | 3 |

**Verified:**
- Every page loads with no script errors and no untranslated keys. This was checked for its main roles plus some cross-role checks, 73 page/role loads in all.
- Spot checks in Arabic/RTL + dark mode (dashboard) and at 375 px phone width (My Tasks): no horizontal scroll.

**Tips:**
- Add `?state=empty`, `?state=error` or `?state=loading` to most list pages to see those states.
- Modals open by URL, for example `document.html?id=POL-IT-0012#modal=quiz`.

## How to open the mockup
1. Open `EPMS/mockup/index.html` in Chrome or Edge by double-clicking it. An internet connection is needed for the CDN libraries and fonts.
2. Pick a persona (for example "Employee" or "Compliance Officer") and click through. Use the role switcher in the header to change persona at any time.
3. Optional: to serve it over HTTP, run the command below inside `EPMS/mockup`, then open `http://localhost:5190`.

```bash
python -m http.server 5190
```
