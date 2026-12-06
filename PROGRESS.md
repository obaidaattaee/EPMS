# EPMS build progress
Current: M06 · step B (screens) — backend committed in fff85de (601/601 green). Next: translate page, reader toggle/banners, editor chip, then step C (E2E, demo, QA, tag).
Updated: 2026-12-07

## Environment
- Prerequisites: ✅ except free disk (26 GB on C:, 60 GB recommended) — see qa/env-check.txt
- Docker resources: 9 GB RAM, 4 CPUs (WSL2 backend)
- Toolchain smoke tests passed: docker hello-world, dotnet console build, pnpm + Vite build, Playwright test
- Notes: Docker Compose ships as v5; check-prereqs.ps1 now accepts v2+

## Modules
| Module | Status | Tag | QA report | Open issues |
|---|---|---|---|---|
| M00 Kernel & shell | done | M00-done | qa/M00/qa-report.md | L1–L4 env limits, O-1, O-2 (minor) |
| M01 Identity & access | done | M01-done | qa/M01/qa-report.md | D1 (Publish/Approvals demo → M08/M09), D2 realm-wide password policy, D3 invite e-mail → M07 |
| M02 Organization & configuration | done | M02-done | qa/M02/qa-report.md | O1 working-day table owner sign-off, O2 E2E shares the demo tenant (minor) |
| M03 Library & search | done | M03-done | qa/M03/qa-report.md | O1 OCR/Office extraction deferred (disk), O2 k6 uses clause texts not attachment pages, O4 E2E shares the demo tenant (minor) |
| M04 Authoring & templates | done | M04-done | qa/M04/qa-report.md | O1 mention bell → M07, O2 clause drag → Move up/down, O3 suggestions (D-2), O5 OCR (disk), O6 screen-reader smoke, O7 Linux visual baselines from first CI run, O9 collab single replica |
| M05 Version control | done | M05-done | qa/M05/qa-report.md | O1 publish from the UI → M08/M09, O2 AI "What changed" → M22, O4 E2E shares the demo tenant (minor) |
| M06 Bilingual content | todo | | | |
| M07 Notifications | todo | | | |
| M08 Workflow & approval | todo | | | |
| M09 Publishing & distribution | todo | | | |
| M10 Attestation & campaigns | todo | | | |
| M11 Training & quizzes | todo | | | |
| M12 Employee portal | todo | | | |
| M13 Review & lifecycle | todo | | | |
| M14 Exceptions & waivers | todo | | | |
| M15 Frameworks & mapping | todo | | | |
| M16 Violation reporting | todo | | | |
| M17 Reporting & dashboards | todo | | | |
| M18 Audit & evidence | todo | | | |
| M19 Operator console & subscriptions | todo | | | |
| M20 Integrations & public API | todo | | | |
| M21 Mobile apps | todo | | | |
| M22 AI assistant | todo | | | |
| M23 Hardening & go-live | todo | | | |

## Decisions made during build
- Nav visibility uses permission rules (`perm` + optional allowed scopes, `anyOf`, `allOf`) over the M01 seed keys. Checked against the mockup's role-based NAV for all 10 templates: no differences.
- Base key `self.service` (held by every template) gates My Tasks, Profile and Notifications.

