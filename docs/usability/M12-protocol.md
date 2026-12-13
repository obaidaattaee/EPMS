# M12 usability protocol: first acknowledgment without training (NFR-USA-01)

**Goal.** A new employee completes an acknowledgment without training in under 2 minutes (median), and at least 90% of participants succeed.

**Not CI-gated.** The automated E2E test `prt.spec.ts → timed` checks the same path on every run (under 2 minutes for a scripted user); this protocol measures real people. Results are recorded in the PR of the release that runs the study.

## Participants

- At least 8 per persona: **Employee** (new joiners, under 3 months, no EPMS training), **Manager** (has a team), **Approver** (holds approval tasks).
- Mix of English-first and Arabic-first readers; at least 2 per persona use a phone (360–414 px wide).
- Nobody from the project team, compliance or IT.

## Setup

- Staging tenant seeded with the demo data. Each participant gets their own account with one overdue policy (no quiz) and two more open acknowledgments, and, for Approvers, two approval tasks.
- Facilitator plus note-taker. Screen and audio recording with consent. Think-aloud, no help unless the participant is stuck for 60 seconds (then it counts as a failure for that task).

## Tasks (read aloud, one at a time)

| # | Task | Success | Timed |
|---|---|---|---|
| 1 | "You've just signed in. Find the policy you are late on." | Opens the overdue document from My Tasks (row or Read button) | From the first view of My Tasks to the document page |
| 2 | "Read it and confirm you've read it." | Acknowledgment recorded (done card shown) | From the document page to the done card (the NFR-USA-01 time is task 1 + task 2) |
| 3 | "Read the same policy in Arabic / English." | Switches the content language with the reading toggle | — |
| 4 | "You're unsure what clause 3.3 means for you. Ask the person responsible." | Question sent with the clause selected | From the document page to the toast |
| 5 | "Find all policies that apply to you about information security." | Library, "Applicable to me", the category tile | — |
| 6 (Manager) | "How is your team doing on acknowledgments?" | Opens Team completion from the hero | — |
| 7 (Approver) | "Approve the document waiting for you." | Opens the approval from the Approve tab | — |

## Measures

- Time on task (seconds), success or failure, number of errors (wrong page, wrong button), assists.
- After the session: SUS questionnaire and a single ease question per task (1–7).
- Report per persona and overall: median and 90th percentile time for tasks 1+2, success rate per task, SUS mean, top 5 issues with severity (Blocker / Critical / Major / Minor) and the screen.

## Pass criteria

- Median time for tasks 1+2 below 120 seconds for Employees, and success rate at least 90%.
- No Blocker or Critical issue left open.

## Results

| Date | Release | Persona | n | Median 1+2 | Success | SUS | Notes |
|---|---|---|---|---|---|---|---|
| | | | | | | | |
