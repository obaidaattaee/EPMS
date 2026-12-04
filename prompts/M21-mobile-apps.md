# M21 · Mobile Apps (iOS and Android)

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **L** · Phase E (Platform & reach) · Depends on: M00, M01, M07, M08, M10, M12 (M03 search, M22 assistant when enabled) · Blocks: M23 (mobile items in the compatibility matrix and pen test).

---

## 1. Context

**EPMS** employees "occasionally" need to find, read and acknowledge policies. Reviewers and approvers act "weekly, on mobile" (SRS §2.3). The SRS requires **native iOS and Android apps** for employees and approvers (§2.4, PRT-06) supporting tasks, reading, attestation, approvals, search, the assistant and push, plus **one-tap approval with change summary and redline** (WF-10). Push must **carry no document content** (COM-02), and deep links must open the exact screen after authentication (NTF-05).

Per doc 11 §3.3 the apps are **Capacitor 7 shells around a mobile build of the React web app** (`apps/mobile`). They reuse `packages/ui`, `packages/i18n` and `packages/api-client` and add native capabilities through plugins. React Native/Expo is the fallback if Capacitor fails the usability bar (D-3).

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | §2 repo (`apps/mobile`), §3.5 auth (mobile = OIDC + PKCE via system browser, tokens in Keychain/Keystore), SDC-01…22. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` §3.3 | Why Capacitor, and the fallback. |
| `prompts/M00-kernel-and-shell.md` | Shell, `packages/ui`, screen states, i18n/RTL rules. |
| `docs/00-SRS.md` §2.3, §2.4, PRT-05/06, WF-10, NTF-01/03/05, COM-02, NFR-CMP-01, NFR-USA-01, NFR-SEC-01/02, ATT-02/03/04, AI-02/03 | Requirements. |
| `mockup/mobile/index.html` | The five reference phone screens to port 1:1. |
| `mockup/app/tasks.html`, `document.html`, `approval.html`, `assistant.html`, `library.html`, `search.html`, `notifications.html`, `profile.html` | Web screens whose mobile layouts these are. |
| `docs/DESIGN.md` | Visual language (same tokens; 44 px touch targets). |

**All SDC-01 … SDC-22 apply.** The most critical here:
- **SDC-13:** push and lock-screen text carry no confidential content.
- **SDC-05:** every action re-checked server-side.
- **SDC-06:** SoD on mobile approvals.
- **SDC-09/10:** EN/AR, RTL, and accessibility with VoiceOver/TalkBack.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Ship **store-ready iOS and Android apps** that let an employee clear their policy tasks in under 2 minutes, and let an approver go **from a push notification to a recorded decision in one tap after authentication**. The apps are secure (biometric unlock, no content in push, no data left on lost devices), bilingual, and fully driven by the same API and permissions as the web.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| PRT-06 | Native apps with: My Tasks, reading, attestation (read-proof + quiz), approvals, search, assistant, push |
| WF-10 | Approver mobile flow: change summary, redline, one-tap Approve, plus Return/Reject/Request info with comment |
| NTF-01 (push channel), NTF-03, NTF-05, COM-02 | Push via FCM/APNs registered per device. Payloads hold IDs only. Deep links (universal links / app links) open the exact screen after auth. Per-category push preference. |
| PRT-05, NFR-CMP-01 | Responsive from 360 px. iOS and Android latest two major versions. |
| NFR-USA-01 | New employee completes an attestation in < 2 min without training |
| NFR-SEC-01/02 | TLS 1.2+, certificate pinning optional (per-tenant toggle off by default for proxies), OWASP MASVS L1 + selected L2 controls |
| ATT-02 | Attestation records device/user agent = `EPMS-iOS/1.x (iPhone15,2; iOS 18.1)` etc. |
| LOC-06 | EN/AR with full RTL mirroring, Almarai/Figtree bundled |
| AI-02/03 | Assistant screen when the tenant flag `ai.assistant` is on (M22). Hidden otherwise. |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Authoring, editing, admin and compliance consoles on mobile | Not on mobile (web only). The apps show a "Open on desktop" hint for those deep links. |
| Notification routing, templates, digests | M07 (M21 adds the push channel adapter + device registry) |
| Workflow, attestation and quiz rules | M08, M10, M11 (M21 calls their APIs) |
| Assistant backend | M22 |
| MDM/EMM packaging (Intune app protection, AppConfig) | Should-level follow-up. M21 exposes AppConfig keys for tenant URL (see §5). |
| Store accounts, app review submission | Release process (M23 checklist) |

## 4. Dependencies

**Consumes**
| Contract / API | From | Use |
|---|---|---|
| OIDC (Keycloak) public client `epms-mobile` with PKCE, refresh tokens | M01 | Login |
| `GET /api/v1/me`, `/me/preferences` | M01 | Roles, permissions, language, theme |
| `GET /api/v1/portal/tasks` (unified My Tasks feed) | M12 | Home |
| `GET /api/v1/documents/{id}` (reader payload, clauses, attachments), language variants | M03, M06 | Read |
| `POST /api/v1/attestations/{id}/progress` (scroll %, time, attachments opened) · `POST .../acknowledge` · `POST .../decline` · quiz endpoints | M10, M11 | Attest |
| `GET /api/v1/wf/tasks?mine` · `GET /api/v1/wf/tasks/{id}` (summary, redline) · `POST /api/v1/wf/tasks/{id}/decision` | M08, M05 | Approvals |
| `GET /api/v1/search` | M03 | Search |
| `POST /api/v1/ai/ask` (streaming) | M22 | Assistant |
| `GET /api/v1/notifications`, preferences | M07 | Alerts tab |
| `INotificationChannel` registration | M07 | Push adapter plugs into M07's router |

**Exposes**
| Contract / event | Used by |
|---|---|
| `Mob.DeviceRegistered`, `Mob.DeviceRevoked` | M18 (audit), M19 (usage) |
| Push channel adapter `push` (FCM + APNs) for M07 | M07 router |
| Deep link scheme `https://{tenant}.<domain>/m/...` + `epms://` fallback | M07 email/push templates, M20 chat cards |

