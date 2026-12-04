# M07 · Notifications

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase B (Document lifecycle) · Depends on: M00, M01, M02 (can run in parallel with M03–M06) · Blocks: M08, M09, M10, M13, M14, M20 (Teams/Slack channels), M21 (push channel).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

Almost every other module needs to tell someone something: "you have an approval task", "please acknowledge this policy", "your review is due". This module owns **how** a notification reaches a person. That covers which channels, in which language, immediately or as a digest, what is safe to include, and whether it was delivered. Other modules only **raise events**.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline: module anatomy, kernel services, outbox/events, jobs, **SDC-01…22**. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` | The kernel contracts you consume (`INotifier` interface, `IOutbox`, `IJobScheduler`, `IAuditWriter`, `IFeatureFlags`, `ICalendar`) and the shell (bell button in the header). |
| `docs/00-SRS.md` §4.17 (NTF-01..07), ADM-08, BR-07, BR-08, BR-17, §8.3 INT-03, §8.4 COM-01/02 | Requirements for this module. |
| `docs/DESIGN.md` | Tokens and components. |
| `mockup/app/notifications.html`, `mockup/app/templates.html`, `mockup/js/shell.js` (header bell dropdown, lines ~145–160) | Screens to port. |
| `mockup/data/mock.js` → `notifications` | Seed shape for inbox items. |

**All system design constraints SDC-01 … SDC-22 apply.** Especially **SDC-13** (no confidential content in email/push/chat), SDC-07 (idempotent handlers), SDC-08 (tenant time zone), SDC-09 (EN+AR).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Replace M00's log-only `INotifier` with a real **notification service**. It provides:
- An **event catalogue** that other modules raise.
- A **channel router** that delivers to email and in-app now, with Teams/Slack and push plugging in later through the same channel interface.
- **Per-recipient language** resolution.
- **Bilingual templates** with placeholders and a live preview, editable by the Policy Admin.
- User **preferences**: channels and immediate or daily digest per category, with mandatory categories locked.
- **Delivery and bounce tracking**, surfaced to admins.
- A **deep-link builder** that every module uses so links open the exact screen after login (NTF-05).

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| NTF-01 | Notifications for the BRD §14 events via **email** and **in-app**. The channel abstraction is ready for Teams, Slack (M20) and mobile push (M21). |
| NTF-02, ADM-08 | Bilingual notification templates with placeholders and preview. Each recipient gets their preferred language. |
| NTF-03 | Immediate vs daily digest per category. Mandatory categories can't be turned off. |
| NTF-04, SDC-13 | Emails carry titles the recipient may see and deep links only. Never Confidential/Restricted body content. |
| NTF-05 | Deep links that open the exact screen after authentication (web now, mobile in M21) |
| NTF-06 | Delivery status, bounces and failures, surfaced to admins |
| NTF-07 (Could) | SMS/WhatsApp channel **interface only**, disabled. Real providers are out of scope. |
| INT-03 | SMTP or provider API per region. Tenant-custom sender domain (SPF/DKIM verification status shown). |
| — | In-app notification centre: header bell dropdown + full page, read/unread, mark all read, mentions filter |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| **Deciding when** a reminder or escalation fires (BR-07, BR-08, BR-17 schedules) | The owning module: M08 (workflow SLA), M10 (attestation), M13 (review), M14 (exception). They raise events, and M07 delivers. |
| Teams/Slack bots and Adaptive Card actions | M20 (implements `INotificationChannel` for `teams` and `slack`) |
| Push tokens, FCM/APNs sender | M21 (implements `INotificationChannel` for `push`) |
| Notification **content** inside scheduled report emails | M17 |
| Admin UI for reminder schedules and SLAs | M02 (`reminders` screen) |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `INotifier` interface (replace the log implementation), `IOutbox`, `IJobScheduler`, `IAuditWriter`, `IFeatureFlags`, `ICalendar`, `ITenantContext`, `IPermissionService` | M00 | Core plumbing |
| `IUserDirectory.GetRecipients(ids)` → name_en/ar, email, preferred_language, status, time zone | M01 | Resolve recipients and language |
| `IDocumentVisibility.CanSee(userId, docId)` (documents) and the owning module's permission check for other objects | M03 / owning module | Decide whether a title may appear (NTF-04) |
| `IBranding` (logo, colours, sender display name, sender domain) | M02 | Email header and from-address |
| `ICalendar` working days and time zone | M02 via M00 | Digest send time (08:00 tenant time, working days) |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `INotifier.Raise(NotificationRequest)` (event key, recipients, object ref, placeholders, mandatory flag, dedup key) | Kernel service implementation | M08, M09, M10, M11, M13, M14, M16, M18, M19 |
| `NotificationEventCatalog` (static registry: key, category, default channels, mandatory, placeholders, sensitivity) | Contracts | All modules register their events here |
| `IDeepLinkBuilder.For(objectRef, action?)` → `https://{tenant}/…` | Contracts | All modules, M20, M21 |
| `INotificationChannel` (`Key`, `IsEnabled(tenant)`, `SendAsync(rendered, recipient)`) | Contracts (extension point) | M20 (teams, slack), M21 (push) |
| `Ntf.Delivered`, `Ntf.Bounced`, `Ntf.Failed` | Integration events | M17 (delivery stats), M20 (SIEM optional) |

