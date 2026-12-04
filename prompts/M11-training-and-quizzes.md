# M11 · Training and Quizzes

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **S** · Phase C (Engagement) · Depends on: M00, M01, M03, M04, M05, M06, M09, M10 · Blocks: M12 (summary/FAQ tab), M17 (quiz stats), M20 (LTI), M22 (AI-06 question drafting).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

Reading isn't understanding. This module adds:
- **Knowledge checks.** Quizzes per document version with a question bank, randomisation, pass mark and attempt limit. Acknowledgment in M10 is blocked until the user passes on that exact version.
- **Learning aids.** A plain-language summary, one-page highlights and FAQs in both languages.
- **LMS links.** Links to external courses, with completion recorded when it's reported back.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Baseline and **SDC-01…22**, especially SDC-04, SDC-09 (EN+AR), SDC-15 (AI output labelled and needs human acceptance). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md`, `prompts/M10-attestation-and-campaigns.md` | Kernel, and the attestation gate (`IQuizGate`) you implement. |
| `docs/00-SRS.md` §4.15 (TRN-01..03), ATT-04, BR-20, BR-21, AI-05, AI-06, PRT-02, PRT-04 | Requirements. |
| `docs/DESIGN.md` | Tokens and components (AI label, `ai-glow` panel style). |
| `mockup/app/quiz.html` (builder), `mockup/app/document.html` ("Summary & FAQ" tab + quiz modal) | Screens to port. |

**All system design constraints SDC-01 … SDC-22 apply.**

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. **Quiz builder** per document version:
   - single choice, multiple choice and true/false questions, each linked to a clause
   - bilingual question and option text
   - quiz settings: pass mark, attempts allowed, randomise order, draw N from a bank
   - a slot where AI-drafted questions (M22, AI-06) appear labelled and need explicit **Accept**
2. **Quiz runner** used inside the attestation flow, with server-side scoring. A pass is valid **only for the version it was taken on** (BR-21). Implements `IQuizGate` for M10.
3. **Learning aids** (TRN-02):
   - summary, one-page highlights and FAQs per version in EN + AR
   - authored in a "Learning" tab next to the editor, and shown on the document page's **Summary & FAQ** tab
   - AI-drafted highlights carry the AI label until accepted
   - FAQs promoted from "Ask the owner" (M12, PRT-04) land here
4. **LMS link** (TRN-03): attach an external course URL per document (LTI 1.3 launch and completion callback arrive in M20). Show it on the document page, and record completions received via API.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| TRN-01 | Quizzes per version: single, multiple, true/false. Question bank. Randomisation. |
| ATT-04 | Pass mark + retry limit. Acknowledgment accepted only after a pass (gate exposed to M10). |
| BR-21 | A pass is valid only for the version it was taken on |
| TRN-02 | Summary, one-page highlights, FAQs in both languages per version |
| TRN-03 | Link to external LMS courses (URL now). Completion received via API and recorded. The LTI 1.3 transport is M20. |
| BR-20, AI-10 | Any AI-drafted quiz question or highlight is labelled and can't go live without a named human acceptance |
| — | Copy the quiz forward to a new version as a draft (author confirms). Quiz statistics per question (pass rate, most-missed). |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Generating questions or highlights with AI | M22 (calls `IQuizDraftSink` / `ILearningDraftSink`; M11 stores and labels them) |
| Attestation flow, panel, recording quiz score on the attestation | M10 |
| Ask-the-owner Q&A capture and promote action | M12 (calls `IFaqWriter.Promote`) |
| LTI 1.3 launch / AGS completion transport | M20 |
| Org-wide quiz dashboards | M17 (reads `Trn.*` events and stats) |

## 4. Dependencies

**Consumes**
| Contract | From | Use |
|---|---|---|
| `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IFeatureFlags` | M00 | Core |
| `IDocumentCatalogue` (owner), `IVersionQueries` (status, clause list with `stable_key` + numbers, editability), `IClauseReader` | M03/M04/M05 | Clause links, edit rights (only Draft / Under Revision versions are editable) |
| `ITranslationStatus` | M06 | Which languages are required for this document (quiz text completeness) |
| `IPublicationReader` (quiz required flag) | M09 | Show the "Knowledge check" requirement |
| `IAttestationReader.MyOpen(versionId)` | M10 | Runner only for users with an open attestation (or preview mode for authors) |

