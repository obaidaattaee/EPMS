# Gap audit — M00 … M16 (before M17)

Date: 2026-12-15 · baseline `b5ffe30` (M16-done)

Why: before continuing with M17, every done module was re-checked against its prompt (§9 acceptance criteria, §13 DoD), the hard rules (SDC-01…24) and the deferred items in `PROGRESS.md` and the QA reports. The code was read, not the QA reports' claims. Each gap below is verified again in the code when it is fixed.

Rules for this list:
- **Close now** = a gap in a done module that needs no later module. All of them are fixed before M17 starts.
- **Deferred** = needs a module that doesn't exist yet (M17–M23) or a person (owner sign-off, usability study). Listed at the end with the module that takes it.
- Status: `open` → `fixed <commit>` (with the test that proves it) or `won't fix` (with the decision recorded in `docs/15-open-decisions.md`).

Severity: **High** = a user-visible feature or security property the module promised doesn't work · **Medium** = partial feature, missing rule (SDC), or missing test of a promised property · **Low** = polish, small spec drift, docs.

## P0 — build and security

| ID | Sev | Gap | Status |
|---|---|---|---|
| G-BUILD-1 | High | Backend build fails: `Microsoft.Bcl.Cryptography` 10.0.2 (transitive) hits CVE-2026-128145 / GHSA-jhxf-6qff-p2jg (.NET DoS) and `TreatWarningsAsErrors` turns NU1903 into an error. CI on `main` is red for every new run. | fixed (uncommitted): 10.0.16 pins in `Directory.Packages.props`; build green with `-warnaserror` |
| G-M16-1 | High | R-M16-2: reporter evidence keeps EXIF (GPS, camera serial) and document metadata (author), which can identify an anonymous reporter. | fixed (uncommitted): `IMetadataScrubber` in the scan job for opted-in owner modules (`vio`); allowlist (JPEG/PNG/WebP, PDF, OOXML, plain text), everything else and failed rewrites refused; team evidence (`vio.team`) kept intact; Office comment/tracked-change authors blanked; zip-bomb limits; unit tests green; integration test written, run pending |
| G-DEV-1 | High | `docker compose up` fails on Apple Silicon: `clamav/clamav:stable` is amd64-only, and `api`/`worker` reference `epms-backend:dev` without a build, so Compose tries to pull it from Docker Hub (CI hid it by running `compose build` first). Fix: `clamav/clamav-debian:stable` (multi-arch) and a shared `build` anchor on migrate/api/worker. | fixed (uncommitted, `compose config` OK) |
| G-DEV-2 | High | In Compose the API and worker sent e-mail to `localhost:1025` (their own container), so no e-mail (invitations included) reached Mailpit. | fixed (uncommitted): `Notifications__SmtpHost: mailpit` in `compose.yaml` |
| G-DEV-3 | High | OpenSearch was a hard dependency: the API didn't start without it, readiness failed, search returned 503, and documents changed while it was down stayed stale after it came back. | fixed (uncommitted): optional search with database fallback, backlog + catch-up job, Degraded readiness; core-only `docker compose up` with profiles |
| G-M10-1 | Medium | Disciplinary webhook secret stored in plain text (`att.disciplinary_setting.webhook_secret`). | fixed (uncommitted): `webhook_secret_enc` (tenant DEK), migration `0003`; integration test written, run pending |

## P1 — High

