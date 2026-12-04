# M06 · Bilingual Content

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase B (Document lifecycle) · Depends on: **M00–M05** · Blocks: M08 (submit checks), M09 (publication rule), M10 (language of attestation), M22 (AI translation).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

UI localization (LOC-06) was built in M00. This module is about **content** in two languages. Each document has one **master** language and zero or more **translations**. They are aligned **clause by clause** through the stable keys from M04, and kept honest by per-clause out-of-date flags whenever the master changes. M06 also decides what readers see when their language isn't current, and whether a version may be published.

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M04-authoring-and-templates.md` | `aut.content_variant` (one row per version × language), `aut.clause` projection with `stable_key`, `IContentStore`, `IContentCommands`, Hocuspocus collab. |
| `prompts/M05-version-control.md` | `IVersionDiff`, `IVersionQueries`, version states, `CopyForNewVersion` keeping keys. |
| `prompts/M03-library-and-search.md` | `document.master_language`, `languages[]`, `translation_status`, the document page frame and its language toggle slot. |
| `prompts/M02-organization-and-configuration.md` | `document_type.publish_rule` (`all_translations_current` / `master_only_with_banner`). |
| `docs/12-system-architecture.md` §4.3 (content language is separate from UI language), §6 | SDC-09 and SDC-15. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/00-SRS.md` §4.6 (LOC-01..07), §6.2 (Language Variant: `translation_status`, out-of-date flag per clause), §7 BR-19, BR-20, §4.16 AI-05 | Requirements. |
| `docs/DESIGN.md` | Visual language. |
| `mockup/app/translate.html`, `mockup/app/document.html` (EN/العربية toggle, fallback banner), `mockup/app/documents.html` (Translation column), `mockup/app/editor.html` (Translation button, "Arabic translation flagged for update" check) | Screens. |
| `mockup/data/mock.js` (`clauses` with `en_new`/`ar_new`/`added`, document `translation` values) | Seed and demo data. |

**All system design constraints SDC-01 … SDC-22 apply.** SDC-09 (EN+AR everywhere, logical CSS) and SDC-15 (AI translation labelled until accepted) matter most.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

- Authors and translators work **side by side**, master on one side and translation on the other, **aligned by clause key**, each column in its own direction.
- When a master clause changes, **only that clause** is flagged "Master changed" in each translation, until someone updates it or confirms it's still correct. A translation **can't be marked current while any flag remains** (BR-19).
- Publication follows the document type's rule: either all required translations must be current, or the master may be published alone with a visible banner on the out-of-date language.
- Readers see the document in their preferred language and fall back to the master with a clear notice.

After M06, editing one master clause flags exactly that clause in the translation, and publication obeys the type's rule.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| LOC-01 | One master language per document (from M03, chosen in the M04 wizard) and zero or more translation variants **inside the same version** (`aut.content_variant` with `is_master=false`). M06 owns **starting** a translation, which creates a variant with the master's clause skeleton (same stable keys, empty text). |
| LOC-02 | Side-by-side translation editor aligned by clause `stable_key`, each column in its own direction, both columns scrolling together |
| LOC-03 | Per-clause out-of-date flags. When a master clause's text changes (added, modified) or a clause is removed, the corresponding translation clause is flagged, until it's **updated** (edited and marked) or **confirmed unchanged** |
| LOC-04 | Publication gate per document type (M02 `publish_rule`): `all_translations_current` blocks publish while any **required** language isn't current; `master_only_with_banner` allows it and marks the out-of-date language for a reader banner |
| LOC-05 | Reader language: the document is shown in the user's preferred language (M01 profile) when that variant exists. Otherwise it falls back to the master with a notice. Out-of-date translations show a banner. |
| BR-19 | "Mark translation current" is refused unless every flagged clause is updated or confirmed |
| BR-20 / AI-05 (hook) | "AI translate" (per clause or all flagged) is a **slot** filled by M22. Results enter as `ai_pending` and count as **not current** until a human accepts them. |
| Translation status | Per variant: `missing` (no variant), `in_progress` (variant exists and some clauses are untranslated), `outdated` (≥1 flagged clause), `current`. Pushed to M03 `document.translation_status` (worst status across required languages) for the Documents list column. |
| Submit check | Contributes the check "Arabic translation flagged for update" / "Translation current" to M04's submit-checks registry. It's informational, or blocking when the type rule is `all_translations_current` and the change class is minor with a silent publish. Decided by the M09 gate at publish; M06 only reports. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| UI localization, resource files, EN/AR UI toggle (LOC-06) | **M00** |
| Recording the language a user attested in (LOC-07) | **M10** (reads `IReaderLanguage`) |
| The AI translation engine | **M22** |
| Diff computation | **M05** (`IVersionDiff`) |
| Third languages beyond EN/AR | Future. The model supports any `language` code, but the UI and tests cover EN and AR only. |

