# Module implementation prompts

> **Autonomous build:** start Claude Code with [00-master-goal.md](00-master-goal.md) as the goal. It sets up the Windows machine (`scripts/windows/`), then builds M00→M23 with browser testing and a senior manual QA gate per module, and doesn't stop until the project is complete. The standing rules live in [/CLAUDE.md](../CLAUDE.md).

There is one self-contained prompt per module (M00–M23). Hand a file to an engineer or a coding agent to build that module. The build order, sizes and dependencies are in [docs/13-implementation-roadmap.md](../docs/13-implementation-roadmap.md).

Every prompt has the same 13 sections:
1. Context and required reading
2. Goal
3. Scope (in and out)
4. Dependencies
5. Domain model
6. API and events
7. Screens (ported 1:1 from the mockup)
8. User stories
9. Acceptance criteria (Given/When/Then)
10. Expected result (demo script)
11. Seed data
12. Test plan
13. Definition of done

Shared rules that every prompt assumes and doesn't repeat:
- [docs/12-system-architecture.md](../docs/12-system-architecture.md): architecture, libraries, and the **SDC-01…22** constraints
- [docs/14-module-contracts.md](../docs/14-module-contracts.md): the canonical names of cross-module interfaces and events
- [docs/DESIGN.md](../docs/DESIGN.md): the visual language
- [docs/00-SRS.md](../docs/00-SRS.md): the requirements, which win on behaviour

| Phase | Prompts |
|---|---|
| A. Foundation | [M00](M00-kernel-and-shell.md) · [M01](M01-identity-and-access.md) · [M02](M02-organization-and-configuration.md) |
| B. Document lifecycle | [M03](M03-library-and-search.md) · [M04](M04-authoring-and-templates.md) · [M05](M05-version-control.md) · [M06](M06-bilingual-content.md) · [M07](M07-notifications.md) · [M08](M08-workflow-and-approval.md) · [M09](M09-publishing-and-distribution.md) |
| C. Engagement | [M10](M10-attestation-and-campaigns.md) · [M11](M11-training-and-quizzes.md) · [M12](M12-employee-portal.md) · [M13](M13-review-and-lifecycle.md) |
| D. Compliance | [M14](M14-exceptions-and-waivers.md) · [M15](M15-frameworks-and-mapping.md) · [M16](M16-violation-reporting.md) · [M17](M17-reporting-and-dashboards.md) · [M18](M18-audit-and-evidence.md) |
| E. Platform & reach | [M19](M19-operator-console-and-subscriptions.md) · [M20](M20-integrations-and-public-api.md) · [M21](M21-mobile-apps.md) |
| F. Intelligence | [M22](M22-ai-assistant.md) |
| G. Release | [M23](M23-hardening-and-go-live.md) |