| ID | Gap | Evidence | Status |
|---|---|---|---|
| G-M01-1 | An invited user can never sign in: invite writes the DB row only (no Keycloak user, no invitation e-mail). D3 is closable now that M07 exists. | `Iam/Application/Users.cs` InviteAsync | fixed (uncommitted): Keycloak account + `execute-actions-email` (password, verify e-mail, TOTP per policy) inside the invite transaction; import option "Send invitations" → `InvitationJob` per new local user; realm SMTP → Mailpit; adapter unit tests + integration test written | |
| G-M01-2 | "Reset MFA" flips a local flag; the Keycloak OTP credential is not removed. | `Users.cs` ResetMfaAsync, `IIdentityAdmin` | fixed (uncommitted): OTP credentials removed, `CONFIGURE_TOTP` required, Keycloak + EPMS sessions ended; SSO users → 422 `mfa_managed_by_idp`; tests written | |
| G-M02-1 | Tenant branding (logo, primary colour, font) is never applied in the shell or on the login page; `/adm/branding/public` has no caller. | `shell/Sidebar.tsx`, `LoginPage.tsx` | fixed (uncommitted): `useTenantBranding` applies colour (light/dark) and fonts as CSS variables; logo in sidebar and sign-in; Branding save refreshes it; unit test. Fonts other than Figtree/Almarai still need their @fontsource packages (G-M02-5, needs network) | |
| G-X-1 | SDC-24 "every data type importable": no importer in Authoring (doc templates), Notifications (templates, preferences), Versions (legacy history), Loc (translations), Workflow (templates, delegations), Pub (scheduled publications), Rev (schedules, legal holds), Vio (categories); missing in Adm (holidays, document types, metadata fields), Cmp (equivalences), Trn (learning aids). | module registrations | fixed 31907c1: 14 importers (`adm.holidays`, `adm.document_types`, `adm.metadata_fields`, `aut.templates`, `ntf.templates`, `ntf.preferences`, `loc.translations`, `wf.templates` (as drafts), `wf.delegations`, `rev.schedules`, `rev.legal_holds`, `vio.categories`, `cmp.equivalences`, `trn.learning_aids`); `ImporterCoverageTests` (13 tests: dry-run errors, commit, unchanged re-run). Legacy version history and scheduled publications: won't fix (docs/15 F1, F2) |
| G-M04-1 | "From a framework template" still hard-disabled though M15 is done (AUT-09). | `NewDocumentPage.tsx`, `Drafts.cs` 409 `option_unavailable` | fixed e4e5743: `start=framework` builds a section per domain and a clause per control, mapped as partial coverage when the author may map (`IFrameworkTemplateSource`, M15); wizard framework + domain pickers (`FrameworkTemplateTests`) |
| G-M03-1 | Word/PDF attachments and bulk-imported documents are not text-indexed although M04 has OpenXML/PdfPig extraction (LIB-05). OCR of scanned PDFs stays with M23 (Tika image). | `Lib/Application/Importer.cs` ExtractText | fixed e4e5743: draft attachments (`aut.attachment.extracted_text`, migration 0005) and bulk-import files go through the OpenXML/PdfPig extractor (`IAttachmentTextExtractor`); `AttachmentTextTests`, `RulesTests.Word_and_pdf_sources_go_through_the_extractor`. The search-hit assertion couldn't be confirmed locally (OpenSearch test container OOM-killed in the shared 6 GB Docker); OCR stays with M23 |

## P2 — Medium

