# 09 — Inspiration and Visual References

Research done on 3 Dec 2026 before designing (design gate, step 1). We take ideas only, never copy designs or assets.

## 1. References and what we take from each
| # | Reference | Link | What we take |
|---|---|---|---|
| 1 | NAVEX PolicyTech / NAVEX One (category leader) | https://www.navex.com/products/policytech-policy-procedure-management-software | Tasks-first home, activity dashboard, attestation tracking, and AI summaries of policies for reviewers |
| 2 | ConvergePoint / Ideagen Compliance | https://www.trustradius.com/compare-products/convergepoint-policy-management-software-vs-navex-one | The full lifecycle (draft → review → approve → distribute → attest) shown as one visible pipeline |
| 3 | Drata dashboard: readiness per framework | https://help.drata.com/en/articles/13259515-dashboard-overview-new-experience | **Framework readiness cards** with % ready, controls remaining and a progress bar. Frameworks at 0% are hidden. |
| 4 | Drata dashboard redesign case study | https://monicycle.github.io/portfolio/DrataDash.html | Lead with audit readiness by framework, flag failures, surface upcoming tasks, and make it responsive because managers check on phones |
| 5 | Vanta vs Drata (G2 reviews) | https://www.g2.com/compare/vanta-vs-drata | Users prefer a dashboard that **tracks status without flooding** them with data. Restraint over noise. |
| 6 | SmartSuite: GRC dashboards by role | https://www.smartsuite.com/grc-foundation/design-grc-dashboards-role-board-executive-owner-auditor-operator | **One data source, different dashboards per role** (executive, owner, auditor, operator). Write each dashboard's purpose first. |
| 7 | SmartSuite: dashboards without noise | https://www.smartsuite.com/grc-foundation/grc-dashboards-reporting-risk-controls-issues-and-evidence-without-creating-noise | Avoid meaningless red/amber/green heatmaps. Link figures to the source records and evidence (drill-down). |
| 8 | ServiceNow Risk & Compliance dashboard | https://www.servicenow.com/docs/r/yokohama/security-management/grc-ced-risk-compliance-db-reports.html | Visual vocabulary: line charts, donuts, lists and heatmaps, with role-based visibility |
| 9 | FusionCharts: dashboard best practices | https://www.fusioncharts.com/blog/dashboard-design-best-practices/ | Order: **KPI cards → trend charts → breakdowns → tables**. Bright colour only for alerts. Accessibility. |
| 10 | Wavespace: SaaS dashboard design | https://www.wavespace.agency/blog/how-to-design-saas-dashboard | Every KPI compared to a baseline (▲/▼ vs last period). One primary chart per view, not competing equals. |
| 11 | SaaSFrame: 2026 dashboard patterns | https://www.saasframe.io/blog/the-anatomy-of-high-performance-saas-dashboard-design-2026-trends-patterns?1547ecc4_page=1 | Modular cards, high-level for managers and granular tables for analysts |
| 12 | DEV: SaaS dashboard trends 2026 | https://dev.to/thekitbase/saas-dashboard-design-trends-in-2026-with-examples-121m | **Live activity feed next to aggregates**, one accent colour, and a polished dark theme |
| 13 | Saudi DGA "Platform Code" unified design system | https://arabnews.com/node/2579757/amp | Arabic-first accessibility, consistent terminology, responsive. Relevant for KSA government buyers. |
| 14 | DGA UI (community theme) | https://cdn.jsdelivr.net/npm/sdga-ui@1.0.37/README.md | Confirms **IBM Plex Sans Arabic** as the expected Arabic typeface and `dir="rtl"` mirroring |

## 2. Design direction ("wow, but clear")
1. **Dark-teal hero band** on My Tasks and the Dashboard: a personal greeting, today's date in Gregorian and Hijri, and 3–4 headline figures in large type over a subtle gradient with a geometric pattern.
2. **KPI row**: 4–6 tiles. Each has a coloured icon tile, a big number, a trend vs last period and a sparkline.
3. **One primary chart per dashboard**, with supporting charts in a 2–3 column grid underneath.
4. **Every figure is clickable** and drills into the filtered table.
5. **Activity feed** beside the charts ("Sara acknowledged POL-HR-0003 · 2 min ago").
6. **Role-specific dashboards** from the same data (executive, compliance, manager-team, owner-own-docs, auditor).
7. Polished **dark mode** with deep teal surfaces and the same chart palette.
8. **Restraint**: generous alignment and fixed meaning per colour. No decoration cards.

## 3. Chart and indicator catalogue (where each is used)
| Visual | Library / technique | Used on |
|---|---|---|
| KPI tile + sparkline | Chart.js line (no axes) | Every dashboard, My Tasks, Team, Operator |
| Ring progress | SVG | Compliance score, campaign progress, my completion, framework readiness cards |
| Half-doughnut gauge | Chart.js doughnut (180°) | Overall compliance index, AI answer rate, SLA adherence |
| Donut with centre total | Chart.js doughnut | Documents by status, exceptions by risk, cases by status |
| Stacked bar (horizontal) | Chart.js bar | Attestation by department (completed / in progress / overdue) |
| Grouped / stacked column | Chart.js bar | Documents published vs retired per month, approvals by step |
| Line / area trend with target line | Chart.js line + dashed target | Attestation rate over 12 months, AI questions per week, platform API latency |
| Radar | Chart.js radar | Framework coverage by domain |
| Bubble / scatter risk matrix | Chart.js bubble + 5×5 CSS matrix | Exceptions likelihood × impact |
| Polar area | Chart.js polarArea | Violation categories |
| Heatmap grid | CSS grid with colour scale | Coverage domain × framework, attestation department × month, user activity hour × weekday |
| Calendar heatmap | CSS grid (GitHub style) | Review due dates over the next 12 months |
| Funnel | CSS trapezoids | Approval pipeline (Draft → In Review → Approved → Published), campaign (Assigned → Opened → Read → Acknowledged) |
| Bullet / progress bars | CSS | SLA vs target, quotas (80% / 100% warnings), framework readiness |
| Leaderboard bars | CSS | Top/bottom departments, approver turnaround |
| Timeline | CSS | Version history, case activity, audit chain |
| Workflow tracker | CSS | Approval steps |
| Live activity feed | List | Dashboard, tenant health |
| Status chips + overdue flags | CSS | All tables |
| Uptime bars (90 days) | CSS | Operator platform health |
| Hash-chain badge | CSS | Audit log integrity |