## 4. Dependencies

**Consumes:**
- M00 `IAuditWriter`, `IOutbox`, `IFeatureFlags`
- M01 `ICurrentUser.PreferredLanguage`, permissions `doc.edit` (Own/Y scopes; translators are co-authors with edit scope)
- M02 `IDocumentTypeCatalogue.PublishRule`
- M03 `IDocumentCatalogue` (`master_language`, `languages[]`), `IDocumentCommands` (update `translation_status`), the page slot registry
- M04 `IContentStore`, `IContentCommands.CreateVariant`, Hocuspocus collab (per clause or per variant), `Aut.ContentSaved`, `Aut.ClauseStructureChanged`
- M05 `IVersionQueries`, `IVersionDiff`, `Ver.VersionCreated` (copy translation state into the new draft)

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `ITranslationStatus` (`ForVersion(versionId)` → per language `{status, flagged, untranslated, aiPending, pct}`; `ForDocument(docId)` → worst) | Contract | M03 (Documents column), M08 (approval screen info), M09 (gate), M17 |
| `ILocalizationGate.CanPublish(versionId)` → `{allowed, rule, blockingLanguages[], bannerLanguages[]}` | Contract | M09 |
| `IReaderLanguage.Resolve(user, documentId, requestedLang?)` → `{lang, isFallback, isOutdated, notice}` | Contract | M03 document page, M10 (records the language read), M12, M21 |
| `ITranslationCommands.ApplyAiSuggestion(variantId, clauseKey, text, aiInteractionId)` | Contract | M22 |
| `Loc.TranslationStarted`, `Loc.ClausesFlagged {versionId, lang, keys[]}`, `Loc.ClauseResolved`, `Loc.TranslationStatusChanged {documentId, versionId, lang, status}`, `Loc.TranslationMarkedCurrent` | Integration events | M03, M07 (notify translators/owner), M09, M17 |
| Frontend: `<TranslationGrid>`, `<ReaderLanguageToggle>`, `<FallbackBanner>` | Frontend contract | M03 frame, M10 reading view, M21 |

## 5. Domain model (schema `loc`)

| Table | Key columns | Rules |
|---|---|---|
| `translation` | `id`, `tenant_id`, `version_id`, `language`, `variant_id` (→ `aut.content_variant`), `status` (`in_progress`/`outdated`/`current`), `marked_current_by`, `marked_current_at`, `required` (bool, from `document.languages`), `created_at` | One per (version, non-master language). `missing` = no row. |
| `clause_sync` | `tenant_id`, `translation_id`, `stable_key`, `state` (`untranslated`/`current`/`outdated`/`ai_pending`), `master_hash_at_sync` (SHA-256 of the normalized master clause text when last synced), `master_change` (`added`/`modified`/`removed`/null), `resolved_by`, `resolved_at`, `resolution` (`updated`/`confirmed`/`ai_accepted`) | One row per master clause key (and per removed key until resolved). |

### Rules
1. **Start a translation:**
   - `CreateVariant(versionId, lang)` copies the master's **structure** (sections, clause nodes with the same keys) with empty text.
   - One `clause_sync` row per key with `untranslated`.
   - Translation status `in_progress`.
2. **Master change detection:**
   - On `Aut.ContentSaved` / `Aut.ClauseStructureChanged` for a **master** variant, compute each clause's normalized text hash. For each translation clause in `current` or `ai_pending` whose `master_hash_at_sync` differs, set `outdated` + `master_change=modified`.
   - A new master key → a new row `untranslated` with `master_change=added` (counts as flagged). The translation editor auto-inserts an empty clause node at the aligned position.
   - A removed master key → the row is `outdated` with `master_change=removed`. Resolving it deletes the translation clause ("Remove from translation") or "confirm" keeps it with a warning. It must be resolved before current.
   - Pure renumbering or moves don't flag (keys are unchanged).
   - **Debounce:** evaluate at most every 10 s per variant (collab saves are frequent). Idempotent by hash.
