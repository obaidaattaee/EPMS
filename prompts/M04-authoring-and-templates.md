# M04 · Authoring and Templates

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **XL** · Phase B (Document lifecycle) · Depends on: **M00, M01, M02, M03** · Blocks: M05, M06, M08, M11, M15, M22.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

M03 created the document aggregate and its frame. M04 gives authors the **workspace to write**:
- a new-document wizard
- a structured bilingual rich-text editor with **stable clause identifiers**
- document templates with mandatory sections
- real-time co-editing with autosave and crash recovery
- comments with @mentions
- attachments
- Word/PDF as an authoritative source
- branded PDF/Word export

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M00-…`, `M01-…`, `M02-…`, `M03-…` | Contracts you consume: `IFileService`, `INotifier`, `IAuditWriter`; `ICurrentUser`, `IUserDirectory`; `IDocumentTypeCatalogue`, `IMetadataSchema`, `ITaxonomy`, `IBranding`; `IDocumentCommands`, `IDocumentLifecycle`, the document page slot registry. |
| `docs/12-system-architecture.md` §3, §4, §6 | Module rules, frontend structure, SDC-01…22. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` §3.8 | Tiptap 3 + Yjs/Hocuspocus, Gotenberg, OpenXML, PDF.js, ClamAV; **decision D-2** on track changes. |
| `docs/00-SRS.md` §4.5 (AUT-01..09), §4.6 LOC-01/02 (clause alignment needs), §4.7 VER-02, §6.1–6.3 (Language Variant, Clause), BR-01, BR-20, NFR-REL-01 | Requirements. |
| `docs/DESIGN.md` | Visual language. Use the document reading type (15 px, 1.75). |
| `mockup/app/new.html`, `mockup/app/editor.html`, `mockup/app/doc-templates.html` | Screens to port. |
| `mockup/data/mock.js` (`clauses`, `docTypes`, `frameworks`, `users`) | Seed content. |

**All system design constraints SDC-01 … SDC-22 apply.** The key ones here are SDC-07 (idempotent autosave), SDC-09 (mixed RTL/LTR content), SDC-12 (attachments scanned), SDC-15 (AI only via the gateway, labelled until accepted) and SDC-19 (editor bundle code-split).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

An author can create a document from a type template, a Word/PDF upload or a clone, then write it with colleagues in real time, in English and/or Arabic, with:
- auto-numbered sections and clauses whose **stable keys survive every edit and every version** (the foundation for translation alignment, control mapping, citations and redlines)
- tables, images, links, callouts and footnotes
- inline comments and @mentions
- attachments up to the configured size
- autosave every 30 s at most, and recovery after a crash
- export to branded PDF and Word with the right watermark

A browser crash loses at most 30 s of work. Arabic renders correctly in the PDF.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| AUT-01 | Rich-text editor (Tiptap 3): headings (H1–H3), numbered clauses, bulleted/ordered lists, tables, images, links, callouts (info/note/warning), footnotes, quotes, superscript, undo/redo. **Mixed RTL/LTR** text with per-block `dir` auto-detection and a manual override. |
| AUT-02 | Upload Word (.docx) or PDF as the **authoritative source**. In-browser preview (DOCX converted to PDF via Gotenberg → PDF.js). Text extraction (Tika + OCR) for search. Optional "Convert to editable content" for DOCX (mammoth → HTML → Tiptap, best effort, with a warning). |
| AUT-03 | Templates per document type: mandatory sections (Purpose, Scope, Roles, Statements, Compliance, Exceptions, Related documents, Revision history by default), each with EN/AR guidance text. Mandatory sections can't be deleted from a draft. Includes a template admin screen. |
| AUT-04 | Automatic numbering of sections (1, 2, 3) and clauses (1.1, 1.2, 3.4). **Stable clause identifiers** (`stable_key`) persist across edits, reorders and versions. Numbers are recomputed; keys never change. |
| AUT-05 (Should) | Co-authoring with presence (avatars, cursors) via Yjs/Hocuspocus. Inline **comments anchored to text** with threads, resolve and @mentions. **Suggestion (track-changes) mode is behind decision D-2**: feature flag `aut.suggestions`, off by default. The UI toggle "Editing / Suggesting" only appears when it's on. |
| AUT-06 | Attachments (appendices, forms, diagrams, checklists) per draft, max size per file configurable (default 50 MB), scanned before use |
| AUT-07 | Export to PDF and Word with tenant branding (M02), document ID, version, status, effective date and a watermark: "Draft" for drafts, "Controlled copy" for published views, "Uncontrolled when printed" in the footer |
| AUT-08, NFR-REL-01 | Autosave (debounced 2 s after the last change, hard ceiling 30 s), crash/disconnect recovery from the Yjs state, "Saved {n}s ago" indicator, no data loss on submit |
| AUT-09 (Should) | Create from an existing document (clone) or from a framework-mapped template (the template list comes from M15; the option is disabled until then) |
| BR-20 (hook) | Content nodes carry `aiSuggested` marks. Submit is blocked while any unresolved AI suggestion exists (AI generation itself is M22). |
| LIB-04 (trigger) | Starting a new draft of a Published document asks M03 `IDocumentLifecycle` for **Under Revision** |