**Exposes**
| Contract | Kind | Used by |
|---|---|---|
| `IQuizGate.HasPassed(userId, versionId)`, `IQuizGate.Status(userId, versionId)` → `{ required, passed, attemptsUsed, attemptsAllowed, lastScore }` | Contracts | M10 |
| `<QuizRunner versionId onPassed />` React component | Frontend export | M10 panel, M21 mobile |
| `<SummaryFaqTab versionId lang />` React component | Frontend export | M12 document page |
| `IQuizDraftSink.AddDrafts(versionId, questions[], model)`, `ILearningDraftSink.SetDraft(versionId, kind, textEn, textAr, model)` | Contracts | M22 |
| `IFaqWriter.Promote(versionId or documentId, qEn, qAr, aEn, aAr, sourceQuestionId)` | Contracts | M12 |
| `Trn.QuizAttempted`, `Trn.QuizPassed`, `Trn.QuizFailedFinal`, `Trn.LmsCompletionRecorded` | Integration events | M10, M17, M07 (`quiz.failed_max_attempts` to owner) |

## 5. Domain model (schema `trn`)

| Table | Key columns | Rules |
|---|---|---|
| `quiz` | `id`, `tenant_id`, `version_id` (unique), `pass_mark int` (50–100, step 5, default 80), `attempts_allowed int?` (null = unlimited, default 2), `randomize bool` (default true), `draw_from_bank bool`, `draw_count int?`, `status` (`draft` / `ready`), `updated_by`, `updated_at` | Editable only while the version is Draft / Under Revision. **Frozen** (immutable) once the version is Published (trigger), because results must stay explainable. |
| `question` | `id`, `quiz_id`, `order`, `type` (`single` / `multi` / `tf`), `text_en`, `text_ar`, `clause_key?`, `in_bank bool`, `source` (`human` / `ai`), `ai_model?`, `accepted_by?`, `accepted_at?` | `source = ai` and `accepted_by` null → **excluded** from the runner, and the quiz can't be set `ready` (BR-20). |
| `option` | `id`, `question_id`, `order`, `text_en`, `text_ar`, `is_correct bool` | single/tf: exactly one correct. multi: ≥ 1 correct. tf: exactly two options (True/False, localised). |
| `attempt` | `id`, `tenant_id`, `quiz_id`, `version_id`, `user_id`, `attestation_id?`, `started_at`, `submitted_at`, `question_ids uuid[]` (served set + order), `answers jsonb`, `score int`, `passed bool`, `language` | Immutable after submit. Scored server-side. `question_ids` stores what was actually served (randomisation/bank) so the score is reproducible. |
| `learning_aid` | `id`, `tenant_id`, `version_id`, `kind` (`summary` / `highlights` / `faq_item`), `order`, `q_en`, `q_ar`, `text_en`, `text_ar`, `source` (`human` / `ai` / `promoted_question`), `ai_model?`, `accepted_by?`, `accepted_at?`, `source_ref?` | Highlights = bullet list (stored as an array in text with markdown bullets). FAQ items have q+a. Unaccepted AI items aren't visible to readers. |
| `lms_link` | `id`, `tenant_id`, `document_id`, `title_en`, `title_ar`, `url`, `kind` (`url` / `lti13`), `lti_registration_id?`, `required_before_ack bool` (default false) | One or more per document |
| `lms_completion` | `id`, `tenant_id`, `lms_link_id`, `user_id`, `completed_at`, `score?`, `source` (`api` / `lti_ags`), `external_ref` | Idempotent on (`lms_link_id`, `user_id`, `external_ref`) |