## 5. Domain model (schema `mob`, tenant-scoped with RLS)

| Table | Key columns | Rules |
|---|---|---|
| `device` | `id`, `tenant_id`, `user_id`, `platform` (`ios`/`android`), `push_token` (encrypted with tenant DEK), `app_version`, `os_version`, `model`, `locale`, `registered_at`, `last_seen_at`, `revoked_at` | One row per install. Token rotation updates the row. User deprovision → all devices revoked (M20 event). |
| `push_message` | `id`, `tenant_id`, `device_id`, `notification_id` (M07), `category`, `deep_link`, `status` (`queued`/`sent`/`failed`/`invalid_token`), `provider_message_id`, `sent_at`, `error` | Invalid-token responses revoke the device automatically |
| `mobile_session_policy` (tenant config, owned here, edited in M01 Security page) | `tenant_id`, `biometric_required`, `inactivity_lock_minutes` (default 5), `allow_offline_reading` (default false), `screenshot_block` (default false), `pinning` (default false), `jailbreak_block` (default warn) | Read by the app on login |

**Push payload (COM-02, SDC-13):**
- `{ t: "<category>", id: "<notificationId>", l: "<deep link path>", b: <badge> }`, plus a **generic localized alert**: "Action needed", "Approval request", "New campaign".
- The **document title** goes in the visible text only when the document is Public or Internal **and** the tenant enables "show titles in push" (default **off**). Otherwise the text is generic, e.g. "A policy is waiting for your decision".
- iOS uses `mutable-content` + a Notification Service Extension that fetches localized text with the user's token, so text is never in the provider payload.

**On-device storage:**
- Tokens live in Keychain/Keystore only.
- No document bodies are cached unless `allow_offline_reading`. If it's on, they're encrypted with the platform keystore and wiped on logout, revocation or tenant switch.
- Clear the WebView cache on logout.

**AppConfig / managed config keys:** `tenantUrl`, `forceBiometric`, `disableScreenshots`.

## 6. API

