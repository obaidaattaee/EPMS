# 07 — Mockup Folder Structure

```
EPMS/
├─ docs/                      ← these planning documents
└─ mockup/
   ├─ index.html              login + persona picker
   ├─ report-followup.html    anonymous case follow-up (public)
   ├─ design-kit.html         tokens + components
   ├─ css/
   │  └─ app.css              tokens (CSS vars), component classes, dark mode, RTL fixes
   ├─ js/
   │  ├─ tw.js                Tailwind config (green/teal palette, fonts, darkMode: 'class')
   │  ├─ i18n.js              shared strings + t() + page string registration
   │  ├─ app.js               Alpine store (lang/theme/role), helpers, x-icon directive,
   │  │                       chart helpers, ring(), toast(), hash modals, formatting
   │  └─ shell.js             sidebar + header + assistant drawer + role switcher
   ├─ data/
   │  └─ mock.js              window.MOCK (all fictional data)
   ├─ app/                    tenant platform: one file per screen (≈55 files)
   │  ├─ tasks.html  library.html  search.html  document.html  assistant.html
   │  ├─ acknowledgments.html  requests.html  notifications.html  profile.html  team.html
   │  ├─ approvals.html  approval.html
   │  ├─ documents.html  new.html  editor.html  translate.html  versions.html  quiz.html
   │  ├─ publish.html  campaigns.html  campaign.html  reviews.html  import.html
   │  ├─ dashboard.html  analytics.html  exceptions.html  exception.html
   │  ├─ frameworks.html  framework.html  framework-import.html  coverage.html  control.html
   │  ├─ evidence.html  audit.html  reports.html  ai-insights.html
   │  ├─ cases.html  case.html
   │  ├─ doc-types.html  metadata.html  workflows.html  workflow.html  reminders.html  templates.html
   │  └─ onboarding.html  org.html  users.html  roles.html  security.html  hr-sync.html
   │     branding.html  integrations.html  ai-settings.html  config-history.html  subscription.html
   ├─ operator/               Platform Operator console (separate)
   │  └─ tenants.html  tenant-new.html  tenant.html  plans.html  health.html  access.html
   └─ mobile/
      └─ index.html           phone-frame gallery
```

## Page template
```html
<!doctype html>
<html lang="en" dir="ltr">
<head>
  <meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
  <title>My Tasks · EPMS</title>
  <script src="https://cdn.tailwindcss.com/3.4.16"></script>
  <script src="../js/tw.js"></script>
  <link href="https://fonts.googleapis.com/css2?family=Figtree:wght@400;500;600;700&family=Almarai:wght@300;400;700;800&family=Source+Code+Pro:wght@400;500;600&display=swap" rel="stylesheet">
  <link rel="stylesheet" href="../css/app.css">
</head>
<body x-data="page()">
  <div id="content" data-page="tasks"> …screen… </div>
  <script src="../data/mock.js"></script>
  <script src="../js/i18n.js"></script>
  <script src="../js/app.js"></script>
  <script src="../js/shell.js"></script>
  <script> STR({...}); function page(){ return {...} } </script>
  <script src="https://cdn.jsdelivr.net/npm/chart.js@4.4.1/dist/chart.umd.min.js"></script>
  <script src="https://unpkg.com/lucide@0.460.0/dist/umd/lucide.min.js"></script>
  <script src="https://cdn.jsdelivr.net/npm/alpinejs@3.14.1/dist/cdn.min.js"></script>
</body>
</html>
```

## Naming rules
- **Files**: kebab-case, named after the screen and not the role (`approvals.html`, not `approver-home.html`).
- **Page id** (`data-page`) = the file name without `.html`. The shell uses it for the active menu item and the access check.
- **i18n keys**: `section.item` for shared strings (`nav.tasks`, `st.published`) and short keys for page strings.
- **Data fields**: bilingual fields end in `_en` / `_ar` and are read through `L(obj, 'title')`.