### Scoring rules
- single/tf: 1 point when the selected option is correct. multi: 1 point only if the selected set equals the correct set (no partial credit). Score = round(points / served × 100).
- Pass = score ≥ pass mark.
- Attempts: when `attempts_used == attempts_allowed` without a pass, the result is `Trn.QuizFailedFinal`. The owner and Policy Admin are notified. The user sees "No attempts left — the document owner has been notified." An owner or Policy Admin can **grant one extra attempt** (audited).
- Randomise: shuffle question order **and** option order per attempt. Bank: draw `draw_count` from `in_bank` questions (must be ≤ bank size, and ≥ 1 per clause marked "must cover", optional).
- **Version binding (BR-21):** `HasPassed` checks `attempt.version_id == versionId`. Copying a quiz to a new version never copies attempts.
- The runner **never** sends `is_correct` to the client. Correct answers are revealed after submit only if the tenant setting `show_answers_after = true` (default true for passed attempts, false for failed attempts that have retries left).

## 6. API

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /api/v1/trn/versions/{versionId}/quiz` | `doc.edit` (owner/editor), Policy Admin | Builder data |
| `PUT /api/v1/trn/versions/{versionId}/quiz` `{ settings, questions[] }` | `doc.edit` on a Draft/Under Revision version | Save. Validation errors per question (`no_correct_option`, `missing_translation:ar`, `tf_requires_two_options`, `bank_too_small`). |
| `POST /api/v1/trn/versions/{versionId}/quiz/questions/{id}/accept` / `…/discard` | `doc.edit` | Accept or discard an AI draft (BR-20). Audit records the acceptor. |
| `POST /api/v1/trn/versions/{versionId}/quiz/copy-from/{prevVersionId}` | `doc.edit` | Copy forward as a draft |
| `GET /api/v1/trn/versions/{versionId}/quiz/stats` | owner, Policy Admin, Compliance | Attempts, pass rate, per-question correct %, most-missed |
| `POST /api/v1/trn/versions/{versionId}/attempts` | user with an open attestation (or `doc.edit` for preview, `preview = true`, not counted) | Start → served questions without answers + attempts left |
| `POST /api/v1/trn/attempts/{id}/submit` `{ answers }` + `Idempotency-Key` | attempt owner | Score → `{ score, passed, attemptsLeft, review? }` |
| `POST /api/v1/trn/versions/{versionId}/users/{userId}/extra-attempt` `{ reason }` | owner, Policy Admin | Grant one extra attempt |
| `GET /api/v1/trn/versions/{versionId}/learning?lang=` | any user who can see the document | Accepted summary, highlights, FAQs |
| `PUT /api/v1/trn/versions/{versionId}/learning` | `doc.edit` | Edit summary/highlights/FAQ (EN+AR) |
| `POST /api/v1/trn/learning/{id}/accept` | `doc.edit` | Accept an AI-drafted aid |
| `GET/POST/DELETE /api/v1/trn/documents/{docId}/lms-links` | `doc.edit` | Manage LMS links |
| `POST /api/v1/trn/lms/completions` `{ linkId, userRef, completedAt, score?, externalRef }` | API client scope `trn.completions.write` (M20 OAuth) | TRN-03 completion ingest (idempotent) |

**Events published:** `Trn.QuizAttempted`, `Trn.QuizPassed`, `Trn.QuizFailedFinal`, `Trn.LmsCompletionRecorded`.
**Events consumed:** `Pub.VersionPublished` (freeze quiz; refuse publish if quiz required but not `ready`; see gaps), `Ver.VersionCreated` with `basedOnVersionId` (offer copy-forward).

## 7. Screens

### 7.1 Quiz builder: `/documents/:id/quiz` (version = current draft, or `?version=`)
**Mockup:** `mockup/app/quiz.html`. Entry: "Knowledge check → Edit" in the M09 publish wizard, the editor's more-menu, and the document page for authors. Max width 1200 px.
- **Header:**
  - title "Knowledge check"
  - subtitle (LTR) "`POL-IT-0012 · v4.0 ·` title"
  - button **Generate questions with AI** (violet text, `sparkles`, AI panel style). Visible only when the `ai.authoring` flag is on; it calls M22. When the flag is off the button is hidden.
- **Questions column** (cards, stacked):
  - Card header: number tile (green-dark), type select (Single choice / Multiple choice / True / false), AI label "AI draft — review" when `source = ai` and not accepted, spacer, clause tag `§3.2` (LTR; a click opens a clause picker), delete (danger icon-button with confirm).
  - Question text input (semibold). **EN and AR fields**: the mockup shows one input, so add an EN | ع pill toggle in the card header that switches all text fields of the card. A small red dot on the toggle shows the language is incomplete.
  - Options: radio (single/tf) or checkbox (multi) marking correct + option input + green "Correct" chip on correct ones. "+ Add option" (not for tf). Remove option ✕. TF auto-creates "True"/"False" (localised, read-only text).
  - AI draft cards use the AI panel style (3 px violet start bar) with actions: success sm **Accept**, ghost sm **Discard**.
  - Secondary button **Add question** at the bottom. Drag handle to reorder (dnd-kit, keyboard accessible).
- **Settings aside** (320 px, sticky):
  - title "Quiz settings"
  - **Pass mark** slider 50–100 step 5 with the value at the inline end ("80%")
  - **Attempts allowed** select 1 / 2 / 3 / Unlimited
  - switch **Randomize question order**
  - switch **Draw from question bank** → reveals "Questions per attempt" number (≤ bank size) and an "In bank" checkbox per question card
  - info box: "A pass is valid only for the version it was taken on."
  - **Stats** link (when the version is published) → stats drawer
  - Sticky bar: ghost **Cancel**, primary **Save**. Save validates. Errors are scrolled into view and the card is outlined red.
- **Preview** button (secondary, header): opens `<QuizRunner preview>` in a modal (not counted).
- **Read-only:** when the version is Published, all inputs are disabled with a banner "This quiz is locked because the version is published. Start a new version to change it." plus a **Copy to new draft** action when a newer draft exists.
- States: loading skeleton cards; empty ("No questions yet — add one or generate with AI"); error.

### 7.2 Quiz runner: modal inside the attestation flow
**Mockup:** `mockup/app/document.html` quiz modal (`#modal=quiz`).
- Modal lg: violet tile `list-checks`, title "Knowledge check", subtitle "3 questions · pass mark 80% · 2 attempts left".
- Question cards: "1." number in green-dark + text. Options as full-width selectable rows (radio or checkbox), selected = green-dark border + mint background. Keyboard: arrows within a group, Space selects.
- Caption: "Your result is recorded against this version only."
- Footer: Cancel / primary **Submit answers** (disabled until every question is answered).
- **Result view** (same modal):
  - **Passed**: done illustration, "You passed — 100%", primary "Continue to acknowledge" → the M10 ack modal.
  - **Failed with attempts left**: "75% — pass mark is 80%", "1 attempt left", secondary "Review the document", primary "Try again". Correct answers are not shown.
  - **Failed final**: "No attempts left — the document owner has been notified." with ghost Close.