| Method & path | Auth | Purpose |
|---|---|---|
| `POST /api/v1/mob/devices` | user | Register `{platform, pushToken, appVersion, osVersion, model, locale}` → `{deviceId}` |
| `PATCH /api/v1/mob/devices/{id}` | user (own) | Token refresh, locale change |
| `DELETE /api/v1/mob/devices/{id}` | user (own) / admin | Revoke (logout or admin action) |
| `GET /api/v1/mob/devices?userId=` | tenant admin | List a user's devices (Users page, M01) |
| `GET /api/v1/mob/config` | user | Tenant mobile policy, feature flags, min supported app version |
| `GET /api/v1/mob/push-text/{notificationId}` | user | Localized title/body for the iOS service extension / Android data message (permission-checked) |
| `/.well-known/apple-app-site-association`, `/.well-known/assetlinks.json` | public | Universal / app links per tenant domain |

**Integration events published:** `Mob.DeviceRegistered`, `Mob.DeviceRevoked`.
**Push delivery:** M21 implements M07's `INotificationChannel` extension point with key `push` and registers it in M07's channel router. M07 calls `SendAsync(rendered, recipient)` for each notification routed to push. M21 subscribes to **no** notification event; the push channel is invoked, not event-driven.
**Consumed:** `Iam.UserDeactivated` (revoke devices), `Ten.TenantSuspended` (block app with suspended screen).

**Minimum app version:** `GET /mob/config` returns `minVersion`. Older apps show a blocking "Update required" screen with a store link.

## 7. Screens (mobile layouts in `apps/web/src/mobile/*`, served inside Capacitor)

Port the five phone frames in `mockup/mobile/index.html` 1:1. Global rules:
- 44 px minimum touch targets, safe-area insets, bottom tab bar
- system back gesture works, and the iOS swipe-back edge mirrors in RTL
- pull-to-refresh on lists
- dark/light follows the system unless the user chose otherwise

**Bottom tab bar (5 tabs):** Tasks (`list-checks`) · Library (`library-big`) · Ask (`sparkles`, hidden if AI is off) · Alerts (`bell`, with badge) · Me (`user`). The active tab is green-dark (green in dark mode).

**a) Sign-in / tenant selection**
- First launch asks for "Your organization's EPMS address" (or a pre-filled MDM `tenantUrl`). It's validated against `/.well-known/epms-tenant`, then opens the system browser for OIDC (SSO/MFA handled by the IdP or Keycloak), then returns to the app.
- Optional biometric enrolment prompt: "Use Face ID to unlock EPMS".
- Errors: unknown domain, tenant suspended, app too old.

**b) My Tasks: home (phone 1)**
- **Hero (dark teal, flush to the edges, under the notch):** date (long, Gregorian + Hijri per tenant setting), "Hi {first name} 👋", three mini stat tiles: **N to acknowledge**, **N overdue**, **N% compliance**.
- **Task list:** each card has a tile (`file-check-2`; red tile if overdue), the title (1 line, truncated), and a due label coloured by urgency ("2 d overdue" red, "Due in 3 d" amber, otherwise muted), plus a chevron that flips in RTL.
- **Task kinds:** read & acknowledge, approve, review outcome (opens a web hint), exception decision (approvers).
- **States:** skeleton cards; empty "You're all caught up" with the `done` illustration; error with retry.

**c) Read & acknowledge (phone 2)**
- Top bar: back arrow (flips in RTL), `POL-IT-0012 · v3.1` (mono, brand colour, LTR), status chip "Published", the title (15 px bold), and a **thin progress bar for read-proof scroll %**.
- Body: the clauses rendered with `doc-body` styles (14 px headings with clause numbers, 12.5–14 px paragraphs, relaxed leading). There's a language switch (EN/ع) when a translation exists, with a fallback notice (LOC-05).
- Attachments are listed with "Open" (counts toward the "open each attachment" read-proof).
- **Sticky bottom bar:** the full-width primary button "I acknowledge". It's **disabled until read-proof is met** (scroll to end, minimum time, attachments). The helper text explains what's missing ("Scroll to the end · 1:20 left"). If a quiz is required, the button reads "Take the quiz" first.
- On tap, the attestation statement shows in a bottom sheet, then **Confirm**. Success shows "Acknowledged ✓", the button turns into a success state, and haptic feedback plays. **Decline** is a secondary link that opens a reason sheet (ATT-05).

