# M09 · Publishing & distribution: senior QA report

| | |
|---|---|
| Module | M09 (`prompts/M09-publishing-and-distribution.md`) |
| Build | `main`, dev stack (API from the working tree, Vite web, Compose Postgres, Valkey, Mailpit, ClamAV, SeaweedFS, OpenSearch 2, Gotenberg 8), 7 Dec 2026 |
| Environment | Windows 11, Docker Desktop, .NET 10, Node 26 / pnpm, Chromium (Playwright) |
| Tester | Senior QA (manual + automated) |
| Verdict | **Pass.** No open Blocker, Critical or Major issues. Everything found in this pass was fixed and retested (§4). |

## 1. Automated suite

| Suite | Result |
|---|---|
| Backend `dotnet test` from `backend/` (unit, architecture, Testcontainers integration) | **785 / 785 passed** (8 min 08 s, fresh Testcontainers). New: `Epms.Modules.Pub.Tests` (25), covering:<br>• the demo audience arithmetic (2,480 − 46 + 38);<br>• excludes winning over includes in any order;<br>• sub-units only when asked;<br>• role, job title, location and person lines;<br>• Everyone leaving external people out;<br>• `Contains` agreeing with the full evaluation;<br>• the Restricted rule and malformed lines;<br>• every gate blocker, the silent rule, future schedules;<br>• the 500 threshold, reading time, acknowledge-by dates and the 10-minute undo window.<br>`PubTests` (15 integration tests), covering:<br>• the seed (publications in force, the Partner Portal, the scheduled STD-PR-0002);<br>• the demo preview (2,472, per-rule deltas, per-unit sum) and 403 without the permission;<br>• the Restricted rule (422 `restricted_requires_explicit`);<br>• publish now with supersede in every language, one event, audit, members, stored attestation settings, the computed next review date and the settings trigger;<br>• the gate (403 for Author and Compliance, review date, mandatory acknowledgment, silent major, empty audience, past schedule, mass confirmation with the exact count, not approved);<br>• LOC-04 both rules;<br>• a minor silent publish (event and audit, no notifications);<br>• the parallel publish race (one publication, 409 for the other);<br>• scheduled publish at 05:00 UTC, idempotent go-live, cancel;<br>• joiner, mover and leaver on dynamic audiences, a frozen audience that does not move, and inactive people not counted;<br>• retire: mass confirmation in the API, pending, undo at minute 7, commit, events, closed members, 409 `undo_window_closed`, audit, still readable;<br>• public links (flag, classification, anonymous read, 404 after the flag is off);<br>• RLS on every `pub` table. |
| Frontend Vitest | **112 passed**: `apps/web` 72 (new `pub.test.ts`, 7: signed deltas, complete and empty rule lines, attribute options, the Restricted attributes and the 500 threshold, next-day scheduling across month, year and leap days, LTR isolation of codes), `packages/ui` 35, `packages/api-client` 5. |
| Typecheck and ESLint (`no-role-checks`, `no-physical-direction`, `i18next/no-literal-string`) | clean in all packages |
| i18n parity | ok, 2,531 keys in EN and AR. The checker is now plural-aware: EN needs `_one` and `_other`, AR needs all six forms, and placeholders are compared per base key. |
| Playwright + axe against the dev stack | **156 / 156 passed** (10.1 min) on a fresh seed. New `pub.spec.ts` (10):<br>• the wizard end to end (rules with live deltas −46 / +38, total 2,4xx, mass box, done screen);<br>• the nothing-to-publish state;<br>• Publish and Retire hidden for the author;<br>• retire → pending chip → undo;<br>• the partner portal (portal name, exactly 2 documents, 404 page);<br>• axe for EN/AR × light/dark on the wizard and the retire modal;<br>• the phone layout. |
| Load | **Pass.** The preview over 27,472 people has p95 60 ms (target < 800 ms). A publish to 25,000 people wrote all 25,000 member rows in 3.7 s (target < 60 s). Details in §5. |

## 2. Demo script walk-through (prompt §10)

The screenshots are in `qa/M09/screens`, produced by `qa/M09/capture.mjs` on a fresh seed.

Run on a fresh seed as Reem Al-Dosari (Policy Administrator), with Noura (author) and the partner user for the portal. All 18 screenshots were reviewed.