**Version records:** M04 needs a draft version to edit. The version aggregate belongs to the **Versions module** (M05). M04 implements the **draft-only skeleton** of `ver.document_version` **inside the `Epms.Modules.Versions` project**: create draft, provisional label, editors list, autosave timestamp. M05 then adds numbering rules, immutability, compare and restore. This keeps module ownership intact (SDC-02).

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Version numbering (major/minor), change class rules, immutability, compare/redline, restore, version list | **M05** |
| Translation variants, side-by-side translation editor, out-of-date flags | **M06** (M04 stores content **per language variant** so M06 can build on it) |
| Submit for approval (workflow selection, SLA, routing) | **M08**. M04 hosts the button and the submit modal shell, calling M08's `IApprovalEngine` (hidden until M08's flag is on). |
| Change summary and change class persistence | **M05** (`IVersionCommands.SetChangeInfo`), captured in the submit modal |
| Control mapping panel in the editor | **M15** (side-panel slot "Mapping") |
| AI assist actions (draft, plain language, shorten, check against controls, summarize) | **M22** (toolbar slot "AI assist", hidden until the flag is on) |
| Quiz builder, summary/highlights/FAQ | **M11** |
| Notification delivery of @mentions | **M07** (M04 raises `INotifier` events) |

## 4. Dependencies

**Consumes:**
- M00 `IFileService` (attachments, source files, exports), `IJobScheduler` (export jobs), `INotifier`, `IAuditWriter`, `IOutbox`, `IFeatureFlags`
- M01 `ICurrentUser`, `IUserDirectory` (mention picker), permissions `doc.edit` (Own scope for authors), `config.documents` (templates)
- M02 `IDocumentTypeCatalogue` (template id, patterns), `IMetadataSchema`, `ITaxonomy` (classification → watermark flag), `IBranding`, `ITenantCalendar`
- M03 `IDocumentCommands.CreateDraftDocument`, `IDocumentLifecycle`, `IDocumentIndexer`, the page slot registry

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `IContentStore` (`GetVariant(versionId, lang)`, `GetClauses(versionId, lang)` → `[{stable_key, number, heading?, text_plain, html}]`, `GetCanonicalJson(versionId, lang)` for hashing) | Contract | M05 (compare, hash, freeze), M06, M09 (published render), M11, M15, M22 |
| `IContentCommands` (`CreateVariant(versionId, lang, fromTemplate|cloneOf|empty)`, `CopyForNewVersion(fromVersionId, toVersionId)`, `ApplyPatch` for M22 suggestions) | Contract | M05, M06, M22 |
| `IAttachmentReader` (list per version, signed URL, opened tracking hook) | Contract | M10 (read-proof "open each attachment"), M03 Attachments tab |
| `IExportService.Request(versionId, lang, format, watermark)` → job → file id | Contract | M03 (Download), M09, M18 |
| `ITemplateCatalog` (templates per document type, mandatory sections with EN/AR headings and guidance) | Contract | M22 (AI drafting from a template) |
| `Aut.DraftCreated`, `Aut.ContentSaved` (throttled, at most 1/min per variant), `Aut.ClauseStructureChanged` (keys added/removed/reordered), `Aut.CommentAdded`, `Aut.MentionRaised`, `Aut.AttachmentAdded`, `Aut.AttachmentRemoved`, `Aut.ExportReady` | Integration events | M06 (out-of-date flags), M07, M15, M22 |
| Frontend: `<PolicyEditor>`, `<ClauseRenderer>` (read-only renderer used by M03/M05/M06/M10), `<AttachmentList>`, editor slot registry (`toolbar`, `sidePanel`, `submitChecks`) | Frontend contract | M05, M06, M08, M10, M15, M22 |

## 5. Domain model

