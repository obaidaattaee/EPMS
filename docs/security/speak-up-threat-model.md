# Speak-up channel: threat model (M16)

Scope: reporting a concern (named or anonymous) from the app or the public page, following up with a case key, and the investigation workspace.
Method: STRIDE over the data flows below, with the four threats the M16 prompt names (anonymity, insider access, brute force, correlation)
called out. Status: written with M16; to be reviewed by the product owner and the security lead before go-live (see the QA report).

## Assets

1. **Reporter identity of an anonymous report.** The most important asset: it must not be stored, so it can't leak, be subpoenaed or be guessed.
2. **Case content:** description, messages, notes, evidence, finding.
3. **Case keys:** the only credential an anonymous reporter has.
4. **The fact that a person is on a case team** (an insider learns who investigates what).

## Data flows

```
Employee (app, signed in) ──POST /violations/reports──▶ API ──▶ vio.case (+ key hash), kernel.audit_event, outbox
Anyone (public page, no account) ──POST /public/speak-up/reports──▶ API (identity stripped at ingress)
Reporter with key ──POST /public/speak-up/session──▶ API ──▶ HttpOnly cookie (case-bound) ──▶ GET case / POST messages, evidence
Case team (app) ──/violations/cases/*──▶ API ──▶ RLS: only team rows ──▶ every read audited
```

## Threats and controls

### A. Anonymity (de-anonymisation of a reporter)

| Threat | Control | Evidence |
|---|---|---|
| The report row stores who sent it | `reporter_id` NULL and `key_clear` NULL for anonymous reports; the API doesn't even read the signed-in user for them | `VioTests.Anonymous_report_keeps_no_identity_anywhere` |
| The audit trail names the actor | Requests on the private paths run in a privacy scope: audit `actor_type='anonymous'`, `actor_id`, `ip`, `user_agent` NULL; a DB CHECK refuses anything else for anonymous rows | migration `kernel/0004_anonymous_actor.sql`, same test |
| Logs, traces or metrics carry the IP, user agent or user id | `PrivacyMiddleware` replaces the IP by a keyed fingerprint (used only for rate limiting, never stored), removes UA / X-Forwarded-For, and scrubs trace tags; OpenTelemetry enrichment skips private paths | same test (captured logs) |
| Outbox events or notifications carry content or identity | Events carry ids and statuses only; notification templates carry the staff reference or key hint | same test (outbox and `ntf.notification` rows) |
| Timing: the exact submit time links a report to a person seen at a desk | Anonymous `opened_at` is rounded to the hour; the reporter's messages and evidence have no author | same test |
| Uploaded files carry the uploader | `created_by` NULL in the privacy scope. Residual: **file metadata** (EXIF, document author) can identify the reporter. The form text and this model tell users to strip it; automatic stripping is a follow-up (R-M16-2). | |
| The public page loads third-party assets that see the visitor | Fonts are self-hosted; the page makes same-origin requests only; no analytics | E2E `vio.spec.ts` (request hosts) |
| A signed-in browser leaks identity on the public page (cookies, dev headers, bearer tokens) | `IdentitylessIngressMiddleware` refuses any request carrying Authorization, X-Dev-* or an API key (`400 identity_not_accepted`) and drops every cookie except `epms_speakup*` before routing | `VioTests.Public_pages_refuse_any_identity_and_stay_anonymous` |
| Idempotency storage keeps the response (with the key) | Idempotency is skipped on private paths (D-M16-4) | code review |
| Search or the AI assistant surfaces case text | No indexer; architecture test | `Violations_are_never_indexed_for_search` |

### B. Insider access (staff reading cases they shouldn't)

| Threat | Control | Evidence |
|---|---|---|
| A permission is granted to the wrong person | Visibility is by **case-team membership** in Postgres RLS, not by permission: a mis-granted `vio.manage_cases` sees an empty list and 404s | `VioTests.Mis_granted_permission_still_sees_no_cases_and_reads_are_audited`, `Postgres_rls_returns_only_team_cases` |
| Reads leave no trace | Every case read, message read and evidence download writes an audit event (AUD-01) | same test |
| Notes reach the reporter | Notes are a separate table that the reporter-bound RLS policy can't read; the public DTO has no notes field | `Follow_up_shows_messages_but_never_team_notes` |
| Administrators browse cases | Tenant admin has `config.org` (settings) but no case permission; the settings API returns no case content | `Report_validation_and_permission` |
| Database operators read text | Description, messages, notes and findings are encrypted with the tenant key (AES-GCM) | `vio.case` holds ciphertext (test checks the marker is not readable) |
| Removing someone from a team doesn't take effect | Membership is read per request; removal applies on the next call | isolation test |

### C. Brute force on case keys

| Threat | Control | Evidence |
|---|---|---|
| Guessing keys | 40-bit keys (`VC-XXXX-XXXX`, 32-symbol alphabet without look-alikes) instead of the prompt's 30-bit `VC-XXXX-NN` (D-M16-2) | `RulesTests` (format, entropy) |
| Online guessing from one client | 5 failed attempts per client fingerprint per 15 minutes, then `429 case_key_attempts` | `Wrong_keys_get_one_generic_answer_and_are_rate_limited_per_client` |
| Guessing one key from many clients | Per-key lockout after 10 failures, doubling from 15 minutes up to a day | `RulesTests` (lockout) |
| Offline cracking after a DB leak | Keys are stored only as Argon2id (19 MiB, t=2) hashes; the lookup index is an HMAC under a secret derived from the tenant key, not the key | `RulesTests` |
| Telling "wrong key" from "locked" or "other tenant" | One generic 404 `case_key_invalid`, and a dummy Argon2 verification when no row matches so the timing is the same | same integration test |
| Memory exhaustion via many Argon2 checks | At most one derivation per CPU core at a time (memory bound = cores × 19 MiB) | load check (qa/M16) |
| Session theft | HttpOnly, SameSite=Strict, path-scoped cookie bound to one case; 30-minute sliding expiry; CSRF double-submit on every public POST | `Follow_up_shows_messages_but_never_team_notes` (CSRF) |

### D. Correlation (linking an anonymous report to a person from other data)

| Threat | Control | Residual |
|---|---|---|
| Statistics single someone out | Category and document breakdowns merge buckets under k = 3 into "other" | Monthly totals are not bucketed (D-M16-6) |
| The case team guesses the reporter from the text | Out of scope for software; the form tells reporters what to leave out | accepted |
| Network logs at the reverse proxy or WAF keep IPs | EPMS doesn't log them; the deployment guide (M23) must turn off access logs for `/api/v1/public/speak-up/*` and `/api/v1/violations/reports` at the proxy | R-M16-3 (deployment) |
| The named report list shows anonymous ones | `IMyReportsQuery` returns named reports only | `Anonymous_report_keeps_no_identity_anywhere` |

## Residual risks and follow-ups

- **R-M16-1:** OWASP ZAP baseline on `/speak-up/*` was not run in this environment (no ZAP image: disk constraint). Run it in CI (M23).
- **R-M16-2:** EXIF and document-metadata stripping of reporter uploads.
- **R-M16-3:** proxy and WAF access logs must exclude the private paths (deployment guide, M23).
- **R-M16-4:** the per-client attempt limit uses a fingerprint of the source IP; reporters behind one office NAT share it (5 wrong keys per 15 minutes for the whole office). Accepted: legitimate users rarely mistype five times, and the per-key lockout still applies.
