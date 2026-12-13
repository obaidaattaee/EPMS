# EPMS build progress
Current: M14 · start (M13 done and tagged).
Updated: 2026-12-14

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
| M06 Bilingual content | done | M06-done | qa/M06/qa-report.md | O1 publish gate UI → M09, O2 AI translation → M22/M14, O3 add a language from the editor (metadata), O5 E2E shares the demo tenant (minor) |
| M07 Notifications | done | M07-done | qa/M07/qa-report.md | O1 SSE stream (polling 60 s), O2 Teams/Slack/Push → M20/M21, O3 live DNS verifier, O4 caller-formatted dates in Arabic e-mails |
| M08 Workflow & approval | done | M08-done | qa/M08/qa-report.md | O1 free-form diagram (structured lanes), O2 approval dashboard → M17, O3 exception subject/tab → M14, O4 one-tap decisions → M20/M21 |
| M09 Publishing & distribution | done | M09-done | qa/M09/qa-report.md | O1 campaign link and quiz picker → M10, O2 acknowledge panel and 409 document_retired → M10, O3 Arabic scheduled chip repeats "الإصدار" with a v-label (cosmetic) |
| M10 Attestation & campaigns | done | M10-done | qa/M10/qa-report.md | O1 quiz gate interim → M11, O2 heartbeats wait behind a 25k notification fan-out for ~90 s on the dev box (R-M10-1, sizing → M20/M23), O3 disciplinary webhook secret → secrets store (M20/M23), O4 att.spec needs a fresh seed |
| M11 Training & quizzes | done | M11-done | qa/M11/qa-report.md | O1 2,000-submission burst p95 11.3 s on the per-tenant audit chain (R-M11-1, with R-M08-1 → NFR hardening), O2 AI question generation → M14/M22, LTI 1.3 → M20, O3 FAQ promotion caller → M12, O4 long question text cut off on a phone (Minor), O5 trn.spec needs a fresh seed |
| M12 Employee portal | done | M12-done | qa/M12/qa-report.md | O1 bursts above ~250 simultaneous feeds → partial feeds on the dev pool (R-M12-1 → M20/M23), O2 AI assistant entry → M22, O3 review/exception task sources → M13/M14/M16, O4 human usability study per docs/usability/M12-protocol.md, O5 ?tab= ignored on the document page (Minor), O6 prt.spec needs a fresh seed |
| M13 Review & lifecycle | done | M13-done | qa/M13/qa-report.md | O1 first sweep after a bulk load of 5,000 documents in every tenant ≈ 11 min (R-M13-1 → M20/M23), O2 demo fast-forward is a per-cycle dev sweep (D-M13-6), O3 IReviewQuery/IRetentionQuery consumers arrive with M17–M19, O4 rev.spec needs a fresh seed |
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

