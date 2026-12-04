# 01 — Tech Stack

## Goal
Show the whole product as a clickable mockup with the **simplest possible tooling**. There is nothing to install, no build step and no backend. Anyone can open it by double-clicking a file.

## Selection criteria
| # | Criterion | Weight |
|---|---|---|
| 1 | Zero install. It runs from disk (`file://`) in any modern browser. | Must |
| 2 | First-class RTL (logical properties) and dark mode | Must |
| 3 | Easy to read and edit by any developer, using plain HTML | Must |
| 4 | Good-looking charts for the dashboards | Must |
| 5 | Enough interactivity for modals, tabs, wizards, filters and role/language switching | Must |
| 6 | Pages can later be copied 1:1 into the real frontend | Should |

## The stack
| Layer | Choice (pinned version) | Why |
|---|---|---|
| Markup | Plain HTML5, **one file per screen** | Every screen has its own URL. Easy to review and share. |
| Styling | **Tailwind CSS 3.4.16** via Play CDN (`https://cdn.tailwindcss.com/3.4.16`), with the green/teal palette set in `js/tw.js` (see DESIGN.md) | Utility classes. Logical `ms-/me-/ps-/pe-/start-/end-` give RTL for free, and `darkMode: 'class'` gives the dark theme. |
| Design tokens | CSS custom properties in `css/app.css` (`--c-*`), redefined under `.dark` | One source for colours. Component classes (`.btn`, `.card`, `.chip`, `.tbl`…) read the tokens. |
| Interactivity | **Alpine.js 3.14.1** (jsDelivr) | Behaviour in HTML attributes: tabs, modals, drawers, wizards, filters, reactive language/role switching. Tiny and needs no build. |
| Charts | **Chart.js 4.4.1** (jsDelivr) | Donut, bar, line and radar charts. Redraws on theme or language change. |
| Icons | **Lucide 0.460.0** (unpkg UMD) | One consistent outline icon set, rendered through a small `x-icon` Alpine directive. |
| Fonts | Google Fonts: **Figtree** (Latin), **Almarai** (Arabic), **Source Code Pro** (IDs) | Matching weights in both scripts. |
| Mock data | `data/mock.js` sets `window.MOCK` | Works over `file://`, where `fetch()` of JSON files is blocked. |
| i18n | `js/i18n.js` holds the shared strings. Each page registers its own strings as `key: ['English', 'عربي']` pairs. | No hard-coded visible text. Switching language flips `lang`/`dir` instantly without a reload. |
| Shared shell | `js/shell.js` injects the header, sidebar, role switcher, assistant drawer and toasts into every page | One shell, never copied into each page. |
| Preferences | `localStorage` for role, language and theme, with every access wrapped in try/catch | Choices survive across pages. Falls back to defaults if storage is blocked. |
| Local server (optional) | `python -m http.server 5190` | Only for clean `http://` URLs. Not required. |

## Rejected options
| Option | Why not |
|---|---|
| React / Vue + Vite / Next.js | Needs Node, npm and a build. Too heavy for a mockup, and the owner asked for simple tools. |
| Bootstrap | Weaker RTL story (needs a separate RTL build). More generic look. |
| Component libraries (MUI, Ant, PrimeVue) | Lock-in, heavy, and harder to restyle to the EPMS brand. Not needed for static screens. |
| Figma only | Not clickable in a real browser, and does not prove RTL or responsive behaviour with real data lengths. |

## How it fits together
```
page.html
 ├─ <head>  Tailwind CDN → js/tw.js (palette) → fonts → css/app.css
 └─ <body x-data="page()">
      <div id="content"> …screen markup… </div>
      data/mock.js     → window.MOCK
      js/i18n.js       → shared strings + t()
      js/app.js        → Alpine store (lang, theme, role), helpers, x-icon, charts, toasts
      js/shell.js      → wraps #content with sidebar + header (filtered by role)
      inline <script>  → page strings + page() component
      Alpine.js        → starts last
```

## Running
- **Double-click** `mockup/index.html`, or
- serve it over HTTP by running the command below inside `mockup/`:

```bash
python -m http.server 5190
```