**d) Quiz**
- One question per screen, a progress indicator, large radio/checkbox rows, and Next. The result screen shows the score and either pass ("Continue to acknowledge") or fail ("Retry", with N attempts left per ATT-04).

**e) Approval (phone 3)**
- Header: amber `stamp` tile, "Approval needed", due label ("Due tomorrow" in amber).
- Cards:
  1. Doc meta `POL-IT-0012 · v4.0 · Major` (LTR), title, an **AI-label "What changed"** (only shown labelled as AI if the summary was AI-drafted and accepted, AI-10) with the summary text
  2. **Redline cards per changed clause**: `§3.6` with `diff-del` "within 2 hours" and `diff-ins` "within 1 hour"
  3. New clauses: `§3.5 + new` in `diff-ins`
  - "View full document" link
- **Sticky bottom bar:** a two-column grid, **Return** (secondary) and **Approve** (success, `check`). An overflow menu holds Reject and Request info.
- Return, Reject and Request info open a comment sheet; the comment is required for Return/Reject (WF-03).
- Approve shows a confirm sheet with the version hash short form, then records the decision. Biometric re-auth is required if the tenant sets `biometric_required`.
- **SoD:** if the user is the author or an editor, the Approve button is disabled with the explanation "You edited this version, so you can't approve it" (BR-02). The API enforces this as well.

**f) Ask: assistant (phone 4)** (only when the flag is on)
- Header (`surface-2`): violet `sparkles` tile and "Policy assistant".
- Chat bubbles: the user bubble is dark teal; the assistant bubble is white with a hairline. The answer carries an `ai-label` "AI-generated", the text, and **citation chips** (`POL-IT-0012 · §3.6`, LTR) that open the reader at that clause.
- The no-answer state shows "Ask the policy owner" (AI-03).
- Input row: input (placeholder "Ask in English or Arabic…") and a primary send icon button (flips in RTL). Streaming text renders as tokens arrive.

**g) Library and search**
- Search field at the top. Segmented filter "Applicable to me / All I can see" (PRT-03). Category chips, then a result list (title, ID, type chip, effective date). Tapping a result opens the reader. Arabic queries are supported.

**h) Alerts**
- Notification list grouped Today / Earlier, unread dot, and swipe to mark read. Tapping deep-links. Preferences: per-category push on/off and digest (NTF-03); mandatory categories are locked on.

**i) Me**
- Profile (name, title, avatar), language EN/عربي, theme, biometric toggle, push preferences, "My acknowledgments" (PRT-07 list + download personal evidence PDF), devices ("This device", sign out of other devices), About (version, licences), Sign out.

**j) Push notifications (phone 5)**
- Lock-screen examples: "Action needed — A policy is 2 days overdue", "Approval request — A policy is waiting for your decision", "New campaign — Annual Code of Conduct 2026".
- Footer note in the gallery: "Push messages never contain document content".
- Tapping goes through biometric unlock if enabled, then to the exact screen.

**k) System states:** offline banner ("You're offline — showing your last tasks"), suspended tenant, update required, session expired (re-auth preserves the deep link target), jailbreak/root warning (per policy).

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M21-US-01 | As an **employee**, I want to sign in once with my company SSO and unlock with Face ID/fingerprint so that the app is quick and secure. | PRT-06, IAM-01 |
| M21-US-02 | As an **employee**, I want my tasks on the home screen with clear due dates so that I know what to do first. | PRT-01, PRT-06 |
| M21-US-03 | As an **employee**, I want to read a policy and acknowledge it on my phone, including any quiz, so that I can comply anywhere. | PRT-06, ATT-02…04 |
| M21-US-04 | As an **approver**, I want to see what changed and the redline, then approve in one tap, so that I don't hold up the workflow. | WF-10 |
| M21-US-05 | As an **approver**, I want to return or reject with a comment from my phone so that the author gets clear feedback. | WF-03, WF-10 |
| M21-US-06 | As a **user**, I want push notifications that open the exact item, without exposing content on my lock screen. | NTF-01, NTF-05, COM-02 |
| M21-US-07 | As an **employee**, I want to search the library and ask the assistant from my phone so that I get answers on the go. | PRT-06, AI-02 |
| M21-US-08 | As a **user**, I want the app in Arabic with a mirrored layout so that it feels native. | LOC-06 |
| M21-US-09 | As a **tenant admin**, I want to set biometric, lock timeout and offline rules, and revoke devices, so that lost phones don't leak data. | NFR-SEC-01/02 |
| M21-US-10 | As a **new employee**, I want to complete my first attestation in under 2 minutes without training. | NFR-USA-01 |
| M21-US-11 | As the **platform**, I want old app versions blocked when the API changes incompatibly so that users never see broken flows. | NFR-MNT-01 |

