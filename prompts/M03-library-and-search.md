# M03 · Library and Search

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase B (Document lifecycle) · Depends on: **M00, M01, M02** · Blocks: M04 (authoring creates documents here), M05, M06, M09, M10, M12, M15, M16, M22.

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

This module creates the **document aggregate**: the governed item (Policy, Standard, Procedure, Guideline, Form) with its identity, metadata, hierarchy, relations, classification-based visibility and lifecycle status. It also builds the **bilingual search** everyone uses to find documents.

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M00-kernel-and-shell.md`, `prompts/M01-identity-and-access.md`, `prompts/M02-organization-and-configuration.md` | Kernel (`ISearchIndexer`/`ISearchQuery`, `IFileService`, outbox, audit), identity (`IScopeEvaluator`, permission keys), configuration (`IDocumentTypeCatalogue`, `IDocumentCodeGenerator`, `IMetadataSchema`, `ITaxonomy`, `IOrgDirectory`). |
| `docs/12-system-architecture.md` §3, §6 | Module rules, SDC-01…22 (especially SDC-05 and SDC-14: permission filtering inside the search query). |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` §3.5 | OpenSearch with Arabic analyzer, Tika + Tesseract (`ara`+`eng`). |
| `docs/00-SRS.md` §4.4 (LIB-01..11), §6.1–6.3 (Document entity and version state machine), §7 (BR-01, BR-10, BR-11, BR-13, BR-15), §9 NFR-PER-02, §10 | Requirements. |
| `docs/DESIGN.md` | Visual language (status chip mapping). |
| `mockup/app/library.html`, `mockup/app/search.html`, `mockup/app/document.html`, `mockup/app/documents.html`, `mockup/app/import.html` | Screens to port. |
| `mockup/data/mock.js` (`documents`, `categories`, `docTypes`, `clauses`, `versions`, `frameworks`) | Seed data. |

**All system design constraints SDC-01 … SDC-22 apply.** The critical ones here are SDC-05, SDC-14 (permission filter in the query, never post-filtering), SDC-12 (attachments scanned) and SDC-19 (search under 2 s).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. Store every governed document **once per tenant**, with:
   - mandatory bilingual metadata
   - an auto-generated, never-reused ID
   - a parent–child hierarchy (Policy > Standard > Procedure > Guideline)
   - typed relations
   - a classification that controls who can even know it exists
2. Give every user a **Library** that shows exactly what they may see, with an "Applicable to me" view by default and the option to browse everything they're permitted to see.
3. Provide **full-text search** across titles, clause text, attachments (incl. OCR) and metadata in **Arabic and English**:
   - Arabic normalization: diacritics, alef/ya/ta-marbuta variants
   - stemming
   - highlighted snippets
   - clause-level deep links
   - facets
   - results under 2 s at 10,000 documents and 100,000 attachment pages