3. **Resolve a flag:**
   - **Mark updated:** allowed after the translation clause text changed since it was flagged. It sets `current`, `resolution=updated`, and `master_hash_at_sync` = the current master hash.
   - **Confirm unchanged:** sets `current` with `resolution=confirmed`, records who and when, and sets the hash.
   - **AI translate** (M22): sets `ai_pending` with the suggestion inserted as an `aiSuggested` mark. Accepting it in the editor → `current`, `resolution=ai_accepted`, attributed to the human.
4. **Status computation:**
   - any `outdated` or `ai_pending` → `outdated`
   - else any `untranslated` → `in_progress`
   - else `current` only after an explicit **Mark translation current** (BR-19 gate)
   - Edits to the translation text itself never create flags. Only master changes do.
5. **New version:** when M05 creates a draft from a published version (`CopyForNewVersion`), translation variants and their `clause_sync` states are copied as they were. Subsequent master edits in the draft flag as usual.
6. **Required languages** = `document.languages` minus the master. For a non-required language, the publication gate ignores it but readers still see its banner.
7. **Publication gate:**
   - `all_translations_current` → every required language must be `current` → otherwise `{allowed:false, blockingLanguages}`
   - `master_only_with_banner` → `allowed:true`, `bannerLanguages` = required languages not `current`
8. **Reader resolution (LOC-05):**
   - requested = `?lang` or the user's preferred language
   - if a variant exists in the published version: `current` → show it; `outdated`/`in_progress` → show it with banner B (below)
   - if there's no variant → show the master with notice A (below)
   - **Notice A:** "This document is available in {master language} only."
   - **Banner B (mockup):** "The Arabic translation is being updated. Some clauses may differ from the English master version." Outdated clauses get a small "Updated in English — view" link that reveals the master text inline.

## 6. API

All under `/api/v1/loc`.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /versions/{versionId}/translations` | view scope of the version | Per-language status, counts, percentage |
| `POST /versions/{versionId}/translations` (`language`) | `doc.edit` + scope; draft only | Start a translation |
| `GET /versions/{versionId}/translations/{lang}/grid?onlyFlagged=` | view scope | Aligned rows: `{stable_key, number, master{text, html, dir}, translation{text, html, dir}, state, master_change, master_diff_tokens}` (the master diff from the last sync, via M05) |
| `POST /translations/{id}/clauses/{key}/mark-updated` · `/confirm` · `/remove` (removed master clause) | `doc.edit` + scope; draft only | Resolve flags (`If-Match` on the translation) |
| `POST /translations/{id}/mark-current` | `doc.edit` + scope | BR-19 gate; `409 flags_outstanding` with the list |
| `GET /documents/{documentId}/reader-language?lang=` | visibility | `IReaderLanguage.Resolve` result for the document page |
| `GET /versions/{versionId}/publish-gate` | `pub.publish_retire` or `doc.edit` | `ILocalizationGate` result (shown in the editor and publish wizard) |

Editing translation text uses the **M04 collab channel** on the translation variant (`/aut/collab/token?variantId=`). M06 doesn't add a second editing path.

**Integration events published:** §4. **Consumed:** `Aut.ContentSaved`, `Aut.ClauseStructureChanged` (master change detection); `Ver.VersionCreated` (copy state); `Pub.VersionPublished` (freeze the translation rows of that version; push banner flags); `Lib.DocumentMetadataChanged` (`languages[]`, `master_language` changes → recompute `required`).

## 7. Screens

### 7.1 Translation editor (`/documents/{code}/translate?lang=ar`). Mockup: `mockup/app/translate.html`
- **Visible to** users with `doc.edit` scope on the document (Author/co-authors, Policy Admin, Compliance). Opened from the editor's **Translation** button and the Documents list's translation icon.
- **Header card:**
  - back arrow to the editor (mirrored in RTL)
  - title + sub "POL-IT-0012 · v4.0 · EN → AR" (the direction follows the master; for an Arabic master it shows "AR → EN")
  - a progress block "Translation progress" + **pct%** + a thin bar (pct = clauses `current` / total)
  - a status chip: amber "{n} clauses out of date", or green "Current", or grey "In progress"
  - **AI-translate flagged** (violet-outline pill with sparkles; M22 slot, hidden until the flag is on)
  - **Mark translation current** (primary; disabled while flags remain, with the tooltip "Resolve all flagged clauses first")
- **A language selector** appears when more than one translation language exists. "Start {language} translation" shows when the document lists a required language with no variant.
- **Warning banner** (when flags exist): triangle-alert icon + "The translation cannot be marked current until every flagged clause is updated or confirmed." (BR-19)
- **Grid card:**
  - **Sticky column headers:** "EN · Master (English) · v4.0" | "AR · Arabic translation". Each column carries its own `dir` and `lang`; the header row mirrors with the UI direction.
  - **One row per clause** (headings as section rows):
    - **Master cell (read-only):** clause number (mono), master text, muted key badge `#c3-2`. When the clause changed, it shows a mini redline of the master change (`diff-del`/`diff-ins` tokens from M05) so the translator sees exactly what moved.
    - **Translation cell:** the clause number and an inline editable area (a Tiptap instance bound to that clause in the translation variant via collab; `dir="rtl" lang="ar"` for Arabic).
  - **Row state** (start border colour + footer row):
    - `outdated`: amber border; a "Master changed" chip (or "New clause" for added, "Removed from master" for removed); buttons **Mark updated** (enabled only after the text was edited), **Confirm unchanged**, **AI translate** (M22 slot). For removed clauses: **Remove from translation** / **Keep**.
    - `ai_pending`: violet border, chip "AI translation — needs review", **Accept** / **Reject** (the M04 acceptance flow).
    - `untranslated`: grey dashed border + placeholder "Add the Arabic text for clause 3.5".
    - `current`: no border, a muted green "Current" chip.
  - **Filter pills** above the grid: All · Flagged ({n}) · Untranslated ({n}).
  - Both columns scroll together. Keyboard: `Alt+↓` / `Alt+↑` jump to the next/previous flagged row.