## 5. Domain model (schema `ntf`)

| Table | Key columns | Rules |
|---|---|---|
| `event_type` | `key` (e.g. `attestation.assigned`), `category` (`attestation`/`approval`/`publication`/`exception`/`mention`/`review`/`system`), `default_channels text[]`, `mandatory bool`, `placeholders jsonb`, `sensitivity` (`title_only`) | Seeded from code (catalogue), **not** tenant-editable. Platform-wide, no RLS. |
| `template` | `id`, `tenant_id`, `event_key`, `channel` (`email`/`inapp`/`teams`/`slack`/`push`/`sms`), `version int`, `subject_en`, `subject_ar`, `body_en` (MJML/markdown), `body_ar`, `updated_by`, `updated_at`, `is_default` | Platform defaults are copied per tenant on first edit. Edits create a new `version` (history kept, ADM-10). Placeholders are validated against the event's allowed list. Unknown placeholders block save. |
| `preference` | `tenant_id`, `user_id`, `category`, `channel`, `enabled`, `frequency` (`immediate`/`digest`) | Mandatory categories: `enabled` is forced true for `email` and `inapp` and can't be stored false (NTF-03). |
| `notification` | `id`, `tenant_id`, `user_id`, `event_key`, `object_type`, `object_id`, `title_en`, `title_ar`, `icon`, `tone`, `deep_link`, `read_at`, `created_at`, `dedup_key` | In-app item. Unique (`tenant_id`, `user_id`, `dedup_key`) for idempotency (SDC-07). |
| `delivery` | `id`, `tenant_id`, `notification_id`, `channel`, `language`, `status` (`queued`/`sent`/`delivered`/`bounced`/`failed`/`suppressed`), `provider_message_id`, `attempts`, `last_error`, `digest_batch_id`, `created_at`, `updated_at` | One row per channel attempt. Retention 13 months. |
| `digest_batch` | `id`, `tenant_id`, `user_id`, `scheduled_for`, `sent_at` | One per user per tenant day |
| `sender_domain` | `tenant_id`, `domain`, `spf_ok`, `dkim_ok`, `verified_at` | Falls back to the platform sender when unverified |

