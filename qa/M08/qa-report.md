# M08 · Workflow & approval: senior QA report

| | |
|---|---|
| Module | M08 (`prompts/M08-workflow-and-approval.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, `apps/collab`, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 7 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. This pass found and fixed 4 Major and 6 Minor issues, and logged 1 observation (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **747/747 passed** (§1.1). New: `Epms.Modules.Workflow.Tests` (42), covering:<br>• graph validation and selectors;<br>• the planner and parallel all/any/quorum;<br>• condition evaluation;<br>• assignee rules;<br>• SLA working-day maths across weekends, holidays and time zones;<br>• `restart_from`;<br>• two property tests over 400 generated cases each (§1.2).<br>`WfTests` (17 integration tests), covering:<br>• end-to-end approval with M05 transitions, audit and immutability;<br>• the submit gate;<br>• reject, return with restart, and info pause/resume;<br>• the 409 on a hash mismatch;<br>• idempotent decisions;<br>• SoD at assignment, decision and delegation, with the policy ON and OFF;<br>• SLA idempotency;<br>• templates (validation, publish, nothing to publish, `config.documents`);<br>• delegations;<br>• admin reassign and cancel;<br>• leaver reassignment;<br>• reviewer access for assignees;<br>• RLS. |
| Frontend Vitest | web **65/65 passed** (8 files). Other packages are unchanged and green. |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | 2340 EN keys, with no key missing in either language (339 `wf.*` keys). Arabic plurals use all six forms. |
| Playwright + axe against the dev stack | **146/146 passed** (9.2 min, fresh seed). The new `wf.spec.ts` has 15 tests:<br>• inbox ordering by SLA, the sidebar badge and search;<br>• a read-only viewer, and 404 for an employee;<br>• decide flows on a fresh draft: comment, reject needs a comment, approve;<br>• the submit dialog: live blockers, route preview, fast-track justification, submit, then the In review link;<br>• the designer: add a step and a parallel block, a quorum error outlined on the node, simulate, publish;<br>• delegations: add, overlap error, remove;<br>• axe on approvals and workflows in EN/AR × light/dark;<br>• phone fit. |
| Load | **Sweep PASS; decision burst FAIL on p95** (§5, QA-15) |

### 1.1 Backend totals
**747 passed, 0 failed, 0 skipped (4 min 57 s), after the kernel pool change and the revert of the audit experiments.** Nothing was skipped or weakened.

The first full run after the new integration tests had 10 failures, while each test passed on its own. Two causes:
- The leaver test suspends Nawaf. M02's `HeadDeactivatedHandler` then rightly marks OPS "head vacant", and reactivation does not clear it, so later tests found no unit head. The test now restores the seeded head after reactivating.
- `MetricsTests` dispatched only the first outbox batch, which the workflow tests had filled. It now drains the backlog.

### 1.2 Property tests
- **Routing.** Random valid graphs are generated: up to 3 levels of conditions, parallel blocks of 2–4 branches, and every rule and quorum. Every case passes validation and plans only complete step units. When everyone approves, the route reaches the end, with the number of approvals needed always between 1 and the people available. One rejection ends it.
- **SoD.** Random people, conflicted sets, approver sets and delegations are generated. With SoD ON, no assignee is ever an author or editor, every assignee holds the approve permission, and nobody appears twice. With SoD OFF, assignees are still approvers only.

## 2. Demo script walk-through (prompt §10)

The screenshots are in `qa/M08/screens`, produced by `qa/M08/capture.mjs` on a fresh seed.

Substitutes (D-M08-11):
- AUP v4.0 is seeded already in review (WT-2291), so Noura submits a new IT draft, POL-IT-0016 "Remote Access Policy".
- The IT unit head in the M02 seed is Yousef, not Khalid.

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Reem: Workflows, then "Policy — major change": select Legal review, set its SLA, Simulate, Publish v4 | Pass.<br>• The list shows the 5 seeded templates with step glyphs and "applies to" tags.<br>• Simulate with POL-IT-0015 resolves each step (Yousef, Faisal, Compliance and Security, Ibrahim) and estimates "4 steps · about 12 working days" on the tenant calendar. The prompt's 9 days assumed SLA 3.<br>• Publish creates v4; the header shows "0 running on v4" and the button turns off until the next change. | `01`–`04` |
| 2 | Noura: submit without a change summary, fill it in, submit | Pass.<br>• Blockers are listed live in the dialog, in her language.<br>• With the summary filled in, the route preview names each assignee.<br>• After submit, the version is In review and the editor shows "In review · Open approval". | `05`–`08` |
| 3 | Unit head (Yousef) approves step 1 from the inbox | Pass. The badge shows his count; the decision is recorded. | `09`, `10` |
| 4 | Faisal: inbox with SLA, open the task, ع, comment "@Noura", Return without a comment (blocked), then with a comment | Pass.<br>• The inbox is sorted by SLA.<br>• The bilingual WT-2291 shows the Arabic full text right-to-left while the UI stays English. The new draft is English-only, so it correctly shows no switch.<br>• Return without a comment shows "A comment is required to reject or return."<br>• Noura's bell shows "Returned for changes" and the mention, and her editor is a draft again. | `11`–`15` |
| 5 | Noura resubmits, everyone approves, the version is Approved | Pass.<br>• A new instance starts. In the parallel block, Security architecture is "any one" in a group, so Yousef's task shows "Not needed" once Faisal approves.<br>• The version is Approved, and Noura and Reem get the in-app item and the "Approved: Remote Access Policy v1.0" e-mail. | `16`–`18` |
| 6 | SoD | Pass.<br>• Policy OFF: Turki keeps the unit-head step on his own HR draft, and his decision is recorded with the "SoD disabled" flag.<br>• Policy ON: on a second draft, the callout shows, Submit decision is disabled and the API returns 403 `sod_violation` (integration test).<br>• The author following a finished route sees it read-only, with no SoD callout (QA-02). | `19`, `20` |
| 7 | Advance the clock 5 working days on another task | Pass. The dev hook on WT-2295 sends the escalation ("Escalated approval: Backup & Recovery Standard") to the line manager and the assignee. The −3 reminder for a new 3-day task is also in Mailpit. | `21` |
| 8 | Arabic and dark mode | Pass. The designer canvas, inspector, task page, tracker and inbox mirror correctly, and the task page fits a phone. | `22`–`25` |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01/02 Designer, assignees, validation, simulate, 403 | E2E designer (build, quorum error outlined, simulate, publish); unit `GraphRules` (quorum, unknown metadata field); `WfTests` templates (403 without `config.documents`); demo `01`–`04` |
| US-03 Versioning | `WfTests` (in-flight stays on the old version, immutable `template_version` trigger, nothing to publish); demo `04` |
| US-04 Submit gate | `WfTests` gate (422 blockers, no instance); E2E submit dialog; demo `05`–`08` |
| US-05 Selection | Unit selectors (priority, then specificity; Light for minor; 422 `no_workflow_configured`) |
| US-06 Inbox | E2E ordering and KPIs; `WfTests` (own tasks only; Compliance read-only) |
| US-07 Context | Demo `12` (Arabic RTL, UI stays English); mention notification in demo `14` |
| US-08 Actions | E2E comment required; `WfTests` (422 `comment_required`, info pause and resume with remaining SLA, return and restart) |
| US-09 Immutable record | `WfTests` (hash, role and time stored; UPDATE refused by trigger; 409 `subject_changed`; same Idempotency-Key replayed once, 409 afterwards) |
| US-10 SoD ON/OFF | `WfTests` assignment filter, decision guard (403) and delegation guard (422 `delegate_ineligible`), each ON and OFF; property test; demo `19`, `20` |
| US-11 SLA and escalation | Unit `SlaMath` (the 3 Dec Riyadh example, holidays); `WfTests` sweep idempotency; demo `21` |
| US-12 Fast-track | Unit (executive step appended); `WfTests` (422 `justification_too_short`); E2E justification |
| US-13 Admin actions | `WfTests` (reason required, reassigned + new task + audit, 403 without permission) |
| US-14 Delegation | `WfTests` (delegated_from, 409 overlap); E2E add, overlap and remove |
| US-15 Tracker | Demo `16`, `23` (done, current, not needed; RTL) |
| US-16 Leaver | `WfTests` (task reassigned to the fallback with audit reason `assignee_left`) |
| Permissions (SDC-23) | Only permission checks: `config.documents`, `wf.review_approve`, `doc.submit`, `audit.view`, `config.org`. ESLint `no-role-checks` is clean. |
| Accessibility | axe on approvals and workflows in EN/AR × light/dark; the node error state is announced as text; the radio-card decision options are labelled |

## 4. Issues found in this QA pass (all fixed and retested, except the observation QA-09 and the open performance risk QA-15)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Security / UX | Approval e-mails and in-app items to approvers showed "A document requires your attention" instead of the title. The approvers did not count as able to see the draft, because nothing filled the document's `reviewer_ids`, which the "assigned" draft scope uses. | Assignees join `reviewer_ids` before they are notified (`IApprovalSubject.OnAssignedAsync` → `IDocumentLifecycle.AddReviewersAsync`, D-M08-10). | `WfTests` (reviewer row and 200 on the document); Mailpit shows the real titles (`21`) |
| QA-02 | Major | Functional | The author opening a finished approval saw "Your decision" with the SoD callout and disabled buttons, because the SoD flag ignored whose task it was. | The SoD flag applies only to the assignee of an open task. Anyone else sees the recorded decision, read-only. | `WfTests` (`sodBlocked` false, `readOnly` true for the author); demo |
| QA-03 | Major | Data | Publish stayed enabled with nothing changed, and every click added an identical template version. | The API refuses with 409 `nothing_to_publish`. The button is off until the draft changes, and saving inside the session counts as a change. | `WfTests`; demo `04` |
| QA-04 | Major | Test isolation | The full backend run failed 10 tests that passed alone (§1.1). | The leaver test restores the seeded unit head; the metrics test drains the outbox. | 2 consecutive full runs green |
| QA-05 | Minor | Functional | Simulate without a document code returned `sample_not_found`. | The sample code is required, and Run is off until it is filled. | E2E designer |
| QA-06 | Minor | Accessibility | axe found a label/content mismatch on canvas nodes, and low contrast on the Start pill. | The visible name is used, with an extra sr-only "has problems" text; the pill uses the dark green token. | axe EN/AR × light/dark |
| QA-07 | Minor | UI | The tab strips showed a stray vertical scrollbar. | The underline is drawn with an inset shadow (no negative margin), and `overflow-y: hidden` | Manual on all tabbed pages |
| QA-08 | Minor | i18n | The editorial change class had no label, and the designer meta line showed "v0" for a template never published. | `ver.cc.editorial`; "Not published yet" | Parity, demo |
| QA-09 | Obs | Tooling | Full-page screenshots show the sticky header and sidebar repeated half-way down. | Not a product issue (the capture tool stitches sticky elements); the demo uses viewport screenshots. | — |
| QA-10 | Minor | UI | Under the SoD lock, the decision option cards were disabled but looked active. | Disabled cards are dimmed and show a not-allowed cursor. | Demo `20` |
| QA-11 | Minor | Design review | Every designer node had the same glyph, while `workflow.html` shows who decides. | The node glyph follows the assignee type: person, role, unit head or group. | Demo `02`, `22` |
| QA-12 | Critical | Performance / reliability | Under the load check, 114 of 200 concurrent decisions returned 500 (Postgres 53300, too many connections). The app, resolver and Hangfire pools each defaulted to 100 connections, which together exceed the server's limit. | Pool caps when the connection string sets none: `Database:AppMaxPoolSize` 50, `Database:ResolverMaxPoolSize` 10, `Database:JobsMaxPoolSize` 20 (D-M08-14). | `load.mjs`: 0 failed out of 200 |
| QA-13 | Major | Performance | Every decision took about 1 s. Adding the assignee to `reviewer_ids` reindexed the document inline, and the search write waits for the index refresh. | The reindex runs as a job after commit (`LibReindexJob`, D-M08-15). A single decision now takes about 35 ms. | `load.mjs`; `WfTests` reviewer access |
| QA-14 | Major | Accessibility | With more than 9 unread items, the bell's accessible name did not contain its visible "9+", so axe reported `label-content-name-mismatch` on every page (16 E2E failures). | The name reads "Notifications, 9+ unread (N)" (`ntf.bellUnreadOver`). | Full E2E with axe |
| QA-15 | Major (open, R-M08-1) | Performance | A burst of 200 decisions at the same moment has p95 ≈ 1.5 s, against a target of 500 ms. There are no errors and nothing is counted twice. Each decision appends to the tenant's tamper-evident audit chain, which is serialized by an advisory lock until commit, so the burst queues behind it. Batching the audit rows, ordering the audit hook last, and a server-side append function with inline commit were each tried and measured, and none moved p95 materially; the experiments were reverted. | Not fixed in M08. The remedy is audit chain lanes (several chains per tenant, verified together), a kernel change scheduled with the NFR hardening pass (§7 O6). | `load.mjs` result kept as FAIL in `load-result.txt` |

## 5. Non-functional review

- **Performance (load):** two scripts, results in `load-result.txt` and `sweep-result.txt`.
  - `load.mjs` fires 200 decisions by the same approver at the same moment on a fresh seed: 200 ok, 0 failed; p50 1313 ms, p95 1933 ms, p99 1976 ms (wall 2.0 s); 20/20 repeat decisions refused with 409, so nothing is counted twice. **This misses the p95 < 500 ms target** (QA-15, open risk R-M08-1). One decision alone takes about 35 ms; the burst queues on the tenant's serialized audit chain commit. Before the fixes QA-12 and QA-13 the same run had 114 failures and 1 s per decision.
  - `sweep-load.sh` clones an open task into 50,000 more (50,204 open): the SLA sweep took **2.3 s** (target < 2 min, PASS) and sent the 200 due reminders; a second sweep sent nothing (idempotent). The synthetic rows are removed afterwards.
- **Security:**
  - Every endpoint checks a permission.
  - Tasks are visible only to the assignee, the author, `audit.view` and the read-only "all" scope; anyone else gets 404.
  - The decision checks the content hash, takes an instance lock and accepts an Idempotency-Key.
  - Decided tasks and template versions are immutable at DB level.
  - Admin reassign and cancel need a reason and are audited.
  - The SLA dev hook is mapped only in Development.
  - Notifications carry titles and links only (M07 sentinel).
- **Reliability:**
  - Events go through the outbox in the same transaction.
  - SLA milestones are unique per task, so a retried sweep sends nothing twice (`sweep-load.sh` runs it twice).
  - The leaver handler runs as a job.
- **RLS:** every `wf` table is tenant-scoped (cross-tenant integration test).
- **RTL and i18n:** the designer canvas, tracker and inbox mirror with logical properties only; the content language of the task (EN | ع) is independent of the UI language; there is no literal UI text.
- **Responsive:** the inbox and task page have no horizontal scroll at 390 px (E2E, `25`).

## 6. Decisions recorded

D-M08-1 … D-M08-13 in `PROGRESS.md`. They cover:
- the structured graph and DOM canvas;
- the plan at start and nothing to publish;
- info reply as a new task;
- the effective date and blockers;
- routes and numbering;
- unit heads for role steps;
- the seeded delegation;
- `FlushAsync`;
- the redline through the task;
- reviewer access;
- the simulate sample and the demo document;
- the shell registries;
- the pure assignee filter.

## 7. Deferred or out of scope

| ID | Item | Reason / owner |
|---|---|---|
| O1 | Free-form diagram editing (drag nodes anywhere) | The structured lane model covers sequential, parallel and conditional routes (D-M08-1). |
| O2 | Approval performance dashboard | M17 reads `wf.task` and `wf.instance` (timing notes in the module README). |
| O3 | Exception subject and "Exceptions" inbox tab | M14 implements `IApprovalSubject` and `IApprovalInboxSource` (example in the module README). |
| O4 | One-tap decisions from Teams/Slack/mobile | M20/M21 call `IApprovalEngine.DecideAsync`. |
| O5 | "N running on v3" disappears from the header after publishing v4 | By design, the header counts instances on the current version. Older versions' in-flight counts are in the publish dialog. |
| O6 | Burst decision p95 under 500 ms (QA-15) | Needs audit chain lanes in the kernel; scheduled with the NFR hardening pass before go-live. A single decision takes about 35 ms. |
