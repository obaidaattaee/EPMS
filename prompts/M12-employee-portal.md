# M12 · Employee Portal

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase C (Engagement) · Depends on: M00, M01, M03, M07, M08, M09, M10 (M11 nice to have; M13, M14 add task sources when present) · Blocks: M21 (mobile reuses the portal screens), M22 (assistant entry points).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

Most EPMS users are employees who visit occasionally. They must find what they owe, read it, acknowledge it, and ask questions **in under 2 minutes without training** (NFR-USA-01). This module is the **task-first front door**:
- **My Tasks** is the home page for every tenant role (UI-02).
- The **document reading page** composes the pieces built by M03, M09, M10 and M11.
- The **"Applicable to me" library** view.
- **Ask the owner**, with promotion to the FAQ.
- Full responsiveness from **360 px**.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Baseline and **SDC-01…22**, especially SDC-05 (scope filters), SDC-09, SDC-10 (a11y), SDC-11 (four states), SDC-19 (perf budgets). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` | Shell, nav registry, `<ScreenState>`, permission helpers. |
| `prompts/M08-workflow-and-approval.md`, `prompts/M09-publishing-and-distribution.md`, `prompts/M10-attestation-and-campaigns.md`, `prompts/M11-training-and-quizzes.md` | The task sources and components you compose. |
| `docs/00-SRS.md` §4.20 (PRT-01..07), UI-02, LOC-05, LIB-09, NFR-USA-01, NFR-PER-01, PRT-05, BR-10, BR-11 | Requirements. |
| `docs/DESIGN.md` | Tokens; hero band rules (only on My Tasks and Dashboard). |
| `mockup/app/tasks.html`, `mockup/app/document.html`, `mockup/app/library.html`, `mockup/app/acknowledgments.html`, `mockup/mobile/index.html` (phone layouts for reference) | Screens to port. |
| `mockup/data/mock.js` → `myAttest`, `myHistory`, `workflowTasks`, `campaigns`, `documents`, `qa`, `categories` | Seed shapes. |

**All system design constraints SDC-01 … SDC-22 apply.**

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. **My Tasks home** (`/` → `/tasks`). One **unified, permission-aware task feed** from every module: read & acknowledge (M10), approve (M08), periodic review (M13), exception decisions (M14), ready to publish (M09). It's sorted by due date, with tabs by type, a personal hero band (Gregorian + Hijri date, greeting, 4 role-dependent stats, a compliance ring), my campaigns, an assistant entry point and recent updates that apply to me.
2. **Document reading page** (`/documents/:id`). Header with metadata, **content-language** toggle (EN / العربية) with fallback notice (LOC-05), retired banner (BR-10), and tabs Content / Summary & FAQ / Versions / Related / Attachments. The aside holds the M10 acknowledge panel, quick actions (Ask the owner, Ask the AI assistant, Request an exception, Report a concern) and "Mapped to frameworks".
3. **Library** with the **"Applicable to me" / "All I can access"** toggle (PRT-03), category tiles, filters, favourites (LIB-09) and a "My acknowledgment" column. M03 owns search and data; M12 owns this browse experience.
4. **Ask the owner** (PRT-04): a question on a document (optionally tied to a clause). The owner answers. Answers can be promoted to the FAQ (via M11).
5. **Responsive and fast:**
   - every portal screen works at 360 px with no horizontal scroll (PRT-05)
   - p95 page load < 3 s (NFR-PER-01)
   - attestation completes in < 2 minutes for a new employee (NFR-USA-01)

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| PRT-01, UI-02 | Home = My Tasks: tasks (read, attest, review, approve, exceptions, publish) with due dates, recent updates, search and the AI assistant |
| PRT-02 | Browse by category, department and framework. The document page shows summary, owner, version, effective date, attachments, related documents and the Acknowledge button. |
| PRT-03 | Default view: documents applicable to me, with a toggle to browse all permitted documents |
| PRT-04 | Ask the owner from the document page. Answered questions may be promoted to the FAQ. |
| PRT-05 | Responsive from 360 px |
| PRT-07 | My Acknowledgments **entry points** (hero stat, nav). The page itself is built in M10. |
| LOC-05 | View the document in my preferred language, falling back to the master with a notice |
| LIB-09 | Favourites and recently viewed (saved searches are owned by M03) |
| BR-10 | Retired documents show a banner and no acknowledge action |
| NFR-USA-01 | Usability target and the usability test protocol (8+ users per persona) |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Search engine, ⌘K palette results, saved searches, faceted search page | M03 |
| Acknowledge panel, quiz runner, My Acknowledgments page | M10 / M11 (M12 places them) |
| Summary & FAQ content and the FAQ store | M11 (M12 calls `IFaqWriter.Promote`) |
| Approval screen, exception screen, review outcome dialog | M08 / M14 / M13 |
| AI assistant drawer and answers | M22. M12 shows entry points that open the drawer only when the `ai.assistant` flag is on. |
| Exception request and violation report forms | M14 / M16 (M12 links to them with document context) |
| Native mobile shell | M21 |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService`, `IAuditWriter` (reads of Confidential/Restricted, SDC-03), `ICalendar` (Hijri date), `IFeatureFlags` | M00 | Core |
| `IUserDirectory` (me, preferred language, manager), `/me` | M01 | Greeting, persona-dependent stats |
| `IDocumentCatalogue` (categories, filters, permission-filtered lists, recently viewed) | M03 | Library, document header, related docs |
| `IVersionQueries`, `IClauseReader`, `ITranslationStatus` (current / out-of-date per language) | M04/M05/M06 | Content tab, versions tab, fallback notice |
| `ITaskSource` providers (see Exposes) from M08 (approve), M09 (publish), M10 (attest), M13 (review), M14 (exceptions) | Modules | Unified feed |
| `IAttestationReader`, `<AcknowledgePanel>` | M10 | Hero stats, ring, document aside, My acknowledgment column |
| `<SummaryFaqTab>`, `IFaqWriter` | M11 | Summary & FAQ tab, promotion |
| `IAudienceResolver.Contains(rule, me)`, `IPublicationReader` | M09 | "Applicable to me" |
| `IMappingQuery.ForDocument` | M15 (optional) | "Mapped to frameworks" card (hidden until M15) |
| `INotifier` | M07 | Ask-owner notifications |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `ITaskSource` interface: `GetTasks(userId, since?) → TaskItem { key, type (attest\|approve\|review\|exc\|publish\|info_request\|…), objectId, title_en/ar, sub_en/ar, due, status, icon, tone, href, cta }` | Contracts (extension point) | Implemented by M08, M09, M10, M13, M14 (and later M16 for investigators) |
| `GET /api/v1/prt/tasks` aggregate API | HTTP | M21 mobile, M20 Teams "my tasks" |
| `Prt.QuestionAsked`, `Prt.QuestionAnswered`, `Prt.QuestionPromoted` | Integration events | M07, M11, M17 (owner responsiveness) |

