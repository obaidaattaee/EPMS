# EPMS: standing instructions for Claude

This repository is built autonomously from **`prompts/00-master-goal.md`**. These rules always apply, including after context compaction.

1. **Resume first.** Before doing anything, read `PROGRESS.md` (if it exists) and continue exactly from its "Current" line. If it doesn't exist, start the master goal at Phase 0.
2. **Never stop until the whole project is complete** (master goal §8). Don't ask "should I continue?". When a module passes its gate, start the next one. The only allowed pauses are a required reboot, or a credential that can't be substituted (master goal §5.3).
3. **Order and sources:** modules M00→M23 per `docs/13-implementation-roadmap.md`. Behaviour comes from `docs/00-SRS.md`, rules from `docs/12-system-architecture.md` (SDC-01…24), names from `docs/14-module-contracts.md`, look from `docs/DESIGN.md` + `mockup/`, and defaults from `docs/15-open-decisions.md`.
4. **Every module ends with:** the full automated suite green, then a browser walk-through of the prompt's demo script with screenshots, then a **senior manual QA report** (`qa/<module>/qa-report.md`, functional + non-functional). Fix all Blocker/Critical/Major issues, retest, commit, tag `<module>-done`, update `PROGRESS.md`.
5. **Hard rules:**
   - no role-name checks, only permissions (SDC-23)
   - every data type importable (SDC-24)
   - English default + Arabic RTL in Almarai
   - no hard-coded UI text
   - no physical left/right CSS
   - never skip or weaken tests
   - never commit secrets
   - work directly on `main` (no other branches); commit and push each finished step. Before every push run `git fetch origin` and confirm `origin/main` is an ancestor of local `main` (no conflict); if not, pull --rebase and resolve first
6. **Windows machine:** use PowerShell 7 (`pwsh`). Prerequisites are checked by `scripts/windows/check-prereqs.ps1`. Line endings are LF (see `.gitattributes`).
7. Keep `PROGRESS.md` current after every step.