4. Give admins a **Documents** workspace across all lifecycle states, and a **bulk import** with dry-run and a validation report.
5. Provide the **document page frame** (header, tabs, side panel). Later modules plug their panels into it: content and versions (M04/M05), language switch (M06), acknowledge (M10), quiz (M11), ask owner (M12), exceptions (M14), report concern (M16), mappings (M15), assistant (M22).

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| LIB-01 | One repository per tenant for Policy/Standard/Procedure/Guideline/Form, with parent–child hierarchy validated against the parent types allowed by M02 (`document_type.parent_type_codes`). |
| LIB-02 | Mandatory metadata: ID, bilingual title, type, category, owner, department, version (display, from M05), status, effective date, next review date, classification, audience (link to M09), languages, related frameworks (M15 ids). Plus custom fields from M02 `IMetadataSchema`. |
| LIB-03, BR-15 | ID allocated through M02's `IDocumentCodeGenerator` at creation and never reused |
| LIB-04 | Status field with values Draft, In Review, Approved, Published, Under Revision, Retired, Archived. "Overdue" (review date passed) is a **derived flag**, not a status. M03 owns the field; **transitions are requested by owning modules** through `IDocumentLifecycle` (M08 in review/approved, M09 published/retired, M13 archived, M04 under revision). |
| LIB-05 | Full-text search (title, clause body, attachments incl. OCR, metadata) in AR and EN, with normalization, stemming, relevance snippets |
| LIB-06 | Filters: type, category, department, status, framework, control (id from M15), owner, language, classification, date ranges. Results are permission-filtered. |
| LIB-07 | Typed relations: supports, supersedes, references, implements (bidirectional display with inverse labels) |
| LIB-08 | Bulk import: XLSX metadata template + ZIP of files, dry-run, validation report (errors skip rows, warnings import), error report download |
| LIB-09 (Could) | Favourites, recently viewed, saved searches/views (the toolbar's "Saved views" menu) |
| LIB-10, BR-11 | Classification-based visibility. **Restricted** documents are visible only to explicitly assigned users or groups. Confidential and Restricted reads are audited (AUD-01). |
| BR-10 | Retired documents stay searchable for authorized users with a "Retired" label. A banner says they can't be acknowledged. |
| BR-13 | Delete only drafts that were never approved (by their author or a policy admin). Everything else can only be retired/archived. |
| NFR-PER-02 | Search p95 < 2 s at 10k documents / 100k attachment pages |
| Import (generic framework) | Document bulk import (LIB-08) is registered as an `IImporter` (`lib.documents`) on M00's `IImportPipeline`, so it appears in the M02 Import center and shares dry run, error files and history. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Content editing, clauses, attachments upload UI, templates, export | **M04** |
| Version numbers, immutability, compare, version list tab content | **M05** (M03 shows `current_version_label` from the `Ver.*` events) |
| Language variants, translation status chip values, reader fallback banner | **M06** |
| Publishing, audiences, retire flow with undo (the Retire button on the document page) | **M09** |
| Acknowledge panel, read-proof, My acknowledgment column data | **M10** |
| Quiz, summary/highlights/FAQ content | **M11** |
| Ask the owner, "applicable to me" audience logic (PRT-03) | **M12** (M03 ships a provisional rule, see §5.4) |
| Framework mapping data, "Mapped to frameworks" card | **M15** |
| SharePoint / Google Drive import connectors (LIB-11) | **M20**. The import wizard shows them disabled with "Coming with integrations". |
| AI answer card on the search page | **M22** (slot hidden until the flag is on) |

## 4. Dependencies

**Consumes:**
- M00: `ISearchIndexer`, `ISearchQuery`, `IFileService`, `IOutbox`, `IAuditWriter`, `IJobScheduler`
- M01: `ICurrentUser`, `IScopeEvaluator`, `IUserDirectory`, permissions `doc.view_published`, `doc.view_drafts`, `doc.edit`, `pub.publish_retire`, `config.documents`
- M02: `IDocumentTypeCatalogue`, `IDocumentCodeGenerator`, `IMetadataSchema`, `ITaxonomy`, `IOrgDirectory`
- M05: `IPublishedContentProvider` (owned and implemented by M05; until M05 ships, M03 registers a seed implementation behind a dev flag so the Content tab can render seeded clause text)

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `IImporter` implementation `lib.documents` | Extension point (M00) | M02 Import center |
| `IDocumentCatalogue` (`Get`, `GetMany`, `Exists`, `GetForUser` (applies visibility), `ListChildren`, `GetRelations`) | Contract | All later modules |
| `IDocumentCommands` (`CreateDraftDocument(meta)` → id+code, `UpdateMetadata`, `SetOwner`, `AddRelation`, `RemoveRelation`, `DeleteNeverApprovedDraft`) | Contract | M04 (create from wizard), M13 (ownership transfer) |
| `IDocumentLifecycle.RequestStatus(docId, to, reason, actor)`, which enforces the allowed transitions below | Contract | M04, M08, M09, M13 |
| `IDocumentVisibility` (`CanSee(user, docId)`, `BuildFilter(user)`, `SetRestrictedAssignment(docId, users[], groups[])`) | Contract | M09, M10, M15, M17, M22 |
| `IDocumentIndexer.Reindex(docId)`, plus clause/attachment index document types for other modules' content | Contract | M04/M05/M06 push content, M22 reuses the index |
| `IApplicabilityRule` *(extension point)* (`IsApplicable(user, docId)`, `BuildFilter(user)`): default provisional rule in M03 (§5.4), replaced by M09's audience-based rule | Contract | M09 (implements), M12 (Applicable-to-me view) |
| Document page **slot registry** (`registerDocumentPanel({id, area:'side'|'tab', order, permission, component})`) | Frontend contract | M04–M22 |
| `Lib.DocumentCreated`, `Lib.DocumentMetadataChanged`, `Lib.DocumentStatusChanged`, `Lib.DocumentOwnerChanged`, `Lib.DocumentRelationChanged`, `Lib.DocumentDeleted`, `Lib.ImportCompleted` | Integration events | M07, M09, M10, M13, M15, M17, M22 |

## 5. Domain model (schema `lib`)

### 5.1 Tables
| Table | Key columns | Rules |
|---|---|---|
| `document` | `id uuid v7`, `tenant_id`, `code` (e.g. `POL-IT-0012`, unique, immutable), `type_code`, `parent_document_id`, `title_en`, `title_ar`, `summary_en`, `summary_ar`, `category_id`, `owner_id`, `department_id` (org unit), `classification` (`public`/`internal`/`confidential`/`restricted`), `master_language` (`en`/`ar`), `languages[]`, `status`, `review_frequency_months`, `effective_date`, `next_review_date`, `attestation_required`, `current_published_version_id`, `current_version_label` (e.g. `3.1`, from M05), `translation_status` (from M06: `current`/`outdated`/`missing`), `custom jsonb` (validated by `IMetadataSchema`), `tags[]`, `framework_ids[]` (denormalized from M15 for filters), `ever_approved` (bool), `created_by`, `created_at`, `updated_at`, `version` (ETag) | SRS §6.2. `code` is never reused (BR-15). `status` transitions only via `IDocumentLifecycle`. Mandatory fields at creation: title (master language), type, category, owner, department, classification. |
| `document_relation` | `tenant_id`, `from_id`, `to_id`, `kind` (`supports`/`supersedes`/`references`/`implements`), `created_by`, `created_at` | No self-relations, no duplicate kind+pair. `supersedes` cycles are rejected. |
| `restricted_assignment` | `tenant_id`, `document_id`, `principal_type` (`user`/`group`), `principal_id`, `added_by`, `added_at` | Required for every Restricted document (BR-11): saving a document as Restricted with no assignment → `422`. |
| `favourite` | `tenant_id`, `user_id`, `document_id`, `created_at` | |
| `recent_view` | `tenant_id`, `user_id`, `document_id`, `viewed_at` | Last 50 per user, upsert |
| `saved_view` | `id`, `tenant_id`, `user_id`, `screen` (`library`/`documents`/`search`), `name`, `query jsonb`, `is_default` | Powers the toolbar's "Saved views" dropdown. Seeds per user: "Mine", "Overdue", "This month". |
| `document_view_stat` | `tenant_id`, `document_id`, `day`, `views` | Aggregated by job from audit/read events for the "{n} views" header |
| `import_job` | `id`, `tenant_id`, `created_by`, `source` (`file`/`sharepoint`/`gdrive`), `spreadsheet_file_id`, `zip_file_id`, `dry_run`, `status` (`uploaded`/`validating`/`validated`/`importing`/`completed`/`failed`), `rows_total`, `rows_ok`, `rows_warn`, `rows_err`, `report_file_id`, `created_at`, `finished_at` | |
| `import_row` | `job_id`, `row_no`, `title`, `level` (`ok`/`warn`/`err`), `issues jsonb` (`[{code, field, message_en, message_ar}]`), `document_id` | |

### 5.2 Status transitions (LIB-04 + SRS §6.3, document level)
Draft → In Review (M08) → Approved (M08) → Published (M09). In Review → Draft (M08 return/reject). Approved → Draft (withdrawn, M09). Published → Under Revision (M04 starts a new draft) → Published (M09 new version). Published → Retired (M09). Retired → Archived (M13 retention). Any other transition → `409 invalid_transition`.

- **Overdue** = `next_review_date < today(tenant TZ)` and status in (Published, Under Revision). It's computed in queries and shown as a red flag overlay (UI-03).
- `ever_approved` flips to true on the first Approved; after that, delete is impossible (BR-13).

### 5.3 Visibility (LIB-10, BR-11, SDC-14)
A user can see a document when **all** of these hold:
1. **Tenant matches** (RLS).
2. **Status rule:**
   - Published / Retired: needs `doc.view_published` (Aud scope for employees = in the document's audience via M09; until M09, all internal staff).
   - Draft / In Review / Approved / Under Revision: needs `doc.view_drafts` with scope (Own = owner or co-author, Asg = assigned reviewer via M08 contract, Y = all).
3. **Classification rule:**
   - `public` / `internal`: all users passing (2); externals only if explicitly assigned.
   - `confidential`: passing (2), and the read is **audited**.
   - `restricted`: the user is in `restricted_assignment` (directly or via a group), **regardless of role**, plus the user passes (2). Reads are audited.

The same rule is compiled into a SQL predicate (lists) and an OpenSearch filter (search) from **one** rule definition, built on M01's `IScopeEvaluator`. Restricted documents never appear in counts, facets, autocomplete or "related" lists for users who can't see them.

> ⚠️ The mockup shows Restricted documents to the manager, policy admin, compliance and auditor **roles** (`library.html` `base` getter). That contradicts BR-11. **Follow BR-11**: explicit assignment only. The seed assigns the demo personas so the demo still works.

### 5.4 "Applicable to me" (provisional until M12)
The default Library tab. Until M09 registers its audience-based implementation of the `IApplicabilityRule` extension point (built on its `IAudienceResolver`), the default M03 implementation uses: the document requires attestation and is published, **or** the document's department is the user's org unit or an ancestor. The rule sits behind an interface, so M12 swaps it without UI change.

### 5.5 Search index (OpenSearch, per-tenant index `epms-{tenantId}-lib-v1`)
- **One search document per document.** Fields:
  - `code`, `title_en`, `title_ar`, `summary_*`
  - `type`, `category`, `department`, `status`, `classification`, `owner_id`, `framework_ids`, `control_ids`
  - `languages`, `effective_date`, `next_review_date`
  - `acl` (allowed principal ids for restricted, audience ids), `status_scope`
- **Nested `clauses`:** `{stable_key, number, text_en, text_ar}`, pushed by M04/M05 for the **published** version.
- **Nested `attachments`:** `{file_id, name, text}` (Tika + OCR, pushed after scan).
- **Analyzers:**
  - `ar_text`: `arabic_normalization` + a custom char filter for alef variants (أ إ آ → ا), ya/alef-maqsura (ى → ي), ta-marbuta (ة → ه), tatweel removal, diacritics strip, then the `arabic` light stemmer.
  - `en_text`: the `english` analyzer.
  - `code`: keyword plus edge-ngram for ID prefix search ("POL-IT").
- **Query:**
  - `multi_match` over the title (boost 3), summary (1.5), clause text (1) and attachment text (0.7) in both languages.
  - `inner_hits` on clauses for snippet + clause number.
  - Highlighting with `<mark>`.
  - Facets: type, category, language, status, classification, framework.
- Reindex the job on metadata change, on `Pub.VersionPublished` and on `Kernel.FileScanned`.

## 6. API

All under `/api/v1/lib`. Lists use cursor pagination and the `{ items, nextCursor, total }` envelope. Visibility is enforced in every query (SDC-05).

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /documents?scope=mine\|all&q=&type=&category=&dept=&status=&cls=&framework=&control=&owner=&lang=&tag=&effectiveFrom=&effectiveTo=&reviewFrom=&reviewTo=&overdue=&translation=&cursor=&sort=` | `doc.view_published` (published/retired) or `doc.view_drafts` | Library and Documents lists. `scope=mine` = applicable to me (§5.4). |
| `GET /documents/status-counts?…same filters` | `doc.view_drafts` | Status tiles on the Documents screen |
| `GET /documents/{idOrCode}` | visibility | Detail (header data, relations, children, custom fields with labels). Confidential/Restricted read → audit `doc.read`. Also records a recent view. |
| `POST /documents` | `doc.edit` | Create a draft document (used by M04's wizard): `typeCode`, `titleEn`/`titleAr`, `categoryId`, `departmentId`, `ownerId`, `classification`, `masterLanguage`, `reviewFrequencyMonths`, `frameworkIds`, `custom` → `{ id, code }` |
| `PATCH /documents/{id}` | `doc.edit` + scope (owner/admin) | Metadata edits (`If-Match`) |
| `DELETE /documents/{id}` | author of a never-approved draft, or `config.documents` | BR-13; `409 cannot_delete_approved` otherwise |
| `PUT /documents/{id}/restricted-assignment` | `doc.edit` + owner, or `pub.publish_retire` | Users/groups for Restricted docs |
| `GET /documents/{id}/relations` · `POST` · `DELETE /relations/{relId}` | read: visibility; write: `doc.edit` + owner | LIB-07 |
| `GET /search?q=&type[]=&cat[]=&lang[]=&status[]=&cursor=` | any authenticated | Full-text results with highlights, clause hit (number + key), relevance score, facets with counts |
| `GET /search/suggest?q=` | any authenticated | ⌘K palette suggestions (IDs, titles; max 8) |
| `GET/POST/DELETE /me/favourites` · `GET /me/recent` · `GET/POST/PUT/DELETE /me/saved-views` | any authenticated | LIB-09 |
| `GET /import/template.xlsx` | `config.documents` | Download the spreadsheet template (EN/AR headers, data validation lists for type/category/dept/classification) |
| `POST /import/jobs` (spreadsheet + zip file ids, `dryRun`) · `GET /import/jobs/{id}` · `GET /import/jobs/{id}/rows?level=` · `POST /import/jobs/{id}/commit` · `GET /import/jobs/{id}/report.xlsx` | `config.documents` | LIB-08 |

**Integration events published:** §4. **Consumed:**
- `Adm.DocumentTypeChanged`, `Adm.TaxonomyChanged`: reindex labels
- `Iam.UserDeactivated`: flag "owner inactive" for M13
- `Ver.VersionCreated` / `Pub.VersionPublished`: `current_version_label`, reindex clauses
- `Loc.TranslationStatusChanged`: `translation_status`
- `Cmp.MappingAdded` / `Cmp.MappingRemoved`: `framework_ids` / `control_ids`
- `Kernel.FileScanned`: attachment text extraction + index

## 7. Screens

### 7.1 Policy Library (`/library`). Mockup: `mockup/app/library.html`
- **Visible to** everyone except Tenant Admin and Investigator (nav `library`).
- **Header:** "Policy Library", subtitle "Find, read and acknowledge the documents that govern your work". End side: pill tabs **Applicable to me / All I can access** (hidden for External users, who only ever see assigned documents).
- **Category tiles:** a responsive grid (2 / 4 / 8 columns). Each tile has an icon tile, the category name and "{n} documents" (count within the current scope). Clicking toggles a category filter; the active tile gets the `feature` fill + green border.
- **Card "Documents · {n}"**, sub "Published and retired documents you are permitted to see".
  - **Toolbar:** search (placeholder "Search by title or ID, e.g. POL-IT-0012"), Filter (active count badge), Saved views, Export.
  - **Filter panel:** Type, Department, Classification, Frameworks, Status (Published/Retired), and a **Reset** ghost button.
  - **Table columns:**
    - ☆ favourite toggle (aria-pressed)
    - Title (category icon tile + title in the UI language with the summary as tooltip + code in mono)
    - Type
    - Owner (avatar + name)
    - Version (`v3.1`)
    - Effective (localized date, Hijri per preference)
    - Classification (icon: globe for public, eye-off for confidential, lock for restricted; chip)
    - Status (chip; retired = slate)
    - My acknowledgment (icon + text: Acknowledged / To acknowledge / Overdue, from M10; "—" before M10)
  - Row click opens the document.
- **States:** skeleton (8 rows), error with retry, empty "No documents match" + "Try another keyword, clear the filters, or switch to 'All I can access'."
- **Mobile (<768 px):** the table becomes stacked cards (title, code, status chip, acknowledgment). Category tiles scroll horizontally.

### 7.2 Search results (`/search?q=`). Mockup: `mockup/app/search.html`
- **Search bar card:** large input (56 px) with the search icon, a chip "Arabic normalization on" (info tone), and a **Search** primary button. Typing updates the URL (`?q=`); results refresh debounced at 250 ms.
- **Two columns.**
  - **Facets aside (start):** groups Type, Category, Language with checkboxes and counts. Selected facets go to the URL.
  - **Results column:**
    - (M22 slot) "Assistant answer" card: hidden until the AI flag is on.
    - The line "{n} results for "{q}"".
    - **Result rows** (whole row is a link):
      - category icon tile
      - title with `<mark>` highlight + status chip
      - meta line: code · type · version · department
      - snippet paragraph: when the hit is a clause, it starts with **§3.4** in green-dark bold followed by the highlighted clause text; otherwise the highlighted summary
      - a relevance bar on the end side (labelled "Relevance", width = normalized score)
    - The link goes to `/documents/{code}#c{clauseNumber}` (or `?clause=` key) so the reader scrolls to and highlights the clause.
- **Empty state:** "No results" + "Try fewer words, check spelling, or ask the assistant."
- **⌘K palette (shell):** shows suggestions (code + title) and "Search for '…'" as the last item.
- **Arabic:** typing `سياسه` (ta-marbuta → ha) or `أمن`/`امن` finds the same documents. Highlights work on the original text, not the normalized text.

### 7.3 Document page frame (`/documents/{code}`). Mockup: `mockup/app/document.html`
M03 builds the frame. Other modules fill the slots.

- **Header card:**
  - category icon tile
  - a chip row: code (mono), status, classification, type, version (`git-commit-horizontal` icon, `v3.1`), and an overdue flag when relevant (from M10/M13)
  - the title (`h2`) in the **reading language**
  - a meta row: owner avatar + "Owner: name", department, "Effective: date", "Next review: date", "{n} views"
  - **end side:**
    - an EN / العربية reading-language toggle (pill tabs; M06 adds the fallback logic, M03 renders it with the title switch)
    - an action group: **New version** (if `doc.edit` and not read-only; links to M04), Publish (M09 slot), Retire (M09 slot), Download (M04 export), **Copy link** (toast "Link copied")
- **Banners under the header:**
  - Retired: "This document is retired. It stays searchable for reference but can no longer be acknowledged."
  - The translation-fallback banner comes from M06.
- **Underline tabs:** Content · Summary & FAQ · Versions · Related · Attachments.
  - M03 implements **Related**: a list of related documents (icon tile, title, code, relation chip with inverse labels "Supports / Supported by", "Supersedes / Superseded by", "References / Referenced by", "Implements / Implemented by") plus children in the hierarchy. Owners and admins see "Add relation" (picker + kind).
  - Content (M04/M05 via `IPublishedContentProvider`), Summary & FAQ (M11), Versions (M05) and Attachments (M04) are slots that show "Coming soon" placeholders behind flags until their modules ship. The seed provider renders seeded clause text so the demo works.
- **Side column (`aside`):** the slot area. M03 itself renders only the "Mapped to frameworks" placeholder (data from M15 later).
- **Deep link:** `#c3.4` scrolls to the clause with `scroll-margin-top`, briefly highlighted with the `feature` fill.
- **States:**
  - `notFound` for an unknown code **and** for documents the user can't see. Never reveal that a Restricted document exists (it returns 404, not 403).
  - Skeleton header + body while loading.

### 7.4 Documents workspace (`/documents`). Mockup: `mockup/app/documents.html`
- **Visible to** Author, Policy Admin, Compliance and Auditor (read-only). Authors see their own + department documents (scope Own), as in the mockup.
- **Header:** "Documents", subtitle "Every governed document across its lifecycle".
- **Status tiles** (7, a horizontal grid that scrolls on mobile): Draft, In review, Approved, Published, Under revision, Retired, Archived. Each has a status chip, the count (28 px) and a thin colour bar in the status tone. Clicking filters (`?status=`), and the active tile is outlined.
- **Card "Documents · {n}"**, sub "Drafts, reviews, approvals, published and retired".
  - **Toolbar:** search, Filter, Saved views, Export, **Bulk import** (secondary; `config.documents` only), **New document** (primary → `/documents/new`, M04). Hidden for Auditors (`readonly`).
  - **Filter panel:** Type, Owner, Translation (current / outdated / missing).
  - **Table columns:**
    - Title (icon tile, title, code)
    - Owner
    - Status
    - Version
    - Translation (languages icon + chip; outdated = amber, missing = grey)
    - Next review (red flag if overdue)
    - Attestation (mini progress bar + %; "—" when not required; data from M10)
    - Actions (icon links):
      - Edit (hidden for retired/archived/read-only)
      - Translation (M06)
      - Versions (M05)
      - Publish (only for `approved` + `pub.publish_retire`)
      - Delete (only for never-approved drafts → confirm modal "Delete this draft?" + "Only drafts that were never approved can be deleted." → toast "Deleted")
- **States:** skeleton, empty (with the New document CTA), error.

### 7.5 Bulk import (`/documents/import`). Mockup: `mockup/app/import.html`
- **Visible to:** Policy Admin.
- **Header:** "Bulk import", subtitle "Bring existing Word and PDF policies into EPMS with their metadata". End side: **Download template** (secondary, spreadsheet icon).
- **Stepper:** 1 Source · 2 Validation report · 3 Import.
- **Step 1 Source:**
  - Three option cards: **Spreadsheet + files** ("Metadata in XLSX, files in a ZIP"), **SharePoint**, **Google Drive**. The last two are disabled until M20, with a tooltip.
  - **Dropzone** "Drop the spreadsheet and ZIP here" / "XLSX template · ZIP up to 2 GB". After upload, file chips appear ("legacy_policies.xlsx · 142 rows", "documents.zip · 318 MB") with scan status.
  - Checkbox "Dry run first (nothing is saved until you confirm)", checked and **required** for the first run.
- **Step 2 Validation report:**
  - Three stat boxes: green "128 rows ready to import", amber "9 rows with warnings", red "5 rows with errors (skipped)".
  - A stacked progress bar.
  - **Issues table:** Row, Title, Issue (localized message), Level chip (Error/Warning), filterable by level. Download the full report.
  - Issue codes to implement:
    - `owner_not_found`, `missing_effective_date`, `file_not_in_zip`, `missing_required_field` (errors)
    - `arabic_title_missing` → "translation not started"; `unknown_category_mapped` (warnings)
    - `duplicate_code`, `invalid_classification`, `pattern_mismatch` (errors)
- **Step 3 Import:** a progress bar while importing, then the done illustration, "Import complete", "137 documents created as drafts with IDs generated. 5 rows skipped — download the error report." and a link to Documents.
- **Footer buttons:** Cancel/Back and **Validate (dry run)** / **Import {n} documents**.
- **Rules:**
  - Imported rows become **Draft** documents (`ever_approved=false`) with source files attached (M04 treats an uploaded source as authoritative, AUT-02).
  - The legacy code is kept in custom field `legacy_reference` if present.
  - Each row creation is audited; the whole job emits `Lib.ImportCompleted`.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M03-US-01 | As an **employee**, I want a library showing the documents that apply to me, with one click to see everything I may access, so that I find what governs my work quickly. | LIB-01, PRT-03 |
| M03-US-02 | As an **employee**, I want to browse by category and filter by type, department, classification, framework and status so that I narrow results without typing. | LIB-06 |
| M03-US-03 | As an **employee**, I want to search in Arabic or English, including inside clauses and attachments, and land on the exact clause so that I get answers, not just documents. | LIB-05 |
| M03-US-04 | As a **compliance officer**, I want restricted documents visible only to explicitly assigned people, and confidential reads logged, so that sensitive policies stay need-to-know. | LIB-10, BR-11, AUD-01 |
| M03-US-05 | As an **author**, I want a unique, never-reused ID and mandatory bilingual metadata on every document so that documents are traceable for years. | LIB-02, LIB-03, BR-15 |
| M03-US-06 | As an **owner**, I want to link documents (supports, supersedes, references, implements) and see the policy > standard > procedure hierarchy so that readers understand context. | LIB-01, LIB-07 |
| M03-US-07 | As a **policy admin**, I want a workspace with status counts and translation/review/attestation columns so that I manage the whole program from one place. | LIB-04 |
| M03-US-08 | As a **policy admin**, I want to bulk import legacy documents with a dry run and a validation report so that migration is safe. | LIB-08, A-03 |
| M03-US-09 | As an **author**, I want to delete a draft I never sent for approval, but not anything that was ever approved, so that the record stays complete. | BR-13 |
| M03-US-10 | As a **user**, I want favourites, recently viewed and saved views so that I return to my usual documents fast. | LIB-09 |
| M03-US-11 | As any **reader**, I want retired documents clearly labelled and still findable so that I can check what applied in the past. | BR-10 |

## 9. Acceptance criteria

**M03-US-01: library scope**
- **Given** Sara (Employee, Customer Care) and the seed, **when** she opens the Library, **then** "Applicable to me" is active and lists only documents matching §5.4. **When** she switches to "All I can access", **then** all published/retired documents she can see appear, and counts on the category tiles update.
- **Given** an External user, **then** the scope toggle is hidden, and only the 5 assigned documents appear (`POL-IT-0012`, `POL-HR-0003`, `POL-LG-0004`, `STD-IS-0004`, `POL-PR-0002`, as in the mockup seed).
- **Negative:** a user without `doc.view_published` (e.g. holding only the Tenant Admin or Investigator template) calling `GET /lib/documents` gets `403`, and the nav item is hidden.

**M03-US-02: browse and filter**
- **When** I click the "Finance" tile and filter Type = Policy, **then** the list shows only finance policies, the URL holds both filters, and reload restores them.
- **And** "Reset" clears all filters, and the active-filter badge counts selected filters correctly.

**M03-US-03: bilingual search**
- **Given** the seed, **when** I search `email`, **then** POL-IT-0012 is returned with the clause hit **§3.3** highlighted, and clicking opens the document scrolled to clause 3.3.
- **When** I search `سياسه الاستخدام` (ta-marbuta written as ha), **then** "سياسة الاستخدام المقبول" is returned. Searching `امن` matches `أمن`, and `البيانات` matches `بيانات` (stemmer).
- **Given** an attachment PDF containing "approved software list" (scanned image, OCR'd), **then** a search for `approved software` returns the parent document with an attachment snippet.
- **Performance:** with 10,000 synthetic documents and 100,000 attachment pages indexed, p95 latency of `/search` < 2 s under 50 concurrent users (k6).

**M03-US-04: restricted and confidential**
- **Given** POL-FN-0009 (Restricted) assigned to the group "Finance approvers", **when** a Compliance Officer **not** in that group searches "Delegation of Authority", **then** zero results return, facets don't count it, `GET /documents/POL-FN-0009` returns **404**, and it never appears in related lists.
- **When** a member of "Finance approvers" opens it, **then** it renders, and the audit has `doc.read` with classification `restricted`.
- **When** anyone opens PRC-IS-0007 (Confidential), **then** an audit event `doc.read` is written. For Internal documents no read audit is written (only view stats).
- **Negative:** saving a document as Restricted with no assignment → `422 restricted_needs_assignment`.

**M03-US-05: identity and metadata**
- **When** M04 creates a POL in department IT, **then** the code is `POL-IT-0016` (seed counter). The document has status Draft, the required metadata is validated, and missing `categoryId` → `422` with EN/AR messages.
- **And** custom field "Regulatory reference" (required for POL in M02 seed) is enforced at **submit** time (WF-05). At creation it may be empty but shows a warning in the Documents list.

**M03-US-06: relations and hierarchy**
- **When** I relate STD-IS-0004 "supports" POL-IS-0001, **then** POL-IS-0001 shows "Supported by STD-IS-0004" in Related.
- **Negative:** relating a document to itself → `422`. A `supersedes` cycle A→B→A → `422 cycle`. Setting a Guideline as the parent of a Policy → `422 invalid_parent_type`.

**M03-US-07: workspace**
- **Given** the seed, **then** the status tiles show Draft 2, In review 2, Approved 1, Published 22, Under revision 1, Retired 1, Archived 1, matching the `mock.js` list (counts restricted by the viewer's scope).
- **Given** an Auditor, **then** the toolbar has no New/Import buttons, and row actions exclude Edit/Delete/Publish.
- **Given** an Author (Noura, IT), **then** only their own and IT documents are listed (scope Own + department), and `GET /documents?owner=u12` returns only what that scope allows.

**M03-US-08: bulk import**
- **Given** the template with 142 rows and a ZIP, **when** I validate (dry run), **then** nothing is created, the report shows 128 ok / 9 warnings / 5 errors with the localized issues, and the report XLSX downloads.
- **When** I commit, **then** 137 Draft documents are created with fresh codes, and the 5 error rows are skipped. Rerunning the same job is idempotent (no duplicates; the job id is the idempotency key).
- **Negative:** committing without a completed dry run → `409 dry_run_required`. A ZIP containing an EICAR file → that file is rejected, and the row becomes an error `file_rejected`.

**M03-US-09: deletion**
- **Given** POL-IT-0015 (Draft, never approved) owned by Noura, **when** Noura deletes it, **then** it's removed, `Lib.DocumentDeleted` is published and the code isn't reused.
- **Given** PRC-IT-0014 (Approved), **then** the Delete action is hidden, and `DELETE` → `409 cannot_delete_approved`.

**M03-US-10: personal shortcuts**
- **When** I star POL-IT-0012, **then** it appears in my favourites (and in M12's home later). **When** I open 3 documents, **then** `/me/recent` returns them newest first.
- **When** I save the current filters as "Overdue IT", **then** it appears under Saved views and restores the filters.

**M03-US-11: retired**
- **Given** POL-IT-0004 (Retired), **then** it appears in Library only with Status filter = Retired, or under "All I can access". Its page shows the retired banner, and the acknowledge slot is suppressed.

**Cross-cutting**
- **RTL:** the Library, Search and Document pages mirror correctly; codes, emails and URLs stay LTR inside RTL text (`dir="ltr"` isolate), and `<mark>` highlights render correctly in Arabic.
- **Accessibility:** the favourite toggle has `aria-pressed`; tables have header scopes; result links announce the title and clause.
- **Isolation:** the M00 cross-tenant sweep passes for all `/lib` endpoints and the search index (tenant B's index is never queried for tenant A).

## 10. Expected result (demo script)
1. As **Sara (Employee)**: Library opens on "Applicable to me". Click the Information Security tile, then switch to "All I can access".
2. Press ⌘K and type `POL-IT`; the suggestions list IT policies. Search `email`: the result shows §3.3 highlighted, and clicking it scrolls to the clause.
3. Switch the UI to Arabic and search `امن المعلومات`. Arabic results appear with highlights and RTL layout.
4. As **Ahmad (Compliance, not in Finance approvers)**: search "Delegation of Authority". Nothing is found, and the direct URL returns 404. As a Finance approver it opens, and the audit shows the restricted read.
5. As **Reem (Policy Admin)**: open Documents, show the status tiles, filter "Under revision", and see the translation and attestation columns.
6. Run Bulk import: dry run → report (128/9/5) → import → 137 drafts appear in Documents with new codes.
7. On POL-IS-0001 › Related, add "STD-IS-0004 supports" and show the inverse label on the other document.

## 11. Seed data
- **All 30 documents** from `mockup/data/mock.js` `D[]`, with exact codes, titles EN/AR, categories, owners, units, statuses, classifications, effective/next-review dates, framework ids and translation status. `current_version_label` comes from the mock version.
- **Clause text** for POL-IT-0012 from `M.clauses`, delivered through the seed `IPublishedContentProvider` and indexed. Other published documents get 3–6 generated bilingual clauses so search has content.
- **Relations** for POL-IT-0012 as in `document.html` (implements POL-IS-0001, supports STD-IS-0004, references STD-PR-0002, supersedes POL-IT-0004).
- **Attachments:** "Approved software list.xlsx" and "Acceptable use quick guide.pdf" on POL-IT-0012 (scanned clean, text extracted).
- **Restricted assignment:** POL-FN-0009 → group "Finance approvers" + the personas manager u02, policy admin u05, compliance u06 and auditor u07, so the demo matches the mockup while honouring BR-11.
- **Favourites** for u01: POL-IT-0012, POL-FN-0005. Saved views "Mine", "Overdue", "This month" for each persona.
- **A synthetic load dataset** (10k docs, 100k attachment pages) generator script for performance tests only, never loaded in demo.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Status transition table; visibility rule compiled to SQL and to OpenSearch (same truth table, ≥30 cases incl. restricted via group); relation validation (self, cycle, parent type); import row validators (each issue code); Arabic normalizer char map |
| Integration | Create document via `IDocumentCommands` → code allocated; restricted 404 behaviour; confidential read audit; search indexing on `Pub.VersionPublished` / `Kernel.FileScanned`; facets exclude invisible docs; import dry-run vs commit idempotency; delete rules |
| Search relevance | A golden set of 40 queries (20 EN, 20 AR incl. diacritics, alef/ya/ta-marbuta variants, stems, IDs) with expected top-3. CI fails if recall@3 < 90%. |
| Performance (k6) | `/search` p95 < 2 s at 10k/100k with 50 VUs; Library list p95 < 500 ms |
| E2E (Playwright) | Library filters + scope toggle; search to clause deep link; document frame tabs + related add; Documents tiles and actions per role; import wizard full flow; all in EN/AR, light/dark, plus 375 px Library cards |
| Accessibility | axe on all five screens; keyboard-only search → result → clause |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI, including the search golden set and k6 thresholds
- [ ] The visibility rule has a single definition feeding SQL and OpenSearch, with a shared truth-table test
- [ ] The document page slot registry is documented in `apps/web/README.md` with an example panel
- [ ] The provisional "applicable to me" rule is isolated behind `IApplicabilityRule` and documented for M12
- [ ] Screens reviewed against `library.html`, `search.html`, `document.html` (frame), `documents.html` and `import.html` in EN/AR × light/dark
