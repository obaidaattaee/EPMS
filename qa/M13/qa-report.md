# M13 · Review and lifecycle: senior QA report

| | |
|---|---|
| Module | M13 (`prompts/M13-review-lifecycle.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS) |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). One Minor risk is open: the very first sweep after 5,000 documents appear at once in every tenant (R-M13-1, §5). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **933 / 933 passed** |
| New backend tests: `Epms.Modules.Rev.Tests` (15 unit tests) | • next review date across month ends and leap years (31 Aug + 6 → 28 Feb; 29 Feb 2028 + 12 → 28 Feb 2029); • stages and `Advance` never going backwards; • cycles opening at the first milestone with custom offsets; • missed milestones skipped, the latest of each family sent once, nothing before 08:00; • escalation target: the unit head, walking up when the owner is the head, none → fallback; • outcome validation (Retire needs notes); on-time and days overdue; • retention eligibility (archive after the period, purge after retention, never purge when retention is 0); • holds of every scope (document, type, department, tenant); • a grep test: no literal 90/60/30/15 in M13 code outside `ReviewDefaults.cs` and the seeder |
| New backend tests: `RevTests` (11 integration tests) | • list scope and KPIs for Policy Admin, owner, Compliance; • permission matrix allowed **and** denied (manager, employee and external get 404; owner without `review.remind` and compliance get 403 on remind/configure); • No change twice with one `Idempotency-Key` records once; • Minor and Major complete on `Pub.VersionPublished`; • Retire, undo, complete on `Pub.DocumentRetired`; • remind cooldown (once per owner per day); • the 08:00 tenant-time gate (Riyadh vs UTC); • escalation of POL-LG-0006 to the department head; • leaver with no heads → failed transfers, alert, watchdog moves them when a head exists; • retention with a hold: `skipped_hold`, release, then `purge`; approvals, attestations and audit rows untouched; • RLS on every `rev` table |
| Frontend Vitest | **apps/web 90 passed** (new `rev.test.ts`: month arithmetic for Change frequency, the 53 × 7 heatmap grid starting on Monday, stage → chip mapping), permissions 44 passed |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 3,233 keys in EN and AR (plural-aware) |
| Playwright + axe against the dev stack | **219 / 219 passed** on a fresh seed (18 new in `rev.spec`: Reem's dashboard, heatmap filter and arrow keys, No change, Retire + Undo, Remind owners, Noura's scope and Sara's 404, the document card and Change frequency, place and release a hold, the auditor read-only, 360 px × 2 with the call to action in view, axe × 8).<br>• The first full run (before the last fixes) was 218/219: Faisal's My Tasks table overflowed at 1536 px once review tasks joined the feed (#5); fixed and the whole suite rerun on a new seed |
| Load | **Pass** (§5): `/reviews` p95 435 ms for all-scope readers and 167 ms for owners over 5,023 scheduled documents; daily sweep 1.9 s per tenant |

## 2. Demo script walk-through (prompt §10)

`node qa/M13/capture.mjs` on a fresh seed; 21 screenshots in `qa/M13/screens`, each reviewed. Substitutes are listed in PROGRESS.md (D-M13-5, D-M13-6).

| Step | Screens | Result |
|---|---|---|
| 1. Reem → Reviews: due in 30 = 4, due in 90 = 8, overdue 2 (+1 this week), on time 88 % with a rising line; the calendar shows the next 12 months with the overdue day in red; the list puts the two overdue reviews first | `01` | ok |
| 2. A heatmap day (28 Dec) filters the list to POL-HR-0008; Clear day returns | `02` | ok |
| 3. Remind owners: "Reminders sent to 6 owners (4 already reminded today)" (the seed marks today's scheduled reminders as sent); again: "Every owner here was already reminded today." | `03`, `04` | ok after fix #6 |
| 4. Fast-forward POL-OP-0003 by 30 days (dev sweep, D-M13-6): overdue 23 days, "Escalated to dept. head" | `05` | ok |
| 5. Noura opens the reminder deep link: the outcome modal opens on her document; No change → "next review on 13 Dec 2027"; the document card shows it | `06`–`08` | ok |
| 6. Major revision on POL-FN-0005: the draft opens in the editor as v4.0 (major, from 3.0) | `09`, `10` | ok |
| 7. Retire POL-RK-0001 with a reason: info toast with Undo; Undo → "Retirement undone", the review is back | `11`–`13` | ok |
| 8. Tenant Admin deactivates Dana (Compliance, D-M13-5): her documents now belong to Omar (Compliance head); Omar's inbox shows three "You now own …" | `14`, `15` | ok |
| 9. Omar places a hold on the Policy type; retention run: `skipped_hold` for POL-LG-0009 v1.0 (held), `purge` for PRC-FN-0003 v1.0, `archive` for POL-IT-0004 v2.0 (archiving is allowed under a hold, REV-05); "Purges skipped" 0 → 1 (`qa/M13/retention-run.json`) | `16`–`18` | ok after fix #4 |
| Arabic dark Reviews, Arabic light Legal holds, Reviews at 375 px | `19`–`21` | ok after fixes #2, #3 |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| REV-01 Schedule and frequency | Unit date math; `RevTests` schedule override (own docs only where the type allows, `review_override_not_allowed`); E2E Change frequency on POL-OP-0003 (24 months) and the document card |
| REV-02 Reminders and escalation | Unit milestones; `RevTests` sweep idempotency, tenant-time gate, escalation target; demo `05` |
| REV-03 Outcomes | `RevTests` No change idempotency, Minor/Major completion on publish, Retire + undo; E2E No change and Retire + Undo; demo `06`–`13` |
| REV-04 Dashboard | `RevTests` KPIs; E2E KPIs, heatmap filter and arrow-key navigation, Remind owners; axe in EN/AR × light/dark with the modal open |
| REV-05 Retention and legal hold | Unit eligibility and hold scopes; `RevTests` hold → `skipped_hold` → release → `purge`, other modules' rows untouched; E2E place and release a hold, auditor read-only; dry run (`?dryRun=true`) gives the same actions without changes (demo `retention-run.json`) |
| REV-06 Ownership transfer | `RevTests` leaver with failed transfers, alert and watchdog; demo `14`, `15` |
| Permission matrix (10 roles) | `RevTests` matrix (allowed and denied); catalogue + role templates + `docs/srs-permission-matrix.yaml`; nav snapshot test |
| Responsive / a11y | E2E 360 px on both pages (no sideways scroll, the call to action visible); heatmap keyboard (arrows, Home/End, mirrored in RTL); radio-card outcome options |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Major | `/reviews` p95 was about 1 s with 5,000 documents and 20 concurrent readers: every call loaded all schedules and the full document rows | Lib `ListBriefsAsync` reads only the list columns and filters owners in the database; open cycles are read once | Load §5: p95 435 ms / 167 ms |
| 2 | Major | At 375 px the "Record outcome" button sat outside the card (the table scrolled sideways) | Below 640 px the due date moves under the title and the column is hidden | E2E 360 px: button in view, no sideways scroll in the table; demo `21` |
| 3 | Major | The legal-hold screens said a hold stops archiving; the SRS (REV-05) and the job only stop purging, and the run archived a held policy version | The subtitle, callout and Place hold warning now say purging stops and archived versions stay readable (EN/AR) | Demo `16`–`20` |
| 4 | Major | The ownership watchdog returned 500: it published an event outside a unit of work | Publishing moved inside the unit of work (watchdog and leaver handler) | `RevTests` leaver |
| 5 | Major | Faisal's My Tasks table overflowed at 1536 px once review tasks joined the feed ("Periodic review" was the widest task label) | The task label is "Review" / "مراجعة", like its tab | `prt.spec` Faisal at 1280/1440/1536 |
| 6 | Minor | Remind owners a second time said "Reminders sent to 0 owners" | An info toast "Every owner here was already reminded today." | Demo `04` |
| 7 | Minor | "Items preserved" showed 0 for the HR hold: it counted only archive candidates | It counts every unpurged version in scope | Demo `17` |
| 8 | Minor | axe: the heatmap used `role=grid` without rows; the record buttons' accessible name did not contain their visible text | `role=group` with a label; "Record outcome for {code}" | axe × 8 |
| 9 | Minor | Arabic weekday labels overlapped the heatmap | Wider label column | Screenshot `19` |
| 10 | Minor | The subtitle read "90, 60, & 30" | `Intl.ListFormat` long style ("90, 60, and 30" / "90 و60 و30") | Screenshots `01`, `19` |
| 11 | Minor | Re-running `rev.spec` failed the No change test (the seeded review was already recorded) | The test uses whichever of two spare reviews is still open | `rev.spec` run twice |

## 5. Non-functional

| Area | Result |
|---|---|
| Performance (load) | `node qa/M13/load.mjs 5000 600 20`: 5,023 scheduled documents in one tenant, 20 requests in flight. `GET /reviews` all-scope p50 304 / p95 435 ms (window 1,819 rows, page 200); owners p95 167 ms; KPIs p95 371 ms; calendar p95 356 ms. Daily sweep (next five days) 1.5–1.9 s per tenant, about 60 sends a day → 500 tenants at 20 parallel tenant jobs ≈ 0.8 min (target < 10 min). A rerun of the same day sends nothing. |
| R-M13-1 (Minor, open) | The **first** sweep after 5,000 documents appear at once (a bulk import) opened 1,451 cycles and wrote 3,835 reminder rows in 27.4 s for one tenant; if all 500 tenants did that in the same hour it would take about 11 min at 20 parallel jobs. Nothing is lost: the next hourly run picks up the rest. Revisit with batched transactions in M20/M23. |
| Security | Permissions only (SDC-23); no review scope → 404 (no existence leak); remind and configure → 403; RLS on all `rev` tables; holds and releases audited with a reason; the real retention run is dev-only, the dry run needs `retention.legal_hold`; dev sweep and watchdog endpoints only in Development. |
| Data safety | Purge keeps a tombstone (version row, label, hash); approvals, attestations and the audit trail are never touched (`RevTests`); completed outcomes are immutable (trigger). |
| i18n / RTL | All text through i18n (3,233 keys, parity ok); Arabic plurals; heatmap and keyboard mirrored in RTL; dates in the tenant time zone. |
| Accessibility | axe clean (serious/critical) on `/reviews` with the outcome modal and `/legal-holds` with Place hold, EN/AR × light/dark; heatmap keyboard; 44 px touch targets on phones. |
| Configuration | Offsets, escalation, archive and purge periods come from M02 settings and `rev.type_rule` (grep test). |

## 6. Open items (not blocking)

- R-M13-1 (above).
- The "fast-forward" in the demo is a per-cycle dev sweep, not a global dev clock (D-M13-6).
- The reminder email is opened by deep link in the demo; Mailpit delivery itself is covered by M07.
- Reports and evidence packs that read `IReviewQuery` / `IRetentionQuery` arrive with M17/M18; tenant purge with M19.