| ID | Gap | Status |
|---|---|---|
| G-M00-1 | No test that every table with `tenant_id` has RLS enabled + forced + a policy (migration lists are hand-written). | fixed e4e5743 (`RlsCoverageTests.Every_table_with_tenant_id_has_forced_rls_and_a_policy`, passes with no exceptions) |
| G-M00-2 | OpenAPI baseline `docs/api/openapi.json` is stale (no lib/iam/adm/… paths) and oasdiff only runs on PRs while work is pushed to `main`. | fixed 7a7adf8, b48153c: baseline regenerated from the running API (371 paths; M18 paths left out until they land); oasdiff breaking check now also runs on pushes, against the baseline committed with the change, plus a changelog report (actionlint clean) |
| G-M00-3 | CI never pushes multi-arch images or packages the Helm chart on `main` (US-14). | fixed b48153c: `publish` job pushes linux/amd64 + linux/arm64 images (backend, web, collab) to GHCR on green pushes to main; `helm-package` packages the chart per run and pushes it to GHCR as OCI (actionlint clean; runs on the first push) |
| G-M01-3 | IAM-02: no `auth.lockout` audit, new-device notice not raised, e-mail OTP and realm SMTP not configured. | fixed ed475cb (lockout audit, new-device notice): realm stores LOGIN/LOGIN_ERROR/lockout events (also pushed with the security policy); `iam.lockout-sync` every 5 min records `auth.lockout` once per Keycloak lockout of the tenant's users; a sign-in from a device label never seen before raises `auth.new_device` (in-app + e-mail) and is audited (`IamSecurityEventTests`, `SecurityEventRuleTests`). Realm SMTP was already set (G-M01-1). E-mail OTP stays open: Keycloak 26 has no built-in e-mail OTP authenticator (needs an extension) |
| G-M01-4 | IdP certificate expiry never recorded or alerted; no SAML test IdP. | open |
| G-M01-5 | Saved calendar preference (Gregorian/Hijri) is not applied by a shared date formatter (also M02-US-08). | fixed 86f542d: `useFmt` (shared formatter, 44 screens) reads the person's calendar preference; full dates show Gregorian, Umm al-Qura Hijri or both, partial chart labels stay Gregorian (`lib/dates.test.ts`) |
| G-M02-5 | Five allow-listed fonts (Inter, Roboto, IBM Plex Sans Arabic, Tajawal, Noto Kufi Arabic) can be chosen but are not bundled, so they fall back to Figtree/Almarai. Add the @fontsource packages, loaded only for tenants that pick them. | open (needs network for `pnpm add`) |
| G-M02-2 | `Wf.TemplateChanged` not consumed → workflow changes missing from config history (ADM-10). | fixed e4e5743: publishing a workflow template records a read-only entry in the Workflow area via `IConfigHistoryRecorder` (`CleanupTests.A_published_workflow_template_appears_in_the_configuration_history`) |
| G-M04-2 | Reviewers on an open M08 task can't add inline comments (409 `version_locked`). | fixed 72e8f3a, 8c1f23f: the assignee of an open M08 task on a version in review reads it and adds threads/replies (no edits); resolves only threads they started; a delegator keeps read access only (`WfTests.Reviewers_with_an_open_task_comment_inline_on_the_locked_version`) |
| G-M04-3 | Tables: no resize, no add/remove row/column, no header row. | fixed 47f9fa1: table menu (rows/columns above/below, delete, header row on/off, delete table) when the caret is in a table; column resizing on (`schema.test.ts` tables) |
| G-M04-4 | Clauses can't be dragged (only Move up/down). | fixed 47f9fa1: a clause number is its drag handle; drop before/after another clause, also across sections; stable key moves with it (`authoring.test.ts` drag and drop) |
| G-M05-1 | `Lib.DocumentDeleted` not consumed → orphan version/authoring/translation rows after a draft delete. | fixed e4e5743: Versions, Authoring and Loc handle `Lib.DocumentDeleted` (`CleanupTests.Deleting_a_draft_removes_its_versions_content_and_translations`) |
| G-M05-2 | Per-clause "Changed by {editor} · {time}" chip missing. | fixed b111ec5: each save stamps the clauses whose content changed (`aut.clause.changed_by/changed_at`, migration 0006; unchanged clauses keep their stamp, a new version starts clean); the editor view returns `clauseChanges` and draws "Changed by {editor} · {time}" under each changed clause (`AutTests.Each_changed_clause_records_who_changed_it_and_when`, `authoring.test.ts` change chips) |
| G-M06-1 | No UI to add a translation language (wizard / edit details). | fixed e4e5743: Edit details toggles the second language (PATCH languages); editor view returns languages (`DocumentLanguagesTests`, `authoring.test.ts`) |
| G-M06-2 | Translation grid is a plain textarea → inline marks (bold, links, footnotes) lost in translations. | fixed c534e35: the grid cell is a one-paragraph rich editor on the policy editor's inline model (`@epms/editor` `inlineExtensions`: bold, italic, underline, superscript, links, footnotes); `PUT …/clauses/{key}` takes inline `content`, sanitised server-side (unknown nodes refused, unsafe links unlinked); the grid returns each cell's inline JSON and the master shows its marks (`InlineContentTests`, `LocTests.A_rich_translation_keeps_bold_links_and_footnotes`, `inline.test.ts`, `RichCell.test.tsx`) |
| G-M07-1 | 13-month delivery retention not enforced (no purge job). | fixed e4e5743: daily `ntf.delivery-retention` job (`CleanupTests.Deliveries_older_than_13_months_are_purged_except_queued_ones`) |
| G-M07-2 | SPF/DKIM verification is a configured-domain stand-in (no DNS lookup). | open |
| G-M08-1 | (in G-X-1) workflow templates and delegations importers. | fixed 31907c1 (`Workflow_templates_import_as_drafts_and_never_publish`, `Delegations_import_with_the_screen_rules`) |
| G-M08-2 | Designer can't set "chain" escalation or "reassign on escalation" (backend supports both). | fixed e4e5743: escalation target "named chain" (up to 5 levels) and "move the task" checkbox (`wf.test.ts` escalation editing) |
| G-M08-3 | R-M08-1 / R-M11-1: decision bursts p95 1.9 s / 11.3 s on the serialized per-tenant audit chain. | open: no clear fix outside the per-tenant audit hash chain (Kernel Audit, owned by M18 now); revisit with M18/M23 sizing |
| G-M09-2 | External-portal branding override (logo/accent) missing. | fixed b9d2999: optional portal logo and contrast-checked accent colour (`adm.branding.external_*`, migration 0002), Branding › External portal section, `/adm/branding/public` returns them and the shell applies them for external users (`AdmTests.External_portal_branding_overrides_logo_and_colour_for_external_users`, `branding.test.ts`) |
| G-M09-7 | (QA, round 3) A retirement already committed for a later effective day can't be cancelled once the 10-minute undo window has passed. | fixed 44a87fa: `POST /pub/retirements/{id}/cancel` (pub.publish_retire, reason required, audited `pub.retirement.cancelled`, `Pub.RetireUndone` so M13 reopens a review that chose retire; the effective-day job then leaves the document in force); "Cancel retirement" next to the "Retires on …" chip (`PubTests.A_scheduled_retirement_can_be_cancelled_after_the_undo_window`) |
| G-M11-1 | LMS "required before acknowledgment" stored but not enforced by the attestation gate. | fixed e4e5743: `ITrainingGate` (M11) — panel lists `training`, acknowledge refused with 422 `training_not_completed` (`TrainingGateTests`) |
| G-M11-2 | Quiz builder: questions can't be reordered. | fixed e4e5743: move up/down per question (`trn.test.ts` question order) |
| G-M12-1 | Document page "Request an exception" quick action does nothing; quick actions ignore feature flags. | fixed e4e5743: quick actions open `section=exceptions&modal=add` / `section=reports&modal=report` and need the plan flag (`prt.test.ts` quick actions) |
| G-M12-4 | No cached task feed / count (§5); every badge refresh re-runs the fan-out (root cause of R-M12-1). | fixed fbed5f2: My Tasks feed and count cached in Valkey per user/language/permissions for 60 s; any successful API change in the tenant moves the cache generation (before the response leaves); partial feeds never cached; Valkey down → direct (`TaskCacheTests`, `PrtTests.The_feed_is_cached_and_any_change_in_the_tenant_refreshes_it`) |
| G-M13-1 | "Remind owners" has no row selection, reminds non-overdue rows, cuts at 200, no confirm above 50. | fixed 2c9cab0: row checkboxes; with no selection only overdue rows are reminded; batches of 200 instead of a cut; confirm above 50 owners (`rev.test.ts` Remind owners plan) |
| G-M14-1 | Exception supporting attachments: table exists, no API/UI. | fixed be9b5ca: `POST/DELETE /exceptions/{id}/attachments`, download at `GET /exceptions/{key}/attachments/{fileId}` (same visibility as the detail page), own clean `exc` uploads only, editable while draft/pending, audited; "Supporting evidence" section on the detail page (`ExcTests.Supporting_evidence_is_attached_by_the_requester_and_read_by_people_who_see_the_exception`) |
| G-M14-2 | Exceptions register: no pagination; Department/Document/Risk filters missing in UI. | fixed be9b5ca: "Load more" paging (50 per page) and Risk / Department / Document filters kept in the URL (`exc.test.ts` register filters) |
| G-M15-1 | Controls not in global search (prompt §4); deferral to M19 has no owner in the M19 prompt. | fixed 4591942: matching controls (code or title, `/controls/search`) on the search results page and in ⌘K for people who can open control pages (`cmp.test.ts` controls in global search) |
| G-M16-2 | Vio validation errors are English sentences shown raw (also on the Arabic public page). | fixed e4e5743: field errors are codes, translated on the internal and public form (`VioTests.Report_validation_and_permission`) |

