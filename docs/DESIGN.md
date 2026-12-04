---
name: EPMS
version: 2.0
basis: "Adapted from the MongoDB DESIGN.md at getdesign.md/mongodb (an independent analysis, not affiliated with MongoDB). Re-targeted from a marketing site to a dense, bilingual enterprise app."
colors:
  primary: "#00ED64"          # bright green — primary CTA fill only
  primary-hover: "#00B545"
  primary-pressed: "#008C34"
  on-primary: "#001E2B"       # text on green is always ink
  green-dark: "#00684A"       # links, active tab, progress, focus, selected
  green-mid: "#00A35C"
  green-soft: "#C3F0D2"
  feature: "#E3FCEF"          # pale mint: selected / featured surface
  teal-deep: "#001E2B"        # sidebar, hero band, toasts, code, tooltips
  teal: "#003D4F"
  canvas: "#FFFFFF"
  bg: "#F9FBFA"
  surface-3: "#F4F7F6"
  hairline: "#E1E5E8"
  hairline-soft: "#ECEFF1"
  hairline-strong: "#C1CCD6"
  hairline-dark: "#1C2D38"
  ink: "#001E2B"
  charcoal: "#1C2D38"
  slate: "#3D4F5B"
  steel: "#5C6C7A"
  stone: "#7C8C9A"
  muted: "#A8B3BC"
  success: "#00A35C"
  warning: "#E9A100"
  warning-bg: "#FFF8E0"
  warning-text: "#946F3F"
  danger: "#DB3030"
  danger-bg: "#FFEAE5"
  danger-text: "#970606"
  info: "#016BF8"
  info-bg: "#E1F7FF"
  info-text: "#083C90"
  violet: "#7B3FF2"           # AI label, Under Revision
  orange: "#FA6E39"
  pink: "#F06BB8"
  blue: "#3D4F9F"
typography:
  family: "Figtree (Latin), Almarai (Arabic), Source Code Pro (IDs, code)"
  page-title: { size: 28px, weight: 500, line: 1.25, tracking: -0.5px }
  section-title: { size: 22px, weight: 500, line: 1.35 }
  card-title: { size: 16px, weight: 600, line: 1.4 }
  body: { size: 14px, weight: 400, line: 1.55 }
  reading: { size: 15px, weight: 400, line: 1.75 }
  table: { size: 13px, weight: 400, line: 1.5 }
  button: { size: 14px, weight: 600, line: 1.3 }
  badge: { size: 12px, weight: 600 }
  eyebrow: { size: 11px, weight: 600, tracking: 1px, case: uppercase }
  kpi: { size: 28px, weight: 500, tracking: -0.5px }
spacing: { xxs: 4px, xs: 8px, sm: 12px, md: 16px, lg: 20px, xl: 24px, xxl: 32px, xxxl: 40px }
rounded: { xs: 4px, sm: 6px, md: 8px, lg: 12px, xl: 16px, xxl: 24px, full: 9999px }
---

# EPMS Design Language

EPMS uses a **deep teal + bright green** visual language: white working surfaces, 1 px hairlines, flat 12 px cards and pill buttons. It is calm and precise, like a developer tool, not a marketing page. The basis is the MongoDB DESIGN.md. This file adapts it to a dense, bilingual (English first, Arabic second) enterprise app with dark mode.

The mockup implements it in `mockup/css/app.css` and `mockup/js/tw.js`, and the live reference is `mockup/design-kit.html`. The production React app (`packages/ui`) must use these tokens.