- Migrations are SQL-first (embedded `*.sql` per module, tracked in `epms_meta.schema_migrations`) rather than EF migrations: RLS policies, grants and triggers are plain SQL anyway.
- Uploads go through a signed API proxy URL (`/kernel/files/{id}/content?exp&sig`) instead of a direct S3 presigned PUT, so the bucket never needs to be reachable from browsers.
- XLSX/CSV import and export use ClosedXML (MIT).
- Accessibility over exact tokens: amber chip text is #7A5A2E (DESIGN.md #946F3F gives 4.1:1 on #FFF8E0, below AA). Avatar colours and risk-matrix text were picked for ≥ 4.5:1.
- Front-end libraries beyond doc 12 §5: @tanstack/react-router (routing), @fontsource/* (self-hosted fonts), clsx.

- Readiness probes run in parallel (2 s timeout) and are cached 5 s; Keycloak is skipped only when Development + DevAuth.
- One image flag `VITE_DEV_ROUTES` (build arg) turns on dev pages and the dev identity switcher; on in Compose/CI, off in release images.
- Kernel metrics on the `Epms` meter: `epms.outbox.lag`, `epms.jobs.enqueued`, `epms.jobs.failed`; HTTP metrics tagged `tenant.id` + `module`.
- Backend tests run from `backend/` (its global.json selects Microsoft.Testing.Platform).

- Role templates are not stored in the database: they are read from `packages/permissions/role-templates.json` and copied into each tenant as ordinary roles (with `template_key`/`template_version`) so they can be edited and reset.
- Template choices for JIT users, external invitees and the baseline role are data (`defaults` in role-templates.json); C# never names a role (SDC-23). Employment type is an enum (`EmploymentKind`).
- Users endpoints accept `config.org` or `users.manage`; security/IdP endpoints accept `config.org` or `security.manage`. Assigning a role needs `roles.manage` or already covering its permissions (privilege-escalation guard).
- Non-demo tenants (test-b, new ones) are seeded with the ten dev identities so dev headers keep working; "nour" gets the 121-person demo organization.
- `iam.user.manager_id` and `iam.role.cloned_from` are DEFERRABLE INITIALLY DEFERRED so bulk inserts don't depend on row order.
- BFF: a hand-written OIDC code + PKCE client (Microsoft.IdentityModel.JsonWebTokens validates the id_token) rather than the ASP.NET OIDC handler, because the redirect URI and session are per tenant subdomain and the session lives in Valkey. Kernel extension points `IIdentitySource` (cookie → claim before tenant resolution) and `IRequestGuard` (IP allow-list, CSRF after sign-in).
- Dev Keycloak realm (`deploy/keycloak/realms`): the tenant claim `organization` comes from a user attribute (and a hard-coded IdP mapper for brokered users) instead of Keycloak Organizations membership, so the realm imports cleanly. Production maps the same claim from Organizations. "Okta (test)" is a second realm brokered over OIDC; the SAML test IdP is deferred.
- Keycloak runs with `KC_HOSTNAME=http://localhost:8081` + dynamic back channel, so the issuer is the same for browser and API.
- Saving an IP allow-list that excludes the caller's own IP is refused (`422 ip_lockout`).
- Helm refuses to render with `devAuth: true`, and CI greps every values file.
- Imports: an `IImportAuthorizer` per importer; per-job options (`PUT /kernel/imports/{id}/options`, scoped `ImportContext`) carry importer settings such as user-import assignment rules (department / job title / employment type → roles, default roles, existing users update|skip).
- Roles granted by import or invite get the narrowest default scope.
- Keycloak admin sync (`epms-admin` service account) runs inside the saving transaction: a Keycloak refusal returns 502 `identity_provider_unavailable` and rolls the change back.
- TOTP enrolment is never a realm default; turning on MFA for local accounts puts CONFIGURE_TOTP only on the tenant's local users without OTP (SSO users keep their IdP's MFA).
- D-M01-4: one realm for all tenants, so password length/history and lockout are realm-wide (last saved policy wins). Revisit at M19.
- IdP group claims reach the BFF via an `idp_groups` user attribute + token mapper; realm user profile uses `unmanagedAttributePolicy: ADMIN_EDIT`.
- `/bff/login?lang=` → Keycloak `ui_locales`; saved language/theme apply once per real sign-in.

- D-M02-1: the demo config history starts at v12/v13 (seeded, named actors), so the demo edit creates v14 and its rollback v15. Every seeded object gets a v1 "Initial configuration" so its first edit can be compared and rolled back.
- D-M02-2: metadata fields fl1–fl5 (incl. "Regulatory reference" and "Risk rating") are seeded from metadata.html, so demo step 4 opens them instead of creating them. Metadata labels are unique (case-insensitive).
- D-M02-3: seeded job titles follow the prompt (Accountant, Engineer, …) and don't have to match the free-text titles on seeded users.
- D-M02-4: approval SLA and other reminder defaults are the reminders.html values; the calendar card opens on next year in December (holidays are planned ahead).
- D-M02-5: Config history and Import center stay in the Organization menu for `config.org` (+ `users.import` for import), exactly as the mockup; Policy Admins import through Authoring › Import (M04) and the API importers they hold.
- D-M02-6: rollback restores v(N−1) as a new version; a rollback's summary names the original change only once.
- D-M03-1: Demo persona "Ahmad (Compliance)" doesn't exist; Omar (u06) plays the non-assigned Compliance Officer. POL-FN-0009 is assigned to the "Finance approvers" group plus Khalid (owner), Reem and Lina (u06 deliberately excluded).
- D-M03-2: Bulk import runs on the kernel import pipeline (importer `lib.documents`, ZIP passed as job option `zipFileId`) instead of separate `lib.import_job` tables and `/lib/import/*` endpoints; it shares dry run, error file (now with a Level column), history and resume. Committing without a dry run returns the kernel's `409 import_invalid_state` (the prompt's `dry_run_required`).
- D-M03-3: Tika/Tesseract aren't installed (disk). Plain-text sources (.txt/.md) are indexed; Word/PDF text extraction and OCR are deferred. The ZIP is malware-scanned as a whole: a rejected ZIP makes every row that references a file a `file_rejected` error.
- D-M03-4: Restricted documents can't be bulk-imported (`restricted_not_importable`) because they need an explicit assignment (BR-11).
- D-M03-5: POL-IT-0012's published v3.1 clauses exclude the v4.0 AI clause (it's part of the in-review proposal); numbering is contiguous (3.1–3.5).
- D-M03-6: Integration tests start a throwaway OpenSearch container, so search, facets and the visibility filter are tested against the real engine; the visibility truth table (90 cases) is replayed against the in-memory evaluator, SQL and OpenSearch.
- D-M03-7: Seeded attachments are stored as real clean files (plain-text bodies under a `.txt` file name; the display name keeps the original, e.g. "Per diem rates 2026.pdf") so the Attachments tab can download them through a visibility-checked `GET /lib/documents/{code}/attachments/{fileId}`.
- D-M03-8: Until M04 ships the editor, "New document" on the Documents screen opens a minimal create dialog (type, titles, category, department, classification) on `POST /lib/documents`. Bulk import lives at `/import` (the nav item); `/documents/import` redirects there.
- D-M03-9: The document page is a frame with a slot registry (`registerDocumentPanel`, documented in apps/web/README.md). M03 renders Content (seed provider), Related and Attachments itself and registers the "Mapped to frameworks" side panel; Summary & FAQ and Versions arrive with M11/M05 as registered tabs.
- D-M04-1: Saad Al-Qarni (u19) plays the co-author "Sami" of the M04 demo.
- D-M04-2: Co-authors live on the draft version (`ver.document_version.co_author_ids`). Edit scope "own" means document owner or a co-author of the draft; viewing an unpublished version needs doc.view_drafts ("all", or "own" as owner) or edit rights, so readers of a published document never see a revision in progress.
- D-M04-3: POL-IT-0012's v4.0 draft is seeded while the document stays Published (keeps the M03 counts). The first "New version" moves it to Under revision and opens that draft; later presses return 409 `draft_exists` with the editor URL in `detail`.
- D-M04-4: Never-published drafts are searchable by content through the Lib extension point `IDraftContentProvider` (draft clauses + text extracted from an uploaded source). Documents under revision stay indexed by their published version only. Search applies the normal visibility filter, so only people who may see the draft find it.
- D-M04-5: Text extraction uses OpenXML (Word) and PdfPig (PDF) in-process instead of Tika; OCR of scanned PDFs stays deferred (Tika/Tesseract not installed, disk). DOCX → PDF previews and branded PDFs use Gotenberg 8 (LibreOffice / Chromium), which is pulled locally and started by the integration fixture.
- D-M04-6: Uploaded sources are content-sniffed (.docx must be a ZIP package, .pdf must start with %PDF) and must be clean before the draft is created.
- D-M04-7: "doc.create" is audited by Authoring next to Lib's "lib.document.created". Autosaves aren't audited one by one: only each user's first edit of a draft (`aut.content.first_edit`).
- D-M04-8: @mentions go through `INotifier` (the M07 bell and e-mail deliver them); the notification carries the deep link, never the comment text.
- D-M04-9: Translation and Submit controls stay hidden until M06/M08; the Mapping tab is a placeholder until M15. Suggestion mode (`aut.suggestions`, D-2) stays off.
- D-M04-10: Export fonts (Almarai, Figtree, Source Code Pro, OFL) are embedded in the Authoring assembly and inlined as data URIs, so exports render identically offline. Exports are cached per (content ETag, language, format, watermark, branding version, status).
- D-M04-11: Template section key "compliance" is stored as `compliance_monitoring` (role keys may not appear as string literals in backend code, SDC-23).
- D-M04-12: The collaboration server moves from deploy/compose/hocuspocus to apps/collab (Hocuspocus 4.9, TypeScript via tsx) so it shares the content schema with the web editor through @epms/editor. Documents are named `{tenant}:{variantId}`; it calls the API internal hook with the tenant Host header and X-Internal-Key.
- D-M04-13: Section and clause numbers are editor decorations, never stored; stable keys are repaired by a plugin (the node that already owned a key keeps it).
- D-M04-14: Clauses move with Move up/down (toolbar, Alt+↑/↓) inside their section; drag-and-drop of clauses is deferred (the Tiptap drag handle isn't wired). The stable key shows on hover as a badge.
- D-M04-15: "Applicable to me" keeps attestation documents while Under revision (the published version stays in force); people lookup matches names anywhere and e-mails only from the start.
- D-M04-16: The collab server exports OpenTelemetry over OTLP/HTTP (port 4318) only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; Helm runs one replica (documents live in process memory) until sticky routing or the Redis extension is added.
- D-M04-17: Visual goldens are per platform. Windows baselines are committed; CI writes missing Linux baselines (`updateSnapshots: missing`, artifact `visual-baselines-linux`) to be reviewed and committed, and enforces existing ones.
- D-M05-1: Content before M05 (seed JSON) is served by Lib's `ILegacyContentProvider`. Versions answers published content from the version in force and falls back to it, so M03 screens kept working while every library document got a real version record.
- D-M05-2: Lifecycle integration tests run in the "test-b" tenant (category `ver-lab`, unit `VLAB` inserted by the test) because the M03 tests count the 30 "nour" documents.
- D-M05-3: Compare results are cached only when both versions are frozen (approved and later); a pair with an in-review version is always computed live.
- D-M05-4: The seed walks every version through the real transitions (`IVersionSeeding`), so the database guard applies to seeded history. POL-IT-0012 v4.0 is seeded **in review** (it was a draft in M04), so the M04 "New version" E2E now uses GDL-IS-0003. STD-IS-0004 also gets a prior version (v2.2), so restore can be shown on a document without an open revision.
- D-M05-5: M05 emits no `Pub.*` events; publishing, retiring and archiving transitions are called by M08/M09 through `IVersionLifecycle`. Demo step 6 (publish v4.0) waits for M08/M09 and is covered by the integration test.
- D-M05-6: The editor fires a window event `epms:draft-saved` (`DRAFT_SAVED_EVENT` in authoring/slots.ts) after each save; the change markers re-compare about 3 s later, once the collab server's store debounce has run.
- D-M04-18: Images need an English and an Arabic description before they are inserted; exports use the description in their language and fall back to the other.
- D-M02-7: SDC-08 is enforced twice: `.semgrep/sdc-08-day-offsets.yml` in the CI Semgrep step and the architecture test `No_numeric_day_offsets_in_scheduler_code` (Semgrep isn't installed locally).
- Kernel fix: import history passes the allowed importer keys as one array parameter (`ANY($1)`).

## Substitutes in use (need real credentials before go-live)
- None yet.

## M06 plan (working notes; delete when M06 is done)
- New module `Epms.Modules.Loc` (schema `loc`, runs after Authoring): tables `translation` and `clause_sync` (prompt §5). It references Lib, Adm, Versions and Authoring contracts. Authoring doesn't reference Loc, so Loc consumes `Aut.ContentSaved` / `Aut.ClauseStructureChanged` from the outbox.
- A1 migration `0001_loc.sql`: RLS, unique (version, language), clause_sync PK (translation, key). Mutations need an open (draft) version: check `ver.version_is_open` in the service; 409 `version_locked`.
- A2 pure domain: `ClauseHash` (NFC, tatweel, whitespace collapse; reuse the Versions normaliser if public), `TranslationStatusCalc` truth table, `PublishGate` evaluation, `ReaderLanguageResolver` matrix. All unit-tested in a new `Epms.Modules.Loc.Tests`.
- A3 services:
  - `TranslationService`: start (copy the master skeleton with the same keys and empty text through an Authoring port, `IContentCommands.CreateVariant` or a new `ITranslationVariantFactory` in Aut contracts); grid; mark-updated (422 `no_change_since_flag`), confirm, remove/keep; mark-current (409 `flags_outstanding`); `ApplyAiSuggestion`.
  - `MasterSync`: on a master save, debounce about 10 s per variant (a delayed job keyed by variant) and flag by hash idempotently. One `Loc.ClausesFlagged` per batch; status changes emit `Loc.TranslationStatusChanged` once and push the worst status to Lib `translation_status`.
  - Copy translations and states on `Ver.VersionCreated` (based-on) or inside the Authoring new-version copy.
  - `ILocalizationGate`, `IReaderLanguage`, `ITranslationStatus`; register the submit check in the M04 submit-checks registry.
- A4 endpoints `/api/v1/loc` (§6), error catalog EN/AR, audit `loc.translation.started`, `loc.clause.updated`, `loc.clause.confirmed`, `loc.clause.removed`, `loc.translation.marked_current`.
- A5 seed: POL-IT-0012 AR translations current for ≤ v3.1; v4.0 flags c3-2/c3-4 modified and c3-5 added. Statuses per mock.js (`outdated` PRC-IS-0007, POL-HR-0008; `missing` STD-IT-0010, STD-IT-0011, POL-IT-0015, PRC-OP-0008). Sara (u01) preferred language `ar`. Check M02 type publish rules (POL all_translations_current, others master_only_with_banner).
- A6 integration tests (test-b for mutations, "nour" read-only); LibTests counts must stay intact.
- B screens:
  - `/documents/$code/translate?lang=` (translate.html): header progress, filters, aligned grid with mini redline, row states and actions, Alt+↑/↓, lock banner, mobile stacking.
  - Translation cell editing: decide between per-clause Tiptap on the collab variant and the full editor column. Record it as D-M06-x.
  - Reader toggle and fallback banners on the document page using `/loc/documents/{id}/reader-language`.
  - Documents column chips; editor header chip "AR: n out of date" and a Translation action.
- C: E2E `loc.spec.ts`, axe, demo capture `qa/M06/capture.mjs`, QA report, tag `M06-done`.

### M06 decisions (move to the decisions list at close)
- D-M06-1: POL-IT-0012 v4.0 is in review (D-M05-4), so its seeded flags (3.2, 3.4 modified; 3.5 new) show read-only with the lock banner; the interactive grid demo runs on a draft (new version of POL-HR-0008, whose published Arabic lags on two clauses, or a fresh test-b draft in tests).
- D-M06-2: The grid edits a translation clause by clause over REST (`PUT /loc/translations/{id}/clauses/{key}` → Authoring `IClauseEditor`, which edits the latest JSON and bumps the collab epoch). Different clauses never overwrite each other; the full editor on the translation variant still uses collab.
- D-M06-3: Master sync runs on `Aut.ContentSaved`/`Aut.ClauseStructureChanged` through a delayed job keyed by version and 10-second window, and also on every read (idempotent by hash), because collab saves publish `ContentSaved` at most once a minute.
- D-M06-4: An empty master clause needs no translation (current); it flags as modified once the master writes it. Skeleton rows are untranslated without "added"; only clauses the master adds later are "New clause".
- D-M06-5: The Documents column shows the worst status across required languages of the working version (draft or in review, else published; retired/archived use the last version). POL-IT-0012 therefore shows "Outdated" (v4.0), not the mock's "Current".
- D-M06-6: Documents with a "missing" translation list Arabic as required but get no Arabic variant in the seed. STD-IT-0011 is in review, so notice A is shown to reviewers (Sara can't open it).

## Known risks
- Low disk space (about 8 GB free after pulling Gotenberg in M04). Keycloak, Tika and OTel-LGTM images are not pulled locally; the CI `stack` job covers them. Prune with `docker builder prune -f` after image builds.