- **States:** skeleton rows; read-only when the version is in review or published (banner "Translation is locked while the version is in review"); the empty state for a missing translation offers **Start Arabic translation**.
- **Mobile (<1024 px):** rows stack master over translation, with a sticky toggle to collapse the master text.

### 7.2 Reader language toggle + fallback (slot in M03's document page). Mockup: `document.html`
- The header **English / العربية** pills drive `IReaderLanguage.Resolve`. The default comes from the user's preferred language.
- The pill for a language with no variant is disabled with a tooltip "Not available in Arabic".
- **Fallback notice A** (info callout) or **banner B** (amber callout with `languages` icon), placed under the header exactly where the mockup shows it.
- The content body, title and section headings render in the resolved language with the correct `dir`/`lang`. Clause deep links (`#c3.4`) work in both.
- Outdated clauses in banner-B mode show an inline "Updated in English — view" link that expands the master text beneath (with `lang="en" dir="ltr"`).

### 7.3 Surfaces that show translation status
- **Documents list (M03) Translation column:** chip Current (green) / Out of date (amber) / In progress (grey) / Missing (grey outline), driven by `Loc.TranslationStatusChanged`.
- **Editor (M04) submit checks:** "Arabic translation flagged for update" (✓ when flags exist and are visible to approvers, or "Translation current"). Plus a small chip in the editor header: "AR: 2 out of date".
- **Approval screen (M08) header info:** "Arabic translation: out of date (2 clauses)" with a link to the grid (read-only for approvers).
- **Publish wizard (M09):** the gate result as a blocking error or banner warning.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M06-US-01 | As an **author**, I want to choose a master language and add an Arabic (or English) translation that mirrors the master's structure so that both languages stay aligned clause by clause. | LOC-01 |
| M06-US-02 | As a **translator (co-author)**, I want to see master and translation side by side, aligned by clause, each in its own direction, so that I translate accurately and quickly. | LOC-02 |
| M06-US-03 | As a **translator**, I want only the clauses whose master text changed to be flagged, with a view of exactly what changed, so that I don't re-translate the whole document. | LOC-03 |
| M06-US-04 | As a **translator**, I want to mark a flagged clause updated or confirm it's unchanged so that I can clear flags deliberately. | LOC-03, BR-19 |
| M06-US-05 | As a **compliance officer**, I want "translation current" to be impossible while any flag remains so that a translation can't drift silently. | BR-19 |
| M06-US-06 | As a **policy admin**, I want publication to follow the document type's rule (all translations current, or master-only with a banner) so that critical policies never publish half-translated. | LOC-04 |
| M06-US-07 | As an **employee**, I want to read a document in my language, or see clearly that I'm reading the master or an outdated translation, so that I know which text is authoritative. | LOC-05 |
| M06-US-08 | As a **translator**, I want AI translations of flagged clauses that stay marked until I accept them so that I go faster without giving up control. | AI-05, BR-20 |