| Step | Screens | Result |
|---|---|---|
| 1. Approved PRC-IT-0014 v2.0 shows **Publish** | `01` | ok: Approved chip, Publish in the header actions |
| 2. Timing: schedule 15 Dec 08:00 with the tenant time-zone hint, then back to Now | `02` | ok: hint "Asia/Riyadh", date defaults to tomorrow |
| 3. Audience: Everyone − Interns + IT contractors = **2,472**; per-rule deltas +2,480 / −46 / +38; department donut with a visible legend; dynamic on | `03` | ok |
| 4. Attestation: required, due in 14 days, every major version, reading time, quiz row | `04` | ok |
| 5. Review: tiles (Publish now, 2,472, acknowledge by 21 Dec 2026, Email · In-app), the over-500 box; Publish stays disabled until it is ticked; done screen | `05a`–`05c` | ok: "First version in force" is correct, because PRC-IT-0014 had no earlier published version |
| 6. Retire POL-IT-0012 (reason, affected count, mass confirmation), toast with Undo, "Retirement pending — undo until …" chip; undo restores Published; retire again, expire the window (dev hook), Retired banner, still searchable | `06a`–`06e` | ok |
| 7. Partner portal: portal name in the sidebar, exactly POL-IS-0001 and STD-IS-0004, reading view | `07a`, `07b` | ok |
| 8. Arabic + dark: audience rules, count panel and donut mirror; attestation step; partner portal; phone with the v1.4 scheduled chip | `08a`–`08d` | ok after fix 13 (§4): the chip now shows tenant time (08:00), not browser time |

## 3. Acceptance criteria coverage

| Story | Covered by |
|---|---|
| US-01 Timing | `PubTests` publish now (supersede, one `Pub.VersionPublished`), scheduled (05:00 UTC for 08:00 Riyadh, idempotent go-live, cancel keeps Approved), gate (422 `not_approved`, 403 for Author and Compliance); E2E (Publish and Retire hidden for the author); demo `01`, `02` |
| US-02 Audience | Unit evaluator tests; `PubTests` demo preview (2,472, deltas −46/+38, unit breakdown sums to the total), Restricted rule, inactive people not counted; E2E live count and donut; demo `03` |
| US-03 Dynamic | `PubTests` joiner (`reason = joiner`, `Pub.AudienceMembershipChanged`), mover (IT → Finance), leaver, frozen audience |
| US-04 Notify / silent | Unit silent rule; `PubTests` silent major 422, minor silent (event with `silent = true`, audit, no `document.published` notification); E2E silent switch disabled for a major version |
| US-05 Attestation settings | `PubTests` stored settings returned by `IPublicationReader` (21 days, every 12 months, 300 s reading, quiz), immutability trigger, mandatory acknowledgment, `audience_required`; demo `04` |
| US-06 One published | `PubTests` supersede in every language; parallel race (one row, 409) on the partial unique index |
| US-07 Prerequisites | `PubTests` `review_date_missing` (no date and no frequency), LOC-04 (`translation_not_current:ar` for a policy, none for a procedure), wizard rule shown; Loc tests for the banner rule (M06) |
| US-08 Mass confirm | `PubTests` 422 `mass_confirmation_required` without and with a wrong count, success with 2,480; retire refused without the count; E2E mass box and disabled Publish until ticked; demo `05` |
| US-09 Retire + undo | `PubTests` (reason 422, 403, pending, 409 `retirement_in_progress`, undo at minute 7 with `Pub.RetireUndone`, commit with `Pub.DocumentRetired`, 409 `undo_window_closed`); E2E retire → pending chip → undo; demo `06` |
| US-10 Retired visibility | `PubTests` (document readable after retire, status Retired); demo `06d`, `06e` (banner, still searchable). The acknowledge panel and `409 document_retired` belong to M10 |
| US-11 External portal | `PubTests` (exactly POL-IS-0001 and STD-IS-0004, 404 for anything else, 403 for internal people); E2E portal name and 2 documents, 404 page; demo `07` |
| US-12 Public | `PubTests` (feature off → 404, Internal → 422 `classification_not_public`, Public document → anonymous page, 404 after the flag is off) |
| US-13 Scale | `qa/M09/load.mjs` (§5) |

## 4. Issues found and fixed in this pass