- Language: questions render in the **content language** the user is reading. If the AR text is missing, fall back to EN with the notice "Shown in English".

### 7.3 Summary & FAQ tab on the document page (component used by M12)
**Mockup:** `mockup/app/document.html` tab "Summary & FAQ".
- **Summary**: heading "Summary" + paragraph.
- **One-page highlights** in an AI-panel style box:
  - AI label "One-page highlights", plus caption "AI draft · approved by the owner" when `source = ai` and accepted, or nothing when human-written
  - bullet list
- **Frequently asked questions**: accordion items (`details`), bordered with 12 px radius, question semibold + chevron (rotates when open), answer text. Items promoted from Ask-the-owner show a small tag "From a colleague's question".
- **Related training** (TRN-03), when LMS links exist: card rows with a `graduation-cap` tile, course title, "Opens in your learning system", and a status chip "Completed 12 Nov" when a completion is recorded.
- Direction follows the document content language toggle.
- Empty: "No summary yet". Hidden entirely for readers if there are no aids and no LMS links.

### 7.4 Learning editor: tab "Learning" in the M04 editor's side panel (`/documents/:id/edit?panel=learning`)
Not in the mockup. Fields:
- Summary (EN/AR textarea, 600 chars max each)
- Highlights (list editor, max 8 bullets, EN/AR)
- FAQ items (q/a pairs EN/AR, reorder, delete)
- LMS links list (title EN/AR, URL, kind, "required before acknowledgment" switch, disabled until M20 for LTI)
AI drafts show Accept/Discard like the quiz cards. Saving requires both languages when the document requires an Arabic translation (from M06).

