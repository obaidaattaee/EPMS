# M15 · Frameworks and Control Mapping

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase D (Compliance) · Depends on: M00, M01, M02, M03, M04, M05, M09, M10 · Blocks: M17 (coverage dashboards), M18 (control evidence in packs), M22 (AI mapping suggestions).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

**Frameworks belong to each tenant.** Every customer acquires the regulations and standards that apply to it (e.g. NCA ECC, SAMA CSF, PDPL, ISO 27001) and adds them itself, by hand or by import. **The platform ships no regulatory text** (SRS §4.13, OI-05). This module provides the structure, editor, import tools, many-to-many mapping of documents and clauses to controls, coverage analytics and control-level evidence.

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Engineering baseline, kernel services, **SDC-01…22** |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/DESIGN.md` | Tokens, chart palette, heatmap colours, rings |
| `docs/00-SRS.md` §4.13 (CMP-01..09), AI-07, AUT-04 (stable clause ids), LIB-02 (related frameworks), §6.1/6.2 (Framework/Control, Mapping), §10 (row "Manage frameworks and mapping": Compliance Y, Owner = own docs (map), Auditor = view) | Requirements |
| `docs/13-implementation-roadmap.md` (M15 card) | Scope and exit criteria |
| `prompts/M00-kernel-and-shell.md` | Kernel contracts |
| `mockup/app/frameworks.html`, `framework.html`, `framework-import.html`, `coverage.html`, `control.html`, and the **Mapping** tab of `mockup/app/editor.html` | Screens to port |
| `mockup/js/shell.js` (`NAV`: frameworks + coverage for compliance, auditor; `EXTRA['framework-import']`: compliance), `mockup/js/app.js` (`PERMS`: `frameworks`, `map`, `readonly`; `ring()`) | Permissions and helpers |
| `mockup/data/mock.js` `frameworks[]`, `controls[]`, `documents[].frameworks` | Seed data |

**All system design constraints SDC-01 … SDC-22 apply.** The key ones: SDC-05 (scope; the Auditor is read-only), SDC-09 (bilingual text, LTR codes), SDC-12 (import files scanned), SDC-15 (AI suggestions labelled, human acceptance), SDC-03 (audit every mapping change).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Give compliance teams one place to:
1. **Build** their frameworks and internal control sets (framework → domains → controls, bilingual)
2. **Import** them from a spreadsheet template, CSV or **NIST OSCAL** catalog with column mapping, validation and preview
3. **Map** documents and individual clauses to controls (many-to-many, full/partial)
4. **See coverage**: % controls covered per framework, a heatmap by domain, gaps both ways, cross-framework equivalences
5. **Track framework versions**: change log of added, changed and removed controls with impacted documents
6. **Produce evidence per control**: mapped documents with approval date, review date and attestation rate

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| CMP-01 | Create frameworks: name (EN/AR), version, issuing authority, colour, domains, controls (code, domain, title EN/AR, requirement text EN/AR) |
| CMP-02 | Import from the XLSX template, CSV or OSCAL (JSON/XML catalog): upload → column mapping → validation and preview → save. Validation report: valid, duplicate codes (will update), warnings (e.g. missing Arabic title, which is allowed), errors. |
| CMP-03 | Internal control sets (a framework with `kind = internal`). Activate/deactivate any framework **without losing mappings**. |
| CMP-04 | Map a document **or** a clause (by `stable_key`) to one or many controls, with coverage `full`/`partial`. Mapped by whom and when, and the `ai_suggested` flag. |
| CMP-05 | Cross-framework equivalence: control ↔ control links with a basis note, so one mapped control can satisfy equivalents |
| CMP-06 | Coverage view: % controls mapped per framework, controls with no document, published documents with no mapping, heatmap by domain |
| CMP-07 | Importing a **new version** of an existing framework produces a change log (added / changed / removed controls) and the impacted documents. Mappings carry over for unchanged codes. Removed controls are flagged. |
| CMP-08 (Could) | Documents may reference external GRC risk IDs or links: a simple `external_ref` list on mapping or document. Stored only, no integration. |
| CMP-09 | Control evidence pack (per control): mapped documents with status, approval date, next review, attestation rate. Downloadable (PDF/CSV) via M18's generator. |
| AI-07 (UI and storage) | A suggestion inbox: clause → control suggestions with confidence. Accept / dismiss, and "Accept all ≥ 85%". **Generation** is M22. M15 stores and displays suggestions and records acceptance. |
| Import (generic framework) | The framework spreadsheet/CSV import (CMP-02) is registered as an `IImporter` (`cmp.frameworks`) on M00's `IImportPipeline`; OSCAL stays a dedicated path inside the same wizard. Clause↔control mappings can also be imported (`cmp.mappings`). |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Generating AI mapping suggestions | **M22** (calls `IMappingSuggestionSink.Add`) |
| Editor UI shell and clause model | **M04** (hosts M15's `<MappingPanel>` component in the editor's Mapping tab) |
| Clause stable keys and version immutability | **M04/M05** |
| Attestation rates per document | **M10** (`IAttestationReader.RateForDocument`) |
| Evidence pack generator (multi-control, signed PDF/ZIP) | **M18** (M15 supplies the control data provider) |
| Coverage charts in Analytics/Dashboard | **M17** (reads `ICoverageQuery`) |
| "Create document from a framework-mapped template" (AUT-09) | **M04** (uses `IControlQuery`) |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| Kernel services (`ITenantContext`, `IPermissionService`, `IAuditWriter`, `IOutbox`, `IFileService`, `ISearchIndexer`, `IJobScheduler`, `IFeatureFlags`) | M00 | Standard. Import files go through `IFileService` (scan first, SDC-12). Controls are indexed for search (M03 global search can find a control code). |
| `IDocumentCatalogue.GetDocument`, `ListDocuments(filter)` (status, owner, visibility) | M03 | Mapping targets, gaps "published documents with no mapping" |
| `IClauseReader.ListClauses(versionId)`, `Pub.VersionPublished` clause keys | M04/M05 | Clause-level mapping; carrying mappings to new versions by `stable_key` |
| `Pub.VersionPublished`, `Pub.DocumentRetired` | M09 | Recompute coverage (only **approved/published** documents count as coverage). Retired removes coverage. |
| `IAttestationReader.RateForDocument(documentId)` | M10 | Control page and evidence |
| `IReviewQuery.GetSchedule(documentId)` | M13 | Next review on the control page |

**Exposes**
| Contract / event | Kind | Used by |
|---|---|---|
| `IImporter` implementations `cmp.frameworks`, `cmp.mappings` | Extension point (M00) | M02 Import center |
| `IFrameworkQuery` (list, get, domains, controls) and `IControlQuery.Get(code)` | Contract | M03 (library browse by framework, LIB-06 filter), M04 (templates), M17, M18, M22 |
| `IMappingQuery.ForDocument(id)`, `ForControl(id)`, `ForClause(stableKey)` | Contract | M04 editor panel, M03 document page "Related frameworks", M05 approval impact ("Control mapping impact": `CSC-1-4 · Partial → Full`) |
| `ICoverageQuery.Framework(id)`, `Heatmap()`, `Gaps()`, `Trend()` | Contract | M17, Dashboard "Framework readiness" |
| `IMappingSuggestionSink.Add(suggestions[])` | Contract | M22 |
| `IControlEvidenceProvider.Build(controlId, period)` | Contract | M18 |
| `Cmp.FrameworkCreated`, `Cmp.FrameworkImported {added, changed, removed}`, `Cmp.FrameworkActivated {active: true|false}` (covers deactivation), `Cmp.MappingAdded`, `Cmp.MappingRemoved`, `Cmp.CoverageChanged {frameworkId, pct}` | Integration events | M17 (trend snapshots), M07 (notify owners of impacted documents), M20 (GRC sync later) |

## 5. Domain model (schema `cmp`)

| Table | Key columns | Rules |
|---|---|---|
| `framework` | `id`, `tenant_id`, `short` (e.g. `CSCF`), `name_en`, `name_ar`, `authority_en`, `authority_ar`, `version`, `kind` (`external`/`internal`), `color` (from the chart palette), `active bool`, `predecessor_id null`, `imported_from_file_id null`, `created_by`, `created_at` | `short + version` unique per tenant. Deactivation keeps everything (CMP-03). Inactive frameworks are excluded from coverage KPIs but shown dimmed. |
| `domain` | `id`, `framework_id`, `code`, `name_en`, `name_ar`, `sort` | |
| `control` | `id`, `framework_id`, `domain_id`, `code` (e.g. `CSC-2-2`), `title_en`, `title_ar`, `text_en`, `text_ar`, `sort`, `status` (`active`/`removed_in_new_version`) | `code` unique per framework. At least one of the EN/AR titles is required. A missing language is allowed but shown as a warning ("No Arabic"). |
| `mapping` | `id`, `tenant_id`, `control_id`, `document_id`, `clause_stable_key null`, `coverage` (`full`/`partial`), `mapped_by`, `mapped_at`, `ai_suggested bool`, `suggestion_id null`, `note`, `external_refs text[]` (CMP-08) | Unique (`control_id`, `document_id`, `clause_stable_key`). Mapping at document level when the clause is null. Survives new versions via `stable_key`. If a clause disappears in a new version, the mapping is flagged `orphaned` (shown in the editor panel). |
| `equivalence` | `id`, `tenant_id`, `control_a`, `control_b`, `basis_en`, `basis_ar`, `created_by` | Symmetric. No self-links. Cross-framework only. |
| `import_job` | `id`, `tenant_id`, `file_id`, `format` (`xlsx`/`csv`/`oscal`), `column_map jsonb`, `status` (`uploaded`/`mapped`/`validated`/`saved`/`failed`), `report jsonb` (valid, duplicates, warnings, errors, rows preview), `target_framework_id null` (new version of), `created_by`, `created_at` | Dry run until save (CMP-02). The report is kept for audit. |
| `framework_change` | `framework_id` (new), `predecessor_id`, `change` (`added`/`changed`/`removed`), `control_code`, `diff jsonb`, `impacted_document_ids uuid[]` | CMP-07 change log |
| `mapping_suggestion` | `id`, `tenant_id`, `document_id`, `clause_stable_key`, `control_id`, `confidence numeric(5,2)`, `model`, `status` (`new`/`accepted`/`dismissed`), `decided_by`, `decided_at`, `created_at` | Only written by M22. Accepting creates a `mapping` with `ai_suggested = true` (BR-20 spirit: human acceptance is recorded). |
| `coverage_snapshot` | `tenant_id`, `framework_id`, `date`, `controls`, `mapped`, `full`, `partial`, `by_domain jsonb` | Daily, for trends (M17) |

**Coverage definitions (document them in the UI tooltips):**
- A control is **covered** if ≥ 1 mapping points to a document whose current version is **Published** (Approved-not-yet-published counts as "pending", not covered).
- The control's **coverage level** is the max over its mappings: any `full` → Full, else Partial. It's **None** if no qualifying mapping.
- Framework **% ready** = covered controls / active controls. Domain % uses the same rule per domain.
- **Equivalence (CMP-05):** if control A is covered and A ≡ B, B shows "Covered via equivalence" (counted as covered, displayed with a link icon). Configurable: a tenant setting `count_equivalence_as_coverage` (default true).

**Permissions (SRS §10 + mockup `PERMS`):**

| Permission | Who | Notes |
|---|---|---|
| `frameworks.manage` | Compliance Officer | Create, import, edit, activate. |
| `frameworks.view` | Compliance, Auditor (read-only), Policy Admin | |
| `mapping.manage_all` | Compliance | |
| `mapping.manage_own` | Owner/Author | Only for documents they own. **Owners cannot create or edit frameworks.** |
| Read-only | Auditor | Sees everything, mutates nothing. |
| Employees | — | Only see "Related frameworks" chips on document pages (M03). |

## 6. API

All endpoints are under `/api/v1/frameworks` and `/api/v1/mappings`.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /frameworks` | `frameworks.view` | Cards: name, authority, version, active, color, controls, mapped, pct, domains[{name, c, m}] |
| `POST /frameworks` · `PATCH /frameworks/{id}` · `POST /frameworks/{id}/activate` · `/deactivate` | `frameworks.manage` | CMP-01, CMP-03 |
| `GET /frameworks/{id}` · `/domains` · `/controls?q=&domain=&coverage=` | `frameworks.view` | Detail tabs |
| `POST /frameworks/{id}/domains` · `/controls` · `PATCH/DELETE /controls/{cid}` | `frameworks.manage` | Delete is only allowed when there are no mappings; otherwise mark removed |
| `GET /frameworks/{id}/changes` | `frameworks.view` | CMP-07 change log |
| `POST /frameworks/imports` (file id, format, `targetFrameworkId?`) → job | `frameworks.manage` | Step 1 |
| `PUT /frameworks/imports/{job}/columns` | same | Step 2: column map, returns detected headers + suggestions |
| `POST /frameworks/imports/{job}/validate` | same | Step 3: report + preview (first 50 rows) |
| `POST /frameworks/imports/{job}/save` | same | Step 4: creates or updates the framework; for a new version, computes the change log |
| `GET /frameworks/import-template.xlsx` | same | Downloadable template (EN/AR headers) |
| `GET /controls/{id}` (by id or `?code=`) | `frameworks.view` or mapping rights on any mapped doc | Control page: texts + mapped docs with status, approved date, next review, attestation |
| `GET /controls/{id}/evidence.pdf|csv` | `evidence.export` | CMP-09 single-control pack (delegates rendering to M18) |
| `GET /mappings?document=&control=&clause=` | visibility of the document | |
| `POST /mappings` `{controlId, documentId, clauseKey?, coverage, note}` · `PATCH /mappings/{id}` · `DELETE` | `mapping.manage_all` or `mapping.manage_own` (owner of the doc) | CMP-04. Idempotency key. Audited. |
| `GET /coverage/heatmap` · `/coverage/gaps` · `/coverage/trend?framework=` | `frameworks.view` | CMP-06 |
| `GET/POST/DELETE /coverage/equivalences` | view / `frameworks.manage` | CMP-05 |
| `GET /mapping-suggestions?status=new` · `POST /{id}/accept` · `/dismiss` · `POST /accept-bulk {minConfidence: 85}` | view / `mapping.manage_*` (scope applies per document) | AI-07 inbox |

