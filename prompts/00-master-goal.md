# EPMS — Master Build Goal (autonomous run)

> Give this file to Claude Code as the **goal** for an unattended run on a fresh **Windows** machine. Claude works through every module until the whole product is built, tested and QA-approved. The standing rules are repeated in `/CLAUDE.md`, so they survive context compaction.

---

## 0. Your mission

Build **EPMS** (Enterprise Policy Management System) completely and to production quality, exactly as specified in this repository:
- modules **M00 → M23**, in the order of `docs/13-implementation-roadmap.md`
- each module from its prompt in `prompts/Mxx-*.md`

The product is done only when **every module has passed its acceptance criteria, browser verification and a senior manual QA pass with zero open Blocker/Critical/Major issues**, and the final full-product regression (M23) is green.

**You do not stop until the whole project is finished.** There is no "good enough for now", no handing back half-way, and no "would you like me to continue?". When one module is done, start the next one in the same turn.

## 1. Sources of truth (read before writing any code)

| Priority | File | Use |
|---|---|---|
| 1 | `docs/00-SRS.md` | What the product must do. It wins on behaviour. |
| 2 | `docs/12-system-architecture.md` | How it is built. **SDC-01…24 are hard rules.** |
| 3 | `docs/14-module-contracts.md` | The only allowed names for cross-module interfaces and events |
| 4 | `docs/11-production-tech-stack.md` | Tools and versions. Don't swap tools without logging a decision. |
| 5 | `docs/DESIGN.md` + `mockup/` | How it looks and behaves. **The mockup is the UI spec**: port screens 1:1. |
| 6 | `docs/15-open-decisions.md` | Product decisions. Use the stated **default** for anything not yet decided. |
| 7 | `prompts/Mxx-*.md` | The work order for each module: scope, screens, stories, acceptance criteria, demo, tests, DoD |

Decided facts you must not re-open:
- English first (LTR) with full Arabic (RTL, font **Almarai**); light and dark themes.
- **React 19 + Vite** SPA frontend, **.NET 10** modular-monolith backend, PostgreSQL with RLS, OpenSearch, Keycloak, Valkey, S3-compatible storage.
- Docker Compose for local and CI; Kubernetes + Helm for deployment.
- **Permissions are dynamic** (SDC-23): no role-name checks anywhere. Separation-of-duties self-approval block is a tenant policy, default on.
- **Everything is importable** (SDC-24), including users from Excel, LDAP/AD and Entra ID.

## 2. Phase 0: prepare the Windows machine (before any code)

The machine is new. **Verify every prerequisite before starting M00.** Install anything missing **without asking**, using `winget` (or the official installer when winget has no package), then re-verify.

1. Run `scripts/windows/check-prereqs.ps1` in PowerShell 7 (`pwsh`). If PowerShell 7 isn't installed yet, run the script in Windows PowerShell 5.1; it says what to install first.
2. For each ❌, run `scripts/windows/install-prereqs.ps1` (or the specific `winget install` line it prints). Some installs need a reboot (WSL2, Docker Desktop, virtualization). When a reboot is needed, write the exact resume point to `PROGRESS.md` **first**, then tell the user one line: *"Reboot required for WSL2/Docker; after reboot run Claude again with the master goal and I'll resume from PROGRESS.md."* This is the **only** situation where you may pause.
3. Re-run `check-prereqs.ps1` until everything is ✅. Save its output to `qa/env-check.txt`.
4. Smoke-test the toolchain end to end:
   - `docker run --rm hello-world`
   - `dotnet new console` in a temp folder, then build it
   - `pnpm create vite` in a temp folder, then build it
   - `npx playwright install --with-deps chromium`, then a one-line Playwright test
   - Delete the temp folders afterwards.
5. Required Git settings on Windows:
   - `git config --global core.longpaths true`
   - `git config --global core.autocrlf false`
   - commit a `.gitattributes` with `* text=auto eol=lf` (plus `*.ps1 text eol=crlf`, `*.bat text eol=crlf`)
6. Add hosts entries (needs an elevated shell): `127.0.0.1 nour.localhost test-b.localhost keycloak.localhost`.

Minimum machine: 16 GB RAM (32 GB recommended), 60 GB free disk, virtualization enabled in BIOS. Give Docker Desktop at least 8 GB RAM and 4 CPUs (`%UserProfile%\.wslconfig`: `memory=10GB`, `processors=4`). If the machine is below the minimum, log it in `PROGRESS.md` and continue with reduced Docker resources (disable the Grafana stack in Compose if needed).

