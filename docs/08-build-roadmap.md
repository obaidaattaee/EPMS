# 08 — Build Roadmap

Order: **plan → all code for the milestone → browser check → owner review**. Each milestone ends with a check in the browser at phone, tablet and desktop widths, in dark mode and in Arabic/RTL.

| Milestone | Scope | Screens |
|---|---|---|
| **M0 Foundation** | Tokens, Tailwind config, i18n, Alpine store, shell with role-filtered sidebar, role switcher, language/theme toggles, chart helpers, states, design kit, mock data | `design-kit.html`, `index.html` |
| **M1 Employee journey** | Task-first home and the full read → quiz → acknowledge flow | tasks, library, search, document, assistant, acknowledgments, requests, notifications, profile, report-followup |
| **M2 Authoring & approval** | Draft to approved | documents, new, editor, translate, versions, quiz, approvals, approval |
| **M3 Publishing & lifecycle** | Publish, attest and review | publish, campaigns, campaign, reviews, import, team |
| **M4 Compliance** | The "wow" dashboards and evidence | dashboard, analytics, exceptions, exception, frameworks, framework, framework-import, coverage, control, evidence, audit, reports, ai-insights, cases, case |
| **M5 Configuration** | Policy admin and tenant admin settings | doc-types, metadata, workflows, workflow, reminders, templates, onboarding, org, users, roles, security, hr-sync, branding, integrations, ai-settings, config-history, subscription |
| **M6 Operator & mobile** | Vendor console and phone frames | operator/*, mobile/index |
| **M7 QA pass** | Full checklist (doc 10) on every screen and every role | all |

## After the mockup
1. The owner approves the mockup screen by screen.
2. Research and choose the production stack (separate decision record).
3. The real frontend copies the approved mockup exactly: sections, order, density and visuals.