### 5.1 Schema `aut`
| Table | Key columns | Rules |
|---|---|---|
| `template` | `id`, `tenant_id`, `type_code`, `name_en/ar`, `content_json` (Tiptap doc with `section` nodes), `version`, `active`, `updated_by` | One active template per type (others archived). Linked from M02 `document_type.content_template_id`. |
| `template_section` | `template_id`, `key` (`purpose`, `scope`, `roles`, `statements`, `compliance`, `exceptions`, `related`, `revision_history`, custom), `title_en/ar`, `guidance_en/ar`, `mandatory`, `sort` | Mandatory sections are locked nodes in drafts. |
| `content_variant` | `id`, `tenant_id`, `version_id`, `language` (`en`/`ar`), `is_master`, `ydoc_state bytea` (Yjs update, compacted), `content_json jsonb` (ProseMirror JSON derived on save), `source_file_id` (AUT-02 authoritative upload), `source_mode` (`editor`/`uploaded`), `word_count`, `clause_count`, `saved_at`, `saved_by`, `etag` | One row per (version, language). Master/translation semantics are refined by M06. |
| `clause` | `tenant_id`, `variant_id`, `stable_key` (e.g. `c3-4` for seeded, nanoid for new), `section_key`, `number` (computed, e.g. `3.4`), `is_heading`, `text_plain`, `html`, `order` | **Projection** rebuilt from `content_json` on each save. Used by diff, mapping, search and translation alignment. |
| `comment_thread` | `id`, `tenant_id`, `variant_id`, `clause_key`, `anchor` (Yjs relative position JSON), `status` (`open`/`resolved`), `created_by`, `created_at`, `resolved_by`, `resolved_at` | |
| `comment` | `id`, `thread_id`, `author_id`, `body` (plain text + mention tokens), `created_at`, `edited_at` | Mentions are `@{userId}`. Editing is allowed for 10 min, deleting only your own and only before replies. |
| `attachment` | `id`, `tenant_id`, `version_id`, `file_id` (kernel), `title_en/ar`, `kind` (`appendix`/`form`/`diagram`/`checklist`/`other`), `sort`, `added_by`, `added_at` | Size limit from `settings.max_attachment_mb`. Shown only when `file.status=clean`. |
| `export_job` | `id`, `tenant_id`, `version_id`, `language`, `format` (`pdf`/`docx`), `watermark` (`draft`/`controlled_copy`/`none`), `status`, `file_id`, `requested_by`, `created_at`, `finished_at` | Results cached per (version, language, format, watermark, branding version). |
| `settings` | `tenant_id` pk, `max_attachment_mb` (default 50), `autosave_ceiling_s` (30, read-only), `allow_docx_convert` (true) | Editable by `config.documents` on the templates screen. |

### 5.2 Schema `ver` (draft skeleton only; M05 completes it)
| Table | Columns added by M04 | Notes |
|---|---|---|
| `document_version` | `id`, `tenant_id`, `document_id`, `status` (`draft` only in M04), `provisional_label` (e.g. "v4.0 draft"), `based_on_version_id`, `author_id`, `editors uuid[]` (everyone who saved content, which feeds SoD), `created_at`, `last_saved_at` | M05 adds `number`, `change_class`, `change_summary`, `content_hash`, `approved_at`, `effective_date`, immutability triggers… |

### 5.3 Editor content model (Tiptap schema)
- `doc` → `section+`
  - `section` attrs: `key`, `mandatory`, `stableKey`
  - its content: `heading` (level 1, the section title) followed by blocks
- **Blocks:**
  - `clause`: attrs `stableKey`, `dir` (`auto`/`ltr`/`rtl`), `aiSuggested` (bool), `aiInteractionId`. Content is inline.
  - `subheading`, `bulletList`, `orderedList`, `table`, `image` (file id, alt EN/AR), `callout` (kind), `blockquote`, `footnoteRef` + `footnotes` section
- **Marks:** bold, italic, underline, link, superscript, `comment` (thread id), `suggestion` (only when D-2 is enabled)
- **Numbering:** section *n* = index among sections. A clause number = `n.m`, where m = index of the clause among clauses in that section. It's computed in the renderer and in the server projection from the same function (shared TS + C# test vectors).
- **Stable keys:**
  - assigned when the node is created (nanoid, 10 chars)
  - preserved through edits, moves and **copying content into a new version** (`CopyForNewVersion`)
  - on paste, keys that collide with existing ones are regenerated
  - a split clause keeps the key on the first part and the second gets a new key; a merge keeps the first key

## 6. API

All under `/api/v1/aut` (plus the M05-owned `/api/v1/ver` draft endpoints implemented here).