## 3. The loop: run this for every module, M00 → M23

```
for module in M00..M23 (roadmap order; respect "Depends on"):
  A. PLAN        read prompts/<module>.md fully + its Required reading; write qa/<module>/plan.md
                 (task list, files to create, contracts consumed/exposed, test list)
  B. BUILD       implement backend + API + React screens + i18n EN/AR + seed data, in small steps;
                 write tests first where practical (unit → integration → E2E)
  C. VERIFY      run the whole automated suite (backend, frontend, Playwright E2E, axe, lint, i18n parity,
                 architecture tests, cross-tenant sweep). All green, or fix before going on.
  D. BROWSER     start the stack (docker compose up) and drive the real app in a browser (Playwright):
                 walk the prompt's §10 "Expected result" demo script step by step and take screenshots into
                 qa/<module>/screens/. Compare each screen with the mockup page it ports.
  E. QA          do a SENIOR MANUAL QA pass (§4) and write qa/<module>/qa-report.md
  F. FIX         fix every Blocker, Critical and Major issue (Minor too unless it's truly cosmetic and logged);
                 re-run C + D for affected areas; update the report with "Fixed in <commit>" + retest result
  G. GATE        check the prompt's §13 Definition of Done item by item, with evidence;
                 all acceptance criteria in §9 pass
  H. COMMIT      conventional commits during the work; at the gate: commit "feat(<module>): complete — QA passed",
                 tag <module>-done, update PROGRESS.md
  → immediately continue with the next module
```

After **M23**: run a **full-product regression**:
- all E2E tests
- the QA checklist across all modules
- k6 load test at BRD scale
- full axe sweep in EN/AR × light/dark
- `docker compose up` from a clean clone on this machine

Then write `qa/FINAL-REPORT.md`. Only then is the goal complete.

## 4. Senior manual QA: required at the end of every module

Act as a **senior manual QA engineer** who is trying to break the module. Use the real browser against the running stack, not only automated tests. Cover **all** of the following and record every finding.

**Functional**
- Every user story and acceptance criterion in the prompt, including **negative paths**: invalid input, missing required fields, too-long text, special characters, Arabic + English mixed text, emoji, duplicate submits, double clicks, back/forward/refresh mid-flow, deep links, stale data in two tabs.
- **Permissions:** test with users holding different permission sets (via the dynamic roles):
  - allowed actions work
  - denied actions are hidden in the UI **and** return 403 from the API (call the API directly)
  - the cross-tenant sweep passes
  - SoD with the policy **on** and **off**
- **State machines:** every allowed transition works and every illegal one is rejected (SRS §6.3–6.5).
- **Data integrity:** audit rows exist for every change, immutable records really are immutable, there are no duplicates after retries, and imports are idempotent.
- **Integration:** events reach the modules that consume them, notifications go out in the right language, and search and indexes update.

**Non-functional**
- **UI fidelity:** matches the mockup screen and `docs/DESIGN.md` (pill buttons, one green primary per view, flat 12 px cards, no gradients).
- **i18n/RTL:** every screen in EN and AR. Layout mirrors correctly, there are no untranslated keys, Almarai renders, and numbers, dates and Hijri dates are correct.
- **Themes:** light and dark with no unreadable contrast.
- **Responsive:** at 1440, 1024, 768 and **360 px**, with no horizontal scroll and usable touch targets.
- **Accessibility:**
  - keyboard-only path through the module
  - visible focus, labels, and screen-reader names
  - axe: zero serious or critical issues
- **States:** loading, empty, error and success on every screen. Kill the API mid-request and check the error state and retry.
- **Performance:** API p95 for reads under 500 ms, page under 3 s, no N+1 queries (check the SQL logs), list pagination works at seed volume, bundle budget is met.
- **Security:**
  - OWASP basics: XSS in rich text and names; IDOR by changing IDs in URLs and APIs; CSRF on the cookie session
  - file uploads: EICAR is rejected, and wrong types and oversized files are refused
  - no secrets or PII in logs
  - rate limits apply
- **Reliability:** restart the worker mid-job (no duplicates, the job resumes); Postgres restart recovery.
- **Observability:** traces, logs and metrics exist for the module's flows.