**Events:** see §4. **Jobs:** `cmp.coverage-snapshot` (nightly per tenant), `cmp.import-validate` (async for big files, at least 5k rows), `cmp.reindex-controls`.

## 7. Screens

### 7.1 Frameworks: route `/frameworks`
**Mockup:** `mockup/app/frameworks.html`. **Nav:** Compliance › Frameworks (`landmark` icon; compliance, auditor).
- **Header:** title, sub "Regulations and standards your organization has adopted, with live readiness". Buttons (hidden when read-only): **Import framework** (secondary, `file-up`) → `/frameworks/import`, and **Add framework** (primary, `plus`) → modal.
- **Callout:** info icon + "Your organization adds its own frameworks. EPMS provides the structure, editor and import tools — not regulatory text."
- **Card grid** (`md:2, 2xl:4` columns), one card per framework:
  - 6 px top colour bar in the framework colour
  - name (bold), "Authority · v{version}"
  - **Active switch** on the end side (disabled for read-only; confirm on deactivate: "Mappings are kept")
  - **ring** (92 px) with % ready in the framework colour
  - stat boxes: **Controls**, **Gaps** (red), **Domains**
  - per-domain mini bars: name, thin bar, %
  - **Open framework** secondary full-width button with a mirrored arrow
  - Inactive cards at 70% opacity