## 9. Acceptance criteria

**M21-US-01: sign-in and unlock**
- **Given** a fresh install, **when** the user enters `nour.<domain>`, **then** the system browser opens the tenant's IdP. After MFA, the app shows My Tasks. Tokens are in Keychain/Keystore (verified on a rooted test device: no tokens in plain storage).
- **Given** `biometric_required`, **then** after 5 minutes in the background the app shows a lock screen. Face ID/fingerprint unlocks it, and 3 failures fall back to full re-authentication.
- **Negative:** entering an unknown domain shows "We couldn't find that organization". A suspended tenant shows the suspended screen.

**M21-US-02: tasks**
- **Given** Sara has 5 open attestations (1 overdue), **then** the hero shows "5 to acknowledge · 1 overdue · 71% compliance", and the overdue card has a red tile and "2 d overdue" in red.
- **And** the list matches the web My Tasks for the same user (contract test on the same endpoint).

**M21-US-03: read and attest**
- **Given** read-proof "scroll to end + 60 s", **then** I acknowledge stays disabled until both are met, the progress bar reflects scroll, and the helper text counts down.
- **When** acknowledged, **then** the attestation stores the user, version, language read, timestamp, IP, the user agent `EPMS-iOS/…` or `EPMS-Android/…`, the statement text, and the quiz score (ATT-02).
- **Given** a quiz with pass mark 80% and 2 retries, **then** failing twice blocks acknowledgment and shows "Contact the policy owner". A pass is valid only for that version (BR-21).

**M21-US-04: one-tap approval**
- **Given** a push "Approval request", **when** tapped, **then** after unlock the app opens directly on that approval screen (≤ 2 s on a mid-range device). Tap Approve, then Confirm, and the decision is recorded with `channel=mobile` and the version hash.
- **Given** the approver edited this version, **then** Approve is disabled with the BR-02 message, and a forced API call returns `403 sod_violation`.

**M21-US-05: return/reject**
- **Given** Return, **then** the comment sheet requires at least 1 non-space character before Send is enabled. The author is notified with the comment.

**M21-US-06: push and deep links**
- **Given** a Confidential document approval, **then** the APNs/FCM payload captured in tests contains only `{t, id, l, b}`, and the lock-screen text is generic. No document text or title appears.
- **Given** the tenant enables "show titles in push" and the document is Internal, **then** the title appears via the service extension fetch, never in the provider payload.
- **Given** the user is logged out when tapping a push, **then** after login they land on the target screen (the deep link is preserved).
- **Given** a device token is reported invalid by APNs/FCM, **then** the device is revoked and no further sends are attempted.

**M21-US-07: search and assistant**
- **Given** the Arabic query "كلمة المرور", **then** results include the Password Standard (normalization as in M03).
- **Given** the AI flag is off, **then** the Ask tab is hidden and `/ai/ask` isn't called.
- **Given** an answer, **then** citation chips open the reader scrolled to the cited clause.

**M21-US-08: Arabic**
- **Given** language عربي, **then** the tab order mirrors, chevrons and back arrows flip, text is Almarai, IDs and citation chips stay LTR, and the system back gesture comes from the right edge on iOS.
- **And** VoiceOver and TalkBack read the Arabic labels correctly (manual a11y check recorded).