### 7.5 Quiz stats drawer
Not in the mockup. Drawer from the builder:
- KPIs: attempts, pass rate, average score, final failures
- per-question bar chart (% correct), with most-missed highlighted
- table of users with final failure + "Grant extra attempt" action (reason required)

**All screens:** EN/AR, light/dark, the four states, axe clean (radio groups labelled, the slider has an accessible value text).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M11-US-01 | As an **Author**, I want to build a quiz with single, multiple and true/false questions linked to clauses so that I check the points that matter. | TRN-01 |
| M11-US-02 | As an **Author**, I want a pass mark and attempt limit so that the check is meaningful but fair. | ATT-04 |
| M11-US-03 | As an **Author**, I want questions randomised and drawn from a bank so that people can't just share answers. | TRN-01 |
| M11-US-04 | As an **Employee**, I want to take the quiz in my reading language and know my result immediately so that I can acknowledge without delay. | ATT-04, LOC-05 |
| M11-US-05 | As the **organisation**, we need a pass to count only for the exact version so that a new version re-checks understanding. | BR-21 |
| M11-US-06 | As an **Author**, I want AI-suggested questions clearly labelled and only used after I accept them so that quality stays under human control. | AI-06, BR-20, AI-10 |
| M11-US-07 | As an **Employee**, I want a short summary, highlights and FAQs in my language so that I understand the policy quickly. | TRN-02 |
| M11-US-08 | As an **Owner**, I want good questions from colleagues promoted into the FAQ so that everyone benefits. | PRT-04, TRN-02 |
| M11-US-09 | As a **Policy Admin**, I want to link a document to an LMS course and see completions so that training and policy stay connected. | TRN-03 |
| M11-US-10 | As an **Owner**, I want quiz statistics and the ability to grant an extra attempt so that I can fix confusing questions and unblock people. | ATT-04 |

## 9. Acceptance criteria

**M11-US-01: builder**
- **Given** a single-choice question with no correct option, **when** I save, **then** the error "Mark one correct option" shows on that card and nothing is saved.
- **Given** a True/false question, **then** exactly two options True/False (localised) exist and can't be edited or removed.
- **Given** the document requires Arabic, **when** a question lacks AR text, **then** save is blocked with `missing_translation:ar`, and the card's ع toggle shows a red dot.
- **Negative:** a user without edit rights on the document gets `403`. A Published version's quiz is read-only (API `409 quiz_locked`).

**M11-US-02: pass mark and attempts**
- **Given** pass mark 80% and 2 attempts, **when** a user scores 75% twice, **then** the second result is "No attempts left…", `Trn.QuizFailedFinal` fires, the owner is notified, and M10's acknowledge stays blocked.
- **Given** the owner grants an extra attempt with a reason, **then** the user can start a third attempt, and the audit records who, why and when.

**M11-US-03: randomisation and bank**
- **Given** randomise on, **then** two attempts by the same user present a different question/option order, and `attempt.question_ids` records each order.
- **Given** a bank of 10 and draw 4, **then** each attempt serves 4 distinct bank questions. Setting draw = 12 fails with `bank_too_small`.

**M11-US-04: runner**
- **Given** Sara reads in Arabic, **then** the quiz shows Arabic text RTL. Submit stays disabled until all are answered. The result returns in < 500 ms.
- **And** the network response of `POST /attempts` never contains `is_correct` (automated check).
- **Given** a double-submit (same Idempotency-Key), **then** one attempt is recorded.