**Rendering rules**
- Language = recipient `preferred_language`, falling back to the tenant default, then `en`. Arabic emails render `dir="rtl"` with Almarai web font plus a system fallback.
- Titles are rendered **per recipient**. If `CanSeeTitle` is false, use the generic title ("A document requires your attention"). This rule is enforced in the renderer (NTF-04).
- Placeholders are HTML-escaped. `{{deep_link}}` is always produced by `IDeepLinkBuilder`, never by the caller.
- Every email has a footer: "Confidential content is never included in emails — only titles and secure links." / Arabic equivalent.

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /api/v1/ntf/inbox?filter=all\|unread\|mentions&cursor=` | any user (own) | In-app list (newest first) |
| `GET /api/v1/ntf/inbox/unread-count` | own | Badge count for the header bell (polled every 60 s, or SSE `/ntf/stream` if enabled) |
| `POST /api/v1/ntf/inbox/{id}/read`, `POST /api/v1/ntf/inbox/read-all` | own | Mark read |
| `GET /api/v1/ntf/preferences` / `PUT /api/v1/ntf/preferences` | own | Matrix of category × channel + frequency. Rejects disabling mandatory email or in-app with `422 mandatory_category`. |
| `GET /api/v1/ntf/templates` | `config.docs` (Policy Admin) | Events with channels, languages, 30-day delivery rate |
| `GET /api/v1/ntf/templates/{eventKey}/{channel}` / `PUT …` | `config.docs` | Read/update EN+AR subject/body. Creates a version and an audit event. |
| `POST /api/v1/ntf/templates/{eventKey}/{channel}/preview` | `config.docs` | Render with sample data in `lang` → HTML |
| `POST /api/v1/ntf/templates/{eventKey}/{channel}/test` | `config.docs` | Send to the current user only |
| `GET /api/v1/ntf/deliveries?status=&event=&from=&to=` | `config.docs` or `config.org` | Delivery log, bounces and failures (NTF-06) |
| `GET/PUT /api/v1/ntf/sender-domain` | `config.org` (Tenant Admin) | Custom sender domain and verification status |
| `POST /hooks/ntf/{provider}` | provider signature | Bounce and delivery webhooks (SES/SendGrid/Postmark style). HMAC verified. |

**Events published:** `Ntf.Delivered`, `Ntf.Bounced`, `Ntf.Failed` (IDs only).
**Events consumed:** none directly. Other modules call `INotifier.Raise`, which writes to the outbox in **their** transaction. The worker then fans out.

## 7. Screens

### 7.1 Header bell dropdown (part of the shell)
**Mockup:** `mockup/js/shell.js` (bell button + dropdown).
- The bell icon button has a red count dot (`unread-count`, hidden at 0, shows "9+" above 9).
- The dropdown is 360 px wide and anchored inline-end. Header: "Notifications" + "Mark all read" link (green-dark). The list shows the latest 8: icon tile (tone by category), title in the user's language (bold if unread), relative time. Clicking marks the item read and navigates to the deep link. The footer link "View all" goes to `/notifications`.
- States: loading skeleton (3 rows), empty ("You're all caught up" with the done illustration), error (retry).

### 7.2 Notification centre: `/notifications`
**Mockup:** `mockup/app/notifications.html`. Max width 1100 px. Page title "Notifications", subtitle "Everything EPMS told you about, and how you want to hear about it". Pill tabs on the inline-end of the header: **Inbox** | **Preferences** (`?section=inbox|prefs`).

**Inbox card**
- Underline tabs **All**, **Unread** and **Mentions**, each with a count bubble. "Mark all read" sits inline-end in the tab bar.
- Rows (full-width links): icon tile (tone), title (semibold if unread), timestamp (relative + absolute on hover, tenant time zone), and an unread dot (green-dark) at the inline end. Infinite scroll with cursor.
- States: skeleton rows, empty per tab, error.

**Preferences card**
- Card header: tile "sliders" + title "Preferences" + subtitle "Choose channels and frequency per category. Mandatory items cannot be turned off."
- Table columns: **Category** (name + "Mandatory" caption when mandatory) | one column per **enabled channel** with icon + label (Email `mail`, In-app `bell`, Teams `message-square`, Push `smartphone`, Slack when enabled) holding a switch | **Frequency** select (Immediately / Daily digest).
- Categories (rows): Attestation requests & reminders (**mandatory**), Approval tasks (**mandatory**), New & updated documents, Exception updates, Mentions & comments, Review reminders.
- Mandatory rows: the email and in-app switches are disabled and on, and the frequency select is disabled (always immediate).
- **Channel columns appear only when the channel is enabled for the tenant** (Teams/Slack after M20, Push after M21). In M07 only Email and In-app show.
- A sticky bottom bar shows a note: "Messages arrive in your preferred language (English)." (language name localised), plus a primary "Save changes" button. Save → toast "Saved".

### 7.3 Notification templates: `/setup/templates`
**Mockup:** `mockup/app/templates.html`. Nav: Document setup › Notification templates (Policy Admin). Two-column grid: table on the left, editor 440 px on the right, sticky at xl. It stacks on smaller screens.

**Left: events table** (toolbar with search only, no filters or export)
- Columns: **Event** (localised name + key in mono LTR, e.g. `attestation.assigned`) | **Channels** (tag icons, hidden < md) | **Languages** (chip "EN · ع") | **Delivery (30 d)** (thin progress bar + %, hidden < lg).
- Clicking a row selects it (row background `feature`).
- Seeded events: Attestation requested, Attestation reminder, Approval task assigned, Document published, Review due, Exception expiring, plus every other key registered in the catalogue (§11).

**Right: editor card**
- Header: mail tile, event name, subtitle "Live preview of the email", and EN | ع pill toggle for the language being edited.
- Subject input (direction follows the edited language).
- Placeholder chips (mono, LTR) for the event's allowed placeholders, e.g. `{{user.first_name}}`, `{{document.title}}`, `{{document.id}}`, `{{due_date}}`, `{{deep_link}}`. Clicking inserts at the cursor.
- Body editor (simple rich text: bold, link, list, paragraph) with **live preview** below. The preview is an email frame with a header band (`teal-deep`, tenant logo tile and tenant name in the edited language), body text, a primary "Open in EPMS" button, and the footer note about confidential content.
- Sticky bar: ghost "Send test to me" (toast "Test email sent"), primary "Save".
- Validation: unknown placeholder → inline error, save blocked. Empty AR or EN subject → error "Both languages are required".

### 7.4 Delivery log: `/setup/templates?tab=deliveries`
Not in the mockup. Add it as a second underline tab on the templates page: "Templates | Delivery log".
- Table: time, event, recipient (name + email masked `s***@nour.sa`), channel, language, status chip (sent=grey, delivered=green, bounced=amber, failed=red, suppressed=slate), error message.
- Filters: status, event, channel, date range. Export CSV.
- A bounce banner on the page when bounces exceed 2% in 7 days (NTF-06).

### 7.5 Sender domain (Tenant Admin): section in `/org/integrations` → "Email"
A small card: domain input, DNS records to add (SPF/DKIM values, copy buttons), status chips (SPF ✓/✗, DKIM ✓/✗), "Verify now" button.

**All screens:** EN/AR, light/dark, the four states, keyboard operable. Template preview direction follows the *edited* language, not the UI language.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M07-US-01 | As any **user**, I want to receive notifications in my preferred language so that I understand them without effort. | NTF-02 |
| M07-US-02 | As any **user**, I want an in-app notification centre with unread counts so that I can see what needs my attention. | NTF-01 |
| M07-US-03 | As any **user**, I want to choose channels and immediate or daily digest per category so that I'm not flooded. | NTF-03 |
| M07-US-04 | As the **compliance programme**, we need attestation and approval notices to be mandatory so that nobody can silence their obligations. | NTF-03 |
| M07-US-05 | As a **Policy Admin**, I want to edit bilingual templates with placeholders and a live preview so that messages match our tone without a developer. | ADM-08, NTF-02 |
| M07-US-06 | As a **security officer**, I need emails to never contain confidential content so that mailbox compromise doesn't leak policy text. | NTF-04 |
| M07-US-07 | As a **user**, I want every notification link to open the exact screen after I sign in so that I can act in one click. | NTF-05 |
| M07-US-08 | As a **Policy Admin**, I want to see delivery failures and bounces so that I can fix bad addresses before deadlines are missed. | NTF-06 |
| M07-US-09 | As a **Tenant Admin**, I want emails to come from our own domain so that staff trust them. | INT-03 |
| M07-US-10 | As a **module developer**, I want to raise a notification with one call inside my transaction so that it's delivered exactly once. | SDC-07 |

## 9. Acceptance criteria

**M07-US-01: language**
- **Given** recipients Sara (preferred `en`) and Fahad (preferred `ar`) for the same `attestation.assigned` event, **when** it's raised, **then** Sara's email subject is "Action needed: acknowledge Acceptable Use Policy" and Fahad's is "إجراء مطلوب: الإقرار بـ سياسة الاستخدام المقبول". Fahad's email renders `dir="rtl"`.
- **Given** a user with no preference, **then** the tenant default language is used.

**M07-US-02: in-app centre**
- **Given** 3 unread items, **then** the bell shows "3". Opening one marks it read and the count becomes 2 without reload (≤ 60 s polling or immediately after the action).
- **Given** "Mark all read", **then** all items are read, the count is 0 and the dot disappears.
- **Given** the Mentions tab, **then** only `mention.*` events show.
- **Negative:** user A can't read or mark user B's notifications (`404`).

**M07-US-03: preferences**
- **Given** I set "New & updated documents" to daily digest, **when** 5 documents are published today, **then** I get **one** email at 08:00 tenant time on the next working day listing all 5, plus 5 in-app items immediately.
- **Given** I switch off Email for "Mentions & comments", **then** mentions arrive in-app only.
- **Given** a channel the tenant hasn't enabled (Teams before M20), **then** its column isn't shown and the API rejects it with `422 channel_disabled`.

**M07-US-04: mandatory**
- **Given** the preferences screen, **then** Email and In-app switches for "Attestation requests & reminders" and "Approval tasks" are disabled and on, and frequency is locked to Immediately.
- **Negative:** `PUT /preferences` turning them off returns `422 mandatory_category`, and nothing changes.

**M07-US-05: templates**
- **Given** I edit the Arabic subject of `attestation.assigned` and save, **then** a new template version is stored, an audit event is written (before/after), and the next send uses it.
- **Given** I type `{{user.salary}}` (not allowed), **then** save is blocked with "Unknown placeholder".
- **Given** I toggle EN ↔ ع in the editor, **then** the subject input direction and the preview direction switch, while the UI language doesn't change.
- **Given** "Send test to me", **then** only my address receives it, labelled `[TEST]`.
- **Negative:** an Employee calling the templates API gets `403`.

**M07-US-06: no confidential content (SDC-13)**
- **Given** a Restricted document published to a user who **can** see its title, **then** the email contains the title and deep link only, never clause text or a summary.
- **Given** a recipient who **can't** see the title (for example, an escalation to a manager outside the audience), **then** the title is replaced by the generic text.
- **And** an automated test renders every catalogue event with a seeded sentinel body string and asserts the sentinel never appears in email, Teams or push payloads.

**M07-US-07: deep links**
- **Given** a link to `approval` task 123 while signed out, **when** I click it, **then** I sign in and land on `/approvals/123`, not the home page.
- **Given** the link's tenant differs from my session's tenant, **then** I'm asked to switch tenant (or get `403`). There's no silent cross-tenant access.

**M07-US-08: delivery tracking**
- **Given** a provider bounce webhook for message X, **then** the delivery becomes `bounced` and appears in the log with the reason. If the 7-day bounce rate exceeds 2%, the banner shows.
- **Given** an invalid webhook signature, **then** `401` and nothing changes.

**M07-US-09: sender domain**
- **Given** a verified `nour.sa` domain, **then** emails come from `EPMS <no-reply@nour.sa>`. If unverified, they fall back to the platform sender, and the UI shows SPF/DKIM as failing.

**M07-US-10: raise once**
- **Given** a module raises `workflow.task.assigned` with dedup key `task:123:assigned` twice (retry), **then** exactly one in-app item and one email exist.
- **Given** the business transaction rolls back, **then** nothing is sent.

## 10. Expected result (demo script)
1. As Reem (Policy Admin), open **Notification templates**. Select "Attestation requested", edit the English subject, toggle **ع**, edit the Arabic subject, watch the preview flip to RTL, and click **Save**.
2. Click **Send test to me**. The email arrives in Mailpit (local Compose), branded "Nour Holding Co.", with no policy text.
3. Using the dev "raise event" endpoint (or M08 when ready), raise `attestation.assigned` to Sara (en) and Fahad (ar). Each gets their language, and both see the bell count go up.
4. As Sara, open **Notifications → Preferences**. Attestation and approval rows are locked. Set "New & updated documents" to Daily digest and save.
5. Raise three `document.published` events. Sara gets 3 in-app items now and one digest email at 08:00 (trigger the digest job manually in the demo).
6. Post a fake bounce webhook. It shows as *bounced* in the delivery log.
7. Switch the UI to Arabic and dark mode. All screens mirror correctly.

## 11. Seed data
- Event catalogue (code-registered), with EN+AR default templates for email and in-app:
  - `attestation.assigned`, `attestation.reminder`, `attestation.overdue_escalation`
  - `workflow.task.assigned`, `workflow.task.reminder`, `workflow.task.escalated`, `workflow.decision_recorded`, `workflow.info_requested`, `workflow.returned`
  - `document.published`, `document.retired`
  - `review.due`, `review.overdue`
  - `exception.submitted`, `exception.decided`, `exception.expiring`, `exception.expired`
  - `mention.created`
  - `campaign.launched`
  - `quiz.failed_max_attempts`
  - `owner.transferred`
- Sara's inbox: the items in `mockup/data/mock.js → notifications` (same titles, icons, tones and read flags).
- Preferences for Sara as in the mockup (rows `on` arrays), with Teams/Push columns hidden.
- Local Compose: **Mailpit** as the SMTP sink (add to `deploy/compose`).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Language resolution; mandatory rule; placeholder validation and escaping; title redaction when `CanSeeTitle` is false; digest grouping by tenant day and working calendar; deep-link builder |
| Integration | Raise inside a transaction (commit vs rollback); dedup key; worker fan-out to email (Mailpit) and in-app; bounce webhook (valid/invalid HMAC); template versioning + audit; RLS cross-tenant sweep |
| Contract | `INotificationChannel` test kit that M20/M21 channel implementations must pass |
| E2E (Playwright) | Bell count + dropdown + mark read; preferences lock on mandatory rows; template edit EN/AR with preview direction; delivery log filter. All in EN/AR × light/dark; axe clean. |
| Load | Fan-out of one `document.published` to 25,000 recipients: in-app rows created and emails queued within 15 minutes (NFR-PER-04 share), worker memory stable |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] The sentinel "no confidential content" test covers every registered event and channel
- [ ] `INotificationChannel` contract test kit published for M20/M21
- [ ] Mailpit added to Compose. Provider adapters for SMTP + one API provider, selected by config per region.
- [ ] Templates and preferences screens reviewed against the mockup in EN/AR × light/dark
- [ ] Notification catalogue documented in `backend/src/Modules/Epms.Modules.Notifications/README.md` (event key, category, mandatory, placeholders, owner module)