**M21-US-09: device control**
- **Given** an admin revokes a device in Users › Devices, **then** within 60 s the app's next call returns `401 device_revoked`, local data is wiped, and the login screen shows.
- **Given** `allow_offline_reading = false`, **then** no document bodies persist after the app is killed (filesystem check).
- **Given** `screenshot_block`, **then** Android sets `FLAG_SECURE` and iOS obscures the app switcher snapshot.

**M21-US-10: usability**
- **Given** 8+ first-time employees in a moderated test, **then** median time from push to a completed attestation is < 2 minutes and task success is ≥ 90% (NFR-USA-01), recorded in `docs/` as a verification record.

**M21-US-11: min version**
- **Given** `minVersion` = 1.3.0 and app 1.2.0, **then** a blocking "Update required" screen shows with the store link. Nothing else is reachable.

**General:** every screen has loading/empty/error states (SDC-11). Touch targets ≥ 44 px. Dynamic Type / font scale up to 200% doesn't truncate primary actions. Axe/mobile a11y scanner shows zero serious issues.

## 10. Expected result (demo script)
1. Install the TestFlight / internal-track build. Enter `nour.<domain>` and sign in as Sara (employee) via SSO. Enable Face ID.
2. The home screen matches phone 1: dark-teal hero with 5 / 1 / 71%, task cards.
3. Open the Acceptable Use Policy. Scroll, and the progress bar fills. "I acknowledge" enables, confirm, and see "Acknowledged ✓". The web My Acknowledgments shows the record with an `EPMS-iOS` user agent.
4. Switch to Arabic in Me. The whole app mirrors.
5. As Dr. Faisal (approver), a push "Approval request" arrives with generic text. Tap it, Face ID, the approval screen with what changed and redlines, Approve, confirm. The web tracker shows the step done (`channel=mobile`).
6. As Noura (author of that version), open the same approval. Approve is disabled with the SoD message.
7. As the tenant admin, revoke Sara's device. Sara's app returns to login within a minute and local data is wiped.

## 11. Seed data
- The personas Sara (employee), Dr. Faisal (approver), Noura (author) and Reem (policy admin), with `mockup/data/mock.js` tasks (`myAttest`), the approval task for POL-IT-0012 v4.0, and QA entries for the assistant.
- Tenant mobile policy for Nour: biometric optional, lock 5 min, offline reading off, titles in push off.
- Dev push: Firebase emulator / APNs sandbox keys from the vault. A `push-sink` mock in Compose captures payloads for tests.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Read-proof state machine (scroll, time, attachments); deep-link router (all categories → routes); push payload builder (content-free); min-version comparator |
| Integration | Device register/rotate/revoke; invalid-token auto-revoke; push-text endpoint permission check; deprovision → devices revoked |
| E2E (Playwright mobile emulation on the web build) | Tasks → read → ack; approval approve/return; SoD-disabled state; EN/AR × light/dark at 360 × 780 and 390 × 844 |
| Device E2E (Appium or Maestro on real/emulated iOS + Android) | Login via system browser; biometric lock; push tap → deep link; offline banner; screenshot block; update-required screen |
| Security | MASVS checks: no secrets in the bundle, Keychain/Keystore only, TLS only, no WebView debugging in release, jailbreak/root detection per policy; captured push payloads contain no content |
| Accessibility | VoiceOver/TalkBack run-through of the 5 core flows in EN and AR; font scale 200% |
| Performance | Cold start < 2.5 s on a mid-range Android; push-to-screen < 2 s; bundle size budget (web build < 1.5 MB gzip) |
| Usability | Moderated test (8+ employees, 8+ approvers) per NFR-USA-01 |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass. Device E2E runs in CI on at least one iOS and one Android emulator.
- [ ] iOS (TestFlight) and Android (internal track) builds signed by CI. Store listing assets in EN/AR. Privacy nutrition labels / Data safety form drafted.
- [ ] Universal/app links work for the tenant subdomain and custom domains (M19)
- [ ] D-3 checkpoint recorded: the usability results confirm Capacitor, or trigger the React Native fallback decision
- [ ] Screens reviewed against `mockup/mobile/index.html` by the product owner