**M11-US-05: version binding**
- **Given** Sara passed on v3.1, **when** v4.0 publishes with quiz required, **then** `IQuizGate.HasPassed(Sara, v4.0) = false`, and she must pass v4.0's quiz.

**M11-US-06: AI drafts**
- **Given** M22 adds 2 draft questions, **then** they show with "AI draft — review" and the violet bar, they aren't served to users, and the quiz can't be marked ready while they're unaccepted. **Accept** records `accepted_by` and `accepted_at` (audit). **Discard** removes them.
- **Given** the AI flag is off, **then** the Generate button is hidden.

**M11-US-07: learning aids**
- **Given** a summary, 4 highlights and 2 FAQs in EN+AR, **then** the Summary & FAQ tab shows them in the content language. An AI-drafted, accepted highlights block shows "AI draft · approved by the owner". An unaccepted one isn't visible to readers.

**M11-US-08: promote FAQ**
- **Given** the owner promotes an answered question from M12, **then** a new FAQ item exists on the current version with `source = promoted_question` and the "From a colleague's question" tag. The asker's identity isn't shown.

**M11-US-09: LMS**
- **Given** an LMS link "Security awareness 101", **then** it shows under Related training. **When** `POST /lms/completions` arrives for Sara (valid client scope), **then** her chip shows "Completed {date}". A repeat with the same `externalRef` is ignored.
- **Negative:** a completion call without scope `trn.completions.write` returns `403`.

**M11-US-10: stats**
- **Given** 50 attempts, **then** the drawer shows the pass rate and per-question % correct, highlighting the lowest. Only the owner and users holding the quiz-analytics permission (seeded in the Policy Admin and Compliance templates) can open it.

## 10. Expected result (demo script)
1. As **Noura (Author)**, open the v4.0 draft quiz. Two questions are seeded. Click **Generate questions with AI** (if M22 is enabled; else add manually). Two AI drafts appear. Accept one and discard one.
2. Add a True/false question linked to §3.6. Toggle **ع** and fill in the Arabic. Set pass mark 80%, 2 attempts, randomise, then **Save**. **Preview** the quiz.
3. In the learning panel, write the summary, highlights and 2 FAQs in EN/AR.
4. After publish (M09) as **Sara**, read the policy (M10 panel), **Take the quiz**, fail once (75%), retry, pass (100%), and continue to acknowledge.
5. As Noura, open quiz **Stats**: pass rate and most-missed question.
6. Switch to Arabic + dark mode. Builder and runner mirror correctly.

## 11. Seed data
- POL-IT-0012 v3.1 (published): quiz with 3 questions (from `document.html`: password sharing, where to store Confidential files, lost laptop reporting), pass 80%, 2 attempts.
- POL-IT-0012 v4.0 (draft): quiz with 2 questions from `quiz.html` (§3.2, §3.3) + 2 AI drafts (§3.5 AI tools, §3.6 lost device) unaccepted.
- Learning aids for v3.1: summary, 4 highlights (h1–h4 from `document.html`), 2 FAQs (f1, f2), EN+AR.
- One LMS link on POL-IS-0001 "Security awareness 101" with Sara's completion.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Scoring (single / multi exact-set / tf); pass threshold edges (79/80); attempts exhaustion; randomisation seeding; bank draw; BR-21 gate; validation rules |
| Integration | Builder save/lock on publish; AI draft accept/discard + audit; runner never leaks answers; idempotent submit; extra-attempt grant; LMS completion ingest idempotency + scope; `Trn.*` events consumed by M10 |
| E2E (Playwright) | Build a quiz EN/AR; preview; fail → retry → pass inside the attestation flow; Summary & FAQ tab; EN/AR × light/dark; axe (radio groups, slider) |
| Load | 2,000 concurrent quiz submissions p95 < 500 ms |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] `IQuizGate` contract tested from M10's side (contract test)
- [ ] `<QuizRunner>` and `<SummaryFaqTab>` exported and shown on `/dev/design-kit`
- [ ] No endpoint returns correct answers before submit (automated test)
- [ ] Screens reviewed against `quiz.html` and the `document.html` tab/modal in EN/AR × light/dark