| Method & path | Permission | Purpose |
|---|---|---|
| `POST /drafts` | `doc.edit` | New-document wizard submit: `{ typeCode, meta{titleEn,titleAr,categoryId,departmentId,ownerId,classification,masterLanguage,reviewFrequencyMonths,frameworkIds,custom}, start: 'template'\|'upload'\|'clone'\|'framework'\|'ai', sourceFileId?, cloneOfDocumentId?, frameworkTemplateId?, aiPrompt? }` → calls M03 to create the document, creates `document_version` (draft) and a `content_variant` for the master language → `{ documentId, code, versionId }` |
| `POST /documents/{documentId}/new-draft` | `doc.edit` + owner/admin | New draft of a published document → M03 status Under Revision; copies content and attachments from the current published version |
| `GET /versions/{versionId}/variants/{lang}` | edit or view scope | Content (JSON), clauses, source file info |
| `POST /collab/token?variantId=` | `doc.edit` + scope | Short-lived (5 min) signed token for Hocuspocus |
| Hocuspocus server (`/collab` WebSocket) | token | Real-time Yjs sync. The `onStoreDocument` hook calls the internal API `PUT /internal/aut/variants/{id}/state` (idempotent by Yjs state vector). |
| `PUT /versions/{versionId}/variants/{lang}` | `doc.edit` + scope | Non-collab save fallback (`If-Match`). Same projection logic. |
| `GET /versions/{versionId}/variants/{lang}/preview` | view scope | PDF.js preview URL for uploaded sources |
| `POST /versions/{versionId}/variants/{lang}/convert` | `doc.edit` | DOCX → editable (async job, returns a diff summary and warnings) |
| `GET/POST /variants/{id}/threads` · `POST /threads/{id}/comments` · `POST /threads/{id}/resolve` · `PATCH/DELETE /comments/{id}` | view scope to read; `doc.edit` scope **or assigned reviewer (M08)** to write | Comments and mentions |
| `GET/POST /versions/{versionId}/attachments` · `PATCH /attachments/{id}` · `DELETE /attachments/{id}` | `doc.edit` + scope | Attachments (uses the kernel upload flow) |
| `POST /exports` (`versionId`, `lang`, `format`, `watermark`) · `GET /exports/{id}` | view scope | AUT-07, async |
| `GET /templates?type=` · `GET /templates/{id}` · `PUT /templates/{id}` · `POST /templates` | read: `doc.edit`; write: `config.documents` | AUT-03 |
| `GET/PUT /settings` | `config.documents` | Attachment size limit, DOCX conversion |

**Integration events published:** §4. **Consumed:**
- `Adm.BrandingChanged`: invalidate the export cache
- `Lib.DocumentMetadataChanged`: refresh the editor details panel
- `Kernel.FileScanned` / `FileRejected`: attachment and source status
- `Wf.InstanceStarted` (M08): lock the draft from further editing (M05 handles freezing)

## 7. Screens

### 7.1 New document wizard (`/documents/new`). Mockup: `mockup/app/new.html`
- **Visible to:** Author, Policy Admin, Compliance (`doc.edit`).
- **One card with a 3-step stepper:** 1 Document type · 2 Details · 3 Content. The current step has a green-dark ring; done steps show a check.
- **Step 1 "What are you creating?"** ("The type sets the ID pattern, template, workflow and review cycle.")
  - Type cards in a 1/2/3-column grid. Each has an icon tile, the name, the pattern (mono) and chips "Review {n} mo", "Keep {n} yrs", "{n} in library". The selected card uses `option-card.on` (2 px green border + `feature` fill).
  - Below: "Template sections (mandatory)", the type template's section chips with check icons.
- **Step 2 Details:**
  - An info strip: "ID will be **POL-IT-0016** · Unique and never reused" (live from M02 `preview-id` when type or department changes).
  - **Form grid:**
    - Title (English)* (LTR input) with the error "Enter a title so people can find this document." (required when the master language is EN; Title (Arabic) is required when the master is AR)
    - Title (Arabic) (RTL input)
    - Category*, Department*, Owner* (people picker of users who can author)
    - Classification* (4-option segmented pill control)
    - Master language (English / العربية pills)
    - Review frequency (select, type default marked "(type default)", help "Next review date is calculated from the effective date.")
  - "Frameworks" checkboxes (active frameworks from M15; hidden if none)
  - Custom metadata fields from `IMetadataSchema` for the chosen type, rendered by type
- **Step 3 "How do you want to start?"** ("You can always edit everything in the editor.")
  - Five option cards:
    - **Blank template** ("Start from the type template with guidance text")
    - **Upload Word or PDF** (dropzone "Drop a .docx or .pdf here" · "Up to 50 MB · text is extracted for search")
    - **Clone a document** (document picker limited to visible documents)
    - **From a framework template** (disabled until M15, tooltip)
    - **Draft with AI** (violet "AI-generated" chip; disabled until M22; prompt textarea + help "AI text is inserted as tracked suggestions and labelled until you accept it.")
