# EPMS build progress
Current: M00 · step C · Dockerfiles, compose extras, then frontend shell (backend kernel committed 2611bea, 77 tests green)
Updated: 2026-12-04

## Environment
- Prerequisites: ✅ except free disk (26 GB on C:, 60 GB recommended) — see qa/env-check.txt
- Docker resources: 9 GB RAM, 4 CPUs (WSL2 backend)
- Toolchain smoke tests passed: docker hello-world, dotnet console build, pnpm + Vite build, Playwright test
- Notes: Docker Compose ships as v5; check-prereqs.ps1 now accepts v2+

## Modules
| Module | Status | Tag | QA report | Open issues |
|---|---|---|---|---|
| M00 Kernel & shell | in-progress | M00-done | qa/M00/qa-report.md | – |
| M01 Identity & access | todo | | | |
| M02 Organization & configuration | todo | | | |
| M03 Library & search | todo | | | |
| M04 Authoring & templates | todo | | | |
| M05 Version control | todo | | | |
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

## Substitutes in use (need real credentials before go-live)
- None yet.

## Known risks
- Low disk space (26 GB free) for the full Compose stack (OpenSearch, Keycloak, ClamAV, Grafana stack).
