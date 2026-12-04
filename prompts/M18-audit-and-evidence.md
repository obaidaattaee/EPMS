# M18 · Audit Trail and Evidence

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **M** · Phase D (Compliance) · Depends on: M00 (audit writer + hash chain), M01, M02, M05, M08, M10, M14, M15, M17 · Blocks: M20 (AUD-06 SIEM streaming uses M18's export cursor), M23 (audit readiness).

---

## 1. Context

**EPMS** (Enterprise Policy Management System) is a multi-tenant SaaS platform, also delivered as a single-tenant or air-gapped on-prem edition. Organisations use it to author, approve, publish, attest, review, map and retire policies. The UI is English first (LTR) with full Arabic (RTL), light and dark themes.

M00 already **writes** an append-only, per-tenant, hash-chained `kernel.audit_event` for every state change, in the same transaction. This module makes that trail **usable and provable**:
- search and export
- continuous chain verification with a daily **anchor** to WORM storage
- scoped, time-boxed **auditor access**
- the **evidence pack generator**: signed PDF + ZIP bundles of versions, approvals, attestations, exceptions and mappings for a scope and period

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | Baseline, kernel `IAuditWriter`, `IAuditChainVerifier`, `IFileService`, **SDC-01…22** |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `prompts/M00-kernel-and-shell.md` §5 (`audit_event` table, hash rule, roles), §9 US-04 | What already exists; don't rebuild it |
| `docs/DESIGN.md` | Tokens, drawer, option cards, chips |
| `docs/00-SRS.md` §4.19 (AUD-01..06), ATT-10, IAM-06, CMP-09, TEN-09 (operator access visible to the tenant), §6.2 Audit Event, §7 BR-16, §9 NFR-AUD-01, NFR-SEC-01, §10 rows "View audit log" (Tenant Admin = config events, Compliance Y, Auditor Y) and "Export evidence packs" (Policy Admin Y, Compliance Y, Employee = Own, Auditor Y) | Requirements |
| `docs/13-implementation-roadmap.md` (M18 card) | Scope and exit criteria |
| `mockup/app/audit.html`, `mockup/app/evidence.html`, `mockup/app/elevated-access.html`; the "Download my evidence" action in `mockup/app/acknowledgments.html` (PRT-07, consumed by M12) | Screens to port |
| `mockup/js/shell.js` (`NAV`: evidence for policy_admin, compliance, auditor; audit for compliance, auditor, tenant_admin), `mockup/js/app.js` (`PERMS`: `audit`, `evidence`, `readonly`; `hashKey()`) | Permissions and helpers |
| `mockup/data/mock.js` `audit` (generated from `auditActions`), `campaigns`, `frameworks` | Seed data |

**All system design constraints SDC-01 … SDC-22 apply.** The key ones: SDC-04 (immutability, never update audit rows), SDC-05 (the Tenant Admin sees config events only), SDC-03 (exports and auditor access are themselves audited), SDC-12 (evidence files via signed URLs only), SDC-17 (the signing key lives in the vault/KMS).

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

1. **Audit log explorer:** search, filter and view every audit event with before → after, IP, device and hashes. Export to CSV and PDF (AUD-03).
2. **Integrity:**
   - continuous **hash-chain verification**, with a visible "chain intact" status and "Verify now" (AUD-02)
   - a daily **anchor**: the head hash per tenant written to an S3 **Object Lock** (WORM) bucket, so tampering is provable even by someone with DB superuser rights
   - 7+ years of retention with hot/cold tiering
3. **Auditor access** (AUD-04, IAM-06):
   - a read-only Auditor role with scoped content
   - **time-boxed elevated access requests** with approval and automatic expiry
   - every auditor action logged
4. **Evidence packs** (AUD-05, ATT-10, CMP-09):
   - choose a scope (documents, framework/control set, campaign, org unit, user), a period and contents
   - get a **digitally signed PDF report + ZIP** (CSV files + original documents), kept 90 days, every export logged
5. **Personal evidence** (PRT-07): an employee downloads their own attestation evidence.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| AUD-03 | Authorised users search and export logs (CSV, PDF). Filters: action, actor, object type/id, date range, IP, result. Full-text on object labels. |
| AUD-02, NFR-AUD-01 | Verification service (scheduled + on demand), chain status per tenant, gap/tamper alerts, daily **anchor** to WORM storage, 7-year retention (configurable longer) with partitioning/tiering |
| AUD-04 | Auditor role: read-only scoped content, records and logs. **All auditor access logged** (the reads audited with `actor_role=auditor`). |
| IAM-06 | Time-boxed elevated access (e.g. an external auditor gets read access to Restricted documents of the Finance department for 14 days) with approval and auto-expiry |
| AUD-05 | Evidence pack generator: scope × period × contents → signed PDF + ZIP; history (90 days); audited |
| ATT-10 | Attestation evidence export by document, version, campaign, org unit or user, in PDF and CSV (a pack preset) |
| CMP-09 | Control-level evidence pack (a preset used by M15's control page) |
| PRT-07 | Personal evidence download (an employee's own acknowledgments) |
| TEN-09 (visibility) | Operator access sessions appear in the tenant's audit log with a distinct chip, and are filterable |
| Tenant Admin scope | The Tenant Admin sees **configuration, role, user and operator** events only (SRS §10, mockup `rows` filter) |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Writing audit events and the hash chain itself | **M00** (`IAuditWriter`), done |
| AUD-06 streaming to SIEM (syslog/webhook) | **M20** (uses `IAuditExportCursor` from this module) |
| Retention of documents/versions, legal hold | **M13** (M18 honours `IRetentionService.IsUnderLegalHold` for audit-extract retention overrides) |
| Data inside packs: versions/approvals (M05/M08), attestations (M10), exceptions (M14), mappings and control data (M15), dashboard stats (M17) | Each module exposes an **`IEvidenceSectionProvider`**; M18 orchestrates |
| Operator-side approval of TEN-09 access | **M19**. M18 shows the events. |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `kernel.audit_event` (read via `IAuditQuery`, a kernel read API with an RLS-respecting role), `IAuditChainVerifier` | M00 | Explorer, verification |
| `IFileService` (store outputs, signed URLs, 90-day expiry), `IJobScheduler`, `IOutbox`, `INotifier`, `IPermissionService`, `IFeatureFlags`, vault/KMS signing key handle | M00 | Packs and anchors |
| `IEvidenceSectionProvider` implementations, each `Build(scope, period, lang) → { pdfSections[], csvFiles[], attachments[] }`: **Versions & change summaries** (M05), **Approval records with hashes** (M08), **Attestation statistics & records** (M10), **Exceptions in period** (M14), **Control mappings / control evidence** (M15), **Summary KPIs** (M17), **Audit log extract** (M18 itself) | M05, M08, M10, M14, M15, M17 | Pack contents |
| `IExportRenderer` (PDF via Gotenberg with branding, Arabic shaping; XLSX/CSV) | M17 | Rendering |
| `IOrgDirectory`, `IUserDirectory` | M01/M02 | Scope pickers, actor names |
| `IRetentionService.IsUnderLegalHold` | M13 | Extend retention of audit extracts under hold |
| `Ten.OperatorAccessGranted`, `Ten.OperatorAccessRevoked` | M19 | Elevated-access timeline (operator) |

**Exposes**
| Contract / event | Kind | Used by |
|---|---|---|
| `IAuditQuery.Search(filter, cursor)` (scope-aware), `IAuditExportCursor.ReadAfter(seq)` | Contract | M20 (SIEM), M19 (operator access log view) |
| `IEvidencePackService.Request(scope, period, contents, requestedBy)` → job id | Contract | M15 (control pack button), M10 (campaign evidence), M12 (personal evidence) |
| `IElevatedAccessService.ActiveGrants(userId)` | Contract | M00 `IPermissionService` (adds temporary grants to permission checks) |
| `Aud.ChainVerified {ok, headSeq}`, `Aud.ChainBroken {firstBrokenSeq}`, `Aud.Anchored {date, headHash}` | Integration events | M07 (alert Compliance + operator on broken), M19 (platform health) |
| `Aud.EvidencePackReady {jobId, requestedBy}` | Integration event | M07 (notify the requester) |
| `Aud.ElevatedAccessRequested`, `Aud.ElevatedAccessGranted` (expiry is recorded in the audit log; no separate event) | Integration events | M07 |

## 5. Domain model (schema `aud`; audit rows themselves stay in `kernel`)

| Table | Key columns | Rules |
|---|---|---|
| `chain_status` | `tenant_id`, `verified_through_seq`, `last_verified_at`, `ok`, `first_broken_seq null`, `event_count` | Updated by the incremental verifier. A break raises `Aud.ChainBroken` and is shown red in the UI. **Never auto-cleared.** Cleared only after an operator incident record with a reference. |
| `anchor` | `tenant_id`, `date`, `head_seq`, `head_hash`, `object_key` (WORM bucket), `object_lock_until` | Daily 00:15 tenant time. The object is a signed JSON `{tenant, date, seq, hash, prevAnchorHash, signature}`, i.e. anchors are themselves chained. The bucket has **Object Lock in compliance mode** ≥ 7 years. |
| `export_log` | `id`, `tenant_id`, `kind` (`audit_csv`/`audit_pdf`/`evidence_pack`/`personal_evidence`), `params jsonb`, `requested_by`, `requested_at`, `status`, `file_ids uuid[]`, `size_bytes`, `sha256`, `signature_ref`, `expires_at` (now + 90 days) | Every export is also an audit event `export.*` (SDC-03) |
| `evidence_pack` | `id`, `tenant_id`, `name` (auto e.g. "CSCF · Governance · 2026 YTD"), `scope_type` (`documents`/`framework`/`control`/`campaign`/`org_unit`/`user`), `scope_refs uuid[]`, `period_from`, `period_to`, `contents text[]` (`versions`/`approvals`/`attestations`/`exceptions`/`mappings`/`audit_extract`), `language` (`en`/`ar`/`both`), `status` (`queued`/`running`/`done`/`failed`), `progress`, `pdf_file_id`, `zip_file_id`, `manifest_sha256`, `requested_by`, `created_at`, `finished_at`, `expires_at` | Packs older than 90 days: files deleted, row kept (tombstone with hashes) |
| `elevated_access` | `id`, `tenant_id`, `grantee_id`, `scope` (`classification` ≤ Restricted, `org_units[]`, `document_ids[]`, `frameworks[]`), `permissions` (read-only set), `reason`, `requested_by`, `approver_id`, `status` (`pending`/`approved`/`rejected`/`active`/`expired`/`revoked`), `starts_at`, `ends_at` (max 30 days, tenant-configurable), `decided_at` | Approval by the Tenant Admin **or** Compliance (configurable). Never self-approved (SDC-06). Auto-expiry job. Active grants are cached in Valkey with TTL = `ends_at`. |
| `saved_audit_view` | `id`, `owner_id`, `name`, `filters jsonb` | Convenience |

**Audit visibility rules (server-side, SDC-05):**

| Role | Sees |
|---|---|
| Compliance Officer, Auditor | All tenant events (the Auditor read-only) |
| Tenant Admin | Events where `action` starts with `config.`, `role.`, `user.`, `sso.`, `integration.`, `operator.`, `security.`. **Never** document content reads or case events. |
| Investigator | Events for their own cases only, via the case page (not the explorer) |
| Everyone else | No explorer |
| Violation-case events (`object_type = 'violation_case'`) | Hidden from the explorer except for Compliance with an explicit `audit.cases` grant (default off). Protects reporters (M16). |

**Evidence pack format (AUD-05):**
- **PDF report:**
  - cover (tenant branding, pack name, scope, period, generated at/by, language)
  - table of contents
  - one section per content type with summary tables
  - an appendix with the manifest
  - **Digitally signed:** PAdES-B-B with the tenant's evidence signing key (KMS/OpenBao). The signer is "EPMS Evidence Service — {tenant}". Visible signature block on the last page.
- **ZIP:**
  - `manifest.json`: every file with its SHA-256, the pack metadata, the audit chain head at generation time, the anchor reference
  - `manifest.sig`: a detached signature over the manifest
  - `/csv/*.csv` (UTF-8 with BOM for Excel Arabic support)
  - `/documents/{code}/v{n}.{pdf|docx}` (original files and rendered versions)
  - `/README.txt` (EN/AR) explaining how to verify offline (`epms-verify` CLI or `openssl` commands)
- **Offline verifier:** a small `epms-verify` CLI (Go or .NET single-file) published with releases. It checks the manifest signature and file hashes, and optionally the anchor.

## 6. API

All endpoints are under `/api/v1/audit` and `/api/v1/evidence`.

| Method & path | Permission | Purpose |
|---|---|---|
| `GET /audit/events?action=&actor=&objectType=&objectId=&from=&to=&ip=&q=&cursor=&limit=` | `audit.view` (scope rules above) | Explorer list: time, actor, action, object label, IP, hash prefix |
| `GET /audit/events/{id}` | same | Full event: before/after JSON diff, IP, user agent, trace id, prev_hash, hash, seq |
| `GET /audit/actions` | same | Distinct action keys in scope (filter dropdown) |
| `GET /audit/status` | `audit.view` | `{ ok, eventCount, lastVerifiedAt, firstBrokenSeq?, lastAnchor{date, hash}, siemStreaming: bool }` |
| `POST /audit/verify` | `audit.verify` (Compliance, Auditor) | Full verify job → `202`; result via status + event |
| `GET /audit/volume?days=30` | `audit.view` | Events per day |
| `POST /audit/exports` `{format: csv/pdf, filters}` | `audit.export` | Async; capped at 1M rows per CSV (split files), 5k rows per PDF |
| `GET /audit/anchors?from=&to=` | `audit.verify` | Anchor list + download of the anchor objects |
| `POST /evidence/packs` `{scopeType, scopeRefs, from, to, contents[], language}` | `evidence.export` (Policy Admin, Compliance, Auditor) | Queue a pack → `202 {id}` |
| `GET /evidence/packs?mine=&cursor=` | `evidence.export` | Export history (90 days) |
| `GET /evidence/packs/{id}` | requester or `evidence.export` | Status/progress, and `pdfUrl`/`zipUrl` (signed, 5-min) when done |
| `POST /evidence/personal` `{period?}` | any user (own data only, PRT-07) | Personal evidence PDF+CSV of my acknowledgments |
| `GET /evidence/presets` | `evidence.export` | Presets: Framework readiness, Campaign evidence (ATT-10), Document all versions, Org unit attestation, Control evidence (CMP-09) |
| `GET/POST /audit/elevated-access` · `POST /{id}/approve` · `/reject` · `/revoke` | request: Compliance/Auditor for self or others; approve: `elevated.approve` (Tenant Admin or Compliance per setting, never the requester) | IAM-06 |

**Jobs:**

| Job | When | What |
|---|---|---|
| `aud.verify-incremental` | every 10 min per tenant | From `verified_through_seq` |
| `aud.verify-full` | weekly | Full recompute |
| `aud.anchor` | daily | Writes the anchor object |
| `aud.evidence-build` | queue | Parallel per section, progress updates |
| `aud.expire-exports` | daily | Deletes pack files over 90 days |
| `aud.expire-elevated` | every 5 min | Ends expired grants |
| `aud.partition-maintenance` | monthly | Creates the next partitions. Moves partitions over 13 months to cold storage (compressed tablespace or Parquet export with hash). They stay queryable through the explorer with a "cold — slower" notice. |

## 7. Screens

### 7.1 Audit log: route `/audit`
**Mockup:** `mockup/app/audit.html`. **Nav:** Compliance › Audit log (`scroll-text` icon; compliance, auditor, tenant_admin).
- **Header:** title, sub "Append-only, tamper-evident record of every action — retained {7}+ years".
- **Top grid** `360px | 1fr`:
  - **Chain status card**, using the feature (mint) surface with a green-soft border when OK:
    - a 64 px success square with a `link-2` icon
    - "**Hash chain intact** ✓", "{n} events · last verified {relative}", and a link-style button **Verify now** → toast "Chain verified — no gaps or changes"
    - **when broken:** the danger surface, a `link-2-off` icon, "**Chain broken at #{seq}**", "Contact your security team. This cannot be cleared from the UI."
    - the last anchor date + a short hash (Compliance/Auditor only), linking to `/audit/anchors`
  - **Volume card:** "Events per day (30 days)" with a mini bar chart (axes hidden, green-dark 75%), and a legend on the end side: "Streaming to SIEM ✓" (only when M20's SIEM is configured, else "SIEM not connected")
- **Explorer card:**
  - toolbar: search (action/object/actor), filter toggle, saved views, **Export** (CSV / PDF menu)
  - filter panel: **Action** select (from `/audit/actions`), **Actor** (user combobox), **From/To** dates, Object type, IP
  - table columns: **Time** (date+time, tabular) · **Actor** (avatar + name; "Anonymous" for M16 reporters, shown only with the cases grant; "Operator" chip for TEN-09) · **Action** chip (LTR mono key; tones: `read_restricted` red, `document.*` green-dark (navy→green), `attestation.*` green, `workflow.*` amber, `config.*`/`role.*` violet, `export.*` teal, else grey) · **Object** (md+, LTR, truncated) · **IP** (lg+, LTR) · **Hash** (xl+, `hashKey()` short mono) · chevron (mirrored in RTL)
  - pagination footer (cursor-based "Load more" + count)
- **Event drawer** (end side, 440 px):
  - header: navy `scroll-text` tile, action (LTR), "{id} · {time}"
  - facts: Actor, Object, IP, Device (user agent summarised "Chrome 131 · Windows")
  - **Before → after:** a two-column mono diff, removed on danger-soft and added on success-soft. For large JSON, a collapsible tree with changed keys highlighted.
  - **Hash** box: `prev` and `hash` (green), full and copyable, plus seq and trace id
  - an "Open object" link when the user may see it
- **Tenant Admin variation:** the subtitle adds "Showing configuration and security events", the filter presets limit to those families, and the chain card is visible (status only, no anchors).

### 7.2 Evidence packs: route `/evidence`
**Mockup:** `mockup/app/evidence.html`. **Nav:** Compliance › Evidence packs (`package-check`; policy_admin, compliance, auditor).
- **Header:** title, sub "Audit-ready bundles: versions, approvals, attestations, exceptions and mappings in one signed package".
- **Grid** `1fr | 400px`.
- **Build card** (gold `package-plus`): "Build an evidence pack", "Choose scope, period and contents".
  - **Scope:** option cards (3 columns): **Selected documents** (`files`) · **Framework / control set** (`landmark`) · **Campaign** (`megaphone`). Extended beyond the mockup with **Department** and **Person** (ATT-10) under a "More" toggle.
  - Scope-specific field:
    - documents: a tag input of IDs/titles ("Type an ID or title…"), with chips like `POL-IT-0012 ×` (LTR)
    - framework: select (active frameworks) + optional domain/controls multi-select
    - campaign: select
    - department / person: pickers
  - **From / To** dates (default YTD)
  - **Contents** (2-column checkbox cards with icons): Versions & change summaries (`git-branch`) · Approval records (with hashes) (`stamp`) · Attestation statistics & records (`badge-check`) · Exceptions in period (`file-warning`) · Control mappings (`grid-3x3`) · Audit log extract (`scroll-text`, default off)
  - **Language:** EN / AR / Both (added)
  - info row (surface-2): `file-lock-2` "Output: digitally signed PDF report + ZIP with CSV files and original documents."
  - **sticky footer:** muted "This export is recorded in the audit log." + primary **Generate pack**. While running: a `loader` pulse and "Generating…", with the button disabled.
  - **Presets** (added): a small menu "Start from preset" (Framework readiness, Campaign evidence, Document all versions, Control evidence) that prefills scope + contents.
- **Export history card** (navy `history`): "Export history", "Packs are kept for 90 days". A list of rows:
  - status tile (amber `loader` pulsing while running, green `file-archive` when done, red when failed)
  - name, "{by} · {when} · {size}"
  - **PDF** and **ZIP** icon buttons when done; a "Running" amber chip with a **progress %** while running; "Failed — Retry" when failed
- A toast + notification "Evidence pack ready" when complete (also by email via M07, link only).

### 7.3 Elevated access: route `/audit/access` (tab inside Audit log: **Events | Elevated access | Anchors**)
**Mockup:** `mockup/app/elevated-access.html` (tabs **Elevated access** and **Audit anchors**).
- **Table:** Grantee, Scope summary (chips: "Restricted · Finance", "3 documents"), Reason, Window (`start → end`, with "ends in n days"), Status chip, Approver, actions (Approve / Reject for approvers; Revoke for active ones).
- **"Request access" modal:** grantee (self by default; Compliance can request for an external auditor account), scope builder (classification ceiling, departments, documents, frameworks), duration (max from settings), reason (required).
- **Banner** for an auditor with an active grant, shown across the app: violet "Elevated access active until {date} — all actions are logged".

### 7.4 Anchors: tab `/audit/anchors` (Compliance, Auditor)
**Mockup:** `mockup/app/elevated-access.html`, tab *Audit anchors*. A table of daily anchors: Date, Head seq, Head hash (short, copy), Object lock until, and a **Download anchor** (JSON) button. A callout explains how to verify with `epms-verify`.

### 7.5 Personal evidence (component used by M12 `acknowledgments.html`)
`<DownloadMyEvidence />`: a secondary button "Download my evidence" → a modal with a period (default all time) and format (PDF / CSV). A toast when ready. The file lists my acknowledgments: document, version, language, timestamp, statement text, quiz score and method (online/offline).

**States:** explorer skeleton rows; empty ("No events match these filters"); chain card loading shimmer; pack history empty ("No packs yet — build your first above"); a failed pack shows the error reason (e.g. "Section 'attestations' timed out") with Retry. Everything has forbidden states.
**EN/AR:** action keys stay LTR mono, with an optional human label column in the UI language ("Document published / نُشرت الوثيقة") from an i18n map. IPs, hashes and IDs are LTR-isolated. The drawer opens on the inline-end side (left in RTL). PDF packs in AR use Almarai/Noto Naskh with correct shaping and RTL tables.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M18-US-01 | As a **compliance officer**, I want to search and filter the full audit log and see before/after for each event so that I can reconstruct what happened. | AUD-01, AUD-03 |
| M18-US-02 | As a **compliance officer**, I want to export audit search results to CSV and PDF so that I can hand them to auditors. | AUD-03 |
| M18-US-03 | As an **auditor**, I want proof that the log hasn't been altered (verification + external anchors) so that I can rely on it. | AUD-02, NFR-AUD-01 |
| M18-US-04 | As a **tenant administrator**, I want to see configuration, security and operator-access events so that I can monitor admin changes and vendor access. | §10, TEN-09 |
| M18-US-05 | As an **auditor**, I want read-only access to scoped content and logs, with everything I do recorded, so that the audit is trustworthy. | AUD-04 |
| M18-US-06 | As a **compliance officer**, I want to grant an auditor time-boxed elevated access that expires automatically so that access is never left open. | IAM-06 |
| M18-US-07 | As a **compliance officer**, I want to generate a signed evidence pack for a framework, documents or campaign over a period so that I can answer an audit request in minutes. | AUD-05 |
| M18-US-08 | As a **policy administrator**, I want attestation evidence by document, version, campaign, department or person in PDF and CSV so that I can prove who acknowledged what. | ATT-10 |
| M18-US-09 | As an **external auditor**, I want to verify a pack offline (signature + hashes) so that I don't have to trust the vendor's word. | AUD-05, NFR-SEC-01 |
| M18-US-10 | As an **employee**, I want to download my own acknowledgment evidence so that I have proof of my compliance. | PRT-07 |
| M18-US-11 | As the **platform**, I need audit data retained 7+ years and still searchable so that we meet retention obligations. | AUD-02, BR-16 |

## 9. Acceptance criteria

**M18-US-01: explorer**
- **Given** Compliance, **when** I filter Action = `document.published`, a date range and an actor, **then** only matching events show, sorted newest first, with cursor paging. Total counts are shown approximately ("~2.3k").
- **When** I open an event, **then** the drawer shows before/after, IP, device, prev hash and hash, and the hash equals `SHA-256(prev_hash ‖ canonical row)` (a test recomputes it).
- **And** opening the explorer and each drawer view is itself audited (`audit.viewed` / `audit.event_viewed`), but these **audit-reads are not shown** in the default view (filter "Include audit-access events" off).
- **Performance:** the search over 10M events returns the first page < 1 s p95 (partition pruning on `at`, indexes on `(tenant_id, at desc)`, `(tenant_id, action, at)`, `(tenant_id, actor_id, at)`, `(tenant_id, object_type, object_id)`).

**M18-US-02: export**
- **When** I export 120k rows as CSV, **then** the job runs async, the CSV has a UTF-8 BOM, the columns are time (ISO, tenant TZ + UTC), actor, action, object type, object id, object label, IP, user agent, seq, hash, and the export is logged (`export.audit_csv`).
- **When** I export a PDF over 5k rows, **then** the response is `422 too_many_rows_for_pdf` with a suggestion to use CSV.

**M18-US-03: integrity**
- **Given** an intact chain, **then** the status card is green with the count and last verified time, and **Verify now** completes, updating `last_verified_at`.
- **Given** a superuser alters one audit row, **when** the incremental verify runs, **then** the status turns red "Chain broken at #{seq}", `Aud.ChainBroken` alerts Compliance and the platform operator (M07/M19), and the UI offers no "clear" action.
- **Given** the daily anchor job, **then** an anchor object exists in the WORM bucket with Object Lock retention ≥ 7 years, and attempting to delete or overwrite it fails (integration test against the S3 test store with object lock).
- **And** each anchor contains `prevAnchorHash`, so anchors form their own chain.

**M18-US-04: Tenant Admin scope**
- **Given** I'm the Tenant Admin, **then** the explorer lists only `config.*`, `role.*`, `user.*`, `sso.*`, `integration.*`, `operator.*` and `security.*` events, and an API request with `action=document.read_restricted` returns no rows (scope enforced server-side, SDC-05).
- **Given** an operator accessed the tenant under a TEN-09 grant, **then** the events show with an "Operator" chip and are filterable.

**M18-US-05: auditor read-only**
- **Given** I hold only the Auditor template's read-only permissions, **then** I can view documents, records, dashboards, the audit log and the evidence pages. Every mutate endpoint returns `403`, and every read I make writes an audit event with `actor_role = auditor` (a test samples 10 endpoints).

**M18-US-06: elevated access**
- **Given** Compliance requests 14 days of read access to Restricted Finance documents for the external auditor, **when** the Tenant Admin approves, **then** the auditor can open those documents (Restricted, Finance only), a violet banner shows the expiry, and at the end time the access is gone within 5 minutes (job) and enforced immediately via the TTL cache.
- **Negative:**
  - the requester approving their own request returns `403 sod_violation`
  - a duration over the maximum returns `400`
  - access outside the scope (Restricted HR documents) is still `403`

**M18-US-07: evidence pack**
- **Given** scope = Framework CSCF, period 2026-01-01 → 2026-12-03, contents = versions, approvals, attestations, exceptions and mappings, **when** I click **Generate pack**, **then**:
  - the history shows "CSCF · 2026-01-01 → 2026-12-03 — Running" with progress
  - on completion it shows the size and PDF/ZIP buttons
  - the requester gets the "Evidence pack ready" notification
  - audit `export.evidence_pack` records the scope, period, contents and manifest hash
- **And** the PDF has a cover, TOC, one section per content and a valid PAdES signature (validated with a PDF signature validator in the test).
- **And** the ZIP contains `manifest.json`, `manifest.sig`, the CSVs and the original documents, and every file hash matches the manifest.
- **Given** a section provider fails, **then** the pack status is `failed` with the reason and Retry. Partial files are never offered.
- **Given** 91 days have passed, **then** the files are deleted, the history row shows "Expired", and the hashes stay.
- **Negative:** a user without `evidence.export` (e.g. holding only the Line Manager or Employee template) calling `POST /evidence/packs` gets `403`. A user with it (e.g. via the Auditor template) can generate.

**M18-US-08: attestation evidence**
- **Given** the preset "Campaign evidence" for "Annual Code of Conduct 2026", **then** the pack includes per-user records (user, document, version, language, time, IP, statement, quiz score, method) and summary statistics by department, as CSV and PDF.

**M18-US-09: offline verification**
- **Given** a downloaded pack, **when** I run `epms-verify pack.zip`, **then** it reports signature valid, N files OK and anchor reference present.
- **When** I change one byte in a CSV, **then** it reports which file failed.

**M18-US-10: personal evidence**
- **Given** Sara has 12 acknowledgments, **when** she clicks "Download my evidence" on My Acknowledgments, **then** she gets a PDF + CSV containing only her records.
- **And** calling the endpoint with another user's id is impossible (no such parameter; always `me`).

**M18-US-11: retention**
- **Given** partitions older than 13 months, **then** they're moved to cold storage and still returned by the explorer, with a "cold — slower" hint.
- **Given** a retention of 7 years, **then** no partition younger than 7 years (or under legal hold) is ever dropped (a test fakes the clock).

**Cross-cutting:** in RTL the drawer opens from the left and diff columns keep LTR JSON. Dark mode diff colours meet AA. At 375 px the explorer shows Time/Actor/Action only, and the drawer is full screen.

## 10. Expected result (demo script)
1. As **Lina (Compliance)** → **Audit log**: the green "Hash chain intact · 90,412 events", the volume bars and "Streaming to SIEM" (if M20 is configured).
2. Filter Action = `document.published` → open an event → the drawer shows `status: "approved" → "published"`, IP, device and the prev/hash pair.
3. In psql as superuser, modify one audit row. Click **Verify now**: the card turns red "Chain broken at #…", and an alert email arrives in Mailpit. (Restore the DB snapshot afterwards.)
4. Show `/audit/anchors`: today's anchor. Try deleting it from the S3 console: denied (Object Lock).
5. **Evidence packs** → Framework CSCF, YTD, all contents → **Generate pack**. Watch the progress, then download the PDF (signed, branded, EN) and the ZIP. Run `epms-verify` on the ZIP → OK.
6. As **Tenant Admin** → Audit log shows only config, security and operator events.
7. Elevated access: Compliance requests 2 days for the external auditor → Tenant Admin approves → the auditor sees the banner and the Restricted Finance doc. Advance the dev clock 2 days: access is gone.
8. As **Sara** → My Acknowledgments → **Download my evidence** → PDF with her records.

## 11. Seed data
- The kernel audit seed: 30 days of events (~2,400–3,300/day, weekday pattern as in the mockup `vol()`), covering the action families in `mockup/data/mock.js` `auditActions`. It includes `document.read_restricted`, `config.*`, `role.*`, `export.*` and one `operator.access` session (TEN-09) with a valid chain.
- `chain_status` ok. One anchor per day for 30 days in the dev WORM bucket.
- Export history from the mockup: "CSCF · Governance · 2026 YTD" (Lina, 18.4 MB), "Annual Code of Conduct 2026" (Omar, 6.1 MB), "POL-IT-0012 · all versions" (Reem, 2.8 MB), all `done` with real generated files.
- A dev evidence-signing key in OpenBao (Compose), and a sample offline verification in `docs/`.
- One expired elevated-access grant in history and one pending request.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Visibility rule per role; action-family classification; manifest building and hashing; anchor chaining; elevated-access window logic; partition naming and retention math |
| Integration | Incremental and full verification incl. tamper detection; anchor to an S3 test store with object lock (SeaweedFS/Ceph RGW in Compose) — overwrite denied; pack orchestration with provider stubs (success, timeout, failure → no partial files); PAdES signature validation; ZIP hash verification; personal evidence scope; Tenant Admin scope; auditor reads audited; cross-tenant sweep |
| Security | Signed URLs expire; packs not accessible to other users; SoD on elevated access; no case content leaks into the explorer without the grant; ZAP baseline on `/audit/*`, `/evidence/*` |
| E2E | Explorer filter + drawer; Verify now; pack build and download; elevated-access lifecycle with the dev clock; EN/AR, light/dark, 375 px |
| Performance | Explorer first page < 1 s at 10M events; full verify of 10M events < 15 min (streamed, batch hashing); pack for 5k users × 20 documents < 5 min |
| Tooling | `epms-verify` CLI tests: valid pack, tampered file, tampered manifest, wrong key |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI
- [ ] No code path can `UPDATE` or `DELETE` `kernel.audit_event` (DB trigger + an architecture test grep). Cold-tiering copies with a hash check before detaching a partition.
- [ ] `IEvidenceSectionProvider` is implemented by M05, M08, M10, M14, M15 and M17 (or stubbed with a tracked TODO), and documented in `Contracts/README.md`
- [ ] `epms-verify` is published as a release artifact with EN/AR usage docs
- [ ] Screens match `audit.html` and `evidence.html` in the DESIGN.md style, EN/AR × light/dark. The new Elevated access and Anchors tabs are signed off by the product owner.
- [ ] The evidence signing-key rotation procedure is documented in the runbook (old packs stay verifiable with the published public keys)
