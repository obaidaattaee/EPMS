# 03 — Design System

The live version of this page is `mockup/design-kit.html`. Every screen is built only from the tokens and components listed here.

## 1. Colour tokens
### Brand: navy scale (`brand-*` in Tailwind)
| Step | Hex | Use |
|---|---|---|
| 50 | `#EEF2FA` | Selected row, subtle fills |
| 100 | `#DCE4F4` | Hover fills, chip backgrounds |
| 200 | `#B9C8E8` | Borders on brand elements |
| 300 | `#8EA5D6` | Dark-mode accents |
| 400 | `#5F7DBF` | Dark-mode links |
| 500 | `#3D5CA8` | Focus ring |
| **600** | `#1E3A8A` | **Primary buttons, links, active nav** |
| 700 | `#172F6E` | Primary hover |
| 800 | `#122656` | Sidebar |
| 900 | `#0B1B3F` | Headings, hero bands |
| 950 | `#07112A` | Dark-mode background |

**Accent:** gold `#C9A227`, used sparingly for highlights, "new" badges and the hero gradient edge.

### Neutrals and semantics (CSS variables, redefined under `.dark`)
| Token | Light | Dark | Use |
|---|---|---|---|
| `--bg` | `#F3F5FA` | `#070F24` | Page background |
| `--surface` | `#FFFFFF` | `#0D1830` | Cards, modals |
| `--surface-2` | `#F7F9FC` | `#122042` | Table header, inputs |
| `--border` | `#E3E8F0` | `#1E2C4D` | Dividers |
| `--text` | `#0F172A` | `#E6EBF5` | Body text |
| `--muted` | `#64748B` | `#94A3B8` | Secondary text |
| success | `#16A34A` | `#4ADE80` | Published, completed |
| warning | `#D97706` | `#FBBF24` | In review, due soon |
| danger | `#DC2626` | `#F87171` | Overdue, reject, delete |
| info | `#0284C7` | `#38BDF8` | Approved (document) |
| violet | `#7C3AED` | `#A78BFA` | Under revision, AI label |

### Chart palette (fixed meaning, same order everywhere)
| Order | Colour |
|---|---|
| 1 | navy `#1E3A8A` |
| 2 | sky `#0EA5E9` |
| 3 | teal `#14B8A6` |
| 4 | gold `#C9A227` |
| 5 | violet `#7C3AED` |
| 6 | rose `#E11D48` |
| 7 | slate `#94A3B8` |

Status charts always use the semantic colours above.

## 2. Typography
- **Latin:** Inter 400–800. **Arabic:** IBM Plex Sans Arabic 400–700. The font switches with `html[lang]`.
- **Scale:**

| Size | Use |
|---|---|
| 11–12 | Chips, captions |
| 13 | Tables |
| 14 | Body |
| 16 | Card titles |
| 22 | Page title |
| 30 | KPI numbers |
| 40 | Hero figures |

- Tabular figures for numbers.

## 3. Spacing, radius, elevation
- **Spacing:** 4-px grid. Page padding 16 px on mobile, 24 px on desktop. Grid gap 16 px.
- **Radius:**

| Radius | Use |
|---|---|
| 8 | Inputs, chips |
| 10 | Buttons |
| 16 | Cards |
| 22 | Modals |
| 36 | Phone frames |

- **Elevation:** cards have a 1 px border and a soft layered shadow. Hover lifts interactive cards by 1 px. Modals and drawers get a large shadow over a blurred backdrop.

## 4. Status model
| Status | Chip style |
|---|---|
| Draft | grey |
| In Review | amber |
| Approved | sky |
| Published | green |
| Under Revision | violet |
| Retired | slate |
| Archived | dark slate |
| Superseded | outline |

- **Overdue** is a red flag overlay, not a status.
- **Attestation states:** Assigned, In progress, Completed, Declined, Overdue (flag), Cancelled.
- **Exception states:** Draft, Pending, Approved, Rejected, Expired (flag), Closed, Revoked.
- **Case states:** New, Triage, Investigating, Closed-Substantiated, Closed-Unsubstantiated.

## 5. Component catalogue
| Component | Class / helper | Notes |
|---|---|---|
| App shell | `js/shell.js` | Dark navy sidebar grouped by job and filtered by role. Collapses into a drawer under 1024 px. |
| Header | shell | Global search (⌘K), AI assistant, notifications, EN/ع, theme, role switcher, avatar |
| Hero band | `.hero` | Navy gradient greeting with key personal figures (My Tasks, Dashboard) |
| Button | `.btn .btn-primary/.btn-secondary/.btn-ghost/.btn-danger` | Delete is always red |
| Icon button | `.icon-btn` (+ `.danger`) | Row actions, each with a tooltip |
| Card | `.card`, `.card-h`, `.card-b` | Header = icon tile + title + count + subtitle |
| KPI tile | `.kpi` | Icon tile, value, label, trend ▲/▼ vs last period, sparkline |
| Ring / gauge | `ring()` SVG helper, half-doughnut gauge | Percentages (compliance, coverage) |
| Chip | `.chip .chip-{tone}` | Status and labels |
| Progress bar | `.bar` | Inline in tables (attestation %, campaign progress) |
| Data table | `.tbl` in `.card` | Toolbar: search → filter → saved views → export → add. One-line cells, icon actions. |
| Inputs | `.field .label .input` | Visible label and an example placeholder |
| Switch | `.switch` | |
| Modal / drawer | `.modal`, `.drawer` | Can be opened by URL hash `#modal=…` |
| Stepper | `.stepper` | Wizards |
| Section menu | `.secmenu` | Pages with several tables (`?section=`). Chips on mobile. |
| Heatmap | `.heat` CSS grid | Coverage domain × framework, attestation department × month |
| Calendar heatmap | `.cal` | Review due dates over 12 months |
| Funnel | `.funnel` | Approval pipeline, campaign funnel |
| Risk matrix | `.risk` 5×5 grid | Exceptions likelihood × impact |
| Tracker | `.tracker` | Workflow steps |
| Timeline | `.timeline` | Version history, case activity, audit |
| Redline diff | `.diff-del/.diff-ins` | Compare and approvals |
| AI answer card | `.ai-card` | Answer, citation chips, confidence, AI label |
| States | `.state` | Empty / loading skeleton / error / success |
| Toast | `toast()` | Success, error, undo |
| Phone frame | `.phone` | Mobile gallery |

## 6. Rules
- No breadcrumbs. Lists are tables. Add and edit happen in a modal. Every string comes from i18n dictionaries.
- Logical properties only. Directional icons mirror in RTL. IDs, emails and URLs use `dir="ltr"`.
- Dark mode on every screen. Visible focus ring. AA contrast.
- Every number on a dashboard is computed from mock data and states what it counts.