- **Footer:** Back/Cancel (ghost, arrow icon mirrored in RTL), "Draft saved automatically" muted text, **Next** / **Create & open editor** (primary).
  - Wizard state persists in `sessionStorage` (try/catch) so a refresh doesn't lose input.
  - The document is created only on the final step.
- **States:** validation errors inline + focus to the first invalid field. `409` on a duplicate (unlikely) → toast with retry.

### 7.2 Editor (`/documents/{code}/edit`). Mockup: `mockup/app/editor.html`
- **Doc header card:**
  - back arrow (to Documents; mirrored in RTL)
  - title + status chip ("Under revision" / "Draft") + chip "POL-IT-0012 · v4.0 draft" (provisional label)
  - a second line: cloud-check icon "Saved {n}s ago" (`Saving…` / `Offline — changes kept locally` / `Reconnected` states), co-author avatar stack (live presence), "{n} co-authors"
  - **End side:**
    - pill toggle **Editing / Suggesting** (only if `aut.suggestions` is on)
    - **Translation** (secondary → M06 `/documents/{code}/translate`)
    - **Preview** (secondary, eye icon → opens the PDF export preview in a modal with PDF.js)
    - **Submit for approval** (primary green pill → M08 submit modal; hidden until M08)
- **Three-column layout** (stacks under 1280 px; outline collapses to a drawer).
  - **Outline aside (start, 220 px):**
    - "OUTLINE" eyebrow, then section links "1 Purpose", "2 Scope"…, which scroll and highlight
    - stats box: Words, Clauses, Reading time (words/200 for EN, /180 for AR)
  - **Editor card (centre):**
    - **Toolbar:** block-type select (Paragraph/H2/H3) and icon buttons (bold, italic, underline, bullet list, ordered list, table, image, link, quote, superscript, undo), each with a tooltip and keyboard shortcut. Then a divider and the M22 **AI assist** slot (pill with sparkles; hidden until the flag is on).
    - **Content area** (max width 760 px, reading type):
      - Section headings show the number in mono green-dark ("1." then title).
      - Clauses show the number in mono at the start, the text, and on hover/focus a muted `#c3-1` key badge (author-visible only).
      - Changed clauses (vs the base version) show an amber start bar and a chip "Changed by Noura · 2 days ago" (from M05 diff data once M05 ships).
      - **AI-suggested clauses** have a violet start bar, the "AI SUGGESTION" eyebrow label + "Needs human acceptance before it can be published", and buttons Accept / Reject / Regenerate (actions call M22; M04 owns the marks and the acceptance attribution).
      - **Mandatory sections** show a lock icon on hover with the tooltip "Required by the Policy template". Their guidance text appears as a muted callout until content is written.
      - The callout block style follows DESIGN.md (`surface-2` + 3 px green-dark start border).
  - **Right panel (end, 340 px)** with underline tabs:
    - **Mapping** (M15 slot; placeholder until then)
    - **Comments:** threads (avatar, name, `§3.5`, body, time, Reply, Resolve) and a "Comment… use @ to mention" input. Selecting text + `Ctrl/Cmd+Alt+M` adds a comment.
    - **Files:** attachments (type icon tile, name, size, chip "Malware scan passed" / "Scanning…" / "Rejected", delete) + a dropzone "Drop appendices here · max 50 MB"
    - **Details:** metadata key/values (Type, Owner, Classification, Master language, Review frequency, Audience from M09) with an **Edit details** button opening a drawer bound to M03 `PATCH /documents/{id}`
- **Uploaded-source mode (AUT-02):**
  - The centre area shows the PDF.js viewer of the source with the banner "This document uses an uploaded file as its authoritative source", plus **Replace file** and **Convert to editable** (DOCX only; a warning modal lists what may be lost).
  - Clause-level mapping and translation alignment are limited to document level in this mode. Say so in a help tooltip.
- **Keyboard:** all toolbar actions are reachable; `Ctrl/Cmd+S` forces a save (a toast confirms); `Esc` leaves the toolbar focus.
- **RTL and mixed content:** each block's `dir="auto"` follows the first strong character. A per-block menu offers "Text direction: Auto / Left-to-right / Right-to-left". Numbers and codes inside Arabic text stay isolated (`<bdi>`). The outline and panels mirror with the UI direction, but each clause keeps its own content direction.
- **States:**
  - Loading: skeleton header + paragraph skeletons.
  - Read-only (the user lacks edit scope, or the version is In Review): the toolbar is hidden and a banner explains why ("In review — editing is locked until the workflow returns it").
  - Conflict: another tab with a stale non-collab save → `412` → "Reload latest".
  - Offline: a yellow banner; edits are kept in IndexedDB via `y-indexeddb` and synced on reconnect.