- **Add framework modal:** Name (English)* (LTR input), Name (Arabic) (RTL input), Issuing authority*, Version* ("e.g. 2.0"), plus a Kind selector (External framework / Internal control set). Help text: "Deactivating a framework later keeps all its mappings." Create → navigate to the new framework detail with empty states.
- **States:** empty = "No frameworks yet. Import one or add it manually" with both CTAs. Loading = 4 card skeletons.

### 7.2 Framework detail: route `/frameworks/{id}?tab=controls|domains|changes`
**Mockup:** `mockup/app/framework.html`.
- **Header card:**
  - colour bar
  - ring 110 px "% ready"
  - name, "Authority · v · {n} controls"
  - chips: **Full: n** green, **Partial: n** amber, **None: n** red
  - a **radar chart** (ECharts, 300×180) of domain % on the end side
  - **Underline tabs:** Controls · Domains · Version change log
- **Controls tab:**
  - toolbar with search and **Add control** (manage only)
  - table: **Code** (mono) · **Control** title (bold) · **Domain** tag (md+) · **Mapped documents** (up to 2 ID tags, "+n" overflow, "—" if none) · **Coverage** chip (Full green / Partial amber / None red) · action icon `package-check` → control page
  - the row links to the control page
  - an "Add/Edit control" modal: code, domain, title EN/AR, requirement text EN/AR
