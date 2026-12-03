# 10 — Verification Checklist (definition of done per screen)

## Every screen
- [ ] Opens from the sidebar **and** by direct URL (including `?id=`, `?section=`, `#modal=`).
- [ ] Looks right at **390 px** (phone), **768 px** (tablet) and **≥1280 px** (desktop). There is no horizontal page scroll, and tables fit their card.
- [ ] **Dark mode**: every surface, chart, chip and border uses tokens, and nothing stays white.
- [ ] **Arabic / RTL**: layout mirrors, directional icons flip, Arabic font loads, and IDs, emails and URLs stay LTR. No untranslated strings.
- [ ] **Four states** are reachable: empty, loading skeleton, error with retry, success toast.
- [ ] **Role switcher**: the page shows the right sections and buttons for each allowed role, and the "not available" state for the others.
- [ ] Every input has a visible label and an example placeholder. Pick-lists start empty.
- [ ] Keyboard: tab order is logical, focus is visible, modals trap focus and close with Esc.
- [ ] AA contrast in both themes.
- [ ] No console errors.

## Dashboards
- [ ] Every number is computed from `MOCK` and labelled with what it counts and its period.
- [ ] Every KPI shows a trend vs the last period.
- [ ] Charts redraw on theme and language change, and RTL charts start from the right.
- [ ] Clicking a figure opens the filtered table.

## Lists
- [ ] Toolbar order: search → filter → saved views → export → add.
- [ ] Cells stay on one line, with details in tooltips. Row actions are icon buttons and delete is red.
- [ ] Add/edit opens a modal, and edit opens the same modal filled in.

## Flows to click through end to end
1. Employee: My Tasks → document → read-proof → quiz → acknowledge → My Acknowledgments updated.
2. Employee: request an exception, and report a concern anonymously → case key → follow-up page.
3. Author: new document → editor → AI suggestion → submit (validation) → approver approves → policy admin publishes → audience count → confirmation for more than 500 users.
4. Compliance: dashboard → framework → coverage heatmap → control evidence → evidence pack.
5. Tenant admin: onboarding wizard → SSO → users → roles.
6. Operator: new tenant wizard → tenant detail → suspend.
