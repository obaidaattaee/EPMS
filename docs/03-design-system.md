# 03 — Design System

The live version of this page is `mockup/design-kit.html`. Every screen is built only from the tokens and components listed here.

## 1. Visual language
**Source of truth: [DESIGN.md](DESIGN.md)** (v2, 4 Dec 2026). It is adapted from the MongoDB DESIGN.md: deep teal + bright green, white surfaces, hairline borders, flat 12 px cards, pill buttons. It replaces the earlier navy/gold style. Tokens live in `mockup/css/app.css` (CSS variables, redefined under `.dark`) and `mockup/js/tw.js` (Tailwind `brand-*` = green/teal ramp, `ink-*` = text scale).

| Token | Light | Dark | Use |
|---|---|---|---|
| `--primary` | `#00ED64` | `#00ED64` | Primary button fill only (ink text) |
| `--brand` / `--brand-ink` | `#00684A` | `#00ED64` / `#71F6BA` | Links, active tab, progress, focus |
| `--feature` | `#E3FCEF` | green 8% | Selected / featured surfaces |
| `--bg` | `#F9FBFA` | `#00141D` | Page background |
| `--surface` | `#FFFFFF` | `#001E2B` | Cards, modals |
| `--border` | `#E1E5E8` | `#1C2D38` | Hairlines |
| `--text` | `#001E2B` | `#E8EDEB` | Body text |
| `--muted` | `#5C6C7A` | `#A8B3BC` | Secondary text |
| success / warning / danger / info / violet | `#00A35C` / `#E9A100` / `#DB3030` / `#016BF8` / `#7B3FF2` | brighter variants | Status semantics |
| `--sidebar` | `#001E2B` | `#00141D` | Sidebar, hero band |

**Chart palette (fixed order):** `#00684A`, `#016BF8`, `#00A35C`, `#7B3FF2`, `#FA6E39`, `#F06BB8`, `#A8B3BC`, `#3D4F9F`. Status charts always use the semantic colours.

## 2. Typography
- **Latin:** Figtree 400–700 (a free stand-in for Euclid Circular A). **Arabic:** Almarai 400–700. **Mono:** Source Code Pro for IDs and clause numbers. The font switches with `html[lang]`.
- **Scale:**

| Size / weight | Use |
|---|---|
| 11 / 600 uppercase, 1 px tracking | Table headers, eyebrows |
| 12 / 600 | Chips, badges |
| 13 | Tables |
| 14 | Body |
| 15 / 1.75 line | Document reading |
| 16 / 600 | Card titles |
| 22 / 500 | Modal titles |
| 28 / 500, -0.5 px | Page title, KPI numbers |

- Tabular figures for numbers. Arabic headings use weight 600 and no tracking.

## 3. Spacing, radius, elevation
- **Spacing:** 4 px grid (4, 8, 12, 16, 20, 24, 32, 40). Page padding 16 px on mobile, 24 px on desktop. Grid gap 16 px.
- **Radius:**

| Radius | Use |
|---|---|
| 4 | Tags, AI label |
| 8 | Inputs, search, nav items, ghost buttons |
| 12 | Cards, hero band, dropdowns, toasts |
| 16 | Modals |
| pill | All buttons, chips, pill tabs, icon buttons |
| 42 | Phone frames |

- **Elevation:** cards are flat, with a 1 px hairline and no shadow. Interactive cards darken their border on hover. Only overlays (dropdowns, modals, toasts) get a shadow. The backdrop is flat, with no blur.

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
| App shell | `js/shell.js` | Dark teal sidebar grouped by job and filtered by role. Collapses into a drawer under 1024 px. |
| Header | shell | Global search (⌘K), AI assistant, notifications, EN/ع, theme, role switcher, avatar |
| Hero band | `.hero` | Flat dark-teal greeting band with key personal figures (My Tasks, Dashboard) |
| Button | `.btn .btn-primary/.btn-secondary/.btn-ghost/.btn-danger` | Pills. One green primary per view, with ink text. Delete is always red. |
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