### 7.3 Templates admin (`/setup/templates`). Mockup: `mockup/app/doc-templates.html`
- **Visible to:** Policy Admin (`config.documents`). Add it under the Document setup nav group, after Document types.
- **Two-pane layout:**
  - **Start:** a list of document types, each with its template status (Active · v3).
  - **End:** the template editor, which reuses `<PolicyEditor>` in template mode. Each section is a block with a title EN/AR, a "Mandatory" switch and guidance text EN/AR (callout). Sections are reordered with dnd-kit, and keyboard "Move up/down" is required.
- A settings card shows "Max attachment size (MB)" and "Allow Word conversion".
- Saving creates a new template version. Existing drafts keep their structure, and new drafts use the new template.
- Design it with the existing components only (cards, secmenu, editor, switches), matching DESIGN.md.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M04-US-01 | As an **author**, I want a guided wizard that picks the type, previews the ID and collects mandatory metadata so that every document starts complete and correctly identified. | AUT-03, LIB-02, LIB-03 |
| M04-US-02 | As an **author**, I want to start from the type template, an uploaded Word/PDF, or a clone of an existing document so that I don't start from zero. | AUT-02, AUT-09 |
| M04-US-03 | As an **author**, I want a rich editor with numbered clauses, tables, images, links, callouts and footnotes that handles Arabic and English in the same document so that policies look professional in both languages. | AUT-01, C-01 |
| M04-US-04 | As a **compliance officer**, I want clause numbers that renumber automatically but clause identities that never change so that mappings, translations and citations stay valid across versions. | AUT-04 |
| M04-US-05 | As a **policy admin**, I want templates per document type with mandatory sections and bilingual guidance so that every policy follows our standard structure. | AUT-03 |
| M04-US-06 | As an **author**, I want my work saved automatically and recovered after a crash or disconnect so that I never lose more than 30 seconds of writing. | AUT-08, NFR-REL-01 |
| M04-US-07 | As a **co-author**, I want to edit at the same time as colleagues and see their presence so that we finish faster. | AUT-05 |
| M04-US-08 | As a **co-author or reviewer**, I want to comment on specific text and @mention people so that discussions stay attached to the clause. | AUT-05 |
| M04-US-09 | As an **author**, I want to attach appendices that are scanned for malware so that readers get the supporting files safely. | AUT-06, NFR-SEC-03 |
| M04-US-10 | As any **reader with access**, I want to export a document to PDF or Word with our branding, ID, version, status, effective date and the right watermark so that printed copies are controlled. | AUT-07, NFR-LOC-01 |
| M04-US-11 | As an **author**, I want AI suggestions clearly marked and impossible to submit until I accept or reject them so that a human owns every published word. | BR-20, AI-10 |
| M04-US-12 | As an **owner**, I want "New version" on a published document to open a new draft with the current content so that revisions start from what's in force. | VER-05, LIB-04 |

## 9. Acceptance criteria

**M04-US-01: wizard**
- **Given** Noura (Author, IT), **when** she picks Policy and Department IT, **then** the info strip shows `POL-IT-0016` (from `preview-id`, not consumed).
- **When** she presses Next on Details with an empty English title (master EN), **then** the field shows "Enter a title so people can find this document.", focus moves there, and she can't continue.
- **When** she completes the wizard with "Blank template", **then** a document `POL-IT-0016` (Draft) + a draft version + an EN variant built from the POL template exist, she lands in the editor, and the audit records `doc.create`.
- **Negative:** an Employee opening `/documents/new` sees `forbidden`, and `POST /aut/drafts` → `403`.

**M04-US-02: start options**
- **Upload:** **given** a 12 MB .docx, **then** it's scanned, previewed via PDF.js within 20 s, its text is extracted and indexed (M03 search finds a unique phrase from it), and `source_mode=uploaded`.
- **Negative:** a 60 MB file with a 50 MB limit → rejected before upload with "Max 50 MB". A `.exe` renamed `.docx` → rejected by content sniffing.
- **Clone:** **given** POL-IT-0012, **when** I clone it, **then** the new draft has the same sections and clauses with **new** stable keys (clones are new documents) and no comments or attachments unless "Copy attachments" is ticked.
- **Framework/AI options** are visible but disabled, with explanatory tooltips, until M15/M22 flags are on.