## 5. Domain model (schema `prt`)

| Table | Key columns | Rules |
|---|---|---|
| `owner_question` | `id`, `tenant_id`, `document_id`, `version_id`, `clause_key?`, `asker_id`, `body`, `language`, `status` (`open` / `answered` / `closed`), `answer_body?`, `answered_by?`, `answered_at?`, `promoted_faq_id?`, `created_at` | Visible to the asker, the document owner, delegates of the owner and the Policy Admin. **Never** shown to other employees except through a promoted FAQ (anonymised). |
| `favourite` | `tenant_id`, `user_id`, `document_id`, `created_at` | LIB-09 |
| `recent_view` | `tenant_id`, `user_id`, `document_id`, `viewed_at` | Keep the last 20 per user. Used for "Recently viewed" in search/library. |
| `task_snapshot` (optional cache) | `tenant_id`, `user_id`, `payload jsonb`, `built_at` | Valkey cache preferred: key `t:{tenant}:tasks:{user}`, TTL 60 s, invalidated by `Att.*`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Pub.*`, `Exc.*`, `Rev.*` events for that user |

### Rules
- **Feed aggregation:** call every registered `ITaskSource` in parallel with a 300 ms timeout each. A source that times out is shown as a non-blocking warning row ("Some tasks couldn't load — retry"), never as a failed page. Sort by due ascending, with overdue first.
- **Applicable to me (PRT-03):** documents where I'm in the audience of the current publication (`IAudienceResolver.Contains`), **or** that have an open/completed attestation for me. The "All I can access" view = every Published or Retired document I may see (classification + audience rules from M03). External users have no toggle.
- **Language (LOC-05):** the default content language = my preferred language. If the variant isn't current or doesn't exist, show the master with the notice. The toggle overrides it per visit and is stored in the URL `?lang=`.
- **Read audit:** opening a Confidential or Restricted document writes an audit read event (AUD-01, SDC-03), once per user per document per 30 minutes.

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /api/v1/prt/tasks?type=` | any user (own) | Unified feed + counts per type |
| `GET /api/v1/prt/home` | own | Hero: date (Gregorian + Hijri per tenant calendar), greeting name, role-dependent stats (max 4, see §7.1), compliance ring %, my campaigns (M10), recent updates applicable to me (last 5 published, "New" when < 60 days) |
| `GET /api/v1/prt/library?scope=mine\|all&cat=&type=&unit=&cls=&fw=&status=&q=&cursor=` | `library` | Permission-filtered list + my acknowledgment state per row + category counts |
| `PUT/DELETE /api/v1/prt/favourites/{docId}` | `library` | Toggle favourite |
| `GET /api/v1/prt/documents/{docId}/view?lang=` | can see the document | Composite view model: header, current version clauses in the chosen language + fallback flag, tabs metadata (summary from M11, versions list, related, attachments with signed URLs from M00, mapped frameworks), my attestation (M10), retired flag, quick actions allowed (`can request exception`, `can report`) |
| `POST /api/v1/prt/documents/{docId}/questions` `{ clauseKey?, body, language }` | can see the document + `attest` or `library` | Ask the owner → notify the owner |
| `GET /api/v1/prt/questions?role=asker\|owner&status=` | own / owner | My questions or questions to me |
| `POST /api/v1/prt/questions/{id}/answer` `{ body }` | document owner or delegate, Policy Admin | Answer → notify the asker |
| `POST /api/v1/prt/questions/{id}/promote` `{ qEn, qAr, aEn, aAr }` | document owner, Policy Admin | Creates the FAQ via M11 `IFaqWriter.Promote` (both languages required when the doc requires AR) |

