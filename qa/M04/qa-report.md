# M04 · Authoring and templates: senior QA report

| | |
|---|---|
| Module | M04 (`prompts/M04-authoring-and-templates.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, `apps/collab` Hocuspocus 4.9, Compose Postgres, Valkey, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 6 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm 12, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. This pass found and fixed 5 Major and 8 Minor issues (§4), on top of 9 found and fixed while the E2E suite was written. Deferred scope is in §6 with its reason. |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration with Gotenberg); `dotnet build -warnaserror` clean | **468 / 468 passed** (Authoring unit 60, `AutTests` integration 10, plus the M00–M03 suites) |
| Frontend Vitest: permissions 38, ui 35, editor package 39, web 32, collab 6, api-client 5, operator 1 | **156 / 156 passed** |
| Typecheck and ESLint (incl. `epms/no-role-checks`, `epms/no-physical-direction`, `i18next/no-literal-string`) | clean, all packages |
| i18n parity | 1702 keys, EN = AR |
| Playwright + axe against the dev stack | **91 / 91 passed** (M04: `aut.spec.ts` 15, `aut-visual.spec.ts` 8) |
| Visual goldens (`e2e/aut-visual.spec.ts-snapshots`) | PDF page 1 EN and AR master; editor at 1440 and 1024 px, light and dark, EN and AR: 8 / 8 match |
| Performance `qa/M04/perf.mjs` (30-page policy: 248 clauses, 10,831 words, 31 PDF pages) | editor load p95 **1053 ms** (< 2.5 s); autosave round trip p95 **125 ms** (< 500 ms); 30-page export p95 **699 ms** (< 15 s), see `perf.txt` |
| Helm `helm lint` (shared and dev values) | clean; the chart now renders the collab Deployment, Service, probes and the `/collab` ingress path |

M04 tests:
- **Editor package** (`@epms/editor`, shared by the browser and the collab server):
  - schema round trip;
  - stable-key repair on split, merge, paste and copy (the node that already owned a key keeps it; copies get new keys);
  - mandatory-section guard;
  - numbering decorations against the 23 shared vectors;
  - `dir` detection;
  - Enter at the end of a clause starts the next numbered clause without the AI flag (new in this pass).
- **Authoring unit** (`Epms.Modules.Authoring.Tests`):
  - C# numbering against the same shared vectors (identical to the TS renderer);
  - projection to clause rows;
  - mention parsing from tokens only;
  - duplicate-key and removed-mandatory detection;
  - submit check for unresolved AI suggestions;
  - provisional labels;
  - comment edit window;
  - collab token signing and expiry;
  - source sniffing (.exe renamed .docx refused);
  - PDF HTML (header, footer, watermark, fonts, Arabic RTL with the direction on the template wrapper);
  - Word export (valid package, numbering as text, watermark, page fields, bidi);
  - text extraction;
  - embedded fonts;
  - image descriptions in the export language (new).
- **Integration** (`AutTests`, real Postgres, ClamAV and Gotenberg):
  - wizard → M03 document + draft version + variant from the template, guarded saves (`412`, `422 duplicate_clause_key`, `422 mandatory_section_removed`), `doc.create` audit;
  - New version keeps stable keys, moves the document to Under revision, and a second press opens the existing draft (`409 draft_exists`);
  - collab store hook needs the internal key and is idempotent by content hash (SDC-07);
  - signed image links only for the uploader and people who may see the draft;
  - comments anchored to clauses, mentions through `INotifier`, detached threads, edit rules;
  - Word upload sniffed, previewed, indexed (search finds a phrase from it) and convertible;
  - exports branded, watermarked, cached and visibility-checked;
  - clones get new keys and no comments; templates version on save and an Author gets `403` on `PUT /templates/{id}`;
  - AI suggestion decisions are audited with who and when; an invalid decision gets `400`, an unknown clause `404`, a reader without edit rights `403` and someone who can't see the draft `404` (new).
- **E2E** (`aut.spec.ts`, two browser contexts where needed):
  - axe on the wizard, the templates screen and the editor in EN/AR × light/dark;
  - full wizard in English (ID preview, title validation with focus, blank template, mandatory lock title and blocked deletion) and in Arabic;
  - employee refused (screen and `403`);
  - co-editing with presence, merged edits, comment and mention;
  - crash recovery;
  - offline banner and resync;
  - PDF export download;
  - read-only banner for an auditor;
  - New version on POL-IT-0012;
  - image inserted only with an English and Arabic description (new);
  - AI suggestion Accept: toast "Suggestion accepted and attributed to you", mark removed, submit check clears (new).

## 2. Demo script walk-through (prompt §10)

Screenshots are in `qa/M04/screens/` and can be reproduced with `node qa/M04/capture.mjs [step]` (step 10 deletes the demo draft).

| # | Step | Result | Evidence |
|---|---|---|---|
| 1 | Noura: Documents › New document; Policy with the "Template sections" chips; Details with ID preview POL-IT-00nn; Blank template → editor with 8 guided sections | Pass. Empty title shows "Enter a title so people can find this document." with focus on the field; the ID preview isn't consumed. | `01`–`05` |
| 2 | Arabic clause with an English acronym, a table and a callout; "Saved …" | Pass. "يجب استخدام MFA لجميع الأنظمة" renders RTL with MFA in order; the status reads "Saved just now" and then "Saved n s ago". | `06`, `07` |
| 3 | Saad (co-author) in a second browser: both avatars and carets; comment with @Noura | Pass. Presence avatars and Saad's coloured caret; the thread shows "§1.1" and reaches Noura's panel live. The bell itself arrives with M07 (§6 O1); the mention is delivered to `INotifier` with the deep link. | `08`–`11` |
| 4 | Reorder a clause; numbers change, hover key badges stay | Pass with Move up/down (toolbar, Alt+↑/↓) instead of drag (D-M04-14). The badge `#m3EAd1Dnhx` follows the clause from 4.2 to 4.1. | `12`, `13` |
| 5 | Kill the tab while typing, reopen: nothing lost | Pass (the browser context is closed right after typing; the reopened editor has the text). | `14`, `15` |
| 6 | Drop an attachment: Scanning… then Malware scan passed | Pass | `16`, `17` |
| 7 | Preview the PDF: DRAFT watermark, header with ID and version, Arabic shaped | Pass after QA-02. | `18` |
| 8 | POL-IT-0012 (published) › New version: v4.0 draft with the same keys, status Under revision | Pass. The seeded AI suggestion on 3.5 shows Accept/Reject. | `19`, `20` |

Also checked: the editor in Arabic light/dark and English dark (`21`–`23`), the wizard in Arabic (`24`), the Templates screen (`25`), the editor at 1024 px (`26`) and the read-only banner for the auditor (`27`).

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 wizard (ID preview not consumed, title validation with focus, template sections, `doc.create`, employee `forbidden` / `403`) | Wizard integration test; wizard E2E (EN, AR); employee E2E; demo step 1 |
| US-02 start options (upload sniffed/previewed/indexed, 50 MB limit before upload, `.exe` refused, clone with new keys and no comments, framework/AI options disabled with tooltips) | Upload and clone integration tests; sniffing unit test; client-side size check in the wizard and the Files panel; wizard E2E |
| US-03 editor features (toolbar by mouse and keyboard, image with EN+AR description, link validation, footnote, callout; mixed RTL/LTR; fonts) | Keyboard paths in E2E (Ctrl+A/Backspace guard, Ctrl+Alt+M, Ctrl+S); toolbar names and pressed states checked by axe; image E2E; link validation in the editor; export goldens (Almarai / Figtree / Source Code Pro embedded); demo step 2 |
| US-04 numbering and stable keys (move, split/merge, paste, `422` on duplicates, C# = TS on ≥ 20 vectors) | Editor package tests; shared-vector tests in both languages; save integration test; demo step 4 |
| US-05 templates (8 mandatory sections with guidance, deletion blocked with "Required by the Policy template", new mandatory section only in new drafts, Author `403`) | Template integration test; mandatory guard unit tests; wizard E2E |
| US-06 autosave and recovery (store at least every 30 s, crash, offline banner, idempotent replay) | Collab server test (debounce 2 s, max 30 s); crash and offline E2E; store-hook idempotency test; perf autosave p95 125 ms |
| US-07 co-authoring (avatars, carets, merge, `editors` recorded, no token without edit scope, forged token refused) | Co-editing E2E; collab token unit test; collab server test with two clients; store-hook test (editors) |
| US-08 comments and mentions (anchored with "§n.n", mention, detached on delete, never exported) | Comments integration test; "comment marks never rendered" unit test; co-editing E2E |
| US-09 attachments (Scanning… → passed; rejected shown in red, never downloadable) | Attachment integration test; demo step 6; M02 file-scan tests |
| US-10 export (logo, header, effective date, DRAFT / Controlled copy watermark, footer, page x of y, Word styles, Arabic mirrored, 30 pages < 15 s) | Export unit and integration tests; PDF page 1 goldens EN and AR with text extraction; perf export p95 699 ms |
| US-11 AI suggestion guard (label, Accept/Reject, attribution, submit check) | AI E2E (Accept, toast, mark removed, check clears); AI decision integration test (audit `by`/`at`, 400/404/403); submit-check unit test; demo step 8 |
| US-12 New version (keys kept, Under revision, `409 draft_exists`) | New-version integration test; New version E2E; demo step 8 |
| Cross-cutting: bundle, accessibility, audit | Editor routes are `lazy()` (Tiptap isn't in the `/library` bundle); axe EN/AR × light/dark; editor `role="textbox" aria-multiline` with a label, toolbar names and pressed states; audit events per D-M04-7 |
| SDC-07 idempotent stores · SDC-23 permissions only · SDC-24 importable | Store-hook test; `no-role-checks` lint and architecture test; templates import through the kernel pipeline |

## 4. Issues found in this QA pass (all fixed and retested)

| ID | Sev | Area | Finding | Fix | Retest |
|---|---|---|---|---|---|
| QA-01 | Major | Functional | Enter at the end of a clause made a plain paragraph: no number and no stable key, so the next clause wasn't a clause. | Clause Enter uses `splitBlockAs` to start a new clause (key filled by the repair plugin, no AI flag, same direction). | Editor package test; demo `06` |
| QA-02 | Major | Export | The PDF running header overlapped the first lines of every page (`@page { margin: 0 }` overrode the renderer's margins). | Margins come from Gotenberg; the export cache key carries a layout version so old files aren't reused. | Demo `18`; PDF goldens |
| QA-03 | Major | Export / RTL | Arabic exports didn't mirror the header and footer, and neither spanned the page width: Chromium drops a header template's `<body>` (where `dir` and padding were), and stray `}}` in that CSS dropped two rules. | One wrapper carries the direction, padding and rows; the CSS is a raw string. | Unit test asserts the wrapper direction and no `}}`; AR golden |
| QA-04 | Major | Accessibility | An uploaded image got its file name as English alt text and no Arabic description could be entered (US-03 asks for EN + AR). | "Describe the image" dialog with required English and Arabic descriptions before the image is inserted; exports use the description in their language and fall back to the other. | Image E2E; renderer unit test (3 cases) |
| QA-05 | Major | Deployment | DoD: the collaboration server wasn't in Helm and had no OpenTelemetry; CI's E2E job didn't start collab, Gotenberg or the worker. | Helm Deployment, Service, probes on `/health`, `/collab` ingress path and secrets (`EPMS_COLLAB_SECRET`, `EPMS_INTERNAL_KEY`); OTel traces (load/store, HTTP) and metrics (connections, rejected tokens, store latency) when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; numeric non-root user; CI builds the collab image and starts the M04 services. | `helm lint`; collab tests; local run |
| QA-06 | Minor | Export | The footer repeated the tenant name when Branding sets a custom footer. | A Branding footer is the whole line; otherwise "Uncontrolled when printed · <tenant>". | EN golden |
| QA-07 | Minor | Export | The "Controlled copy" watermark ran off the page. | Smaller size for the controlled-copy mark. | EN golden |
| QA-08 | Minor | UI | The clause key badge covered the start of the clause text on hover. | The badge sits above the clause. | Demo `12`, `13` |
| QA-09 | Minor | UI | The empty comments panel icon was glued to the start of the sentence. | The icon is centred on its own line. | Editor goldens |
| QA-10 | Minor | Test | The first visual tolerance (1 %, default colour threshold) didn't notice the header layout or the faint watermark changing. | PDF goldens use 0.2 % with a 0.05 colour threshold; editor goldens 0.3 %. Re-run confirmed both regressions are now caught. | Visual suite |
| QA-11 | Minor | Test | CI would have failed the visual suite for lack of Linux baselines. | CI writes a missing Linux baseline (artifact `visual-baselines-linux`, to commit) and enforces existing ones; local runs never write. | Config review |
| QA-12 | Minor | Wording | The Accept toast read "Suggestion accepted"; US-11 asks for "Suggestion accepted and attributed to you". | EN and AR strings updated. | AI E2E |
| QA-13 | Minor | Test | Accepting or rejecting an AI suggestion had no automated test (only the submit check did). | Integration test (audit attribution and refusals) and E2E (Accept path). | Both green |

Found and fixed while writing the E2E suite (commit `810d141`):
- the editor stuck on "Connecting…" under React StrictMode;
- Ctrl+Alt+M ignored on the first press;
- "Cannot update a component while rendering" during editor creation;
- presence without peers (the caret extension overwrote the awareness user);
- a pending-comment mark that leaked into the shared document;
- `aria-controls` pointing at nothing (axe);
- missing `aria-required` on required custom fields;
- the mention lookup matching every user through the shared e-mail domain;
- "Applicable to me" dropping documents under revision.

## 5. Non-functional review

- **Security:**
  - Only the API decides who may edit. The collab server accepts short-lived HMAC tokens bound to one document and checks signature, expiry and name, so a forged or expired token is refused.
  - The store hook needs the internal key.
  - Image and attachment links are signed and short-lived, and issued only to people who may see the draft.
  - Uploaded sources are content-sniffed and malware-scanned before use.
  - Comments never reach exports or published content.
  - Export HTML escapes text and drops unsafe links (unit test).
  - The collab container runs as a numeric non-root user with a read-only root filesystem in Helm.
- **Reliability:**
  - Stores are debounced 2 s with a 30 s ceiling and are idempotent by content hash.
  - The browser keeps an offline copy keyed by a collab epoch, so a JSON save can't merge with a stale history.
  - Crash and offline recovery are covered by E2E.
  - Termination gives pending stores 40 s.
- **Performance** (30-page policy, Debug build on a laptop): editor load p95 1.05 s, autosave round trip p95 125 ms, 30-page export p95 0.7 s (`perf.txt`). The editor routes are code-split.
- **Accessibility:**
  - axe shows 0 serious or critical violations on the wizard, templates and editor in EN/AR × light/dark.
  - Toolbar: roving focus, names, pressed states and shortcuts.
  - The editor is a labelled multi-line textbox.
  - Comments are reachable by keyboard (Ctrl+Alt+M).
  - The save status is announced once per state, not every tick.
  - Images carry EN and AR descriptions.
- **Localisation:**
  - 1702 keys at parity.
  - Arabic RTL in Almarai; mixed-direction clauses detect their own direction; IDs stay LTR in Source Code Pro.
  - Exports are mirrored, with Arabic shaping intact (text extraction check in the AR golden).
- **Observability:**
  - The API was already traced.
  - The collab server now exports traces and metrics over OTLP/HTTP in Compose and Helm, with structured JSON logs.
- **Maintainability:**
  - One content schema (`@epms/editor`) is used by the browser and the server.
  - Numbering is shared through test vectors in C# and TS; the spec is in the Authoring README.
  - `ClauseRenderer` and the editor slot registry are documented for M05/M06/M10/M15/M22.

## 6. Open items (none Blocker, Critical or Major)

| ID | Item | Why | Where |
|---|---|---|---|
| O1 | Mention reaching Noura's notification bell (demo step 3 end) | The bell and e-mail delivery are M07; M04 hands the mention with its deep link to `INotifier` (integration test). | M07 |
| O2 | Clause drag-and-drop | Replaced by Move up/down with keyboard shortcuts (D-M04-14); keys and renumbering behave as the story requires. | Revisit with the Tiptap drag handle in M23 polish |
| O3 | Suggestion (track-changes) mode | Decision D-2 is open; flag `aut.suggestions` stays off and the toggle hidden (D-M04-9). | When D-2 is decided |
| O4 | Framework-mapped templates and AI drafting start options | Visible but disabled with tooltips until M15 / M22. | M15, M22 |
| O5 | OCR of scanned PDFs; 12 MB .docx preview timing | Tika/Tesseract aren't installed (disk, D-M04-5). Word/PDF text is extracted in-process; the preview path is tested with a small .docx. | When disk allows; M23 at the latest |
| O6 | Screen-reader smoke test (NVDA / VoiceOver) | No screen reader is available on this machine. axe, role/name checks and keyboard-only E2E cover the toolbar and comments. | Accessibility review before release (M23) |
| O7 | Linux visual baselines | Created by the first CI run and committed from its artifact (QA-11). Windows baselines are committed. | First CI run |
| O8 | Translation and Submit controls | Owned by M06 and M08; hidden until then (D-M04-9). | M06, M08 |
| O9 | Collab scale-out | One replica (documents live in process memory); more replicas need sticky routing by document or the Hocuspocus Redis extension. | M23 hardening |
| O10 | Product-owner review of the new Templates screen | DoD item that needs the owner; screenshots `25` and the EN/AR/dark captures are ready. | Owner |
| O11 | Demo tenant leftovers | The demo draft carries repeated comments from re-running step 3; E2E and demo share `nour` (as in M02/M03). | M23 (dedicated E2E tenant) |