**M04-US-03: editor features**
- **Then** each toolbar action works with mouse and keyboard (bold, italic, underline, lists, table insert/resize/header row, image upload with EN+AR alt text, link with URL validation, quote, superscript, footnote, callout, undo/redo).
- **Given** a clause "يجب استخدام MFA لجميع الأنظمة", **then** the block renders RTL with "MFA" correctly ordered, and the PDF export preserves the order and Arabic shaping (visual check + a text-extraction check from the PDF).
- **And** Arabic text is set in Almarai, Latin in Figtree, and IDs in Source Code Pro in both the editor and the export.

**M04-US-04: numbering and stable keys**
- **Given** section 3 with clauses 3.1–3.6, **when** I move clause 3.5 above 3.2, **then** the displayed numbers become 3.1, 3.2 (formerly 3.5), 3.3…, and every clause keeps its `stable_key`.
- **When** I split clause 3.4 into two, **then** the first keeps `c3-4` and the second gets a new key. When I merge them back, the first key survives.
- **When** I paste clause 3.2 elsewhere in the same document, **then** the pasted copy gets a new key (no duplicates; a server-side check rejects duplicate keys with `422`).
- **And** the C# projection and the TS renderer produce identical numbers for the shared test vectors (≥20 documents).

**M04-US-05: templates**
- **Given** the POL template's mandatory sections, **then** a new POL draft contains all 8 sections with their guidance callouts, and deleting the "Scope" section is blocked with the tooltip "Required by the Policy template".
- **When** a policy admin adds a mandatory "Definitions" section to the POL template, **then** new POL drafts include it, and existing drafts are unchanged.
- **Negative:** an Author calling `PUT /aut/templates/{id}` → `403`.

**M04-US-06: autosave and recovery**
- **Given** I type continuously, **then** a save reaches the server at least every 30 s (measured in E2E with a network log), and "Saved {n}s ago" never exceeds 30.
- **Given** I type, then kill the browser process 5 s later, **when** I reopen the editor, **then** the content includes everything up to at most 30 s before the kill. With `y-indexeddb`, it includes everything typed.
- **Given** the network drops for 2 minutes while I type, **then** an "Offline — changes kept locally" banner shows, and on reconnect the changes sync without conflict.
- **And** saves are idempotent: replaying the same Yjs update produces no duplicate projection rows (SDC-07).

**M04-US-07: co-authoring**
- **Given** Noura and Sami edit the same draft, **then** each sees the other's avatar in the header and a coloured cursor, and simultaneous edits in different clauses merge without loss.
- **And** both are added to `document_version.editors`, which M08 uses for segregation of duties (BR-02).
- **Negative:** a user without edit scope can't obtain a collab token (`403`), and a forged token is rejected by Hocuspocus.

**M04-US-08: comments and mentions**
- **When** I select text in clause 3.5 and comment "Should 3.5 also cover AI browser extensions? @Faisal", **then** a thread is anchored to that text and shows "§3.5" in the panel. Faisal gets an in-app notification (M07) with a deep link to the clause, and the thread survives other users' edits around it.
- **When** the anchored text is deleted, **then** the thread moves to "Detached" with the last-known clause key (not lost).
- **And** comments never appear in exports or published content.

**M04-US-09: attachments**
- **When** I drop "Approved software list.xlsx", **then** it shows "Scanning…", then "Malware scan passed", and only then becomes downloadable.
- **Given** an infected file, **then** it shows "Rejected" in red with a remove action. It's never offered for download, and the audit holds `file.rejected`.

**M04-US-10: export**
- **When** I export the draft to PDF, **then** the PDF has:
  - the tenant logo and the header "Nour Holding Co. · POL-IT-0012 · v4.0 draft · Under revision"
  - the effective date (or "Not yet effective")
  - a diagonal "DRAFT" watermark
  - the footer "Uncontrolled when printed · Nour Holding Co."
  - page x of y in the correct digits for the language
- **When** I export the published v3.1 to Word, **then** the DOCX opens in Word with styles for headings and clauses, the clause numbers as text, and the "Controlled copy" watermark in the header.
- **And** an Arabic-master export is right-to-left with mirrored header and footer, and no broken Arabic ligatures (verified by rendering page 1 to PNG and comparing against a golden image with tolerance).
- **Performance:** a 30-page export completes in under 15 s (p95).

**M04-US-11: AI suggestion guard**
- **Given** a clause with `aiSuggested=true` (seeded), **then** it shows the violet label and Accept/Reject. Accept removes the mark, records `accepted_by` (me) + timestamp in the audit, and the toast reads "Suggestion accepted and attributed to you".
- **Given** unresolved AI suggestions, **then** the submit-checks contract reports "All AI suggestions accepted or rejected" ✗, and M08's submit is blocked.