## 9. Acceptance criteria

**M06-US-01: start a translation**
- **Given** POL-IT-0015 (master EN, `languages=[en, ar]`) with no Arabic variant, **when** the author presses "Start Arabic translation", **then** an AR variant exists with the same sections and clause keys and empty texts, the grid shows all rows `untranslated`, the status is `in_progress`, and the Documents column shows "In progress".
- **Negative:** starting a translation on a version in review or published → `409 version_locked`. Starting the master language as a translation → `422`.

**M06-US-02: side-by-side grid**
- **Given** v4.0 of POL-IT-0012, **then** rows align by stable key (the same clause 3.2 on both sides even after a master reorder), the master column is LTR/EN, the translation column is RTL/AR, and scrolling one scrolls both.
- **And** in Arabic UI the columns swap sides (master on the right), but each column keeps its content direction.
- **And** two translators editing different Arabic clauses concurrently merge without loss (M04 collab).

**M06-US-03: precise flagging**
- **Given** v4.0 (drafted from v3.1) where the master changed clauses 3.2 and 3.4 and added 3.5, **then** exactly three rows are flagged: 3.2 "Master changed", 3.4 "Master changed", 3.5 "New clause". No other row is flagged, and the header shows "3 clauses out of date". *(The mockup shows the flagged set from `en_new`/`added`.)*
- **When** the author moves clause 3.6 above 3.5 without changing text, **then** no new flag appears.
- **When** the author only fixes a double space in clause 2.1, **then** no flag appears (whitespace-normalized hash).
- **When** the master deletes clause 3.3, **then** the AR row 3.3 shows "Removed from master" with Remove/Keep.
- **And** the master-change mini redline in the row matches M05's diff for that clause.

**M06-US-04: resolve flags**
- **When** I edit the Arabic text of 3.2 and press **Mark updated**, **then** the row turns Current, and the audit holds `loc.clause.updated` (who, key, version).
- **When** I press **Confirm unchanged** on 3.4 without editing, **then** it turns Current with `resolution=confirmed`.
- **Negative:** **Mark updated** without an edit since the flag → `422 no_change_since_flag` (the button is disabled in the UI).

**M06-US-05: BR-19 gate**
- **Given** one remaining flagged row, **then** "Mark translation current" is disabled, and `POST /mark-current` → `409 flags_outstanding` with `[{key:"c3-5", state:"untranslated"}]`.
- **When** all rows are current and I mark current, **then** the status is `current`, `Loc.TranslationStatusChanged` fires, the Documents column turns green, and the toast reads "Arabic translation marked current".

**M06-US-06: publication rule**
- **Given** type POL with `all_translations_current` and the AR translation outdated, **when** M09 asks `CanPublish`, **then** `{allowed:false, blockingLanguages:['ar']}`, and the publish wizard shows a blocking error with a link to the grid.
- **Given** type STD with `master_only_with_banner` and AR outdated, **then** `{allowed:true, bannerLanguages:['ar']}`. After publish, Arabic readers see banner B.
- **Given** `ar` isn't in `document.languages` (not required), **then** it never blocks publication.

**M06-US-07: reader language**
- **Given** Sara's preferred language is Arabic and POL-IT-0012's published AR is current, **when** she opens the document, **then** it renders in Arabic, RTL, Almarai, and the toggle shows العربية active.
- **Given** PRC-IS-0007 (translation `outdated` in the seed, published under master-only), **then** Arabic readers see banner B, and outdated clauses carry "Updated in English — view".
- **Given** STD-IT-0011 has no Arabic variant, **then** the العربية pill is disabled, and an Arabic-preferring reader sees the English master with notice A.
- **And** `IReaderLanguage.Resolve` returns the same answer the page shows (M10 will record it as the attestation language).