## P3 — Low

| ID | Gap | Status |
|---|---|---|
| G-M00-4 | Licence gate misses BUSL and NuGet; image scan only covers the backend image. | fixed 80d6322: npm gate also fails on BUSL-1.1 / Elastic-2.0; Trivy licence scan of the backend image covers NuGet and OS packages; web and collab images scanned like the backend (actionlint: no new findings; runs in CI) |
| G-M00-5 | No alert rule for parked jobs / outbox lag. | fixed 803df0b: `deploy/prometheus/epms-alerts.yaml` (parked jobs, job backlog, outbox p95 lag, unreadable job storage) and the same rules as an optional Helm PrometheusRule (`monitoring.prometheusRule.enabled`; `helm template` renders) (`ArchitectureTests.Alert_rules_cover_parked_jobs_and_outbox_lag`) |
| G-M00-6 | Cross-tenant sweep uses real tenant-A ids only for `/sample`. | open |
| G-M01-6 | Users: no CSV export / saved views / KPI sparkline; no `tenant create` CLI. | open |
| G-M02-3 | Unit head leaver: admins not notified. | fixed 6d3d372: `org.head_vacant` notice (in-app + e-mail) to config.org holders when a head leaves (`WfTests.A_leavers_open_tasks_move_to_the_fallback` checks the notice) |
| G-M02-4 | Locations / job titles / taxonomy importers lack commit + idempotent re-run tests. | fixed e1d8829: commit, row errors and an all-unchanged re-run for `adm.locations`, `adm.job_titles` and `adm.taxonomy` (`ImporterCoverageTests.Locations_and_job_titles_import_and_rerun_unchanged`, `Categories_and_tags_import_and_rerun_unchanged`) |
| G-M04-6 | Callout kind picker (note/warning). | fixed b111ec5: callout menu (information / note / warning); inside a callout it changes the kind (`authoring.test.ts` callout kinds) |
| G-M04-7 | `<bdi>` isolation of numbers/codes inside Arabic text. | fixed 493e10f: the shared clause renderer (reader, diffs, acknowledgment) isolates numbers and Latin codes inside Arabic clauses in `<bdi>` (`ClauseRenderer.test.tsx`); the editor keeps `dir="auto"` per block |
| G-M04-8 | Details tab shows Audience as "Set when publishing" though M09 exists. | fixed b111ec5: Details shows the audience of the version in force from M09 ("Audience of v3.0: 1,250"), "Set when publishing" before the first publication (`authoring.test.ts` details audience) |
| G-M04-9 | Editor slot registry has no `toolbar` area (for M22). | fixed b111ec5: editor slot area `toolbar` rendered at the end of the formatting toolbar with the live editor (`PolicyEditor.test.tsx`) |
| G-M04-10 | Master-language value hard-coded in the Details tab. | fixed 72e8f3a: master language label from the locale (`lib.lang.*`), no hard-coded names |
| G-M04-11 | 12 MB .docx preview timing and screen-reader smoke never run. | open |
| G-M05-3 | Hash mismatch is logged/audited but not alerted. | fixed 6d3d372: the nightly mismatch also raises `version.hash_mismatch` to audit.verify holders, deduplicated per version and hash (`VerTests.The_nightly_check_reports_content_that_drifted_behind_the_guards`) |
| G-M06-3 | Approval task: no "Arabic translation: out of date (n)" header. | fixed c534e35: approval context chip "Arabic translation: out of date (n)" for each translation with flagged clauses (`loc.test.ts` approval translation context) |
| G-M06-4 | `Pub.VersionPublished`, `Lib.DocumentMetadataChanged` not consumed by Loc (decide or add). | won't fix (docs/15 F4) |
| G-M07-3 | Arabic e-mail dates pre-formatted by callers. | open |
| G-M07-4 | Notification bell polls every 60 s instead of SSE. | open |
| G-M07-5 | E-mail provider is global, not per region. | won't fix (docs/15 F5) |
| G-M08-4 | `Adm.OrgMembershipChanged` (movers, BR-18) not consumed by Workflow. | won't fix (docs/15 F6) |
| G-M08-5 | `wf.spec` lacks SoD-lock and Delegate-modal tests. | open |
| G-M08-6 | Admin can't manage another user's delegations in the UI. | fixed 238d591: Users › user drawer gets a section slot; Workflow registers that person's delegations for config.org holders (list, add for them, remove) (`iam/slots.test.tsx`; the API already allowed it) |
| G-M08-7 | Approval summary lacks "N people to re-attest". | fixed 44a87fa: approval context "N people to re-attest (major change)" from the audience in force (`pub.test.ts` re-attest count) |
| G-M08-8 | Free-form designer replaced by structured lanes (D-M08-1) — owner decision. | open |
| G-M09-3 | Arabic scheduled chip repeats "الإصدار". | fixed 44a87fa: the chip passes the bare version number, so Arabic reads "الإصدار 1.4" like the header (`pub.test.ts` scheduled chip label) |
| G-M09-4 | Publish done screen shows schedule in browser time zone. | fixed 44a87fa: done screen formats the schedule in the tenant time zone (`pub.test.ts` done screen schedule time) |
| G-M09-5 | `Adm.OrgUnitChanged`, `Wf.InstanceApproved` not consumed by Pub. | fixed 44a87fa: `Adm.OrgUnitChanged` (moved, (de)activated, restored, deleted) re-evaluates the people of the unit's subtree in dynamic audiences (`PubTests.Moving_a_unit_under_a_targeted_unit_moves_its_people_into_dynamic_audiences`); `Wf.InstanceApproved` not needed (docs/15 F7) |
| G-M09-6 | Done screen: notification progress + "Track attestation" target. | open |
| G-M10-2 | AcknowledgePanel missing from `/dev/design-kit`. | open |
| G-M10-3 | `Att/README.md` documents a removed endpoint. | fixed 318604f: removed dev quiz-pass endpoint dropped from the README |
| G-M11-3 | Long quiz question cut off on a phone. | fixed 8276e40: question texts are growing, wrapping text areas in the builder (UI only; tsc + existing trn tests) |
| G-M11-4 | "Generate with AI" shown disabled instead of hidden when the flag is off. | fixed 8276e40: hidden when `ai.assistant` is off (UI only) |
| G-M12-2 | Document page ignores `?tab=`. | fixed 6b86d84: `?tab=` validated (`documentSearch`) and kept in the URL (`lib.test.tsx` document page URL state) |
| G-M12-3 | Content language not kept in `?lang=`. | fixed 6b86d84: `?lang=` drives the requested content language (same test) |
| G-M12-5 | Phone sticky Acknowledge bar / sheet missing. | open |
| G-M12-6 | "Mapped to frameworks" card lacks colour dot and control count. | open |
| G-M12-7 | Library export; Arabic dates in Recent updates. | fixed 6b86d84: Library "Export CSV" (rpt.view all or doc.view_drafts) of the filtered list, UTF-8 BOM, formula-injection guard (`lib.test.tsx` library export); Arabic dates already use the shared formatter (86f542d) |
| G-M13-3 | R-M13-1: first sweep after bulk load uses one transaction per document. | open |
| G-M13-4 | Hijri date in heatmap tooltips. | fixed 86f542d: heatmap tooltips use the shared formatter, so they carry the Hijri date for hijri/both (`lib/dates.test.ts`) |
| G-M13-5 | Documents list: amber next-review marker, attestation column hard-coded "—". | fixed 6b86d84: amber marker for reviews due within 30 days; attestation column from `GET /reports/dashboard/document-rates` in the caller's dashboard scope (`RptTests.Documents_list_gets_attestation_completion_per_document`, `lib.test.tsx` markers) |
| G-M14-3 | Exception detail: "Request information", draft save/edit in UI. | open |
| G-M14-4 | Exception settings/routing not in config history (ADM-10). | fixed fac7ebe: settings and routing writes record read-only versions in a new "Exceptions" area (migration 0003, config.documents sees it) (`ExcTests.Exception_settings_and_routing_changes_show_in_the_configuration_history`) |
| G-M15-2 | Equivalences importer (part of G-X-1). | fixed 31907c1 (`Equivalences_import_as_unordered_pairs_and_recompute_coverage`) |
| G-M15-3 | 5,000-document coverage performance check not run. | open |
| G-M16-3 | Vio categories importer (part of G-X-1). | fixed 31907c1 (`Speak_up_categories_import_by_english_name`) |
| G-M16-4 | No investigator `ITaskSource` ("new cases to triage"). | fixed aafd3d3: `CaseTaskSource` (type `case`): new cases to triage and open cases the user investigates, read under the case-team RLS, no case text; My Tasks "Cases" tab (`VioTests.New_cases_appear_in_the_investigators_my_tasks`) |
| G-E2E-1 | att/trn/prt/rev/exc specs need a fresh seed; make each spec create its own data. | open |
| G-DOC-1 | Root `README.md` still says "no backend and no database" and only explains the mockup; it has no dev-stack instructions. | fixed (uncommitted): README rewritten (layout, development, single-host production) |
| G-PROC-1 | `qa/<module>/plan.md` missing for M02–M16 (master goal step A). Write as-built plans. | open |

## Deferred (not closable before the module that owns it)

| Item | Owner |
|---|---|
| Approval / exception / violation / coverage dashboards and tiles; `IReviewQuery`, `IRetentionQuery`, `IViolationStats`, `ICoverageQuery` consumers | M17 |
| Evidence packs, hash-drift into evidence | M18 |
| Per-tenant password and lockout policy (M01 D2), tenant onboarding | M19 |
| Teams/Slack/push, one-tap decisions, SCIM/HR sync, LTI 1.3, SharePoint/Drive import, ITSM push, webhooks | M20 / M21 |
| AI drafting, translation, "What changed", question generation, assistant entries | M22 |
| OCR (Tika image), ZAP in CI, WAF log exclusion, collab scale-out, dedicated E2E tenant, offline Compose run, Helm on kind, web JS budget, server sizing (R-M10-1, R-M12-1 pool) | M23 |
| Suggestion mode (licence decision D-2), owner sign-offs, human usability study | people |