**M04-US-12: new version from published**
- **Given** POL-IT-0012 v3.1 Published, **when** Noura presses "New version" on the document page, **then** M03 sets the status Under Revision, a draft version "v4.0 draft" is created, content is copied **with the same stable keys**, attachments are copied by reference, and the editor opens.
- **Negative:** pressing "New version" when a draft already exists opens the existing draft instead of creating a second one (`409 draft_exists` with its URL).

**Cross-cutting**
- **Bundle:** the editor route is code-split; initial JS for `/library` doesn't include Tiptap (SDC-19).
- **Accessibility:** the editor content area has `role="textbox" aria-multiline="true"` with a label, toolbar buttons have names and pressed states, comments are reachable without a mouse, and axe shows zero serious violations in EN/AR.
- **Audit:** create draft, new draft, upload source, convert, add/remove attachment, export (who, what, watermark) and AI accept/reject each write audit events. Autosaves are **not** audited individually (only first edit per session and submit).

## 10. Expected result (demo script)
1. As **Noura (Author)**: Documents › New document. Pick Policy, see the "Template sections" chips, fill Details (ID preview POL-IT-0016), choose Blank template, and the editor opens with 8 guided sections.
2. Type a clause in Arabic with an English acronym inside, then add a table and a callout. Watch "Saved 3s ago".
3. Open the same draft as **Sami (co-author)** in a second browser. See both avatars and cursors, then add a comment with @Noura. Noura's bell shows the mention.
4. Drag clause 3.5 above 3.2 and show the renumbering, while the hover key badges stay the same.
5. Kill the browser tab mid-typing, reopen, and nothing is lost.
6. Drop an attachment: Scanning… then Malware scan passed.
7. Preview the PDF: DRAFT watermark, header with ID and version, Arabic shaped correctly.
8. Open POL-IT-0012 (published) and press **New version**: v4.0 draft opens with the same clause keys, and the document status shows "Under revision".

## 11. Seed data
- **Templates** for POL, STD, PRC, GDL, FRM with the 8 mandatory sections from `new.html` (Purpose, Scope, Roles, Statements, Compliance, Exceptions, Related documents, Revision history) and EN/AR guidance text.
- **POL-IT-0012:**
  - versions 1.0 … 3.1 (published content = `M.clauses` without `added`/`en_new`)
  - a **v4.0 draft** containing the `en_new`/`ar_new` modifications and the `added` clause 3.5 flagged `aiSuggested=true`
  - stable keys exactly as in `M.clauses` (`c1`, `c1-1`, … `c3-5`)
- **Comments** from `editor.html`: u06 on §3.5 "Should 3.5 also cover AI browser extensions?", the u03 reply "Will add in v4.1.", u19 on §3.6.
- **Attachments:** the two files listed in `editor.html` (clean).
- **Draft documents:** POL-IT-0015 (AI Acceptable Use Policy, draft) and PRC-OP-0008 with template content.
- **Settings:** max attachment 50 MB.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit (TS + C#) | Numbering function (shared vectors); stable-key preservation on split/merge/paste/move; projection from ProseMirror JSON to clause rows; `dir` detection; mention parsing; template mandatory-section guard |
| Integration | Wizard → M03 create → version + variant; new draft from published (keys preserved, status Under Revision); Hocuspocus store hook idempotency; DOCX upload → preview → text indexed; convert DOCX; attachment scan states; export PDF/DOCX with watermark/branding; comment anchoring across concurrent edits |
| E2E (Playwright, two browser contexts) | Full wizard (EN and AR UI); co-editing + presence; comment + mention; crash recovery (close context mid-typing); offline/online; export download; read-only banner while in review |
| Visual | Golden PNGs of PDF page 1 (EN master, AR master) and the editor at 1440/1024 px in light/dark |
| Performance | Editor load < 2.5 s p95 for a 30-page policy; autosave round trip < 500 ms p95; export 30 pages < 15 s |
| Accessibility | axe on wizard, editor, templates; screen-reader smoke (NVDA/VoiceOver) for toolbar and comments |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI
- [ ] The numbering/stable-key spec is written in `backend/src/Modules/Epms.Modules.Authoring/README.md` with the shared test vectors
- [ ] Decision **D-2** (track-changes licence) is recorded in the decision log. If it's licensed, the `aut.suggestions` flag implementation is done and tested; if not, the toggle stays hidden.
- [ ] `<ClauseRenderer>` and the editor slot registry are documented for M05/M06/M10/M15/M22
- [ ] The Hocuspocus service is in Compose and Helm with health checks and OpenTelemetry
- [ ] Screens reviewed against `new.html` and `editor.html` in EN/AR × light/dark, and the new Templates screen reviewed by the product owner
