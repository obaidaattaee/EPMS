# M05 · Version Control

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase B (Document lifecycle) · Depends on: **M00–M04** · Blocks: M06, M08 (version hash, redline), M09 (publish/supersede), M10 (re-attestation on major), M11 (quiz per version), M13, M18.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

M04 implemented a **draft-only skeleton** of `ver.document_version` inside the `Epms.Modules.Versions` project, plus the content store (`aut.content_variant`, `aut.clause` with stable keys). M05 completes the **Versions module**:
- major/minor numbering driven by change class
- mandatory change summary
- content hashing and **database-enforced immutability** of published versions
- one published version per document
- comparison of any two versions side by side and as a redline, in either language
- restore as a new draft
- prior-version visibility rules
- the plain-language "What changed" note

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M03-library-and-search.md`, `prompts/M04-authoring-and-templates.md` | The document aggregate, lifecycle contract, the `IContentStore` clause projection and the version skeleton you extend. |
| `docs/12-system-architecture.md` §3.3 (immutable records via DB triggers), §6 | SDC-04 is central to this module. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/00-SRS.md` §4.7 (VER-01..07), §6.2 (Document Version entity), §6.3 (version state machine), §7 BR-03, BR-04, BR-16, BR-21; §4.8 WF-06 (version hash), WF-09 (editors) | Requirements. |
| `docs/DESIGN.md` | `diff-del` / `diff-ins` styles, timeline component. |
| `mockup/app/versions.html`, `mockup/app/approval.html` (Redline tab), `mockup/app/document.html` (Versions tab) | Screens to port. |
| `mockup/data/mock.js` (`versions`, `clauses` with `en_new`/`ar_new`/`added`) | Seed data and the diff example. |

**All system design constraints SDC-01 … SDC-22 apply.** SDC-04 (immutability at DB level) and SDC-03 (audit) are the heart of this module.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Every document has a clear, tamper-proof history:
- each version knows who wrote it, when, what changed and why (change summary + class)
- a published version can **never** be modified, even by a direct SQL `UPDATE` as the application role
- publishing a new version supersedes the old one automatically
- only one version is in force at a time
- anyone permitted can compare any two versions clause by clause, in English or Arabic, as a redline or side by side
- authors can restore an old version as a new draft

