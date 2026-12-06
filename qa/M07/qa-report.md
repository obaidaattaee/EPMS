# M07 · Notifications: senior QA report

| | |
|---|---|
| Module | M07 (`prompts/M07-notifications.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, `apps/collab`, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 7 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. This pass found and fixed 1 Critical, 4 Major and 6 Minor issues (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **686 / 686 passed** (§1.1). New: `Epms.Modules.Notifications.Tests` (72: language resolution, mandatory rule, placeholder validation and escaping, title redaction, digest clock on the working calendar, deep links, and the `INotificationChannel` contract kit run against in-app and SMS). `NtfTests` (13 integration tests): rollback and dedup, retries then failure, digest grouping, preferences, inbox own-items-only, templates with validation, versions, audit and test send, webhook HMAC with the log and CSV, sender domain, RLS, unknown recipients, a 1,200-recipient chunked fan-out delivered twice, batch versus single title visibility, and the sentinel test over every catalogue event |
| Frontend Vitest | web **49 / 49** (adds badge text, relative time, placeholder parsing, cursor insert and the format toolbar). Other packages are unchanged and green. |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | 1998 keys, EN = AR (147 new `ntf.*` keys, Arabic plurals in all six forms) |
| Playwright + axe against the dev stack | **131 / 131 passed**. The new M07 `ntf.spec.ts` has 16 tests: bell count, opening an item, mark all read and view all; inbox tabs; another user's item returns 404; locked preference rows and enabled-only channels, with `mandatory_category` and `channel_disabled` errors; the EN/AR template edit, where preview direction follows the edited language and an unknown placeholder blocks save; a signed bounce webhook shows in the filtered log with the banner while a forged one gets 401; the sender domain card; axe on every screen in EN/AR × light/dark; phone fit. |
| Load | **Pass:** 25,000 recipients produce 25,000 in-app rows and 25,000 queued deliveries in **13 s** (target 15 min), and the e-mails then send. Details in §5. |

### 1.1 Backend totals
**686 / 686 passed** after the fan-out rework (QA-01): 684 before, plus the two new integration tests. Nothing was skipped or weakened.

## 2. Demo script walk-through (prompt §10)

The screenshots are in `qa/M07/screens`, produced by `qa/M07/capture.mjs`. Sara's seed language is Arabic, so the script switches her to English for step 3 and restores Arabic at the end (D-M07-9).

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Reem: Notification templates → "Attestation requested". She edits the English subject, toggles ع, edits the Arabic subject (the preview flips to RTL) and saves. | Pass. The Arabic subject field and the preview switch to `rtl` while the UI stays English. Save makes a new version "by Reem Al-Dosari". | `01`–`04` |
| 2 | Send test to me | Pass. The Mailpit message is from `EPMS <no-reply@nour.sa>`, tagged `[TEST]`, in the edited language, branded "شركة نور القابضة", with the safe-content footer and no policy text. | `05` |
| 3 | `attestation.assigned` to Sara (en) and Fahad (ar) | Pass. Both bells go up and each person gets their own language in-app and by e-mail. | `06`–`09` |
| 4 | Sara: Preferences | Pass. Attestation and approval rows are locked (on, immediate, disabled) and show "Mandatory". "New & updated documents" is set to Daily digest and saved. | `10` |
| 5 | Three `document.published` events, then the digest | Pass. Three in-app items appear at once. The dev digest sends one e-mail, "Your daily digest: 3 notifications", listing all three. | `11`, `12` |
| 6 | Fake bounce webhook | Pass. The signed webhook returns 200, and the row shows *Bounced* with the reason in the filtered log. The 7-day bounce banner shows above 2 %. | `13` |
| 7 | Arabic and dark mode | Pass. Inbox, bell, preferences, templates, delivery log and integrations all mirror correctly; the bell dropdown also fits a phone. | `14`–`20` |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| Bell count, open marks read, mark all read | E2E (`3` → open → `2` without reload → none). The 60 s poll and immediate cache updates are in `components.tsx`. |
| Inbox tabs, empty state, own items only | E2E; `NtfTests` (404 on another user's item) |
| Preferences: mandatory rows locked, enabled channels only, frequency | E2E; `NtfTests` (`mandatory_category`, `channel_disabled`); unit mandatory rule |
| Language per recipient (preference, then tenant default) | Unit `RecipientLanguage`; demo `06`–`09` |
| NTF-04 title redaction | Unit redaction; batch versus single visibility integration test; titles are checked again at send time |
| SDC-13: no content in messages | Sentinel integration test over every catalogue event; channel contract kit |
| Templates: bilingual, placeholders, versions, audit, preview, test send | `NtfTests`; E2E; demo `01`–`05` |
| Digest at 08:00 on working days | Unit `DigestClock`; `NtfTests` digest; demo `12` |
| Retries and failure (NTF-06) | `NtfTests` (back-off to `failed`, `Ntf.Failed` published) |
| Bounce webhook and delivery log | `NtfTests` (valid and invalid HMAC, CSV, masked e-mails); E2E; demo `13` |
| Sender domain (INT-03) | `NtfTests`; E2E; `19` |
| M07-US-10 raise once (dedup, rollback) | `NtfTests` rollback and dedup; the chunked fan-out delivered twice still gives one item per person |
| Permissions (SDC-23) | Templates `config.documents` (403 for employees, E2E and integration); log `config.documents`/`config.org`; sender domain `config.org`. No role names. |
| Accessibility | axe on all M07 screens in EN/AR × light/dark; read state as a dot plus text; locked switches are disabled with "Mandatory" text; icon buttons are labelled |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Critical | Performance | The 25,000-recipient load check made no progress in 4 minutes. Each recipient's title check rebuilt a viewer (several queries), and the group lookup re-ran every dynamic group rule over the whole user table, so the cost grew with recipients squared. Everything ran in one transaction. | Audiences above 500 split into `FanOutChunkJob`s, each with its own transaction. Title visibility is checked once per chunk (batch principals, groups and rule); the send job batches per object as well (D-M07-3). | Load: 13 s for 25,000. New integration tests for chunking and batch = single visibility. |
| QA-02 | Major | Functional | The send job could run before the fan-out committed, leaving deliveries queued forever. | Kernel `IUnitOfWork.AfterCommit` (D-M07-2) | `NtfTests` |
| QA-03 | Major | Concurrency | Two fan-outs for the same user and day collided on the digest batch's unique index. | Atomic upsert with a share lock, plus a claim step in the digest job | `NtfTests` digest |
| QA-04 | Major | Security | The sentinel test found reserved placeholder keys passed by callers stored in `notification.data`. | Only the event's own non-reserved placeholders are stored (`CallerValues`). | Sentinel test |
| QA-05 | Major | RTL | The template body editor used a monospace font, so Arabic letters rendered unjoined. | The editor uses the UI font (Almarai for Arabic). | `03`, E2E |
| QA-06 | Minor | RTL | The preview "Subject:" label took the template's direction, so in Arabic it jumped to the wrong side of an English UI. | Only the subject value (`<bdi>`) carries the template direction. | E2E (`dir` on the value) |
| QA-07 | Minor | Functional | A preferences body without `channels` returned 500. | Missing rows and channels are treated as empty. | `NtfTests` |
| QA-08 | Minor | UI | At 900 px height the editor's Save bar was out of reach. | The editor card scrolls inside the viewport. | Manual, `03` |
| QA-09 | Minor | UI | The Templates / Delivery log tabs showed a vertical scrollbar. | `overflow-y: hidden` on the tab strip | Manual |
| QA-10 | Minor | i18n | The delivery log showed language names as hard-coded text. | i18n keys | Parity, lint |
| QA-11 | Minor | UX | The "Saved" toast briefly covers the editor's bottom bar ("Send test to me") for about 4 s. | Not fixed. The toast closes by itself or on click. Logged as an observation; the demo script waits for it. | — |

## 5. Non-functional review

- **Performance (load):** `qa/M07/load.sh` creates 25,000 active users in `nour`, raises one `document.published` and polls.
  - Result: 25,000 in-app rows and 25,000 deliveries 13 s after the raise. Sending to Mailpit followed (15,850 sent within a further ~20 s).
  - API working set: 168 MB before, 481 MB peak while the 50 chunk jobs and the send jobs ran, 355 MB 20 s after (sends still running), no growth beyond the job working set (`qa/M07/load-result.txt`).
  - The synthetic users and their rows are removed at the end.
- **Security:**
  - Webhooks need a per-provider HMAC (401 otherwise).
  - Inbox ids belong to their owner (404 otherwise).
  - Templates are permission-checked and audited. Test sends go only to the caller and are audited.
  - E-mails in the log are masked.
  - Development-only endpoints (`/dev/raise`, `/dev/digest`) are not mapped outside Development.
  - No document content in any message (sentinel).
- **Reliability:**
  - Dedup key per recipient. Rollback sends nothing.
  - Retries use back-off up to 5 attempts, then `failed` and `Ntf.Failed`.
  - A chunk job that runs again inserts nothing new.
- **RLS:** every `ntf` tenant table is under RLS (cross-tenant integration test).
- **RTL and i18n:**
  - Template fields and previews carry their own `dir`/`lang`. The UI language is independent.
  - Arabic e-mails are fully mirrored.
  - No literal UI strings.
- **Responsive:** the bell dropdown fits 375 px, and the inbox has no horizontal scroll (E2E).

## 6. Decisions recorded

D-M07-1 … D-M07-10 in `PROGRESS.md`. They cover:
- `INotifier` and the outbox;
- `AfterCommit`;
- chunked fan-out with batch visibility;
- the in-app flag;
- the digest job;
- the domain-verifier substitute;
- normalised webhooks;
- the e-mail tile;
- Sara's seed language;
- permissions.

## 7. Deferred or out of scope

| ID | Item | Reason / owner |
|---|---|---|
| O1 | SSE stream `/ntf/stream` | Optional in the prompt. The bell polls every 60 s and updates at once after the user's own actions. |
| O2 | Teams, Slack and push channels | M20 and M21. `INotificationChannel` and its contract kit are ready. |
| O3 | Live DNS check of SPF/DKIM | A substitute verifier uses configured domains until a DNS provider is wired (Substitutes in `PROGRESS.md`). |
| O4 | Dates in Arabic e-mails come as the raising module formats them (e.g. "31 Dec 2026") | Placeholder values belong to the caller. M08+ should pass dates already formatted per recipient language, or ISO dates for M07 to format. |
| O5 | Toast over the editor bar (QA-11) | Cosmetic, self-closing. |