**Events published:** `Prt.QuestionAsked`, `Prt.QuestionAnswered`, `Prt.QuestionPromoted`.
**Events consumed:** task-affecting events from M08/M09/M10/M13/M14 (cache invalidation only).
**Notifications raised:** `question.asked` (to owner), `question.answered` (to asker). Add both to the M07 catalogue.

## 7. Screens

### 7.1 My Tasks (home): `/tasks` (default route after login for every tenant role)
**Mockup:** `mockup/app/tasks.html`.

**Hero band** (`teal-deep`, the only hero besides Dashboard):
- Line: calendar icon + long Gregorian date • Hijri date (Umm al-Qura via `Intl … islamic-umalqura`, shown when the tenant calendar is "Hijri" or "Both"), muted on-dark text.
- Greeting "Good morning, {first name}" (time-of-day aware: morning / afternoon / evening). Users whose display name starts with a title (e.g. "Dr.") show the full name.
- Line "You have {a} items needing your attention — {b} overdue." or "You are all caught up. Nice work!"
- **4 stat tiles** (`hero-stat`, linkable), chosen by permission in this priority order:
  1. To acknowledge (attest)
  2. To approve (approve)
  3. Ready to publish (publish)
  4. My drafts (doc.own)
  5. Overdue
  6. Team completion (manager)
  7. Active campaigns
  8. Done this year
  Take the first 4.
- At the inline end, separated by a hairline: ring 132 px (bright green on translucent track) "{n}% my compliance" + note "Share of documents assigned to you that you have acknowledged."