**M06-US-08: AI translation slot**
- **Given** the M22 flag is off, **then** no AI buttons render.
- **Given** it's on and I AI-translate 3.5, **then** the row becomes `ai_pending` with the violet chip "AI translation — needs review". The translation can't be marked current until I accept or reject, and accepting attributes the text to me (audit + M04 mark removed).

**Cross-cutting**
- **Permissions:** an Approver opening the grid sees it **read-only** (no edit or mark buttons; the API returns `403` on mutations). An Employee gets `forbidden`.
- **Locking:** when the version moves to in_review, all M06 mutations return `409 version_locked`, and the grid shows the lock banner.
- **RTL/a11y:** each cell has the right `lang`/`dir`; state chips have text (not colour only); `Alt+↓` navigation works; axe is clean in EN/AR × light/dark.
- **Events:** each flag batch emits one `Loc.ClausesFlagged` (not one per clause). Status changes emit exactly one `Loc.TranslationStatusChanged`.

## 10. Expected result (demo script)
1. As **Noura**: open the POL-IT-0012 v4.0 draft in the editor. The header chip shows "AR: 3 out of date". Click **Translation**.
2. The grid shows EN master on the left and AR on the right. Rows 3.2 and 3.4 say "Master changed" with a mini redline; 3.5 says "New clause". The warning banner shows, and Mark current is disabled.
3. Edit Arabic 3.2 → Mark updated. Confirm 3.4 unchanged. Type the Arabic text for 3.5 → Mark updated. The progress hits 100%. Mark translation current, and the Documents list turns green.
4. Back in the master, edit clause 3.6. The grid flags exactly 3.6.
5. Switch the UI to Arabic: the columns swap sides and each text keeps its direction.
6. As **Sara (Arabic preference)**: open PRC-IS-0007 and see banner B with the "Updated in English — view" links. Open STD-IT-0011 and see the English master with the "available in English only" notice.
7. (With M09 later) try to publish a POL with an outdated AR translation: it's blocked. Publish an STD: allowed with a banner.

## 11. Seed data
- **POL-IT-0012:**
  - every published version (≤ v3.1) has a current AR translation (texts from `M.clauses[*].ar`)
  - **v4.0 draft** AR translation with `clause_sync`: c3-2 `outdated/modified`, c3-4 `outdated/modified`, c3-5 `untranslated/added`, all others `current`. (The mock marks changed clauses via `en_new`; `ar_new` texts are available to demo "Mark updated".)
- **Translation status per document** exactly as `mock.js` `translation`: `outdated` for PRC-IS-0007 and POL-HR-0008; `missing` for STD-IT-0010, STD-IT-0011, POL-IT-0015, PRC-OP-0008; `current` for the rest.
- Type rules: POL = `all_translations_current`; STD/PRC/GDL/FRM = `master_only_with_banner` (from the M02 seed).
- User preferences: u01 Sara = `ar` for the demo of reader language (others `en`).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Status computation truth table (untranslated/outdated/ai_pending/current × explicit mark); master-hash normalization (whitespace, NFC, tatweel); gate evaluation per rule × required languages; reader resolution matrix (preferred × variant existence × status) |
| Integration | Master edit → only the changed keys flagged (moves and whitespace don't flag); added and removed master clauses; debounce + idempotency under rapid collab saves; new-version copy keeps states; version lock on in_review; events emitted once per batch |
| Contract | `ILocalizationGate`, `IReaderLanguage`, `ITranslationStatus` consumed by M09/M10/M03 |
| E2E (Playwright) | Start translation; resolve each flag type; BR-19 blocked/allowed; reader fallback notice A and banner B; grid in Arabic UI; approver read-only |
| Accessibility | axe on the grid and the document page in both directions; keyboard flagged-row navigation; screen-reader announcement of row state |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI
- [ ] The flagging algorithm is documented (normalization, debounce, idempotency) in the module README
- [ ] The M03 document page language toggle and banners use `IReaderLanguage`, with no client-side guessing
- [ ] The M04 submit-checks registry and the Documents translation column are wired to M06 data
- [ ] Screens reviewed against `translate.html` and the `document.html` language behaviour in EN/AR × light/dark
