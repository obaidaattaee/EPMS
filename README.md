# EPMS

Enterprise Policy Management System: a bilingual (Arabic / English), multi-tenant platform for authoring, approving, publishing, attesting and mapping policies.

This repository holds the **planning docs** and a **clickable frontend-only mockup**. It contains no backend and no database.

| Folder | Contents |
|---|---|
| [`docs/`](docs/README.md) | Mockup plan: tech stack, personas, design system, sitemap, screen inventory, mock data, roadmap |
| [`mockup/`](mockup/index.html) | 65 static HTML pages built with Tailwind CSS, Alpine.js, Chart.js and Lucide, with fictional data |

## Run the mockup
Open `mockup/index.html` in a browser, or serve it locally:

```bash
python -m http.server 5190 --directory mockup
```

Then open http://localhost:5190, pick a persona and explore. The header lets you switch role, language (EN/ع) and theme.