| # | Severity | Issue | Fix | Retest |
|---|---|---|---|---|
| 1 | Blocker | `GET publish-draft` answered 500: the anonymous `version` object had `Label` and `label`, which collide under camelCase JSON | Dropped the raw `Label`; `label` is the display label (`v3.1`) | PubTests, E2E |
| 2 | Critical | A new document could never be published: `review_date_missing` because the next review date only existed for seeded documents (REV-01) | The gate accepts a review frequency; the date is computed at publish as effective date + frequency | PubTests publish now and gate |
| 3 | Major | After a publish, the wizard flipped to the 409 "nothing to publish" state instead of the done screen (invalidation refetched the draft) | The draft query loads once per visit; invalidation skips the draft key | E2E wizard |
| 4 | Major | Document header actions overflowed at 375 px | Header column `max-w-full`, action row wraps | E2E phone, demo `08d` |
| 5 | Major | Rule deltas reversed in RTL (`46−`) | Delta isolated as `dir="ltr"` with a true minus sign | E2E, demo `08a` |
| 6 | Major | Colour contrast failures (axe): green and red deltas, the dark header badge dot | `--success-ink` / `--danger-ink`, dark `.dot` colour | axe EN/AR × light/dark |
| 7 | Major | Arabic bell label did not contain its visible text ("(2)"), so axe failed `label-content-name-mismatch` | Zero, one and two forms carry the bare count | axe AR |
| 8 | Minor | Donut legend clipped and unreadable on the dark panel | Chart legend off; an accessible list legend beside it | demo `03` |
| 9 | Minor | The schedule date defaulted to today, which is already past for 08:00 | Defaults to the next calendar day (`nextDay`, unit tested) | Vitest, demo `02` |
| 10 | Minor | Retire effective date used the UTC date, a day off after 21:00 Riyadh | Local calendar date | Manual |
| 11 | Minor | "vv3.1" in three EN strings | Placeholders now carry the display label | i18n parity, demo |
| 12 | Minor | i18n parity check rejected valid Arabic plurals | Plural-aware checker | `i18n:check` |
| 13 | Minor | The scheduled-publication chip showed browser time (13:00 on a UTC+8 machine for 08:00 Riyadh) | Formatted in the tenant time zone, like notifications | Browser: chip shows 08:00 |
| 14 | Minor | Test isolation: LibTests counted documents created by PubTests | LibTests count seeded documents only | Backend suite |

## 5. Load

`node qa/M09/load.mjs 25000` on the dev stack (Windows, Docker Desktop):

| Check | Target | Result |
|---|---|---|
| Audience preview, 20 sequential calls, Everyone − Interns + group, 27,472 people | p95 < 800 ms | p50 47 ms, **p95 60 ms** |
| Publish to 25,000 people (over `InlineMaterialiseLimit`, so `MaterialiseJob` runs with `unnest` inserts) until `materialising = false` | < 60 s | **25,000 rows in 3.7 s** |

The synthetic users and their rows are removed at the end. Notification fan-out for this many recipients was measured in M07: 25,000 in 13 s.

## 6. Non-functional checks

| Area | Check | Result |
|---|---|---|
| Security | Every endpoint requires `pub.publish`, `pub.retire` or `pub.public_links`; no role names (lint `no-role-checks`); 403 for Author and Compliance; RLS on every `pub` table (PubTests) | ok |
| Security | Public page: only Public documents, feature flag checked on every request, 404 after the flag is off | ok |
| Integrity | One published version per document (partial unique index; the parallel race gives one 201 and one 409); publication settings immutable (trigger); every action audited | ok |
| Reliability | Scheduled go-live and retirement commit are idempotent jobs; joiner, mover and leaver handlers run as outbox jobs | ok |
| Performance | §5 | ok |
| Accessibility | axe clean on the wizard, retire modal and portal in EN/AR × light/dark | ok |
| i18n / RTL | No literal strings (lint); logical CSS only (lint); Almarai in Arabic; codes and deltas isolated LTR; tenant-time dates | ok |
| Responsive | 375 px: header actions wrap, wizard steps stack, no horizontal scroll | ok |

## 7. Open items

- The attestation campaign link and the quiz picker are placeholders until M10 (D-M09-11). The acknowledge panel and `409 document_retired` on retired documents also belong to M10.
- In Arabic, the scheduled chip reads "الإصدار v1.4" while the header shows "الإصدار 1.3". The API returns the display label. Cosmetic; left for the M10 label pass.