After M05, any two versions compare correctly in EN and AR, and a published version can't be modified even through SQL.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| VER-01, BR-03 | Major and minor versions. The change class (major/minor) is chosen at submit. The document type rules (M02) map change class → workflow (M08) and re-attestation (M10). Numbering is in §5.2. |
| VER-02 | Each version stores author, editors, timestamps, status, **mandatory change summary**, change class, approval record link, content hash. **Published versions are immutable.** |
| VER-03 | Compare any two versions side by side and as a redline, in either language. Alignment is by clause `stable_key`, with a word-level diff inside modified clauses. Moved clauses are detected. |
| VER-04, BR-04 | Only one Published version per document (and per language variant, see §5.4). Publishing a new version moves the previous one to Superseded atomically. |
| VER-05 (Should) | Restore a prior version as a new draft (content copied, stable keys preserved) |
| VER-06 (Could) | Employees see prior versions only when the document type allows it (M02 `prior_versions_visible`) |
| VER-07 (Should) | Plain-language "What changed" note per version, EN/AR. It is authored, or AI-suggested (M22) and then approved by the author, with an "AI draft · confirmed by author" label. |
| §6.3 | The version state machine: Draft, In Review, Approved, Published, Superseded, Retired, Archived. Transitions are requested by M08/M09/M13 via `IVersionLifecycle`. |
| WF-06 (hash part) | `content_hash` = SHA-256 over the canonical JSON of **all** language variants + attachment file hashes + change class. It's computed at submit and re-verified at every approval decision and at publish. |
| IPublishedContentProvider | The real implementation (replaces M03's seed provider) |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Workflow routing, approval decisions, approval record content | **M08** (M05 stores `approval_record_id` and the frozen hash) |
| The publish action, effective-date scheduling, audiences, and the `Pub.*` events | **M09** (calls `IVersionLifecycle.MarkPublished` / `MarkRetired` and publishes `Pub.VersionPublished`, `Pub.VersionSuperseded`, `Pub.DocumentRetired`) |
| Re-attestation on major versions | **M10** (reacts to `Pub.VersionPublished` with `changeClass=major`) |
| Archive/purge by retention, legal hold | **M13** |
| AI generation of "What changed" | **M22** (M05 stores it with `ai_suggested` + acceptance) |
| Translation out-of-date flags | **M06** (uses M05's clause diff contract) |

## 4. Dependencies

**Consumes:**
- M00 `IAuditWriter`, `IOutbox`
- M01 `ICurrentUser`, `IScopeEvaluator`, permissions (`doc.view_drafts`, `doc.edit`, plus the mockup's `versions` view right for Approver/Auditor, see §7)
- M02 `IDocumentTypeCatalogue` (`prior_versions_visible`)
- M03 `IDocumentCatalogue`, `IDocumentLifecycle`, `IDocumentVisibility`, `IDocumentIndexer`
- M04 `IContentStore`, `IContentCommands.CopyForNewVersion`, `IAttachmentReader`

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `IVersionQueries` (`Get`, `ListForDocument(user)`, `GetPublished(docId)`, `GetDraft(docId)`, `GetEditors(versionId)`) | Contract | M06, M08, M09, M10, M11, M12, M17, M18 |
| `IVersionCommands` (`SetChangeInfo(versionId, class, summaryEn/Ar, whatChangedEn/Ar, whatChangedAiInteractionId?)`, `RestoreAsDraft(versionId)`) | Contract | M04 submit modal, M08 |
| `IVersionLifecycle` (`Submit(versionId)` → freeze + hash + number; `ReturnToDraft`; `Approve(approvalRecordId, expectedHash)`; `MarkPublished(versionId, effectiveAt)` → also `MarkSuperseded` on the previous published version; `Withdraw`; `MarkRetired`; `Archive`) | Contract | M08, M09, M13 |
| `IVersionDiff` (`Compare(aVersionId, bVersionId, lang)` → `[{stable_key, number_a, number_b, change: added|removed|modified|moved|unchanged, tokens:[{op:eq|ins|del, text}]}]`, `Summary(a,b)` → counts) | Contract | M06 (flags), M08 (redline tab, "+1 clause added, 2 modified"), M04 ("Changed by" markers), M15 (mapping impact), M22 |
| `IPublishedContentProvider` (owner; replaces M03's seed implementation) | Contract | M03 Content tab, M10 reading view, M12, M22 |
| `IClauseReader` (`GetClauses(versionId, language)` → `[{stable_key, number, text}]`, `GetClause(versionId, stableKey, language)`; published versions are immutable) | Contract | M06, M11, M12, M14, M15, M22 |
| `Ver.VersionCreated` (carries `basedOnVersionId` / `restoredFromVersionId`), `Ver.ChangeInfoSet`, `Ver.VersionSubmitted`, `Ver.VersionReturned`, `Ver.VersionApproved`, `Ver.VersionRestored` | Integration events | M03 (label, reindex), M06, M07, M08, M11, M17 |

M05 does **not** publish "published", "superseded" or "retired" events. M09 owns those (`Pub.VersionPublished`, `Pub.VersionSuperseded`, `Pub.DocumentRetired`, see docs/14). It calls `IVersionLifecycle` inside its own transaction and writes the `Pub.*` events to the outbox. Consumers that react to publication (M03 reindex, M06, M10, M11, M13, M15, M22) subscribe to `Pub.VersionPublished`.
| Frontend `<VersionTimeline>`, `<VersionCompare>` (redline + side-by-side, language toggle), `<RedlineInline>` | Frontend contract | M03 Versions tab, M08 approval screen, M06 |

## 5. Domain model (schema `ver`)

### 5.1 `document_version` (extends the M04 skeleton)
| Column | Notes |
|---|---|
| `id`, `tenant_id`, `document_id` | |
| `number` (`major int`, `minor int`) + `label` text (`"3.1"`) | Assigned at **submit** (§5.2). Drafts display `provisional_label`. |
| `status` | `draft`, `in_review`, `approved`, `published`, `superseded`, `retired`, `archived` |
| `change_class` | `major`/`minor`, required at submit |
| `change_summary_en`, `change_summary_ar` | **At least one is required at submit** (in the master language). Max 2,000 chars. |
| `what_changed_en`, `what_changed_ar`, `what_changed_ai_interaction_id`, `what_changed_confirmed_by` | VER-07. If AI-sourced, a confirmation is required before submit. |
| `author_id`, `editors uuid[]` | From M04. Frozen at submit. |
| `based_on_version_id` | The published version this draft started from (null for the first) |
| `restored_from_version_id` | VER-05 |
| `content_hash bytea`, `hash_algo` | Set at submit, re-verified at approve and publish |
| `approval_record_id` | From M08 |
| `submitted_at`, `approved_at`, `published_at`, `effective_date`, `superseded_at`, `retired_at`, `archived_at` | |
| `created_at`, `last_saved_at` | |

### 5.2 Numbering rules
- **First submission of a never-published document:** `1.0` (major forced; a minor choice is rejected with `422 first_version_must_be_major`).
- **Later:** from the **base published version** `x.y`:
  - major → `(x+1).0`
  - minor → `x.(y+1)`
- The number is reserved at submit. If the draft is returned and resubmitted with a different class, it's recomputed. Numbers that were never published may be reused **only** while the version is still the same draft (a number is never reused once a version reached Approved).
- **Pre-publication display:** never-published drafts show `0.{n} draft`, where `n` = number of times the draft has been submitted + 1 (matching the mockup's `0.1`, `0.3`). This label is cosmetic and isn't stored as `number`.
- A unique index on `(document_id, major, minor)` where `status <> 'draft'`.

### 5.3 Immutability (SDC-04)
- **The BEFORE UPDATE trigger** on `document_version`:
  - if `OLD.status IN ('approved','published','superseded','retired','archived')`, only these columns may change: `status` (along allowed transitions), the `*_at` timestamps, `effective_date` (only while `approved`)
  - **any other column change raises an exception**
- **The BEFORE UPDATE/DELETE trigger** on `aut.content_variant`, `aut.clause` and `aut.attachment` rows whose version is past `draft`/`in_review` raises an exception. While `in_review`, content is locked by the app (read-only editor) **and** by the trigger except for comment tables.
- **DELETE** of any non-draft version is forbidden by trigger.
- These triggers run for the `epms_app` role, so they apply to the application and to anyone using its credentials. A test proves it with raw SQL.

### 5.4 One published per document and language (VER-04, BR-04)
- A partial unique index: `(document_id) WHERE status = 'published'`.
- `MarkPublished(v)` runs inside the caller's (M09's) transaction:
  1. lock the document row
  2. set the current published version → `superseded` (`superseded_at`)
  3. set `v` → `published` (`published_at`, `effective_date`)
  4. update M03 (`current_published_version_id`, status Published)
  5. audit
  6. return `{ publishedVersionId, supersededVersionId }` so **M09** writes `Pub.VersionSuperseded` + `Pub.VersionPublished` to the outbox in the same transaction
- **Language dimension:** a version contains all its language variants. When M06's rule "master-only with banner" applies, the translation variant inside the published version may be marked `translation_status=outdated` (owned by M06). There's still exactly one published **version**, so per-language uniqueness holds automatically. *(If the product later needs translations published on a different version than the master, that's a change request; see the gap list.)*

### 5.5 State transitions (SRS §6.3)
| From → To | Who (contract caller) | Guard |
|---|---|---|
| draft → in_review | M08 `Submit` | `change_class` + summary set, M04 submit checks pass, hash computed |
| in_review → draft | M08 return/reject | keeps comments and history (BR-05) |
| in_review → approved | M08 final approval | `expectedHash == content_hash` |
| approved → published | M09 publish (now or on the effective date) | the hash is re-verified |
| approved → draft | M09 withdraw before publish | |
| published → superseded | automatic on a newer publish | |
| published → retired | M09 retire | |
| retired/superseded → archived | M13 retention | |
| archived → (purge) | M13 | unless legal hold (M13) |

An invalid transition → `409 invalid_version_transition`.

### 5.6 Diff algorithm (VER-03)
1. Load the clause projections of A and B for the language (`IContentStore.GetClauses`).
2. Align by `stable_key`:
   - in B only → **added**
   - in A only → **removed**
   - in both with a different normalized text → **modified**
   - in both, same text, different relative order → **moved**
   - otherwise **unchanged**
3. For modified clauses, run a **word-level** diff with diff-match-patch over tokens (whitespace + punctuation split; works for Arabic). Merge tiny equal runs (< 2 tokens) for readability.
4. Normalize before comparing: Unicode NFC, collapsed whitespace, tatweel removed. Diacritics are kept (they're meaningful in legal Arabic).
5. **Summary:** counts of added/removed/modified/moved + affected sections.
6. **Uploaded-source versions** (AUT-02) diff at document level only, with the note "Clause comparison isn't available for uploaded files", plus a text diff of the extracted text as a fallback.

Results are cached per (A, B, lang) because published versions are immutable.

## 6. API

All under `/api/v1/ver`.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /documents/{documentId}/versions` | see §6.1 visibility | Timeline: number/label, status, class, date, author, summary, what-changed |
| `GET /versions/{id}` | same | Detail incl. hash (hex, for auditors), approval record link |
| `GET /compare?a={versionId}&b={versionId}&lang=en\|ar` | same, for **both** versions | Diff payload (§5.6) + summary counts |
| `PUT /versions/{id}/change-info` | `doc.edit` + scope; draft only | Class, summary EN/AR, what-changed EN/AR (+ AI interaction id + confirmation) |
| `POST /versions/{id}/restore` | `doc.edit` + owner/admin | VER-05 → new draft (`409 draft_exists` if one exists) |
| `GET /documents/{documentId}/published-content?lang=` | `doc.view_published` + visibility | Used by the document page Content tab and M10 |
| internal `IVersionLifecycle` only | — | Not exposed over HTTP. M08/M09/M13 call it in-process. |

### 6.1 Who can see which versions (VER-06)
- **Published version:** anyone who can see the document (M03 rules).
- **Superseded/retired/archived versions:**
  - users with `doc.view_drafts` (any scope that matches the document), Approvers (the mockup gives `versions` to approvers), Auditors and Compliance
  - Employees/External only if the type's `prior_versions_visible = true`
- **Draft/in-review versions:** `doc.view_drafts` scope (Own/Asg/Y), or the assigned reviewer via the M08 contract.
- A forbidden version id returns 404 (don't leak existence).

**Integration events published:** §4. **Consumed:** `Aut.ContentSaved` (invalidate the draft diff cache), `Lib.DocumentDeleted` (cascade delete drafts only).

## 7. Screens

### 7.1 Version history & compare (`/documents/{code}/versions`). Mockup: `mockup/app/versions.html`
- **Visible to** Author, Policy Admin, Compliance, Auditor and Approver (mockup `EXTRA.versions`), and to Employees when VER-06 allows it.
- **Header:** document title, subtitle "{code} · Version history", end side **Open document** (secondary, file-text icon).
- **Two-column layout** (timeline 380 px / compare fills the rest; stacked under 1024 px).
- **Timeline card** ("Timeline", sub "Published versions are immutable"):
  - Newest first, as a vertical timeline with icons (major = `git-commit-vertical` green-dark tile; minor = `git-commit-horizontal` grey).
  - **Each item:**
    - **v3.1** bold + status chip (published green, superseded outline, archived dark, in review amber, draft grey) + class chip (Major violet / Minor slate)
    - date · author name
    - the change summary line
    - small **A** and **B** pill buttons to pick compare sides (the selected state is filled ink; A and B can't be the same version)
    - **Restore as draft** (ghost, `rotate-ccw`): only on non-published, non-in-review versions, and only with `doc.edit`. Confirm modal → toast "Restored as a new draft" → navigate to the editor.
  - A lock icon with the tooltip "Immutable — SHA-256 {first 8}…" on published/superseded items (auditors can copy the full hash).
- **Compare card:**
  - **Header:** "Compare **v3.1 → v4.0**", sub "Pick A and B in the timeline"; pill tabs **Redline / Side by side**; language pills **EN / ع**.
  - **"What changed" strip:** sparkles label (if AI-sourced: "AI draft · confirmed by author") and the plain-language note.
  - **Summary chips:** "+1 added · 2 modified · 0 removed · 0 moved".
  - **Redline view** (`dir` follows the chosen language): every clause in B's order with its number. Modified clauses show inline `diff-del` (strikethrough red-soft) and `diff-ins` (green-soft). Added clauses are wholly `diff-ins` with a "New" chip; removed clauses are wholly `diff-del` with a "Removed" chip; moved clauses show a "Moved from 3.2" chip. Headings render as section titles.
  - **Side-by-side view:** two columns with headers "v3.1" / "v4.0", clauses aligned row by row by stable key (empty cell placeholders for added/removed), and synchronized scrolling.
  - A **"Changes only"** toggle (default on for long documents with more than 40 clauses).
- **States:** skeleton timeline/compare; "Pick two different versions"; error; an uploaded-source note.
- **Mobile:** the timeline collapses to a select for A/B, and side-by-side becomes stacked with a sticky A/B switch.

### 7.2 Document page "Versions" tab (slot in M03's frame). Mockup: `document.html` tab "versions"
- A compact `<VersionTimeline>` list (number, status chip, class chip, date · author, summary line). Draft and in-review rows appear only for users with `versions` visibility.
- A "Compare versions" link → 7.1 (only for users with the compare right).

### 7.3 Approval screen "Redline vs vX" tab (slot used by M08). Mockup: `approval.html` tab "redline"
- `<VersionCompare mode="redline" changesOnly>` between the base published version and the version under review.
- A legend at the top: green "abc Inserted", red strikethrough "abc Deleted".
- EN/ع toggle.
- The "Change summary" tab's counters ("+1 clause added", "2 clauses modified") come from `IVersionDiff.Summary`.

### 7.4 Editor markers (slot used by M04)
- Clauses modified vs the base version show an amber start bar and "Changed by {editor} · {relative time}" from `IVersionDiff` + the M04 edit metadata.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M05-US-01 | As an **author**, I want to classify my change as major or minor and get the right version number automatically so that readers know how significant it is. | VER-01, BR-03 |
| M05-US-02 | As an **approver**, I want every version to carry a mandatory change summary, its author and editors so that I can decide quickly and know who can't approve. | VER-02, WF-09 |
| M05-US-03 | As an **auditor**, I want published versions to be impossible to alter, with a verifiable hash, so that the evidence holds. | VER-02, SDC-04, BR-16 |
| M05-US-04 | As a **reader**, I want exactly one version in force, with older ones superseded automatically, so that I never follow an outdated policy. | VER-04, BR-04 |
| M05-US-05 | As a **reviewer or owner**, I want to compare any two versions as a redline or side by side, in English or Arabic, so that I see exactly what changed. | VER-03 |
| M05-US-06 | As an **author**, I want to restore an older version as a new draft so that I can roll back a bad change through the normal approval. | VER-05 |
| M05-US-07 | As a **policy admin**, I want to control whether employees can see prior versions per document type so that superseded rules don't confuse staff. | VER-06 |
| M05-US-08 | As an **employee**, I want a short plain-language "What changed" note so that I understand a new version without reading everything. | VER-07 |

## 9. Acceptance criteria

**M05-US-01: numbering**
- **Given** POL-IT-0012 published v3.1 and a draft, **when** it's submitted as **major**, **then** its number is 4.0. **When** returned and resubmitted as **minor**, **then** it becomes 3.2.
- **Given** a never-published document, **when** submitted as minor, **then** `422 first_version_must_be_major`. As major, it's 1.0.
- **And** the draft list shows "0.3 draft" for a document submitted twice and still unpublished.

**M05-US-02: change info**
- **When** the submit is attempted with no change summary in the master language, **then** `422 change_summary_required`, and the M04 submit modal shows "Describe what changed so approvers can decide quickly."
- **Then** the version record shows author u03 and editors `[u03, u19]` (from M04 co-editing), and `IVersionQueries.GetEditors` returns them for M08's SoD check.

**M05-US-03: immutability**
- **Given** v3.1 published, **when** the app role runs `UPDATE ver.document_version SET change_summary_en='x' WHERE id=…`, **then** Postgres raises `immutable_version`. The same goes for `UPDATE aut.clause …` and `DELETE FROM aut.attachment …` of that version.
- **When** M08 approves with an `expectedHash` that doesn't match (content changed after submit through a bug), **then** the approval is refused with `409 hash_mismatch`, and an alert is raised.
- **And** the hash is reproducible: recomputing from the stored content equals `content_hash` (a nightly job verifies all published versions and reports drift to M18).

**M05-US-04: one published version**
- **When** v4.0 is published, **then** in one transaction v3.1 becomes `superseded`, v4.0 becomes `published`, the document's `current_published_version_id` = v4.0, and M09 (the caller, owner of the `Pub.*` events) emits `Pub.VersionSuperseded` and `Pub.VersionPublished {changeClass:'major', previousVersionId:v3.1}` **once** each, in that same transaction. M05 itself emits no `Pub.*` event.
- **Negative:** two concurrent publish calls for different versions of the same document → exactly one succeeds, and the other gets `409 already_published_concurrently` (the partial unique index proves it).

**M05-US-05: compare**
- **Given** the seed (v3.1 vs v4.0), **then** the redline shows:
  - clause 3.2 modified (MFA on all systems)
  - clause 3.4 modified (1 hour vs 2 hours device-loss reporting)
  - clause 3.5 added
  - everything else unchanged
  - the summary "+1 added · 2 modified · 0 removed · 0 moved"
- **When** I switch to ع, **then** the same structure shows with Arabic tokens diffed word by word, the layout is RTL, and clause numbers are aligned.
- **When** a clause is moved without a text change, **then** it's labelled "Moved from 3.x" and isn't shown as removed + added.
- **Side by side:** rows align by stable key, and an added clause has an empty left cell.
- **Negative:** comparing versions of two different documents → `422`. Comparing a version you can't see → `404`.
- **Performance:** a diff of two 300-clause versions < 800 ms p95 (cached on repeat).

**M05-US-06: restore**
- **Given** v3.0 superseded, **when** the owner restores it, **then** a new draft is created with v3.0's content and stable keys, `restored_from_version_id = v3.0`, `based_on_version_id` = current published (v3.1), the document status becomes Under Revision, and the editor opens.
- **Negative:** restoring when a draft already exists → `409 draft_exists` with its link. A non-owner author → `403`.

**M05-US-07: prior-version visibility**
- **Given** the type POL with `prior_versions_visible=false`, **when** Sara (Employee) opens the Versions tab, **then** only the published version is listed, and `GET /ver/versions/{v3.0 id}` → 404.
- **Given** it's switched to true in M02, **then** Sara sees superseded versions (read-only, no compare unless she can see both).

**M05-US-08: what changed**
- **Given** v4.0's what-changed is AI-sourced but not confirmed, **then** submit is blocked with `422 what_changed_unconfirmed`. After confirmation, the label reads "AI draft · confirmed by author" everywhere it's shown (approval screen, compare strip, notification).

**Cross-cutting**
- **Audit:** submit (with hash), approve-hash verification, publish/supersede, restore, change-info edits and hash drift detection are each audited.
- **RTL/a11y:** diff insertions and deletions aren't conveyed by colour only (strikethrough + `aria-label` "Deleted: …" / "Inserted: …"); A/B buttons have `aria-pressed`; axe is clean in EN/AR.

## 10. Expected result (demo script)
1. As **Noura**: open POL-IT-0012 › Versions. The timeline shows v1.0 archived, v2.0 and v3.0 superseded, v3.1 published and v4.0 in review, each with class chips and summaries.
2. Pick A=v3.1, B=v4.0. The redline shows the MFA change, the 2 h → 1 h change and the new AI clause 3.5, with the summary chips.
3. Switch to ع to see the Arabic redline, then to Side by side to see aligned rows.
4. In psql as the app role, try to update v3.1's summary: an error is raised. Show the hash on the lock tooltip.
5. Restore v3.0 as a draft (after the v4.0 workflow ends, or on a second document): the editor opens with old content and the same keys.
6. (With M08/M09 stubs or later modules) publish v4.0: v3.1 becomes superseded automatically, and the document page shows v4.0.

## 11. Seed data
- POL-IT-0012 versions exactly as in `mockup/data/mock.js` `versions`:
  - 1.0 major 2023-04-01 u03 archived "Initial version."
  - 2.0 major 2024-09-15 u03 superseded
  - 3.0 major 2025-10-01 u19 superseded
  - 3.1 minor 2026-10-01 u03 **published** "Clarified limited personal use; editorial fixes."
  - 4.0 major 2026-11-28 u03 **in_review**, with the summary from the mock and what-changed "New clause on generative AI tools; MFA on all systems; device loss reporting reduced to 1 hour." (AI-sourced, confirmed by u03)
- The content of each version is built from `M.clauses` (v4.0 uses `en_new`/`ar_new`/`added`), with the same stable keys. Hashes are computed by the seeder.
- All other published documents: a single published version with the label from `mock.js` (`version` field). Drafts show `0.n`.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Numbering rules (first version, major/minor, resubmit with a class change); state transition guard table; diff aligner (added/removed/modified/moved/unchanged); Arabic tokenization + NFC/tatweel normalization; hash canonicalization (stable key order, whitespace) |
| Integration (DB) | Immutability triggers for every protected table and column (raw SQL as `epms_app`); partial unique index under concurrent publish; publish transaction emits exactly one pair of events; restore copies keys; visibility (VER-06) returns 404 |
| Contract | `IVersionDiff` output schema (consumed by M06/M08/M15); `IVersionLifecycle` transitions; `IPublishedContentProvider` |
| E2E (Playwright) | Versions page A/B picking, redline/side-by-side, EN/ع toggle, restore flow; document Versions tab per role (employee with/without VER-06) |
| Performance | 300-clause diff < 800 ms p95; timeline for 50 versions < 300 ms |
| Accessibility | Diff semantics for screen readers; keyboard selection of A/B; axe EN/AR × light/dark |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI, including the raw-SQL immutability tests
- [ ] The nightly hash-verification job is scheduled per tenant and reports drift as an alert + audit event
- [ ] M03's seed `IPublishedContentProvider` is removed and replaced by the real one
- [ ] `<VersionCompare>` and `IVersionDiff` are documented for M06/M08/M15
- [ ] Screens reviewed against `versions.html`, the `approval.html` redline tab and the `document.html` versions tab in EN/AR × light/dark