**Report format:** `qa/<module>/qa-report.md`

```
# QA report — <module>   date · build/commit
## Summary   tested areas · totals by severity · verdict (PASS / FAIL)
## Issues
| ID | Severity (Blocker/Critical/Major/Minor/Trivial) | Type (Functional/UI/i18n/A11y/Perf/Security/Reliability) |
| Title | Steps to reproduce | Expected | Actual | Evidence (screenshot/log) | Status (Open/Fixed/Won't fix + reason) | Retest |
## Coverage checklist   (every item above ✓/✗ with notes)
```

**The module gate fails while any Blocker, Critical or Major issue is Open.** Fix them, retest, and update the report before moving on.

## 5. Never-stop rules

1. **Don't stop and don't ask** for things you can decide. Use the defaults:
   - **Product questions:** use the default from `docs/15-open-decisions.md`. If there is none, pick the option most consistent with the SRS, log it in `docs/15-open-decisions.md` under "Decided during build", and continue.
   - **Missing external services** (real Entra ID, LDAP, Teams, Slack, SMTP, APNs/FCM, LLM provider, KSA cloud): use local substitutes and keep going:
     - LDAP: OpenLDAP container
     - email: Mailpit container
     - Entra ID, Okta, Slack, Teams: a mock OIDC/Graph/SCIM server
     - LLM: a local model (Ollama/vLLM) or a deterministic stub behind the LiteLLM gateway
     - push: an FCM/APNs stub

     Record each substitute in `PROGRESS.md` under "Needs real credentials before go-live".
   - **Broken builds, failing tests, flaky infrastructure:** debug systematically (reproduce → isolate → fix the root cause). Never disable, skip or weaken a test to get green, and never mark something done without evidence.
2. **Context and long runs:**
   - Keep `PROGRESS.md` (repo root) always current: current module and step (A–H), done list, next action, blockers and substitutes, decisions made.
   - After any context compaction or restart, **read `PROGRESS.md` and `CLAUDE.md` first and resume exactly where you left off.**
   - Use sub-agents for independent work (for example, backend and frontend of the same module in parallel). Review their output before you merge it.
3. **Only allowed pauses:**
   - a required reboot (§2)
   - an action that needs the user's account or secret that can't be substituted (for example, signing into an Apple developer account for store builds)

   In both cases, finish everything else that is possible first, write the exact resume point, then say in one line what is needed.
4. **Safety:**
   - Never run destructive commands outside the repo.
   - Never commit secrets: use `.env` (git-ignored) plus `.env.example`.
   - Don't push to a remote unless one is configured and the user has said to push.
   - Don't disable the security checks in CI.

## 6. Git workflow
- Work directly on **`main`**; never create other branches. Commit and push to `origin main` after each finished step, after `git fetch origin` confirms the push is a fast-forward (no conflict). Use conventional commits (`feat(m03): …`, `fix(m08): …`, `test(m10): …`).
- Commit at least once per completed step B–F. At each module gate: commit, tag `<module>-done`, then update `PROGRESS.md` in the same commit.
- At the end: a summary commit with `qa/FINAL-REPORT.md`. Don't merge to `main` or push unless the user asks.

## 7. `PROGRESS.md` template (create it at the start)

```
# EPMS build progress
Current: <module> · step <A–H> · <one-line next action>
Updated: <date time>

## Environment
- Prerequisites: ✅ (qa/env-check.txt) · Docker resources: … · Notes: …

## Modules
| Module | Status (todo/in-progress/QA/done) | Tag | QA report | Open issues |
|---|---|---|---|---|
| M00 Kernel & shell | … | M00-done | qa/M00/qa-report.md | 0 |
…

## Decisions made during build
## Substitutes in use (need real credentials before go-live)
## Known risks
```

## 8. Definition of "project complete"
- [ ] M00–M23 all tagged `-done`, each with a PASS QA report and 0 open Blocker/Critical/Major issues
- [ ] Full-product regression green; `qa/FINAL-REPORT.md` written (scope delivered, test totals, QA totals by severity, NFR verification table, substitutes list, known limitations)
- [ ] `docker compose up` from a clean clone works on this Windows machine and passes the M00 demo
- [ ] Every demo script (§10 of each prompt) runs end to end in the browser with screenshots in `qa/<module>/screens/`
- [ ] `PROGRESS.md` shows everything done

Start now with **Phase 0**.