## Principles
1. **Flat by default.** Cards and tables have a hairline border and **no shadow**. Shadows are only for things that float: dropdowns, modals, toasts.
2. **One bright green per view.** `primary` (#00ED64) fills the single main action on a screen. Everything else is outlined, ghost or a link. Never use green for body text or large areas.
3. **Text on green is ink** (#001E2B), never white.
4. **Dark teal frames, white works.** The sidebar and the optional greeting hero band are `teal-deep`. The work happens on white `canvas` surfaces.
5. **No decoration that looks generated:** no gradients, glows, glass or blur, sparkle patterns, or tilted cards.
6. **Calm type.** Headings are weight 500 with slight negative tracking. 600 is only for buttons, card titles and badges. Arabic uses 600 for headings and no tracking.

## Colour roles
| Role | Light | Dark | Notes |
|---|---|---|---|
| Page background | `bg` #F9FBFA | #00141D | |
| Card / modal surface | `canvas` #FFFFFF | #001E2B | |
| Subtle section, table header | #F9FBFA / #F4F7F6 | #062634 / #0B2D3B | |
| Border | `hairline` #E1E5E8 | #1C2D38 | Inputs use `hairline-strong` #C1CCD6 |
| Text | `ink` #001E2B | #E8EDEB | |
| Secondary / muted text | `slate` #3D4F5B / `steel` #5C6C7A | #C1CCD6 / #A8B3BC | |
| Primary action | `primary` #00ED64 + ink text | same | |
| Links, active tab, focus, progress | `green-dark` #00684A | #00ED64 | |
| Selected / featured | `feature` #E3FCEF + 2 px #00ED64 border | rgba(0,237,100,.08) | Option cards, chosen plan |
| Sidebar | `teal-deep` #001E2B | #00141D | Active item: 10% green fill + 3 px green start bar |

### Status chips (document lifecycle)
| Status | Tone | Light (bg / text) |
|---|---|---|
| Draft | grey | #F4F7F6 / #3D4F5B |
| In Review | warning | #FFF8E0 / #946F3F |
| Approved | info | #E1F7FF / #083C90 |
| Published | success | #E3FCEF / #00684A |
| Under Revision | violet | #F1EAFE / #5A2BB8 |
| Retired | slate | #F4F7F6 / #5C6C7A |
| Archived | dark | #001E2B / #00ED64 |
| Superseded | outline | transparent / #5C6C7A, hairline-strong border |
| **Overdue** (flag) | danger | #DB3030 icon + text |

### Chart palette (fixed order)
`#00684A` green-dark · `#016BF8` blue · `#00A35C` green-mid · `#7B3FF2` violet · `#FA6E39` orange · `#F06BB8` pink · `#A8B3BC` grey · `#3D4F9F` indigo. Status charts use the semantic colours. Grid lines are rgba(0,30,43,.06). Tooltips are `teal-deep`.

## Shape and elevation
| Token | Value | Use |
|---|---|---|
| `rounded.xs` | 4 px | Tags, AI label |
| `rounded.sm` | 6 px | Icon tiles (small), citation chips |
| `rounded.md` | 8 px | Inputs, search, ghost buttons, nav items, icon tiles |
| `rounded.lg` | 12 px | Cards, hero band, dropdowns, toasts, option cards |
| `rounded.xl` | 16 px | Modals |
| `rounded.full` | 9999 px | **All buttons**, status chips, pill tabs, icon buttons, pagination |

| Level | Shadow | Use |
|---|---|---|
| 0 | none + hairline border | Cards, tables, tiles (default) |
| 1 | `0 1px 2px rgba(0,30,43,.04)` | Hovered interactive card |
| 2 | `0 4px 12px rgba(0,30,43,.08)` | Popovers |
| 4 | `0 16px 48px -8px rgba(0,30,43,.16)` | Modals, dropdowns, toasts |

The modal backdrop is a flat rgba(0,30,43,.5), with no blur.

## Components
- **Buttons:** pill, height 40 (sm 32, lg 44), padding 0 20 px, 14 px/600.
  - Primary: green fill, ink text, pressed #008C34.
  - Secondary: transparent, `hairline-strong` border, ink text. Hover darkens the border.
  - Ghost: 8 px radius, no border.
  - Danger: #DB3030 fill, white text.
  - On dark: green primary, or an outline with a #3D4F5B border.
- **Inputs:** 40 px tall, 8 px radius, `hairline-strong` border. Focus is a `green-dark` border plus a 1 px ring.
- **Tabs:** underline tabs (active = `green-dark` text and 2 px underline) for page sections. **Pill tabs** (active = ink fill, white text) for filters and segmented choices.
- **Cards:** white, hairline, 12 px. Header 16/20 px padding with a bottom hairline. Title 16/600.
- **Tables:** 11 px uppercase eyebrow headers on `surface-2`, 12 px row padding, `hairline-soft` row dividers, IDs in Source Code Pro. Arabic headers aren't uppercased or tracked.
- **Hero band** (My Tasks, Dashboard only): flat `teal-deep`, 12 px radius, white text, bright-green figures/labels, stat tiles with a `hairline-dark` border.
- **Callout:** surface-2, hairline, 3 px `green-dark` start border.
- **AI content:** `ai-label` (violet, 4 px, uppercase eyebrow). AI panels are a white card with a 3 px violet start bar. No gradients.
- **Citation chip:** `feature` fill, `green-soft` border, `green-dark` text.

## Typography
- **Figtree** stands in for the original's Euclid Circular A, which is a paid font. Figtree is a free, geometric, open-licence font with a similar feel. If the company licenses Euclid Circular A, swap the family name; the type scale stays the same.
- **Almarai** for Arabic (`html[lang="ar"]`), with the same scale, weight +100 on headings and no letter-spacing.
- **Source Code Pro** for document IDs, clause numbers, code and API keys.
- All fonts are self-hosted in production (no Google Fonts calls on-prem).

## Do / Don't
**Do**
- Keep one green primary button per view (a modal counts as its own view).
- Use pills for every button and status chip.
- Put numbers in tabular figures.
- Use logical properties so RTL mirrors automatically.

**Don't**
- Don't use white text on bright green.
- Don't use shadows on resting cards.
- Don't use gradients, glow or blur.
- Don't use the bright green as text on white (fails contrast). Use `green-dark`.
- Don't add new accent colours outside the chart and status palettes.

## Brand note
These are MongoDB's recognisable colours. EPMS keeps the system (structure, scale, shapes) and must keep **its own logo, name and favicon**. Before a public launch, consider shifting `primary` (for example to a slightly different green) so the product isn't mistaken for MongoDB.
