# M18 · Audit trail & evidence: senior QA report

| | |
|---|---|
| Module | M18 (`prompts/M18-audit-and-evidence.md`) |
| Build | `main`, backend tests in throwaway SDK containers (Testcontainers Postgres, Valkey, OpenSearch 256 MB heap, Gotenberg) run on an isolated snapshot of `HEAD` + the M18 files (other agents had uncommitted, non-compiling work in the tree), web checks in the `epms-web-1` dev container |
| Environment | macOS, Docker Desktop (~6 GB shared), .NET 10, Node 22 / pnpm |
| Tester | Senior QA (automated + code review). The browser walk-through of §10 is **pending**: another agent owns Chrome (see §2) |
| Verdict | **Pass (automated).** No open Blocker, Critical or Major issue. Everything found during the run was fixed and retested (§4). Browser walk-through, screenshots and the Playwright run are handed to the QA agent. |

## 1. Automated suite

| Suite | Result |
|---|---|
| `Epms.Modules.Aud.Tests` (unit) | **34 / 34 passed** — visibility per `audit.view` scope and the cases grant, 13 action-family cases, config-family prefixes, keyset cursor (round trip, garbage, oversize), LIKE escaping, canonical anchor body + chaining (and the offline tool recomputes the same body), manifest (sorted, hashes, chain head, path sanitising incl. `../../etc/passwd`), elevated windows (max, exact end, pending never live), retention math (cold > 13 months, never dropped < 7 years or under hold, a shorter setting still keeps 7), user-agent summary, invariant pack names under `ar-SA` (Hijri calendar), brand-colour sanitising, **PAdES** sign + validate + one-byte tamper, CMS attributes (content-type, message-digest, ESS signing-certificate-v2, no signing-time), **epms-verify**: valid pack, tampered file (named), tampered manifest, wrong key, unlisted file; WORM store refuses overwrite/early delete |
| `AudTests` (integration, Nour seed) | **13 / 13 passed** (10 in the full class run, the remaining 3 after fixes #2, #5 and a tenant filter in the seed test, rerun) — seed (history, operator session, green chain, 31 chained anchors, grants); explorer filters, newest-first keyset paging, drawer before/after + device + **hash recomputed as SHA-256(prev ‖ canonical row)**, audit reads audited and hidden by default; Tenant Admin scope (no document reads, drawer 404, operator events filterable, no anchors / export); case events hidden; **tamper → red, Aud.ChainBroken + notification, sticky after the row is restored**; anchors (prev hash, lock ≥ 7 y, overwrite/delete refused, signature, idempotent, API); CSV (BOM, header, `'=HYPERLINK`, audited, other user 404), PDF 422 over 5,000, PDF render; elevated access (400 over max / no reason, 403 non-holder, out-of-scope HR grant leaves Finance closed, `403 sod_violation`, approve → document readable + banner, clock past the end → closed at once, job marks expired, event); **evidence pack** (done, valid PAdES-B-B, ZIP manifest + detached signature, every file hash, BOM, epms-verify OK, `export.evidence_pack` with the manifest hash, `evidence.pack_ready`, files only for the requester, 403 for Line Manager / Employee, Policy Admin can't add an audit extract, Auditor template can generate); failing / slow section → `section_failed:` / `section_timeout:` and **no file stored**; personal evidence (only my rows, CSV row count, audited, `userId` ignored); auditor reads audited on 10 endpoints with `actor_role = auditor`, mutations 403; cross-tenant isolation |
| `Epms.Architecture.Tests` | **all passed** (incl. `No_role_name_checks_in_backend_code`) |
| Regression (`LibTests`, `RlsCoverage`, `TenancyAndApi`, `AttTests`; `Epms.Modules.Lib.Tests` 190 / 190, `Notifications.Tests` 97 / 99) | Lib unit tests green with the elevated-access rule. In long combined runs on the shared 6 GB Docker, five `LibTests` that need the OpenSearch index (and once the pack test through Gotenberg) failed with the search/PDF containers under memory pressure; run on their own, `LibTests` 14 / 14, the two Iam upgrade tests and the pack test pass on exactly the committed content (17 / 17), and `LibTests` also pass on pristine `HEAD` (O9). The two `Notifications.Tests` failures are the label test reading `packages/i18n` which the isolated snapshot didn't contain; the four new events have EN/AR labels (`aud.test.ts`) |
| Web Vitest (`src/modules/aud`, `att`, `shell`) | **31 / 31 passed** (hash key, action tones, diff lines, sizes / approximate totals with Latin digits, EN/AR parity of 190+ `aud.*` keys and the 4 new notification labels) |
| `packages/permissions` | **56 / 56 passed** (templates vs `docs/srs-permission-matrix.yaml` with the five new keys) |
| Typecheck / ESLint (`i18next/no-literal-string`, logical CSS) | clean for every M18 file |
| Playwright `e2e/aud.spec.ts` | **written** (explorer filter + drawer, Verify now, Tenant Admin scope + Operator chip, anchors download, forbidden, elevated-access lifecycle with SoD and the banner, pack build → done → PDF/ZIP, presets, personal evidence, axe EN/AR × light/dark on three pages, 375 px). **Run pending** with the browser walk-through. |

## 2. Demo script (prompt §10) — browser walk-through pending

| Step | Covered by |
|---|---|
| 1. Compliance → Audit log: green chain, volume bars, SIEM chip | `Seed_has_history…`, status/volume endpoints; SIEM shows "not connected" until M20 |
| 2. Filter `document.publish` → drawer `approved → published`, IP, device, prev/hash | `Explorer_filters_pages_newest_first_and_the_drawer_proves_the_hash` |
| 3. Superuser edits a row → Verify now → red, alert | `A_tampered_row_turns_the_chain_red_and_stays_red` (notification raised to `audit.verify` holders; e-mail via M07) |
| 4. Anchors; delete refused by Object Lock | `Anchors_chain_and_cannot_be_overwritten_or_deleted` (WORM contract in-process; see O1 for the dev SeaweedFS bucket) |
| 5. Evidence pack CSCF YTD → progress → PDF + ZIP → epms-verify | `Evidence_pack_is_signed_complete_audited_and_private_to_its_requester` |
| 6. Tenant Admin sees config/security/operator only | `Tenant_admin_sees_configuration_security_and_operator_events_only` |
| 7. Elevated access 2 days → approve → banner → clock +2 days → gone | `Elevated_access_lifecycle_sod_window_and_scope` (external auditor account u10; Lina u07 is already on the document's assignment in the seed) |
| 8. Sara → Download my evidence | `Personal_evidence_contains_only_my_records` |

## 3. Non-functional review

| Area | Finding |
|---|---|
| Security (SDC-05) | Visibility is part of the SQL (`AuditSql.Build`), the drawer re-checks in memory and answers 404 out of scope; Tenant Admin never gets document or case events; case events need `audit.cases` (no template has it) |
| Security (SDC-13 / packs) | Scope documents are filtered with `IDocumentVisibility` as the requester; a selected-documents scope naming an invisible document is a 400 "not found"; the job runs **as the requester** (their permissions and scope); attestation rows are restricted to visible document codes; files only to the requester through signed short-lived URLs (SDC-12) |
| Security (exports) | CSV cells through kernel `CellSafety` (formula injection), numbers unquoted; PDF HTML: every interpolated value `WebUtility.HtmlEncode`d, brand colour must be `#RRGGBB`, logo only as a raster data URL; ZIP entry names sanitised (no `..`, no rooted paths) |
| Integrity | Incremental verify resumes from the last verified seq **and hash** (a later change to a verified row's hash is caught); Verify now recomputes the whole chain up to 1M events; breaks are sticky; anchors chain and their table has an immutability trigger; no code path updates or deletes `kernel.audit_event` (trigger unchanged; the only new writer is the seed/import backfill, which appends to the chain) |
| Signing (SDC-17) | ECDSA P-384 per tenant wrapped by the tenant DEK behind `IEvidenceSigner` (KMS/OpenBao seam); PAdES-B-B (ETSI.CAdES.detached, ESS v2, no signing-time); rotation runbook `docs/runbooks/evidence-signing-key.md` |
| Auditor reads (AUD-04) | Kernel middleware records `auditor.read` with the path only (never the query string) after each successful GET of a holder of `audit.reads_logged`; failures are logged, never surfaced |
| Elevated access | Read-only by construction (widens published-side document visibility only); window checked on every read, so access ends at the exact time even before the 5-minute job; SoD requester ≠ approver ≠ grantee (DB check too) |
| Performance | Explorer: indexes `(tenant_id, at desc, seq desc)`, `(tenant_id, action, at)`, `(tenant_id, actor_id, at)`, `(tenant_id, object_type, object_id)`; keyset paging; counts capped at 100k ("~"). 10M-event load and the 15-minute full verify were **not** measured (shared 6 GB Docker; O3) |
| i18n / a11y | EN + AR for every string, action keys, IPs, hashes in LTR isolates, drawer on the inline end, mirrored chevrons, Latin digits; tables with scoped headers, status chips with text |
| Operability | Jobs: verify-incremental (10 min), verify-full (weekly), anchor (00:15 tenant time), expire-exports (daily), expire-elevated (5 min), partition-maintenance (monthly, retention check) |

## 4. Issues found and fixed during QA

| # | Severity | Issue | Fix |
|---|---|---|---|
| 1 | Critical | Live dev API returned 500 on document pages: the M18 module reached the live host before its migration | Migrations applied at once (`aud:0001`, `kernel:0005`), API healthy; rule followed from then on |
| 2 | Major | Audit export job wrote files while the reader was open on the same connection | Rows read first, files stored after |
| 3 | Major | Incremental verify alone did not catch a change to an already-verified row | Verify now runs the full recompute (≤ 1M events inline, else queued) |
| 4 | Major | Role-name literal (`"auditor"`) in the read-audit payload broke the SDC-23 architecture rule | Label derived from the action key; no literal |
| 5 | Major | Pack PDF over Gotenberg timed out with 2,000-row tables | 500 rows per table in the PDF, full data in the CSVs |
| 6 | Minor | Dates formatted with the current culture (Hijri under `ar-SA`) in pack names and keys | Invariant culture everywhere (unit test under `ar-SA`) |
| 7 | Major | Pack and audit export jobs could stay "running" on an unexpected error; with the fail-fast PDF renderer (42a0a8c) a section's 503 was reported as `section_failed` | Jobs end `failed` (`pack_failed` / `export_failed`) on any error; a 503 keeps `pdf_unavailable` |
| 8 | Major | Existing tenants would never receive the new grants | `template-upgrades.json` v3 (templateVersion 3), applied by the seed; on the dev DB the nour Tenant Admin / Compliance / Auditor roles are at version 3 with the new keys (SQL check); the Iam upgrade tests now follow the current template version |
| 9 | Minor | `Field` takes a render prop; literal strings in the drawer and anchors callout | Converted; strings moved to i18n |

## 5. Decisions

D-M18-1 … D-M18-12 in `PROGRESS.md`.

## 6. Open items

| # | Item |
|---|---|
| O1 | Dev SeaweedFS refused the first Object Lock PUT during the seed (InternalError); the S3 WORM store now sends Content-MD5. Anchors on the dev stack start with the daily job; re-check the bucket (object lock + versioning) in the browser walk-through |
| O2 | Browser walk-through, screenshots and `e2e/aud.spec.ts` run (QA agent) |
| O3 | Load: 10M-event explorer p95, 15-minute full verify, 5k users × 20 documents pack — not run on the shared 6 GB Docker (M23) |
| O4 | Physical monthly partitioning / cold tiering of `kernel.audit_event` is an operations step (D-M18-4); retention math and the "cold" hint are in place |
| O5 | OWASP ZAP baseline on `/audit/*`, `/evidence/*` (CI, M23) |
| O6 | `epms-verify` single-file publish as a release artifact in CI (project and docs exist) |
| O7 | Existing tenants get the five new permission keys on a fresh seed or role reset (as M17) |
| O9 | Long combined integration runs on the shared 6 GB Docker starve OpenSearch / Gotenberg (search-index `LibTests`, the pack PDF); classes pass when run on their own — CI with more memory should run the full suite |
| O8 | SIEM chip shows "not connected" until M20 uses `IAuditExportCursor` |

## 7. Post-tag security fixes

After `M18-done`, the security review raised three findings. All are fixed in `e48ad02` (the tag is unchanged), and each has a test:

| # | Severity | Finding | Fix | Test |
|---|---|---|---|---|
| S1 | High | The legacy audit importer was gated on `audit.verify`, resolved legacy e-mails to EPMS users and accepted any time | New break-glass permission `audit.import`, granted by no template (no upgrade entry needed); legacy actor kept as a payload label, actor type `system`, no user id; action and object type prefixed `legacy.` ("legacy" family in the explorer); times later than now refused at dry run and commit; importing user on every row (`imported_by`) and in `audit.legacy_imported`; rows appended after the chain head, so the chain still verifies | `Legacy_audit_import_is_break_glass_labelled_appended_and_never_resolves_people` |
| S2 | Medium | The auditor read log matched case-sensitive path prefixes | Decided after routing from the matched endpoint (GET, `/api/v1` route pattern, `ReadAuditMetadata` marker); explorer first page and drawer record their own events, cursor pages are logged, the banner poll is skipped | `Auditor_reads_are_logged_whatever_the_path_casing_and_on_later_explorer_pages` (`/API/V1/AUDIT/STATUS`, `/Api/V1/Lib/...`, cursor page) |
| S3 | Medium | `epms-verify` accepted duplicate or unsafe entry names | Duplicates (case-insensitive, `./` and backslash normalised), absolute names, `.`/`..` segments and backslashes are refused before anything is trusted | `Epms_verify_rejects_duplicate_and_unsafe_entry_names` (crafted ZIPs) |

Retest on `HEAD` plus the fix: `Epms.Modules.Aud.Tests` 36 / 36, `Epms.Architecture.Tests` 10 / 10, `AudTests` + `ImportPipelineTests` + `IamTests` 35 / 35.

Follow-ups on `e48ad02`, fixed in `e605d39` (each with a test):

| # | Severity | Finding | Fix | Test |
|---|---|---|---|---|
| S4 | Medium | The middleware's "page 1" rule (cursor key present) could differ from the explorer's (cursor decodes) for empty, whitespace or invalid cursors | One rule: the explorer flags the request (`HttpContext.Items`) when it writes its own read event; the middleware logs whenever the flag is absent | `Empty_whitespace_and_invalid_cursors_are_logged_exactly_once` |
| S5 | Medium | `legacy.`-prefixed case events escaped the case-visibility filter | `CaseEvents`: one prefix-aware case rule for the SQL filter (explorer, actions list, exports, pack audit extracts) and the drawer check; the importer refuses case rows unless the importing user holds `audit.cases`. Other Aud visibility filters checked: the Tenant Admin's config-family prefixes don't include `legacy.` (legacy rows stay hidden from that scope); pack audit extracts select only object ids of documents the requester can see, so a legacy row about a restricted document follows the same rule | `Legacy_case_events_stay_hidden_and_need_audit_cases_to_import`, `Case_events_are_recognised_in_live_and_legacy_form` |

Retest on `HEAD` plus the fix: `Epms.Modules.Aud.Tests` 43 / 43, `Epms.Architecture.Tests` 10 / 10, `AudTests` + `VioTests` 27 / 27.