**Grid** (xl: 2/3 + 1/3)
- **My Tasks card** (span 2):
  - header: tile `list-checks`, "My Tasks · n", sub "Everything waiting for you, sorted by due date"
  - underline tabs with icons and counts: All, Read & acknowledge, Approve, Review, Exceptions, Publish. Tabs with 0 items are hidden, except All.
  - Table columns:
    - **Document**: tone tile + title + id (mono) + sub (version, or step name for approvals)
    - **Task**: tag (Acknowledge / Approve / Periodic review / Exception decision / Publish). Hidden < md.
    - **Due**: flag/clock icon + label toned + date below
    - **Status**: chip. Hidden < sm.
    - **CTA**: button sm (Read / Review / Decide / Publish) with a trailing arrow (flips in RTL). **Primary if overdue, secondary otherwise.**
  - Row click → href.
  - States:
    - loading: skeleton 5
    - error: retry + traceId
    - empty: done illustration "You're all caught up" / "New tasks will appear here as soon as they are assigned to you."
    - partial-source warning row
- **Right column:**
  - **My campaigns** (only when I have active campaign items): rows with ring 64 px (green when 100%), name, "{a} of {b} documents acknowledged", due label toned.
  - **Ask the policy assistant** (AI panel style, only if flag `ai.assistant`): violet tile, title, sub; input "Ask a question in English or Arabic…" + send button (opens the M22 drawer with the text); 3 suggested question chips.
  - **Recent updates**: "Newly published versions that apply to you". Rows: category tile, title, "v{n} · {date}", green-dark "New" chip when < 60 days.

**Mobile (≤ 640 px):** the hero stacks (ring below the stats, stats 2×2). Table rows become cards (title, task tag, due, CTA full-width). Tabs scroll horizontally.

### 7.2 Document reading page: `/documents/:id`
**Mockup:** `mockup/app/document.html`.

**Header card** (surface-2 band):
- large category tile
- line 1:
  - id (mono, green-dark, LTR)
  - status chip
  - classification chip (Restricted `lock`, Confidential `eye-off`, Public `globe`)
  - type tag
  - version tag `v3.1`
  - red overdue flag when my attestation is overdue
- title 22–26 px in the **content language**, with matching direction
- meta row: owner avatar + "Owner: name"; department; "Effective: date"; "Next review: date"; "n views"
- right side:
  - pill toggle **English | العربية** (content language)
  - buttons by permission: secondary **New version** (doc.edit, not read-only) → M04 editor; primary **Publish** (publish + Approved) → M09; ghost danger **Retire** (retire + Published) → M09 modal
  - download icon-button (PDF export from M04 with "Controlled copy" watermark)
  - copy-link icon-button → toast "Link copied"