- **Domains tab:** cards grid (md:2, xl:3). Each card: name, "m / c" tag, thick bar in the framework colour, "{pct}% mapped".
- **Version change log tab:**
  - card "v{prev} → v{this} changes", sub "Imported {date} · documents that need attention"
  - table: Change chip (Added green / Changed amber / Removed red) · Code · Control · Impacted document (ID tag, links)
  - empty if no predecessor

### 7.3 Import framework wizard: route `/frameworks/import` (Compliance only)
**Mockup:** `mockup/app/framework-import.html`. A stepper: **Upload → Map columns → Validate & preview → Done**, with a sticky footer (Back/Cancel and Next/Save).
1. **Upload:**
   - three option cards: **XLSX** "Spreadsheet template", **CSV** "Comma-separated", **OSCAL** "NIST OSCAL catalog" (`file-json` icon)
   - a dashed drop zone "Drop your framework file here", showing the file chip after upload ("cloud_controls_v2.xlsx · 48 controls")
   - an optional "This is a new version of…" framework select (enables CMP-07)
   - a "Download template" link
2. **Map columns:** "Match the columns in your file to EPMS fields". Rows of `[file column tag] → [EPMS field select]` for Control code, Domain, Title (English), Title (Arabic), Requirement text (+ Requirement text Arabic). Auto-suggested by header names (EN/AR). OSCAL skips this step (fixed mapping: `group` → domain, `control.id` → code, `title`, `parts[statement]` → text).
3. **Validate & preview:**
   - three stat boxes: **valid** (success-soft), **duplicate codes (will update)** (warning-soft), **missing Arabic title (allowed)** (danger-soft per the mockup; **change it to warning tone**, because it's allowed, and use danger only for blocking errors)
   - preview table: Code · Domain · Title (EN) · Title (AR, rtl) · status chip (OK / No Arabic)
   - for a new version, also an "Changes vs v{prev}" summary
   - blocking errors (missing code, duplicate within file) disable Save
4. **Done:** `done` illustration, "Framework imported", "{n} controls added in {d} domains. Map documents from the coverage page." with a primary **Frameworks** button.

### 7.4 Coverage & mapping: route `/coverage?section=heat|gaps|cross|ai`
**Mockup:** `mockup/app/coverage.html`. **Nav:** Compliance › Coverage (compliance, auditor). Layout: `250px secmenu | content`.
- **Heatmap** (teal `grid-3x3`):
  - card "Coverage heatmap", sub "Share of controls in each domain covered by at least one approved document", legend 0/40/70/100%
  - per active framework: a colour dot, name link, overall %, then a row of domain cells (min 64 px tall) with name, % large, "m/c" small
  - cell colour by value: < 40% red tint, 40–69% amber, ≥ 70% teal; white text when > 60%
  - clicking a cell goes to the framework filtered by domain
- **Gaps** (red `shield-off`, count), two halves:
  - **Controls with no document** "Highest audit risk": rows of code, title, framework short tag → control page
  - **Documents with no mapping** "Published but not linked to any control": rows of ID, title, arrow → document
- **Cross-framework** (navy `git-merge`): card "Cross-framework mapping", "One control satisfies equivalent controls in other frameworks", **Add equivalence** (manage). A table with dynamic columns, one per active framework short code (CSCF ⇄ PDP, ITC…), plus **Basis**. An "Add equivalence" modal: control A picker, control B picker (different framework), basis EN/AR.
- **AI suggestions** (violet `sparkles`, count of new; shown only when the `ai.mapping` flag is on):
  - card "AI mapping suggestions", "Review and confirm — nothing is mapped without a human", and an **Accept all ≥ 85%** secondary
  - rows: document title + `§clause` + clause excerpt → arrow → control code + title → **confidence** label + bar (green > 85, amber > 70, else red) → ✓ / ✗ icon buttons
  - accepted rows tint success-soft with chip "Mapped". Dismissed rows get chip "Dismissed".
  - every suggestion carries the `AiLabel` until accepted (SDC-15)

### 7.5 Control evidence page: route `/controls/{code}`
**Mockup:** `mockup/app/control.html`.
- **Header:** large teal tile, code (mono, green-dark), tag "{short} · {domain}", coverage chip, H2 title, and a primary **Download control evidence pack** (`package-check`).
- **Two cards side by side:** **EN** requirement text, and **AR** (`dir=rtl`).
- **Mapped documents card:** "Approval, review and attestation for each". Table: Document (title + `ID · v`) · Status chip · Approved (date, md+) · Next review (md+) · Attestation bar + % (min 150 px). Clause-level mappings show the clause number under the title, plus a coverage chip.
- **Empty:** "No document covers this control" / "Map an existing document clause or create a new document from a framework template." with buttons **Map a clause** (opens the mapping modal) and **New document from template** (→ M04).

### 7.6 Editor Mapping panel component (hosted by M04)
**Mockup:** `mockup/app/editor.html` right panel, tab **Mapping**. Help "Clauses mapped to framework controls. AI suggestions show confidence."
- Cards per mapping: `§3.2 → CSC-2-2`, a **Full/Partial** chip, the control title.
- AI suggestions show a violet `✨ 87%` tag and a dark **Accept** pill.
- **+ Map a clause** secondary full-width button → modal: clause select (current draft clauses), framework → control combobox (search by code/title), coverage radio Full/Partial, note.
- Owners may map **only their own documents** (`mapping.manage_own`).

### 7.7 Approval context chip (consumed by M08)
`IMappingQuery` supplies "Control mapping impact" chips for the approval screen, e.g. `CSC-1-4 · Partial → Full`. The diff between the draft's mappings and the published version's.

**States:** every list/table has loading skeletons, empty and error states. Read-only (Auditor): every mutate button is hidden, the switches are disabled, and the API returns `403`.
**EN/AR:** framework, domain and control names display in the UI language with a fallback marker ("No Arabic"). Codes are always LTR-isolated. The radar and heatmap labels are localized. The ring numerals use tabular figures.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M15-US-01 | As a **compliance officer**, I want to create a framework with domains and bilingual controls so that I can model the regulations we follow. | CMP-01 |
| M15-US-02 | As a **compliance officer**, I want to import a framework from XLSX, CSV or OSCAL with column mapping, validation and preview so that I don't type hundreds of controls. | CMP-02 |
| M15-US-03 | As a **compliance officer**, I want internal control sets and to activate or deactivate frameworks without losing mappings so that the coverage view reflects what's in force. | CMP-03 |
| M15-US-04 | As a **policy owner**, I want to map my document's clauses to controls (full/partial) so that auditors see which policy satisfies which requirement. | CMP-04 |
| M15-US-05 | As a **compliance officer**, I want to declare equivalent controls across frameworks so that one mapping satisfies several regulations. | CMP-05 |
| M15-US-06 | As a **compliance officer**, I want a coverage heatmap and gap lists both ways so that I can prioritise missing policies. | CMP-06 |
| M15-US-07 | As a **compliance officer**, I want importing a new framework version to show added, changed and removed controls and the impacted documents so that I can update policies. | CMP-07 |
| M15-US-08 | As an **auditor**, I want a control-level evidence view and download (mapped documents, approval, review, attestation) so that I can test a control quickly. | CMP-09, AUD-04 |
| M15-US-09 | As a **compliance officer or owner**, I want to review AI mapping suggestions with confidence and accept or dismiss them so that mapping is faster but stays human-controlled. | AI-07, AI-10, BR-20 |
| M15-US-10 | As a **policy owner**, I want to reference external GRC risk IDs on a mapping so that the policy links to our risk register. | CMP-08 |

## 9. Acceptance criteria

**M15-US-01: create**
- **Given** I'm Compliance, **when** I add "Cloud Security Controls / ضوابط الأمن السحابي", authority "National regulator", version 2.0, **then** the framework appears as a card with 0% and 0 controls, and audit `framework.created` is written.
- **When** I add domain "Governance" and control `CCS-1-1` with only an English title, **then** it saves, and the control row shows a "No Arabic" warning chip.
- **Negative:** a duplicate code in the same framework returns `409 control_code_exists`. A user without `cmp.manage_mapping` framework rights (e.g. holding only the Owner/Author or Auditor template) calling `POST /frameworks` gets `403`.

**M15-US-02: import**
- **Given** `cloud_controls_v2.xlsx` with 48 rows (2 duplicate codes, 1 missing Arabic), **when** I complete Upload → Map → Validate, **then** the report shows **45 valid · 2 duplicates (will update) · 1 missing Arabic (allowed)**, the preview lists the first rows, and **Save** creates 48 controls in 6 domains (duplicates update the earlier row in the same file per the "will update" rule).
- **Given** an OSCAL catalog JSON, **then** the column-mapping step is skipped and groups become domains.
- **Given** the file is EICAR, **then** the upload is rejected by the kernel scan, and the wizard shows the error state.
- **Given** a row without a code, **then** the validation lists the blocking error with its row number, and Save is disabled.
- **And** the import report is stored and linked to the framework (audit `framework.imported`).

**M15-US-03: activate/deactivate**
- **Given** QMS is inactive, **then** its card is dimmed and it's excluded from the heatmap and the dashboard "Framework readiness".
- **When** I deactivate CSCF and reactivate it, **then** every mapping is still there and the coverage numbers are identical.

**M15-US-04: map**
- **Given** I'm Noura (Owner of POL-IT-0012), **when** I map clause 3.2 → CSC-2-2 **Full** in the editor panel, **then** the mapping stores `clause_stable_key`, `mapped_by`, `mapped_at`; audit `mapping.added`; and once the version is Published, CSC-2-2's coverage becomes Full and the CSCF % recalculates.
- **Given** the next version keeps clause 3.2's stable key, **then** the mapping carries over. If the clause is deleted, the mapping is flagged orphaned in the panel.
- **Negative:** Noura mapping a document she doesn't own gets `403`. An Employee sees no Mapping tab. A mapping on a Draft-only document doesn't count as coverage until published (a test asserts the % is unchanged).

**M15-US-05: equivalence**
- **Given** CSC-2-3 ≡ PDP-3-1 (basis "Encryption of personal data") and CSC-2-3 is Full, **then** PDP-3-1 shows "Covered via equivalence" and is counted when `count_equivalence_as_coverage = true`.
- **Negative:** linking a control to itself, or two controls in the same framework, returns `400`.

**M15-US-06: coverage**
- **Given** the seed, **then** the heatmap cells equal `domain.m / domain.c`. For example, CSCF Governance shows 92% (11/12) in teal with white text.
- **And** Gaps › "Controls with no document" lists exactly the controls with coverage None, and "Documents with no mapping" lists only **Published** documents with zero mappings.
- **And** a user with view-only framework permissions (e.g. via the Auditor template) sees the same numbers and can't add equivalences.

**M15-US-07: new version**
- **Given** CSCF v1.0 is mapped, **when** I import v2.0 as "new version of CSCF", **then** the change log shows CSC-5-1 Added, CSC-2-2 Changed (scope widened) and CSC-2-9 Removed. Each change lists the impacted documents (STD-IT-0010, STD-IS-0004, POL-IS-0001). Mappings to unchanged codes are carried to v2.0. Owners of impacted documents get a notification (M07).

**M15-US-08: control evidence**
- **Given** CSC-1-4 is mapped to 2 documents, **then** the control page shows status, approved date, next review and attestation % per document, the EN and AR texts side by side, and **Download control evidence pack** produces a PDF/CSV (audited `export.control_evidence`).
- **Given** the control has no mappings, **then** the empty state with both CTAs appears.

**M15-US-09: AI suggestions**
- **Given** the flag `ai.mapping` is off, **then** the AI section is hidden and the endpoints return `403 feature_disabled`.
- **Given** 4 new suggestions (92, 88, 76, 64%), **when** I click **Accept all ≥ 85%**, **then** exactly 2 mappings are created with `ai_suggested = true`, `decided_by = me`, and the rows show "Mapped". The others stay new.
- **Negative:** an Owner bulk-accepting suggestions for documents they don't own skips those rows, and the response lists `skipped: [ids]`.

**M15-US-10: GRC refs**
- **When** I add `RISK-0142` and a URL to a mapping, **then** they display as tags on the control page. Values are stored verbatim, and the URL scheme is limited to https.

**Cross-cutting**
- In RTL the secmenu is on the right, the heatmap domains run right to left, codes stay LTR, and the radar labels are Arabic.
- At 375 px the framework cards stack, the heatmap scrolls horizontally, and the wizard steps show numbers only.

## 10. Expected result (demo script)
1. As **Lina (Compliance)** → Compliance › **Frameworks**: four sample framework cards with rings, gaps and domain bars. QMS is dimmed.
2. Click **Import framework**: pick XLSX, upload `cloud_controls_v2.xlsx`, review the auto column mapping, validate (45 / 2 / 1), and save: "48 controls added in 6 domains".
3. Open **CSCF** → Version change log: Added, Changed and Removed with the impacted documents.
4. **Coverage** → Heatmap. Click "Third-party" (50%) → framework controls filtered. Gaps → open a "no document" control → empty state.
5. As **Noura (Owner)**, open POL-IT-0012 in the editor → Mapping tab → map §3.5 → CSC-1-4 Partial. Publish (via M08/M09 demo shortcuts): CSC-1-4 now shows the document and the % increases.
6. Back as Lina → Coverage › AI suggestions (with the flag on and seed suggestions): **Accept all ≥ 85%**, and 2 rows turn "Mapped".
7. As **Auditor** → Control CSC-1-4 → **Download control evidence pack**. The Auditor sees no edit buttons anywhere.

## 11. Seed data
- `mockup/data/mock.js` `frameworks[]` (f1 CSCF v2.0, f2 PDP v1.0, f3 ITC v3.0 internal, f4 QMS inactive) with colours `#00684A`, `#016BF8`, `#00869B`, `#00A35C` and the domain counts `c`/`m`.
- `controls[]` with codes, titles, domain index, coverage and docs. Generate mapping rows consistent with each control's `docs` and `coverage`.
- `documents[].frameworks` must be consistent with the mappings.
- A CSCF v1.0 predecessor plus the three change-log entries (CSC-5-1 add, CSC-2-2 change, CSC-2-9 remove).
- 4 equivalences from the mockup `cross` table, and 4 AI suggestions from the mockup `sugg` (seeded as if from M22, model `seed`).
- `coverage_snapshot` 12 months from `M.trends.coverage`.
- Sample import files in `backend/tests/fixtures/frameworks/` (xlsx, csv, OSCAL JSON, plus a broken file).

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Coverage computation (full/partial/none, published-only, equivalence on/off, inactive frameworks excluded); import validators (duplicates within file and vs existing, missing language, bad codes); OSCAL parser; change-log diff (title/text change = changed; code missing = removed) |
| Integration | Full import pipeline with the scan; mapping carry-over across versions by `stable_key` (with the M05 stub); `Pub.VersionPublished` recalculates coverage and emits `Cmp.CoverageChanged`; Owner scope on mapping; Auditor read-only on all endpoints; cross-tenant sweep |
| Contract | `ICoverageQuery` numbers equal what M17 shows (shared fixture) |
| E2E | Import wizard XLSX + OSCAL; heatmap → framework; editor mapping panel (Owner); suggestions bulk accept; control evidence download; EN/AR, light/dark, 375 px |
| Performance | Coverage recompute for a framework with 1,000 controls × 5,000 documents < 2 s; heatmap API p95 < 500 ms; import of 5,000 rows validates < 30 s (async job with progress) |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] No regulatory text shipped in code or seed (seed frameworks are clearly marked "(sample)", per OI-05)
- [ ] The import template XLSX (EN/AR headers) is downloadable and documented
- [ ] Screens match `frameworks.html`, `framework.html`, `framework-import.html`, `coverage.html`, `control.html` and the editor Mapping tab in the DESIGN.md style, EN/AR × light/dark, signed off by the product owner
- [ ] `IMappingSuggestionSink` documented for M22. `IControlEvidenceProvider` documented for M18.
