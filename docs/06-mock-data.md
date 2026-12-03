# 06 — Mock Data

All data lives in `mockup/data/mock.js` as `window.MOCK`. It is fictional, and any resemblance to real organizations is coincidental. Frameworks contain **sample structure and placeholder text only**. No real regulatory content is included, per SRS OI-05.

## Tenant
| Field | Value |
|---|---|
| Name | Nour Holding Co. / شركة نور القابضة |
| Region | KSA (Riyadh) |
| Edition / Plan | Shared SaaS / Enterprise |
| Users | 2,480 (the 25k scale is shown in the operator console totals) |
| Languages | English (default), Arabic |
| Calendar | Gregorian + Hijri |
| Subdomain | `nour.epms.example` |

## Datasets
| Collection | Count | Key fields | Notes |
|---|---|---|---|
| `orgUnits` | 12 | id, name_en/ar, parent, head, headcount | Executive Office, Finance, HR, IT, Legal, Compliance, Operations, Procurement, Sales, Marketing, Risk, Customer Care |
| `personas` | 11 | role, name_en/ar, title_en/ar, unit, initials, colour | One per role (see doc 02) |
| `users` | 40 | id, name_en/ar, unit, title, roles, source, status, lastActive | Used in tables (team, users, assignees) |
| `docTypes` | 5 | code, name, pattern, reviewMonths, workflow | POL, STD, PRC, GDL, FRM |
| `categories` | 8 | name_en/ar, icon | Information Security, HR, Finance, Legal & Ethics, Health & Safety, Procurement, Data Privacy, Operations |
| `documents` | 30 | id (e.g. `POL-IT-0012`), title_en/ar, type, category, owner, unit, version, status, classification, effective, nextReview, attest {required, rate}, frameworks, languages, translation | Covers every status, including overdue reviews, retired and restricted |
| `clauses` | 1 document fully written (POL-IT-0012) in EN + AR | key, number, text_en/ar | Used by document, editor, translate, compare |
| `versions` | 4 for POL-IT-0012 | number, class, summary, author, date, status | Timeline and compare |
| `tasks` | per role | type, doc, due, status | My Tasks content per persona |
| `workflowTasks` | 9 | id, doc, version, step, assignee, due, class, fastTrack | Approvals inbox |
| `campaigns` | 3 | name, docs, audience, due, assigned/opened/read/acknowledged | Funnel and progress |
| `exceptions` | 10 | id, doc, clause, requester, likelihood, impact, status, start, expiry, controls | Risk matrix and register |
| `frameworks` | 3 | id, name, version, authority, domains[{name, controls, mapped}], active | "Cybersecurity Controls (sample)", "Data Protection (sample)", "Internal IT Controls" |
| `controls` | ~24 | code, domain, title_en/ar, mappedDocs, coverage | Framework detail and gaps |
| `cases` | 6 | key, category, doc, anonymous, investigator, age, status | Cases |
| `audit` | 30 | at, actor, action, object, ip, hash | Audit log |
| `notifications` | 8 | type, text_en/ar, at, read | Bell and centre |
| `activity` | 12 | who, action, object, ago | Live feed |
| `trends` | 12 months | attestationRate, published, retired, aiQuestions | Charts |
| `tenants` (operator) | 8 | name, region, edition, plan, users, storageGB, status, health | Operator console |
| `services` (operator) | 6 | name, uptime90[], p95 | Health page |

## Computation rule
Dashboard figures (counts by status, attestation rates, coverage %, risk distribution) are **computed in JS from these arrays** at render time. They are never typed by hand, so every number is consistent across screens.