- Banners under the header:
  - Retired: info "This document is retired. It stays searchable for reference but can no longer be acknowledged."
  - Fallback (warning, when viewing a language that isn't current): "The Arabic translation is being updated. Some clauses may differ from the English master version."
- Underline tabs: **Content · Summary & FAQ · Versions · Related · Attachments** (`?tab=`).

**Main card:**
- **Content**: `doc-body` max 760 px.
  - clauses with numbers (mono, green-dark), headings with numbers
  - reading 15 px / 1.75
  - each clause has an anchor `#c3.2` for deep links and citations
  - end callout "End of document. Controlled copy — uncontrolled when printed."
  - scroll progress is reported to M10 when an attestation is open
- **Summary & FAQ**: `<SummaryFaqTab>` (M11).
- **Versions**: timeline of versions (tile green for published, amber for in review, slate for others; "v3.1", status chip, change-class tag, date · author; change summary). In-review versions only for users with `versions`. Secondary **Compare versions** → M05 (`versions` permission).
- **Related**: 2-column cards (category tile, title, id, relation tag Supports / References / Implements / Supersedes).
- **Attachments**: rows (type tile, name, size). A click opens a signed URL in a new tab **and** marks it opened for M10's read-proof. The chip shows "Opened" / "Not opened" when an attestation is open.

**Aside:**
1. `<AcknowledgePanel>` (M10) when I have an open request and the doc is Published. The done card replaces it after acknowledging.
2. **Quick actions** card:
   - **Ask the owner** (violet): "Answers may become FAQs" → modal
   - **Ask the AI assistant** (sky): "Grounded in this policy". Opens the M22 drawer scoped to this document. Hidden if the flag is off.
   - **Request an exception** (green): "Time-bound, max 12 months" → M14 form pre-filled with the document. Needs `request`.
   - **Report a concern** (red): "Named or anonymous" → M16 form pre-filled. Needs `report`.
3. **Mapped to frameworks** card (M15, hidden until available): tags with framework colour dot, short name, "· n controls".

**Ask-the-owner modal:**
- violet tile, owner avatar + name
- Clause select (optional; options "3.2 — first 60 chars…" in the content language)
- Your question (required), placeholder "e.g. Does clause 3.3 apply to encrypted USB drives?"
- Cancel / primary **Submit** → toast "Question sent to the owner"

**My questions** list: section on `/requests?section=questions` (M14/M16 own `/requests`; M12 adds this tab), showing status and the answer when available.

**Owner inbox:** `/documents/questions` (owner, Policy Admin)
- table: document, clause, question (truncated), asked, status
- answer drawer with textarea + **Answer**, then **Promote to FAQ** (EN/AR q/a fields prefilled from the question/answer, asker never shown)

**Mobile:** the aside moves below the header as a sticky bottom bar "Acknowledge" (opens the panel as a sheet). Tabs scroll horizontally. The content uses full width.

### 7.3 Library: `/library`
**Mockup:** `mockup/app/library.html`. Nav: Knowledge › Policy Library (all except Tenant Admin and Investigator).
- Header: title, sub "Find, read and acknowledge the documents that govern your work". Pill toggle at the inline end **Applicable to me | All I can access** (hidden for external users). Default "Applicable to me".
- **Category tiles** grid (2 / 4 / 8 columns): tone tile + name + "{n} documents" (count within the current scope). Selected tile = green-dark border + ring. A second click clears it.
- **Documents card:** "Documents · n", sub "Published and retired documents you are permitted to see".
  - Toolbar: search "Search by title or ID, e.g. POL-IT-0012" (deep searches go to M03 `/search?q=`), Filters toggle with active-count badge, export (role-based).
  - Filter panel (surface-2 grid): Type, Department, Classification, Framework, Status (Published / Retired), Reset.
  - Columns:
    - star favourite toggle (filled star when on)
    - **Title**: category tile + title (summary as tooltip) + id
    - Type tag: hidden < md
    - Owner avatar + name: hidden < xl
    - Version: hidden < lg
    - Effective: hidden < lg
    - Classification chip with icon: hidden < md
    - Status chip
    - **My acknowledgment**: done (green ✓ "Acknowledged"), to do (amber clock "To acknowledge"), overdue (red flag "Overdue") or "—". Hidden < sm.
  - Pagination footer.
- States:
  - loading skeleton 8
  - error
  - empty "No documents match" / "Try another keyword, clear the filters, or switch to "All I can access"."

### 7.4 Usability protocol (deliverable, not a screen)
`docs/usability/M12-protocol.md`: the task script for the NFR-USA-01 test. It covers new employee → find the overdue policy → read → quiz → acknowledge, with 8+ participants per persona (Employee, Manager, Approver), measuring time-on-task and success. Results are recorded in the PR.

**All screens:** EN/AR, light/dark, the four states, axe clean, 360 px no horizontal scroll, keyboard path (skip link → tasks table → CTA).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M12-US-01 | As an **employee**, I want to land on My Tasks with everything I owe, sorted by due date, so that I know exactly what to do next. | PRT-01, UI-02 |
| M12-US-02 | As a **user with several roles**, I want one inbox combining acknowledgments, approvals, reviews, exception decisions and publishing so that nothing is missed. | PRT-01 |
| M12-US-03 | As an **employee**, I want a quick view of my compliance and campaigns so that I see my standing at a glance. | PRT-01 |
| M12-US-04 | As an **employee**, I want to browse documents by category, department and framework, defaulting to the ones that apply to me, so that I'm not overwhelmed. | PRT-02, PRT-03 |
| M12-US-05 | As an **employee**, I want the document page to show summary, owner, version, effective date, attachments and related documents so that I have full context. | PRT-02 |
| M12-US-06 | As an **Arabic-speaking employee**, I want to read in Arabic and be told when the translation lags behind so that I'm never misled. | LOC-05 |
| M12-US-07 | As an **employee**, I want to ask the owner a question about a clause so that I get an authoritative answer. | PRT-04 |
| M12-US-08 | As an **owner**, I want to answer questions and promote good ones to the FAQ so that everyone benefits. | PRT-04 |
| M12-US-09 | As an **employee on my phone**, I want every portal screen to work at 360 px so that I can comply on the go. | PRT-05 |
| M12-US-10 | As a **new employee**, I want to complete an attestation in under 2 minutes without training so that compliance isn't a burden. | NFR-USA-01 |
| M12-US-11 | As a **frequent reader**, I want favourites and recently viewed so that I get back to key documents quickly. | LIB-09 |
| M12-US-12 | As a **compliance officer**, I need reads of Confidential and Restricted documents audited so that access is traceable. | AUD-01 |

## 9. Acceptance criteria

**M12-US-01/02: feed**
- **Given** Sara (Employee) with 5 open attestations (1 overdue), **then** My Tasks lists 5 rows, overdue first with a **primary** "Read" CTA, and the others secondary. The hero says "You have 5 items needing your attention — 1 overdue." Tabs show only All and Read & acknowledge.
- **Given** Faisal holds Approver + Employee, **then** the feed merges approvals and acknowledgments, and the Approve tab shows his 3 tasks.
- **Given** the M13 source times out, **then** the page renders the other sources plus a warning row, and the API returns `200` with `partial: ["review"]`.
- **Negative:** tasks of other users never appear (`ITaskSource` receives the caller id only; integration test with 2 users).
- **Perf:** `/prt/tasks` p95 < 500 ms with 5 sources. The home page loads in p95 < 3 s on a throttled Fast-3G profile.

**M12-US-03: hero**
- **Given** Sara completed 7 of 12, **then** the ring shows 58%. **Given** the tenant calendar is "Both", **then** the date line shows "Thursday, 3 December 2026 • Jumada II 23, 1448 AH" (EN) and the Arabic equivalent in AR.
- **Given** a Manager, **then** the stats include "Team completion" (linking to `/team`).

**M12-US-04: library**
- **Given** "Applicable to me", **then** only documents in my audiences or with my attestations show. Category counts reflect that scope. **Given** "All I can access", **then** permitted Published and Retired documents show, and Restricted ones only if I'm explicitly assigned (BR-11).
- **Given** external user Omar, **then** the toggle is hidden and only assigned documents show.
- **Given** filters Type = Policy + Department = IT, **then** the badge shows "2", and Reset clears everything including the category.

**M12-US-05: document page**
- **Given** POL-IT-0012, **then** the header shows id, status, classification, type and version, plus owner, department, effective, next review and views. All 5 tabs work. The attachments open via signed URLs.
- **Given** I'm an Author with `doc.edit`, **then** "New version" shows. **Given** Employee, **then** it doesn't. **Given** Auditor (`readonly`), **then** no edit buttons.

**M12-US-06: language**
- **Given** my preferred language is Arabic and the AR variant is current, **then** the content opens in Arabic RTL while the UI language can independently be English.
- **Given** the AR variant is out of date, **then** the warning notice shows when Arabic is selected, and the clauses shown are the latest **published** Arabic text, or the master if none (LOC-05).

**M12-US-07/08: ask the owner**
- **Given** Sara asks about §3.3, **then** Noura (owner) gets `question.asked`, and Sara sees it under My questions as Open.
- **Given** Noura answers, **then** Sara is notified and sees the answer. **Given** Noura promotes it with EN/AR text, **then** an FAQ appears in Summary & FAQ with the "From a colleague's question" tag and without Sara's name.
- **Negative:** another employee can't read Sara's question (`404`). Only the owner, the owner's delegate or a user holding the answer-any-question permission (seeded in the Policy Admin template) can answer (`403` otherwise).

**M12-US-09: responsive**
- **Given** a 360 × 740 viewport, **then** `/tasks`, `/library`, `/documents/:id` and `/acknowledgments` have no horizontal scroll (Playwright asserts `scrollWidth ≤ clientWidth`), and all CTAs are ≥ 44 px tall.

**M12-US-10: usability**
- **Given** the protocol with ≥ 8 new-employee participants, **then** the median attestation time is < 2 min and the task success rate is ≥ 90%. The results are attached to the PR (not CI-gated).

**M12-US-11: favourites and recent**
- **Given** I star POL-IT-0012, **then** it persists across sessions and devices. The last 20 viewed documents are listed in M03's "Recently viewed".

**M12-US-12: read audit**
- **Given** I open a Confidential document twice within 10 minutes, **then** one audit read event is written. After 30 minutes, a second event.

## 10. Expected result (demo script)
1. Log in as **Sara (Employee)**. You land on **My Tasks**: hero with date + Hijri, "Good morning, Sara", 4 stats, 58% ring. The tasks table has the overdue Acceptable Use Policy at the top with a green **Read** button.
2. Click **Read**. On the document page, switch the content to **العربية** (the UI stays English). The panel tracks reading. Complete the quiz and acknowledge (M10/M11). Back on My Tasks, the row is gone and the ring went up. Total time is under 2 minutes.
3. On another document, click **Ask the owner** about §3.3. Log in as **Noura**, answer, then **Promote to FAQ**. As Sara, the FAQ is visible.
4. Open **Library**: "Applicable to me" shows fewer documents than "All I can access". Filter by IT. Star a document.
5. Log in as **Faisal (Approver + Employee)**: the feed mixes approvals and acknowledgments.
6. Resize to 360 px: everything fits, and the table rows become cards. Repeat in Arabic + dark mode.

## 11. Seed data
- Reuse the seeds of M08 (workflow tasks), M09 (publications), M10 (`myAttest`, `myHistory`, campaigns) and M11 (summary/FAQ).
- Categories from `mock.js → categories` with tones and icons. Documents with `cat`, `cls`, `frameworks`, `views`, `related` and attachments as in `library.html` / `document.html`.
- Favourites for Sara: POL-IT-0012, POL-FN-0005.
- `mock.js → qa` first 3 questions as assistant suggestions.
- One open owner question on POL-IT-0012 §3.3 (Sara → Noura) and one answered question on POL-HR-0003.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Hero stat selection per role; greeting time-of-day; Hijri formatting; feed merge/sort with overdue first; "applicable to me" predicate; language fallback decision |
| Integration | `ITaskSource` fan-out with timeouts (partial response); cache invalidation on events; library scope filters incl. Restricted and external; ask/answer/promote permissions; read audit throttling; RLS sweep |
| Contract | `ITaskSource` contract test kit that M08/M09/M10/M13/M14 implementations must pass |
| E2E (Playwright) | Employee happy path to acknowledgment (timed); multi-role feed; library toggle + filters + favourites; ask the owner end to end; 360 px no-scroll on 4 screens; EN/AR × light/dark; axe |
| Perf | Lighthouse CI on `/tasks` and `/documents/:id`: LCP < 2.5 s desktop, JS ≤ 250 KB gzip per route (SDC-19); k6 `/prt/tasks` at 5,000 concurrent sessions p95 < 500 ms |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI (except the usability study, which is attached to the PR)
- [ ] `ITaskSource` contract kit published, with M08/M09/M10 providers passing it
- [ ] My Tasks is the post-login landing page for all tenant roles
- [ ] Screens reviewed against `tasks.html`, `document.html`, `library.html` (+ `mobile/index.html` for small screens) in EN/AR × light/dark
- [ ] The usability protocol document is written and results recorded