## M08 plan
1. Backend `Epms.Modules.Workflow` (schema `wf`): templates + immutable versions (structured graph: steps, parallel all/any/quorum, conditions with yes/no lanes), selector matching, engine (plan of stages evaluated at start, step runs, tasks, decisions with hash check, idempotency, SoD at assignment/decision/delegation), submissions (blockers), delegations, admin reassign/cancel, comments with mentions, SLA sweep job (reminders −3 wd and due, escalation +N wd, idempotent marks), leaver handler, dev SLA hook, `IApprovalEngine`/`IApprovalReader`/`IApprovalInboxSource`.
2. Seed: 5 templates (v3, 2, 1, 1, 2), Security Architecture group, in-flight instances (WT-2291 on AUP v4.0 at Legal review, WT-2288, WT-2295 + mock rows that have in-review versions), comments §3.5/§3.6, delegation u04→u35. Integration tests.
3. Screens: workflows list, designer (DOM canvas, inspector, template settings, simulate, publish with errors), approvals inbox with KPIs, approval task (summary, redline, full text, comments, decision card, tracker, delegate modal), submit dialog in the editor, delegations section in profile.
4. E2E + axe, demo capture, load check, QA report, tag.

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
- D-M06-1: POL-IT-0012 v4.0 is in review (D-M05-4), so its seeded flags (3.2, 3.4 modified; 3.5 new) show read-only with the lock banner; the interactive grid demo runs on a draft (new version of POL-HR-0008, whose published Arabic lags on two clauses, or a fresh test-b draft in tests).
- D-M06-2: The grid edits a translation clause by clause over REST (`PUT /loc/translations/{id}/clauses/{key}` → Authoring `IClauseEditor`, which edits the latest JSON and bumps the collab epoch). Different clauses never overwrite each other; the full editor on the translation variant still uses collab.
- D-M06-3: Master sync runs on `Aut.ContentSaved`/`Aut.ClauseStructureChanged` through a delayed job keyed by version and 10-second window, and also on every read (idempotent by hash), because collab saves publish `ContentSaved` at most once a minute.
- D-M06-4: An empty master clause needs no translation (current); it flags as modified once the master writes it. Skeleton rows are untranslated without "added"; only clauses the master adds later are "New clause".
- D-M06-5: The Documents column shows the worst status across required languages of the working version (draft or in review, else published; retired/archived use the last version). POL-IT-0012 therefore shows "Outdated" (v4.0), not the mock's "Current".
- D-M06-6: Documents with a "missing" translation list Arabic as required but get no Arabic variant in the seed. STD-IT-0011 is in review, so notice A is shown to reviewers (Sara can't open it).
- D-M06-7: BR-19 refusal lists the open clauses in the RFC 9457 `errors` object (`{"c3-5": ["untranslated"]}`), the same shape as validation errors, rather than the prompt's array.
- D-M06-8: The reader's language is the requested pill, else the saved preference (`me.preferredLanguage`, which the UI language switch saves). Dev identities keep the tester's UI language, so the E2E sets Sara's preference explicitly. Languages are document metadata: a new document lists only its master, so the grid offers no start until `languages[]` includes Arabic.

- D-M07-1: Modules raise notifications through the kernel `INotifier.RaiseAsync`, which only writes `Ntf.NotificationRaised` to the caller's outbox: rollback sends nothing, and the fan-out runs after commit. M04's mention call became the catalogue event `mention.created`.
- D-M07-2: Kernel `IUnitOfWork.AfterCommit(Action)` defers side effects (job enqueues) to after the outermost commit and drops them on rollback, so the send job never races the fan-out transaction.
- D-M07-3: Audiences above 500 are split into `FanOutChunkJob`s (500 each, own transaction, same dedup key). Title visibility (NTF-04) is checked once per chunk through batch `IDocumentVisibility.WhoCanSeeAsync`, `IPrincipalResolver.ResolveManyAsync` and `IOrgDirectory.GroupIdsOfUsersAsync` (each dynamic group rule is evaluated once, not once per user).
- D-M07-4: The in-app row always exists (inbox history); the in-app preference only sets its `in_app` flag (bell and inbox show flagged rows). Frequency applies to e-mail only; in-app is always immediate.
- D-M07-5: The digest is an hourly per-tenant job that sends batches due at 08:00 tenant time on working days. Each batch is claimed atomically; a partial unique index keeps one open batch per user and day.
- D-M07-6: Sender-domain verification goes through `IDomainVerifier`; the shipped adapter trusts the configured domain list (substitute). Records shown: SPF TXT and DKIM CNAME.
- D-M07-7: Provider webhooks are normalised to `{type, messageId, reason}` with `X-Epms-Signature: sha256=<hmac>` per provider secret, served tenantless under `/hooks/ntf/{provider}`; the tenant comes from the message id (`<delivery>.<tenant>@epms`).
- D-M07-8: E-mails show the tenant initial on a brand-coloured tile when no logo is set, and never carry document content (titles and links only; sentinel test over every event).
- D-M07-9: Sara's seed language is Arabic (mockup), while the demo script wants her in English: the E2E and the demo capture set her preference to English and restore Arabic afterwards.
- D-M07-10: Templates, the delivery log and the Integrations e-mail card use existing permissions (`config.documents`; the log also `config.org`; sender domain `config.org`), not new ones.

- D-M08-1: The workflow graph is structured, not free-form: an ordered list of steps, parallel blocks (single-step branches, all/any/quorum) and conditions with yes/no lanes. The designer is a DOM canvas with an inspector rather than a drag-and-drop diagram library, and `GraphRules.Validate` returns per-node error codes (422 `graph_invalid`) that the canvas outlines.
- D-M08-2: The route is planned once at start (`Planner.Plan` resolves the conditions on the subject's facts). Running instances keep their template version, and publish writes an immutable `template_version` row. Publishing an unchanged draft is refused (409 `nothing_to_publish`).
- D-M08-3: Request info pauses the task. The author's reply creates a new task with the remaining SLA, so decided tasks never change (DB trigger) and the waiting time is not counted.
- D-M08-4: Submission needs a planned effective date (it can change at publication). The blockers come back in the RFC 9457 `errors.blockers` array, the same shape as M06's BR-19 refusal.
- D-M08-5: The screens are at `/workflows`, `/workflows/:id` and `/approvals/:taskId` (the shell has no `/setup` prefix). Task numbers continue as WT-n from 2300 after the seeded WT-2288…2299.
- D-M08-6: The seeded "role" steps of the mockup are modelled as unit-head steps (Legal → head of LEG, Compliance → head of CMP, Executive → head of EXE) so that routes follow org changes. Escalation targets are the assignee's line manager (`line_manager`), then the unit chain.
- D-M08-7: The seeded delegation is Faisal → Turki (u35 does not exist in the M01 seed). Turki heads HR, so the SoD ON/OFF demo uses his own HR draft.
- D-M08-8: Kernel `IUnitOfWork.FlushAsync` lets the engine read its own pending rows (task numbers, step runs) inside one transaction.
- D-M08-9: Approvers read the redline and full text through `/wf/tasks/{code}/redline` and the task view, which check the task, rather than through M05's version endpoints, which check document permissions.
- D-M08-10: People given an approval task join `lib.document.reviewer_ids` (new `IDocumentLifecycle.AddReviewersAsync`, called through `IApprovalSubject.OnAssignedAsync` before they are notified). The "assigned" draft scope then lets them open the draft, and their notifications carry the real title instead of the NTF-04 placeholder.
- D-M08-11: Simulate needs a sample document code (the facts come from a real version). The demo samples POL-IT-0015 and submits a fresh IT draft ("Remote Access Policy") because AUP v4.0 is already seeded in review (WT-2291). The IT unit head in the M02 seed is Yousef, not Khalid.
- D-M08-12: Shell registries let modules add UI without the shell knowing them: `registerNavBadge` (sidebar counts, polled every 60 s; Approvals uses `/wf/tasks/mine/count`) and `registerProfileSection` (the delegations card on the profile page).
- D-M08-13: Assignee filtering (permission, SoD, delegation) is a pure function, `AssigneeFilter.Apply`, so the property test can run it over generated cases. The SoD flag on the task view is only for the assignee of an open task; anyone else following the route sees it read-only.
- D-M08-14: Connection pools are capped when the connection string sets no "Pool Size": app 50, resolver 10, Hangfire 20 (`Database:*MaxPoolSize`). Together they stay below Postgres' default 100 connections, so a burst queues instead of failing with 53300.
- D-M08-15: Adding reviewers to a document does not reindex it inline; `LibReindexJob` runs after commit, so a decision never waits for the search refresh.
- D-M08-16: The audit chain stays one serialized chain per tenant in M08. The burst p95 (QA-15, risk R-M08-1) is accepted for now; the remedy (chain lanes) belongs to the NFR hardening pass.

- D-M09-1: "Everyone" means every active internal person. External people join only through an explicit rule (a group, a person), and inactive people are never in an audience.
- D-M09-2: Intern is an employment type (`EmploymentTypes.Intern`) and the seeded "Interns" group is dynamic over it, so the demo's "exclude Interns" works through either attribute. The generated Nour workforce totals 2,480 internal people (46 interns) plus 87 external contractors, 38 of them active in IT contractors: the demo audience is 2,480 − 46 + 38 = 2,472.
- D-M09-3: External access follows the audience. External members of a publication are written as `aud:{userId}` ACL entries on the document (`IDocumentLifecycle.SetExternalAudienceAsync`), apart from the explicit Restricted assignment; anything not assigned answers 404. The demo contractor is x07 Omar Tanaka, and the sidebar shows "Partner Portal · Nour Holding Co." for external people.
- D-M09-4: "Applicable to me" in the library follows the audience for documents that M09 governs (published or retired through a publication); seeded documents without a publication keep M03's rule. `IAudienceMembership` is its own class over the Pub tables only: Lib's applicability rule needs it while the document catalogue is being built, so a dependency back on Lib was a DI cycle that hung the container.
- D-M09-5: Members are inserted with `unnest` arrays rather than COPY (COPY bypasses the RLS column defaults). Above 5,000 people `MaterialiseJob` writes them after commit and the publication shows `materialising`.
- D-M09-6: One live publication per version is a partial unique index (`publication_version_live`); the loser of a parallel publish gets 409 `already_published_concurrently` (BR-04).
- D-M09-7: Lib computes the next review date when a version is published (effective date + review frequency, REV-01) through `IDocumentLifecycle.SetVersionAsync(..., effectiveDate)`. The publish gate's "review date" (BR-01) is therefore satisfied by a stored date or a review frequency; before this, a brand-new document could never be published.
- D-M09-8: The seeded scheduled publication is STD-PR-0002 v1.4 (an approved minor revision seeded by Aut), 08:00 tenant time in 7 days; POL-IT-0016 does not exist in the seed. PRC-IT-0014's approved version is v2.0 in the M05/M08 seed (the prompt says v1.2).
- D-M09-9: Development hooks stand in for a test clock: `POST /pub/dev/publications/{id}/go` (go live now) and `POST /pub/dev/retirements/{id}/expire` (close the undo window). Both answer 404 for another tenant's ids.
- D-M09-10: Campaign linking and the quiz row are placeholders until M10/M11 (the wizard shows "none yet"); "Track attestation" on the done screen links to `/campaigns`.
- D-M09-11: The public page is an API (`GET /api/v1/public/{tenant}/docs/{slug}`) plus an SPA route without app chrome, behind the tenant flag `pub.public`, for Public documents in force only. Embedding is an iframe with `?embed=1`; there is no separate `embed.js`.
- D-M09-12: The mass confirmation (over 500 people) needs the exact count back in the API for both publish and retire (SDC-20). The `IPublishing.RetireAsync` port has no count, so other modules cannot retire a document assigned to more than 500 people without a person confirming in the dialog.
- D-M09-13: i18n parity is checked per plural group: English needs `_one`/`_other`, Arabic all six forms, and Arabic singular/dual forms may spell the number out instead of `{{count}}` (or its formatted copy `{{n}}`).
- D-M10-1: The demo's manager "Hamad" is played by Khalid Al-Otaibi (u02), Finance manager with Sara in his reporting line; the seed has no Hamad. His team view counts direct and indirect reports.
- D-M10-2: The quiz gate (`IQuizGate`) is an interim implementation until M11: quizzes are never required by seeded publications, and `POST /att/{id}/dev/quiz-pass` (Development only) records a pass so the "Take the quiz" path can be shown. Demo step 1 publishes with read-proof only (scroll + reading time).
- D-M10-3: There is no movable server clock in the dev stack. `POST /att/dev/sweep?attestation=&days=` (Development only) moves one request's assigned and due dates back by N days and runs the sweep now; it stands in for "advance the test clock 24 days".
- D-M10-4: Reminder repeats after the due date stop at the first escalation (M10-US-06: due 17 Dec → 14, 17, 20, 23 Dec, manager 24 Dec, head 31 Dec). Without an escalation step they run until the last step. Sends on Friday/Saturday move to the next working day.
- D-M10-5: Reading time counts only while the tab is visible (`visibilityState`), not on window focus; the heartbeat is every 15 s, capped at 20 s per beat and by the wall time since the previous beat. Reaching ≥ 98 % scroll posts at once.
- D-M10-6: A request belongs to at most one campaign. Launch attaches the audience's open requests for those documents that are in no campaign and creates the rest; people who completed the current version are not asked again. A launch that would assign nobody is refused (422 `campaign_nothing_to_assign`) instead of creating an empty campaign.
- D-M10-7: The campaign funnel counts requests (person × document), as its subtitle says; the non-completers list counts people.
- D-M10-8: "Escalate to managers" sends one `campaign.escalation` notification per line manager naming their people (up to five names, then "+N"), not one per person; every open request is logged as a manual reminder and its escalation level raised in bulk. 2,394 people took 2.4 s.
- D-M10-9: A second acknowledge of a completed request answers 409 `attestation_closed`; client retries are covered by the Idempotency-Key middleware.
- D-M10-10: The seed gives the documents of the demo campaigns (POL-HR-0003, POL-LG-0004, POL-LG-0006, POL-HR-0010, POL-PR-0002) a publication in force for everyone with read-proof (scroll + 3 min), so Sara's pending items show their progress rows. Department completion varies by a stable per-unit factor (0.7–1.25).
- D-M10-11: The HR disciplinary webhook secret is stored in the tenant's `att.disciplinary_setting` row (RLS) and never returned by the API (only `hasSecret`). Moving it to the secrets store is open item O3 (M20/M23).
- D-M10-12: E2E specs share the demo tenant. att.spec publishes to Sara alone and launches its campaign to a 3-person group, so it doesn't flood the 7-day e-mail volume; ntf.spec's bounce-banner test now adds signed bounces until the API reports > 2 % before it checks the banner.
- D-M10-13: The seed writes each open request's past reminder history (milestones before today, sent 09:00 local), its overdue status and escalation level, so the first sweep after seeding only sends today's milestones.
- D-M10-14: A heartbeat answers only what changes while reading (status, progress, missing gates, opened attachments); the client merges it into the panel. Settings come from `IPublicationReader.AttestationSettingsAsync` (one indexed read), not the full publication with its audience count.
- D-M10-15: The tenant-by-host cache (30 s) refreshes an expired entry in one caller while the others keep the previous answer, so a burst never queues on the 10-connection resolver pool.
- D-M10-16: The heartbeat load check is open loop (2,000 readers every 5 s = 3× the panel rate, sent to the API directly) and runs once the publish's notification fan-out has drained; that drain time is reported on its own. A KPI trend may carry a `tone` (good/bad) when an increase is bad news, such as overdue counts.
- D-M11-1: A quiz can be edited while its version is draft, in review or approved (the spec says draft or under revision); this lets the seeded in-review v4.0 of POL-IT-0012 be edited. Publishing freezes it (`Pub.VersionPublished` handler plus `quiz_frozen`/`question_frozen` triggers). A locked quiz links to the newest working version.
- D-M11-2: Quiz statistics are visible to the document owner and to holders of `rpt.view:all`; extra attempts are granted by the owner or holders of `pub.publish_retire:all`, with a 10–500 character reason (audited). The final-failure notice `quiz.failed_max_attempts` goes to the same granters, in each recipient's language.
- D-M11-3: The correct answers are returned only after a pass or in a preview; a failed attempt shows the score only (no tenant setting yet).
- D-M11-4: An unsubmitted attempt is reused on reload, so the draw never changes mid-attempt; one attempt per user × version is serialised with a transaction advisory lock. Submit is idempotent by Idempotency-Key.
- D-M11-5: Pass rate in the statistics is per person (people who passed / people who tried); the average score is over all attempts.
- D-M11-6: "Generate questions with AI" waits for the AI assistant (M14/M22); the AI drafts arrive through `IQuizDraftSink`/`ILearningDraftSink` and the seed holds two. Previews leave AI drafts out; a pending draft keeps the quiz from being ready.
- D-M11-7: LTI 1.3 launch links wait for integrations (M20): only https URL links are accepted now (`lti_unavailable`). LMS completions are recorded with the `trn.completions.write` scope (permission check), keyed by link × user × external reference (201 new, 200 repeat).
- D-M11-8: Copy-forward is an offer in the builder (`copyFrom`) when the new version has no questions and the version it is based on has a quiz; nothing is copied without the author's click.
- D-M11-9: Publishing with the quiz required needs a ready quiz (`quiz_not_ready` blocker). The publish wizard turns the requirement on only when the quiz is ready and links to the builder of the version being published.
- D-M11-10: The Summary & FAQ tab follows the reader's language toggle for its content only; the headings stay in the interface language. When Arabic content is missing the English is shown with a note.
- D-M11-11: Trn integration tests create their documents in OPS with a "Test · " title so the seed checks (next IT code, library count) don't depend on the test order in the shared fixture.
- D-M11-12: SDC-24: quiz questions (`trn.questions`) and LMS completions (`trn.lms_completions`) are importable. The commit runs as a background job with no signed-in user, so the question importer checks edit rights on every version in the file through `IImportAuthorizer` when the dry run and the commit are requested; the job then appends questions without a user check. Attempts, statistics and AI drafts are not imported: attempts are evidence produced by people taking the quiz, statistics are derived from them, and AI drafts come from the assistant.
- D-M11-13: Learning aids stay editable after the version leaves draft (FAQ answers are added later too), so the learning panel follows the server: a 403 shows the forbidden state, anything else is editable.
- D-M11-14: The 2,000-submission burst is above its p95 target because every submission appends to the per-tenant audit chain (D-M08-16); spread over 60 s the same load gives p95 24 ms. Recorded as open risk R-M11-1 for the NFR hardening pass, with R-M08-1.
- D-M11-15: The seeded v4.0 of POL-IT-0012 stays in review with its outdated Arabic translation and unaccepted AI clause (the M05, M06 and M08 demos need them). The M11 demo capture cancels that review, brings the translation up to date, accepts the clause and resubmits by API before approving and publishing.
- D-M12-1: `ITaskSource` / `ITaskFeed` live in the Kernel (`Epms.Kernel.Tasks`) so that Att, Workflow and Pub implement them without depending on Prt. The feed runs each source in its own tenant scope as the system and passes a `TaskRequest` (caller id, effective permissions, language, time); a source that fails or passes `Portal:TaskSourceTimeoutMs` (300 ms) is left out and named in `partial`.
- D-M12-2: The library list, search, favourites and recently viewed stay in Lib (M03); M12 adds "applicable to me = audience rules OR assigned an attestation" (`IAssignedDocuments`, by Att) and forces "applicable to me" for external people.
- D-M12-3: The catalogue has no question permission, so owner questions are answered by the document owner, the owner's delegate for the day (M08 delegations) or holders of `pub.publish_retire`; promotion to the FAQ by the owner or `pub.publish_retire`. Anyone else gets 404.
- D-M12-4: The Confidential/Restricted read audit (AUD-01) is throttled in Lib to one `doc.read` per person and document per 30 minutes, keyed on the last recently-viewed time.
- D-M12-5: A question's language is read from its text (Arabic letters → ar), not from the reading toggle; the FAQ promotion form prefills the matching language.
- D-M12-6: The document page gets a `flag` panel area (next to the overdue flag) for the "Overdue for you" chip; quick actions are a bare side panel.
- D-M12-7: `/requests` keeps its menu rule (`exc.request` or `vio.report`, per the mockup); My questions lives there as a tab and is reached from the `question.answered` notification.
- D-M12-8: "Ask the AI assistant" (task card and quick action) is shown only with the `ai.assistant` flag and `ai.qa`; it opens the assistant panel built in M22.
- D-M12-9: The NFR-USA-01 two-minute check is automated for a scripted user (`prt.spec.ts → timed`); the human study follows `docs/usability/M12-protocol.md` and is not CI-gated.
- D-M12-10: The M12 demo answers the POL-IT-0012 knowledge check by API (correct options read from the database) so the screenshots show reading and acknowledging; the quiz runner itself is covered by M11.
- D-M13-1: New permissions `review.view` (all, own_docs), `review.record_any`, `review.remind`, `review.configure` (all, own_docs), `retention.legal_hold` and `retention.view`, added to the catalogue, the role templates and the SRS matrix. Policy Admin: view/record/remind/configure all; Compliance: review.view all + legal hold + retention view; Author: view and configure own docs; Auditor: review.view and retention.view.
- D-M13-2: A document's owner always sees and records its review, whatever their role; `review.view:all` sees everything; without any review scope the API answers 404 (no existence leak). The Reviews menu item follows the mockup (authors and policy admins): it needs `review.record_any` or `review.configure`. Compliance and auditors read review data on the document page card and through the API.
- D-M13-3: `rev.type_rule` holds the archive period (default 24 months, `ReviewDefaults`) and whether owners may override the frequency (seed: policies no, other types yes); the purge period is the document type's `retentionYears` × 12 (0 = never). Reminder offsets and the escalation day come from the M02 `review` reminder rule.
- D-M13-4: Only a deactivation is a leaver (a suspension is not). A mover is `Iam.UserUpdated` with `orgUnit`. A leaver's documents go to the head of their own unit (or up the chain); a mover's go to the head of each document's department; no active head → `failed`, Policy Admins alerted, daily watchdog retry.
- D-M13-5: Demo and test data: two long-archived documents (POL-LG-0009, PRC-FN-0003) for retention, an active HR labour-case hold and a released procurement hold. The demo leaver is u21 Dana (Compliance), because the seeded u13 owns no documents.
- D-M13-6: The demo's "fast-forward 15 days" uses the dev-only `POST /reviews/dev/sweep?cycle=&days=`, which moves one cycle's due date back and runs both sweeps, instead of a global dev clock. Escalation falls back to every holder of `review.record_any` when no department head exists.
- D-M13-7: A legal hold has one scope (document, document type, department or the whole tenant). "Items preserved" counts every unpurged version in scope. A purged version keeps its row, label and content hash (`purged_at`), so history and evidence still reference it.
## Substitutes in use (need real credentials before go-live)
- E-mail: Mailpit over SMTP in development (`Notifications:Provider=smtp`). Production needs a Postmark server token (`Notifications:PostmarkToken`) or SMTP relay credentials per region, and the provider's webhook secret (`Notifications:WebhookSecrets:<provider>`).
- Sender-domain verification: a configured-domains verifier (`Notifications:VerifiedDomains`) stands in for live SPF/DKIM DNS lookups (D-M07-6).

## Known risks
- R-M13-1: The first review sweep after 5,000 documents appear at once (bulk import) takes 27 s per tenant (one transaction per document); 500 tenants doing it in the same hour ≈ 11 min at 20 parallel jobs. Daily sweeps take 1.9 s. Batch the transactions in M20/M23.
- R-M12-1: Bursts above about 250 simultaneous My Tasks feeds exhaust the dev box's 50-connection app pool (one connection per task source); feeds come back partial, no errors. Spread over 60 s, 5,000 sessions give p95 15 ms. Server sizing in M20/M23.
- Low disk space (about 8 GB free after pulling Gotenberg in M04). Keycloak, Tika and OTel-LGTM images are not pulled locally; the CI `stack` job covers them. Prune with `docker builder prune -f` after image builds.
