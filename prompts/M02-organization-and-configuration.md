# M02 · Organization and Configuration

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase A (Foundation) · Depends on: **M00, M01** · Blocks: M03 (document types, metadata, taxonomy), M07, M08, M10, M13, M14 (calendars and reminder defaults), M09 (org data for audiences).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes. **"Configurable" in the SRS means changeable by an admin through the UI, without code or redeployment** (SRS §1.5). This module is where most of that configurability lives.

### Required reading (in this order)
| File | Why |
|---|---|
| `prompts/M00-kernel-and-shell.md`, `prompts/M01-identity-and-access.md` | Kernel services and identity/permission contracts you consume. |
| `docs/12-system-architecture.md` §3 and §6 | Module anatomy, `ICalendar`, `IJobScheduler`, `IAuditWriter`, the SDC constraints. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/00-SRS.md` §4.3 (ADM-01..11), §4.4 LIB-02/LIB-03, §6.2, §7 (BR-06..09, BR-12, BR-15, BR-17), §10 | Requirements. |
| `docs/DESIGN.md` | Visual language. |
| `mockup/app/org.html`, `mockup/app/doc-types.html`, `mockup/app/metadata.html`, `mockup/app/reminders.html`, `mockup/app/branding.html`, `mockup/app/config-history.html`, `mockup/app/import-center.html` | Screens to port. |
| `mockup/data/mock.js` (`orgUnits`, `docTypes`, `categories`, `users`) | Seed data. |

**All system design constraints SDC-01 … SDC-22 apply.** The most relevant are SDC-03 (every config change audited), SDC-08 (durations come from tenant config, never constants), SDC-09 (bilingual labels) and SDC-18 (feature flags).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Give tenant admins and policy admins **no-code control** of the structures the rest of the product depends on:
- the **organisation** (org units hierarchy, locations, job titles, groups)
- the **document setup** (document types with ID pattern, workflow template link, review default, retention, publication rule; custom metadata fields; categories; tags; classification labels)
- the **time rules** (reminder schedules, escalation chains, SLAs, working days, holidays, time zone, Gregorian/Hijri display)
- **branding** (logo, primary colour, fonts, export watermark and footer)

Every configuration change is **versioned**: you can compare any two versions and roll back.

After M02, an admin configures a new document type with custom metadata and a Hijri calendar without code, and can roll the change back.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| ADM-01 | Org units (hierarchy, head, headcount), locations, job titles, employee groups. Manual CRUD here. HR sync arrives in M20 and marks records `source=hr`. |
| ADM-03 | Document types: EN/AR name, code (`POL`…), icon, ID pattern, linked document template (content template authored in M04), metadata schema (which custom fields apply), workflow template link (the template itself is in M08), default review frequency, retention period. Flags: *publish only when all required translations are current* (rule consumed by M06), *employees may view prior versions* (consumed by M05), *HR disciplinary link* (consumed by M10). |
| ADM-04 | Custom metadata fields: text, number, date, single select, multi select, user, org unit. Required flag, bilingual labels, options EN/AR, "applies to" document types. |
| ADM-05 | Taxonomy: categories (EN/AR, icon), tags (free labels), classification labels (default Public, Internal, Confidential, Restricted) with their rule badges (public URL allowed, watermark, read logged, no email content, explicit assignment). |
| ADM-06 | Branding: logo (SVG/PNG via `IFileService`), primary colour (from a curated, contrast-checked palette), Latin and Arabic fonts (from an allow-list), export watermark text and footer, with a live preview of the app and a PDF page. |
| ADM-07 | Reminders and escalation chains, SLA defaults, working days, public holidays, time zone. Delivered as **tenant rule sets** consumed by M07/M08/M10/M13/M14. M02 stores and validates them, and provides the calendar math. |
| ADM-10 | All configuration changes versioned and auditable. Compare any two versions (YAML-style diff) and roll back (creates a new version). |
| ADM-11 | Calendar display: Gregorian, Hijri (Umm al-Qura) or both, as the tenant default. Users override it in their M01 profile. |
| LIB-03, BR-15 | ID pattern grammar + a per-tenant, per-type, per-department counter that never reuses a number. M02 owns the **generator service**; M03 calls it. |
| Import center (decision 4 Dec 2026) | `/admin/import`: one place listing every registered importer (from M00's `IImportPipeline`) with template download, "Start import", last run and history. M02 implements `IImporter`s for **org units, groups (with members), locations, job titles and taxonomy (categories, tags)**. |
| BR-06..09, BR-12, BR-17 | Seeded default values for all durations (14-day attestation due, 3-day reminders, 7/14-day escalations, 90/60/30 review reminders, 15-day review escalation, 12-month max exception, 5 working days ownership transfer, 2-day SLA escalation), all editable. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| HR sync, SCIM, directory connectors (LDAP/AD, Entra ID, Okta, Google), sync log, overrides (ADM-02) | **M20**. M02 exposes `IOrgDirectoryWriter` for it. M20's connectors appear as sources in the Import center. |
| The import engine (upload, mapping, dry run, chunked commit, error files) | **M00** (`IImportPipeline`). User import is M01's importer. |
| Bilingual notification templates (ADM-08) | **M07** |
| Integrations, API clients, webhooks (ADM-09) | **M20** |
| Workflow template designer | **M08**. M02 only stores the *link* from a type to a workflow template id. |
| Document content templates (mandatory sections, guidance text) | **M04**. M02 stores the link from type to template. |
| Subdomain and custom domain fields shown on the branding mockup (TEN-07) | **M19**. Shown read-only here: "Managed by your provider". |
| Users, roles, security | **M01** |
| Plans, quotas | **M19** |

## 4. Dependencies

**Consumes:** M00 kernel services, including `IImportPipeline` (lists importers and history for the Import center). M01's `ICurrentUser`, `IUserDirectory` (unit heads, member lists), `Permission` constants (`config.org` for org/branding/calendar; `config.documents` for doc types, metadata and reminders, per SRS §10).

**Exposes:**
| Contract | Kind | Used by |
|---|---|---|
| `IOrgDirectory` (units tree, ancestors/descendants, head of unit, locations, titles, groups, membership) | Contract | M01 (team scope), M08 (org-unit-head resolution), M09 (audiences), M13 (ownership transfer BR-12), M17 |
| `IOrgDirectoryWriter` | Contract | M20 (HR sync, directory sync), M02's own importers |
| `IImporter` implementations `adm.org_units`, `adm.groups`, `adm.locations`, `adm.job_titles`, `adm.taxonomy` | Extension point (M00) | Import center |
| `IDocumentTypeCatalogue` (type by code, rules, metadata schema, review default, retention, publish rule, prior-versions flag, HR link flag, workflow template id, content template id) | Contract | M03, M04, M05, M06, M08, M09, M10, M13 |
| `IDocumentCodeGenerator.Next(typeCode, deptCode)` → `POL-IT-0016` (transactional, never reused) | Contract | M03 |
| `IMetadataSchema` (fields per type, validation of a values bag, EN/AR labels) | Contract | M03, M04 |
| `ITaxonomy` (categories, tags, classification labels + rule flags) | Contract | M03, M07 (no email content), M09 (public URL), M04 (watermark) |
| `ITenantCalendar` (implements M00's `ICalendar` fully: working days, holidays, tenant TZ, `AddWorkingDays`, `IsWorkingDay`, Hijri formatting helpers) | Contract | All schedulers |
| `IReminderPolicy` (rule sets: attestation, review, approval SLA, exception expiry; offsets + escalation targets) | Contract | M08, M10, M13, M14 |
| `IBranding` (logo URL, primary colour, fonts, watermark, footer) | Contract | Shell theming, M04 exports, M07 email layout |
| `Adm.OrgUnitChanged`, `Adm.OrgMembershipChanged`, `Adm.DocumentTypeChanged`, `Adm.MetadataSchemaChanged`, `Adm.TaxonomyChanged`, `Adm.CalendarChanged`, `Adm.ReminderPolicyChanged`, `Adm.BrandingChanged`, `Adm.ConfigVersionCreated` | Integration events | Consumers above + M18 (audit/config views) |

## 5. Domain model (schema `adm`)

### 5.1 Organisation
| Table | Key columns | Rules |
|---|---|---|
| `org_unit` | `id`, `tenant_id`, `code` (e.g. `FIN`, unique), `name_en`, `name_ar`, `parent_id`, `head_user_id`, `source` (`manual`/`hr`), `active`, `sort` | Tree with no cycles. `code` feeds `{DEPT}` in ID patterns. Moving a unit publishes `Adm.OrgUnitChanged`. Headcount is computed from `iam.user` via `IUserDirectory`, not stored. |
| `location` | `id`, `tenant_id`, `name_en`, `name_ar`, `city`, `country`, `time_zone` (optional override), `source`, `active` | |
| `job_title` | `id`, `tenant_id`, `name_en`, `name_ar`, `source`, `active` | |
| `group` | `id`, `tenant_id`, `name_en`, `name_ar`, `kind` (`static`/`dynamic`), `rule jsonb` (dynamic: org unit/location/title/employment type), `source` | Used by audiences (M09) and restricted visibility (LIB-10). |
| `group_member` | `group_id`, `user_id`, `added_by`, `added_at` | Static groups only |

**Deactivating vs deleting:** units, locations and titles referenced by users or documents can only be **deactivated**. Delete is allowed only when unused (`409 in_use` with counts).

### 5.2 Document setup
| Table | Key columns | Rules |
|---|---|---|
| `document_type` | `id`, `tenant_id`, `code` (2–4 uppercase, unique), `name_en`, `name_ar`, `icon`, `id_pattern` (default `{TYPE}-{DEPT}-{####}`), `parent_type_codes[]` (allowed parents for LIB-01 hierarchy, default Policy > Standard > Procedure > Guideline), `content_template_id`, `workflow_template_id` (major), `workflow_template_minor_id`, `review_months` (12/24/36 or custom 1–60), `retention_years`, `publish_rule` (`all_translations_current`/`master_only_with_banner`), `prior_versions_visible` (bool), `hr_disciplinary_link` (bool, default false), `attestation_default` (bool), `active`, `version` | Seeded with POL, STD, PRC, GDL, FRM from `mock.js`. Changes apply to **new** documents only (mockup card note). |
| `id_counter` | `tenant_id`, `type_code`, `dept_code`, `last_value` | Row-locked increment inside the caller's transaction. Never decremented, never reused, even if the document creation rolls back. Use a separate committed allocation table (`id_allocation`) so gaps are acceptable but **reuse is impossible** (BR-15). |
| `metadata_field` | `id`, `tenant_id`, `key` (snake_case, immutable), `label_en`, `label_ar`, `help_en/ar`, `type` (`text`/`number`/`date`/`single_select`/`multi_select`/`user`/`org_unit`), `options jsonb` (`[{value, en, ar}]`), `required`, `applies_to_type_codes[]` (empty = all), `sort`, `active` | Removing a field used by documents → deactivate only. |
| `category` | `id`, `tenant_id`, `key`, `name_en`, `name_ar`, `icon`, `sort`, `active` | Seed the 8 categories from `mock.js`. |
| `tag` | `id`, `tenant_id`, `value` (lowercase-kebab), `created_by` | Free labels, deduplicated. |
| `classification` | `tenant_id`, `key` (`public`/`internal`/`confidential`/`restricted`), `label_en/ar`, `description_en/ar`, `public_url_allowed`, `watermark`, `read_logged`, `no_email_content`, `explicit_assignment` | The four keys are fixed (the system relies on them). Labels, descriptions and some flags are editable, but `restricted.explicit_assignment` and `restricted.no_email_content` are locked true (BR-11, NTF-04). |

### 5.3 Time rules
| Table | Key columns | Rules |
|---|---|---|
| `calendar` | `tenant_id` pk, `time_zone` (IANA, default `Asia/Riyadh`), `working_days` (bitmask; KSA default Sun–Thu), `display` (`both`/`gregorian`/`hijri`), `version` | |
| `holiday` | `id`, `tenant_id`, `name_en`, `name_ar`, `date_from`, `date_to`, `recurring_hijri` (bool), `year` | Excluded from SLA counting. Seed Founding Day, Eid al-Fitr, Eid al-Adha, National Day for 2027. |
| `reminder_policy` | `tenant_id`, `kind` (`attestation`/`review`/`approval_sla`/`exception_expiry`), `steps jsonb` (`[{offset_days:-3, anchor:'due', action:'remind', target:'assignee'}, {offset_days:7, anchor:'due', action:'escalate', target:'line_manager'}, …]`), `repeat_every_days`, `default_due_days`, `count_working_days` (bool), `version` | Seeds = BR-07, BR-08, BR-17, EXC-05 exactly as `reminders.html` shows them. Valid targets: `assignee`, `owner`, `line_manager`, `department_head`, `assignee_manager`, `requester`, `register_flag`. |

### 5.4 Branding and config history
| Table | Key columns | Rules |
|---|---|---|
| `branding` | `tenant_id` pk, `logo_file_id`, `primary_color`, `font_latin`, `font_arabic`, `watermark_text_en/ar`, `export_footer_en/ar`, `version` | `primary_color` must pass WCAG AA against white **and** against `#001E2B` (validated server-side). Fonts come from an allow-list of self-hosted fonts (Figtree, Inter, Roboto; Almarai, IBM Plex Sans Arabic, Tajawal, Noto Kufi Arabic). |
| `config_version` | `id`, `tenant_id`, `area` (`org`/`doc_types`/`metadata`/`taxonomy`/`calendar`/`reminders`/`branding`/`security`*), `object_key`, `version_no`, `snapshot jsonb`, `changed_by`, `changed_at`, `summary_en/ar`, `rollback_of` | Every write in this module produces a snapshot in the **same transaction** as the change and its audit event. *`security` snapshots arrive from M01 via `Iam.SecurityPolicyChanged`; `workflow` from M08; `ai` from M22. |

**Rollback** = create a new version whose snapshot equals the chosen old one. It never mutates history. Rollback is refused (`409`) when it would break referential rules (e.g. re-adding a field key whose type was changed incompatibly); the response explains why.

## 6. API

All endpoints under `/api/v1/adm`. Writes need `If-Match` (ETag = `version`) and are audited plus snapshotted.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /org/units?tree=true` · `POST /org/units` · `PUT /org/units/{id}` · `POST /org/units/{id}/deactivate` · `DELETE /org/units/{id}` | read: any user (names only); write: `config.org` | Org unit tree |
| `GET /org/units/{id}` | `config.org` | Detail: head, people count, source, members (first 12 + link) |
| `GET/POST/PUT/DELETE /org/locations…`, `/org/titles…`, `/org/groups…`, `POST /org/groups/{id}/members` | same | Lists |
| `GET /document-types` · `GET /document-types/{code}` | any user | Read (needed by authoring screens) |
| `POST /document-types` · `PUT /document-types/{code}` · `POST /document-types/{code}/deactivate` | `config.documents` | Write. A delete of a type with documents → `409 in_use`. |
| `POST /document-types/{code}/preview-id?dept=IT` | `doc.edit` | Returns the **next** ID without allocating (for the "ID will be" preview) |
| `GET /metadata/fields` · `POST` · `PUT /{id}` · `POST /{id}/deactivate` | read: any user; write: `config.documents` | Custom fields |
| `GET /taxonomy/categories` · `POST/PUT/DELETE…` | same | Categories |
| `GET /taxonomy/tags?q=` · `POST /taxonomy/tags` · `DELETE /taxonomy/tags/{id}` | read/create: `doc.edit`; delete: `config.documents` | Tags |
| `GET /taxonomy/classifications` · `PUT /taxonomy/classifications/{key}` | same | Classification labels |
| `GET /calendar` · `PUT /calendar` · `GET/POST/DELETE /calendar/holidays` | read: any user; write: `config.documents` (reminders screen) | Working calendar |
| `GET /reminder-policies` · `PUT /reminder-policies/{kind}` | read: any user; write: `config.documents` | Reminder and escalation rule sets |
| `GET /calendar/compute?from=&addWorkingDays=` | any user | Helper for UIs (due date previews) |
| `GET /branding` (public subset, unauthenticated, for the login page) · `PUT /branding` | write: `config.org` | Branding |
| `GET /config-history?area=&cursor=` · `GET /config-history/{id}` · `GET /config-history/{id}/diff?against=` · `POST /config-history/{id}/rollback` | `config.org` (all areas) or `config.documents` (its own areas) | History, diff, rollback |

**Integration events published:** see §4. **Consumed:** `Iam.UserDeactivated` (if they head a unit → flag "unit head vacant" and notify admins), `Iam.SecurityPolicyChanged`, `Wf.TemplateChanged` (M08), `Ai.SettingsChanged` (M22) → snapshot into `config_version`.

## 7. Screens

Routes sit under `/admin/…` (Organization group, `config.org`) and `/setup/…` (Document setup group, `config.documents`), matching the mockup nav groups `g.org` and `g.setup`.

### 7.1 Organization (`/admin/org`). Mockup: `mockup/app/org.html`
- **Header:** "Organization", subtitle "Org units, locations, job titles and groups — synced from HR, editable here".
- **KPI row:**
  - Active users (with sparkline and +trend)
  - Org units
  - Locations
  - Last HR sync (time + "OK" trend chip; shows "Not connected" until M20)
- **Layout:** section menu (start side) + content card. Sections with counts:
  - Org units ("Hierarchy")
  - Locations ("Offices & sites")
  - Job titles ("From HR")
  - Groups ("For audiences")
- **Toolbar** on each section: search, Saved views, Export, **Add**. There's no filter button.
- **Org units section:** a two-pane layout.
  - **Tree pane** (start): the tenant root row with a building icon and tenant name, then unit rows (indent arrow `corner-down-right`, name, headcount). The selected row is highlighted with the `feature` fill.
  - **Detail pane:** unit name and code (mono), three stat boxes (Unit head with avatar, People, Source "HR sync · SCIM" or "Manual"), then "Members" as avatar chips (first 12) and a "View all" link to Users filtered by unit.
  - **Actions:** edit (drawer: names EN/AR, code, parent, head picker), deactivate.
  - Drag-to-reparent is optional; keyboard alternative "Move to…" is required.
- **Locations / Job titles / Groups:** tables with Name (EN), Name (AR, `dir=rtl`), People count, and row actions edit/delete. The Groups editor supports static members (people picker) or a dynamic rule builder (org unit / location / title / employment type).
- **States:** skeleton tree/table, empty ("No locations yet" + Add), error.

### 7.2 Document types (`/setup/doc-types`). Mockup: `mockup/app/doc-types.html`
- **Header:** "Document types", subtitle "Each type sets its ID pattern, template, workflow, review cycle and retention — no code needed". Card sub: "Changes apply to new documents only".
- **Toolbar:** search, Saved views, Export, **Add type**.
- **Table columns:**
  - Type (icon tile + name + code)
  - ID pattern (mono chip, LTR)
  - Workflow (link to the M08 template; plain text until M08)
  - Review (months)
  - Retention (years)
  - Publication rule (chip: "All translations current" = green / "Master-only with banner" = sky)
  - In use (count)
  - Actions: Edit; Delete is disabled when count > 0, with the tooltip "In use by N documents"
- **Edit modal** (`?modal=type&code=POL`, title "Document type"), in a two-column grid:
  - Name (English)*, Name (Arabic)*
  - ID pattern* with help "{DEPT} = department code, {####} = running number" and a **live preview** ("Next ID: POL-IT-0016")
  - Workflow (select)
  - Review (months) select 12/24/36/custom
  - Retention (years) number
  - Additional fields not in the mockup but required by ADM-03: Icon picker, Parent types (multi), Content template (select; M04 provides options), Minor-change workflow (select), Metadata fields (multi-select of custom fields, also editable from the Metadata screen).
  - Switches: "Publish only when all required translations are current", "Employees may view prior versions", "HR disciplinary link for overdue or declined attestations", "Attestation required by default".
  - Footer: Cancel / **Save**.
- **Validation:**
  - Pattern tokens allowed: `{TYPE}` `{DEPT}` `{YYYY}` and `{#…#}` (3–6 digits).
  - The pattern must contain a number token.
  - A changed pattern applies only to future IDs; the modal warns about this.

### 7.3 Metadata & taxonomy (`/setup/metadata`). Mockup: `mockup/app/metadata.html`
- **Header:** "Metadata", subtitle "Custom fields, categories, tags and classification labels — bilingual".
- **Section menu:** Custom fields ("Extra metadata per type", count), Categories ("Browse structure"), Tags ("Free labels"), Classifications ("Visibility rules", 4).
- **Toolbar:** search, Saved views, **Add**. No filter, no export.
- **Custom fields table:**
  - Label
  - Field type (chip with icon: Text, Single select, Multi select, User, Date, Number, Org unit)
  - Applies to (type codes, "All")
  - Required (Yes/No chip)
  - Actions
  - **Add/Edit drawer:** label EN/AR, help EN/AR, key (auto from the EN label, editable only on create), type, options editor for selects (value + EN + AR, reorderable via dnd-kit with keyboard support), required, applies-to type checkboxes.
- **Categories table:** Category (icon tile + EN), Arabic name (`dir=rtl`), Documents count, actions. Delete is blocked when in use.
- **Tags:** a chip cloud. Each chip has a tag icon, the value and a remove "x" (`config.documents` only). An add input sits above.
- **Classifications:** four cards in a 2×2 grid. Each has the label + document count, description, and rule badges (Public URL allowed / Watermark / Read logged / No email content / Explicit assignment). An edit button opens labels/descriptions and the unlocked flags; locked flags show a lock icon and tooltip.

### 7.4 Reminders & calendar (`/setup/reminders`). Mockup: `mockup/app/reminders.html`
- **Header:** "Reminders & calendar", subtitle "Reminder schedules, escalation chains, SLAs, working days and calendars — configurable without code".
- **Layout:** one card, with a two-column grid on desktop.
- **Rule cards (start column),** one per policy kind, each with an icon tile, title, description and a rule-ID chip:
  - Attestation reminders (BR-07)
  - Review reminders (BR-08)
  - Approval SLAs (BR-17)
  - Exception expiry (EXC-05)
- **Each card shows a horizontal milestone track:**
  - Dots on a line; each dot = a step with an icon (bell/calendar/repeat/arrow-up/flag), a label (e.g. "−3 days", "Due date", "Every 3 d", "+7 days") and a target ("Reminder", "Due", "Line manager", "Dept. head", "Owner", "Assignee's manager", "Requester", "Flag + register").
  - The colour encodes the kind: info for reminders, warning for due, danger for escalation.
  - **Edit** (pencil) opens a drawer listing the steps (offset number, anchor before/after due, action remind/escalate, target select, add/remove step), the repeat interval, the default due days and "count working days only".
  - A preview line reads: "For an item due Thu 17 Dec 2026: reminder Mon 14 Dec, due Thu 17 Dec, escalate to line manager Sun 27 Dec" (computed with the calendar).
- **End column:**
  - **Working calendar card** ("Used for SLAs and due dates"):
    - Working days as 7 toggle pills (Su…Sa, localized day names in Arabic; KSA default Su–Th on)
    - Time zone select (IANA, searchable, default "Asia/Riyadh (UTC+3)")
    - Date display select (Gregorian + Hijri / Gregorian / Hijri (Umm al-Qura))
  - **Public holidays card** ("Public holidays 2027", "Excluded from SLA counting"): rows of name + date range + delete, plus **Add holiday** (name EN/AR, from/to, "recurs on Hijri date" switch). A year switcher.
- **Sticky save bar:** "Configuration changes are versioned and audited." + **Save changes**.

### 7.5 Branding (`/admin/branding`). Mockup: `mockup/app/branding.html`
- **Header:** "Branding", subtitle "Your logo, colours, fonts, export watermark and domain".
- **Two columns.**
- **Form card:**
  - Logo: preview tile + **Upload** (SVG/PNG, at most 1 MB, scanned via `IFileService`) + help "SVG or PNG · used in the app, emails and exports"
  - Primary colour: a swatch row of curated, contrast-safe colours (radio buttons with a visible selected ring and an accessible name)
  - Latin font / Arabic font selects (the allow-list in §5.4; Arabic default **Almarai**)
  - Export watermark (EN/AR) and Export footer (EN/AR)
  - Subdomain (read-only, `nour.epms.example`) and Custom domain (disabled, "Managed by your provider — TEN-07") until M19
  - Footer: Reset / Save changes
- **Live preview card:**
  - A miniature app frame (sidebar, a greeting "Good morning, Sara", content lines, an "Acknowledge" button in the chosen colour)
  - A PDF page mock (watermark text across, header "Nour Holding Co. · POL-IT-0012 · v3.1", body lines, footer text)
  - Both update instantly.
- **Note:** the chosen primary colour themes **tenant-facing accents** (logo tile, PDF header rule, email header) and **does not** replace the DESIGN.md `primary` button colour in the app, which keeps contrast guarantees. State this in the UI help text.

### 7.6 Configuration history (`/admin/config-history`). Mockup: `mockup/app/config-history.html`
- **Header:** "Configuration history", subtitle "Every configuration change is versioned — compare and roll back".
- **Two columns.**
  - **Start:** a timeline list of changes. Each row has an area icon tile, a bold summary ("Reminder rules updated"), a `vN` chip, the actor avatar + name, and relative time. Filters: area select, date range.
  - **End:** a diff card. Header "Reminder rules updated · v13 → v14". A diff body renders the snapshot as YAML lines in mono: `-` lines use `diff-del` styling, `+` lines `diff-ins`, context lines are muted. It's always LTR, even in Arabic UI, because keys are code.
  - "Compare with…" select to diff against any older version.
  - Footer: **Roll back to previous** (secondary, `rotate-ccw` icon) → a confirm modal listing the effects → a new version is created; toast "Rollback applied (v15)".
- Tenant admins see all areas. Policy admins see only document-setup areas. (Visibility is by permission: `config.org` areas vs `config.documents` areas.)

### 7.7 Import center (`/admin/import`). Mockup: `mockup/app/import-center.html`
- **Visible to:** anyone holding `import.run` or at least one importer's own permission (e.g. `users.import`). Nav: Organization › Import center (`upload` icon).
- **Header:** "Import center", subtitle "Bring your existing data into EPMS from Excel, CSV or connected directories".
- **Importer cards grid** (one card per importer the user may run, grouped: People & organization · Documents & compliance): icon tile, name, one-line description, "Last import: {date} · {n} rows" or "Never", actions **Download template** (secondary) and **Start import** (primary). Cards come from M00's importer registry, so modules added later appear automatically: Users (M01), Org units, Groups, Locations, Job titles, Taxonomy (M02), Documents (M03), Offline attestations (M10), Exceptions (M14), Frameworks (M15). Directory sources (M20) appear as an extra "Connected directories" card that links to M20's connector settings.
- **Start import** opens the generic wizard (Upload → Mapping → Dry run → Confirm) for file importers. The Users importer opens its richer wizard (`/admin/users/import`, M01).
- **Import history table:** Importer, Source (file name / connector), Started by, Started, Status chip (Running / Done / Done with errors / Failed / Cancelled), Created · Updated · Errors counts, actions: download error file, view details (drawer with mapping and options used).
- **States:** skeleton cards + table; empty history ("No imports yet"); error with retry; forbidden.
- **RTL:** cards and stepper mirror; file names and counts LTR-isolated.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M02-US-01 | As a **tenant admin**, I want to maintain org units, locations, job titles and groups so that ownership, audiences and team scopes reflect our organisation. | ADM-01 |
| M02-US-02 | As a **policy admin**, I want to configure document types with ID pattern, workflow, review frequency, retention and publication rule so that each kind of document behaves correctly without code. | ADM-03, LIB-03 |
| M02-US-03 | As an **author**, I want document IDs generated from the type pattern and never reused so that references stay unambiguous for years. | LIB-03, BR-15 |
| M02-US-04 | As a **policy admin**, I want custom metadata fields with bilingual labels, types and a required flag so that documents capture what our regulators ask for. | ADM-04 |
| M02-US-05 | As a **policy admin**, I want to manage categories, tags and classification labels so that people can browse and visibility rules are clear. | ADM-05 |
| M02-US-06 | As a **policy admin**, I want to edit reminder schedules, escalation chains and SLAs so that follow-ups match our culture and regulations. | ADM-07, BR-07, BR-08, BR-17 |
| M02-US-07 | As a **policy admin**, I want working days, holidays and the time zone defined so that due dates and SLAs skip weekends and Eid. | ADM-07, ARC-02 |
| M02-US-08 | As a **tenant admin**, I want to show dates in Gregorian, Hijri or both so that staff read dates the way they're used to. | ADM-11, NFR-LOC-01 |
| M02-US-09 | As a **tenant admin**, I want our logo, colour, fonts, watermark and export footer so that EPMS and its exports carry our identity. | ADM-06 |
| M02-US-11 | As an **administrator**, I want one Import center to bring org units, groups, locations, job titles and taxonomy (and every other importable data) from Excel/CSV so that onboarding doesn't need manual typing. | ADM-01, ADM-05, decision 4 Dec 2026 |
| M02-US-10 | As a **tenant admin**, I want every configuration change versioned with a diff and a one-click rollback so that mistakes are recoverable and auditors see who changed what. | ADM-10, AUD-01 |

## 9. Acceptance criteria

**M02-US-01: organisation**
- **Given** the seeded 12 units, **when** I add "Treasury" under Finance with head u02, **then** it appears in the tree under Finance, `Adm.OrgUnitChanged` is published, the audit holds before/after, and a `config_version` snapshot exists.
- **Negative:** making a unit its own descendant → `422 cycle`. Deleting a unit with people → `409 in_use` showing the count; deactivate is offered instead.
- **Given** a Policy Admin (no `config.org`), **then** the Organization nav is hidden and `POST /org/units` returns `403`.
- **RTL:** the tree indents from the right, and the `corner-down-right` icon is mirrored.

**M02-US-02: document types**
- **When** I create type `SOP` ("Standard Operating Procedure" / "إجراء تشغيل قياسي") with pattern `SOP-{DEPT}-{####}`, review 24, retention 7, rule "master-only with banner", **then** it is selectable in M03/M04's new-document wizard (verified via `IDocumentTypeCatalogue` in an integration test) and has "In use: 0".
- **Negative:** pattern `SOP-{DEPT}` (no number token) → `422 pattern_needs_number`. Code `pol` (lowercase) → `422`. A duplicate code → `409`.
- **Given** a type with 22 documents, **then** Delete is disabled in the UI, and the API returns `409 in_use`.
- **Given** I change POL's review default from 12 to 24, **then** existing documents keep their review frequency, and new documents get 24 (the "applies to new documents" note).

**M02-US-03: ID generation**
- **Given** `POL-IT-0015` was the last allocated, **when** two authors create IT policies concurrently, **then** they receive `POL-IT-0016` and `POL-IT-0017` (no duplicates, verified with 50 parallel requests).
- **Given** a creation transaction rolls back after allocating `0018`, **then** `0018` is never issued again (the next is `0019`).
- **And** `preview-id` returns the next number without consuming it.

**M02-US-04: custom metadata**
- **When** I add "Regulatory reference" (text, required, applies to POL, STD), **then** `IMetadataSchema.Validate("POL", {})` fails with `regulatory_reference: required` and EN/AR messages, while `Validate("GDL", {})` passes.
- **When** I add a single-select "Risk rating" with options Low/Medium/High (EN/AR), **then** the M03/M04 forms render it with Arabic option labels in Arabic UI.
- **Negative:** changing a field's type when documents have values → `409 type_change_in_use`. Deactivate it instead.

**M02-US-05: taxonomy**
- **Given** the four classification labels, **then** `restricted` shows the locked flags "Explicit assignment" and "No email content", and the API refuses to unset them (`422 locked_flag`).
- **When** I rename "Internal" to "Company internal" / "داخلي للشركة", **then** chips across the app show the new labels after refresh, and the key `internal` is unchanged.
- **And** tags are deduplicated case-insensitively: adding "MFA" when "mfa" exists returns the existing tag.

**M02-US-06: reminder policies**
- **Given** the seeded attestation policy, **then** the card shows exactly: −3 days Reminder → Due date → Every 3 d Reminder → +7 days Line manager → +14 days Dept. head (BR-07).
- **When** I change the line-manager escalation from +7 to +5 and save, **then** `IReminderPolicy.Get("attestation")` returns +5, `Adm.ReminderPolicyChanged` is published, and config history shows `- escalate… 7` / `+ … 5`.
- **Negative:** a step with an unknown target, or an escalation before the due date → `422`. Saving without `If-Match` → `428`. Saving with a stale ETag → `412`.

**M02-US-07: working calendar**
- **Given** working days Sun–Thu and the holiday Eid al-Fitr Sat 20 – Tue 23 Mar 2027, **when** `AddWorkingDays(Thu 18 Mar 2027, 3)` is computed, **then** the result is **Sun 28 Mar 2027**. Fri 19 and Sat 20 are weekend, Sun 21 – Tue 23 are holidays, so the three working days counted are Wed 24, Thu 25 and Sun 28.
- **And** the test asserts a table of at least 12 cases written and signed off by the product owner. It covers month-end, year-end, holidays spanning weekends, a recurring Hijri holiday moving year to year, and `count_working_days=false` (calendar days).
- **And** the preview sentence on the reminders screen matches the server computation.

**M02-US-08: calendar display**
- **Given** the tenant display `both`, **then** dates render as "Thu 3 Dec 2026 · 23 Jumada II 1448" (Hijri via `Intl` `islamic-umalqura`), in Arabic with Arabic month names and Arabic-Indic or Latin digits per locale setting.
- **Given** a user preference of `gregorian` (M01), **then** that user sees Gregorian only (the user overrides the tenant).

**M02-US-09: branding**
- **When** I upload a PNG logo, **then** it's scanned (M00), and only after `clean` does it show in the sidebar brand tile, the login page and the PDF preview.
- **Negative:** a primary colour that fails AA against white → `422 contrast`. Uploading an EXE renamed to `.png` → rejected by content sniffing.
- **And** the preview updates without saving. Reset reverts unsaved edits.

**M02-US-10: config history**
- **Given** any write in this module, **then** exactly one `config_version` row and one audit event are created in the same transaction (a rollback test proves atomicity).
- **When** I roll back "Reminder rules updated v14", **then** v15 is created with v13's snapshot, consumers receive `Adm.ReminderPolicyChanged`, and v14 still exists.
- **Given** a Policy Admin, **then** the history shows only `doc_types`, `metadata`, `taxonomy`, `reminders` and `calendar` areas. Org, branding and security are hidden, and their API returns `403`.
- **RTL:** the diff body stays LTR inside the RTL page.

**M02-US-11: import center and org importers**
- **Given** I hold `config.org` and `import.run`, **then** the Import center lists every importer I may run; a user with only `users.import` sees just the Users card.
- **Given** an org-units XLSX with a parent column (codes) and 120 rows including 2 cycles and 1 unknown parent, **when** I dry-run, **then** the report flags those 3 rows, shows the resulting tree depth, and writes nothing.
- **When** I commit, **then** units are created parents-first, `Adm.OrgUnitChanged` is published per unit, one `config_version` is recorded for the import, and re-running the file changes nothing.
- **Given** a groups file with member emails, **then** unknown emails are row errors and known ones become members (`Adm.OrgMembershipChanged`).
- **Negative:** a Policy Admin without `import.run`/`config.org` gets `403` on org importers.
- **RTL:** Arabic names in UTF-8 CSV and XLSX import intact; the Import center renders mirrored.

## 10. Expected result (demo script)
1. As **Nasser (Tenant Admin)**: Organization › Org: browse the tree, select Finance, show the head, people and members; add "Treasury"; switch to Locations and add "Khobar".
2. Branding: upload a logo, pick a colour and see the live app + PDF preview update; set the Arabic font to Almarai; save.
3. As **Reem (Policy Admin)**: Document setup › Document types: create `SOP` with pattern `SOP-{DEPT}-{####}` and see the next-ID preview `SOP-IT-0001`.
4. Metadata: add the required field "Regulatory reference" for POL/STD; add a select "Risk rating" with Arabic options; switch the UI to Arabic and show the labels.
5. Reminders & calendar: change the attestation escalation to +5 days; toggle Friday as non-working (already off); add a holiday; read the preview sentence.
6. Config history (as Nasser): show the reminder change diff (`- 7` / `+ 5`), roll it back, and see v15 created.
7. Import center: download the Org units template, import the sample file with a dry run first, then commit; open the history row and download the (empty) error file.
8. Show the audit table and `audit/verify` = ok.

## 11. Seed data
From `mockup/data/mock.js`:
- **Org:**
  - 12 org units with heads and codes (EXE, FIN, HR, IT, LEG, CMP, OPS, PRC, SAL, MKT, RSK, CC)
  - Locations: Riyadh HQ 1,620; Jeddah 482; Dammam 310; Remote 68
  - Titles: Accountant, Engineer, Manager, Specialist, Agent, Director
  - Groups: IT contractors, People managers, Finance approvers, Interns, Field staff
- **Document setup:**
  - Document types POL/STD/PRC/GDL/FRM with the patterns, reviews, workflows and retentions in `mock.js`; POL publish rule = all translations current, others master-only
  - Metadata fields fl1–fl5 as in `metadata.html`
  - 8 categories; the 12 tags; the 4 classifications with the rule badges in `metadata.html`
- **Time rules:**
  - Calendar Asia/Riyadh, Sun–Thu, display both
  - Holidays 2027: Founding Day 22 Feb; Eid al-Fitr 20–23 Mar; Eid al-Adha 26–29 May; National Day 23 Sep
  - Reminder policies exactly as in `reminders.html`
- **Branding:** Nour logo, primary `#00684A`, Figtree / Almarai, watermark "Controlled copy", footer "Uncontrolled when printed · Nour Holding Co."
- **Config history:** 5 historical versions matching `config-history.html` (for the demo).
- ID counters set so the next IT policy is `POL-IT-0016`.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | ID pattern parser and validator; never-reuse allocation; metadata value validation per field type (EN/AR messages); reminder step validation; working-day arithmetic table (≥12 cases); Hijri formatting; contrast check; YAML diff generator |
| Integration | Concurrent ID allocation (50 parallel); config snapshot + audit atomicity; rollback emits events; in-use guards (unit, type, field, category); RLS isolation of all `adm` tables (M00 sweep) |
| Contract | `IDocumentTypeCatalogue`, `IMetadataSchema`, `ITenantCalendar`, `IReminderPolicy` contract tests that M03/M08/M10 will reuse |
| E2E (Playwright) | Each of the 6 screens: happy path + one validation error + empty state, in EN/AR × light/dark; reminders preview sentence; rollback flow |
| Accessibility | axe on all 6 screens; keyboard reparent ("Move to…"); colour swatches have accessible names; the diff view is announced as code |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria pass in CI
- [ ] Every default duration in the code comes from `IReminderPolicy` or `ITenantCalendar`. A Semgrep rule flags numeric literals used as day offsets in scheduler code (SDC-08).
- [ ] All contracts in §4 are documented and have contract tests
- [ ] The working-day test table is reviewed and signed off by the product owner
- [ ] Screens reviewed against `org.html`, `doc-types.html`, `metadata.html`, `reminders.html`, `branding.html`, `config-history.html` and `import-center.html` in EN/AR
- [ ] Org, group, location, job-title and taxonomy importers registered and covered by dry-run, commit and idempotent re-run tests × light/dark
