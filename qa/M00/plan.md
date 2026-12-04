# M00 plan — Kernel, platform skeleton and app shell

## Build order (each step ends with green tests and a commit)
1. **Monorepo skeleton**: `pnpm-workspace.yaml`, `turbo.json`, root `package.json`, `packages/config` (tsconfig, eslint), `backend/Epms.sln`.
2. **Shared permission data**: `packages/permissions/templates.json`, a checked-in copy of SRS §10 (template → permission → scope). Read by the backend seeder (dev identities) and the frontend nav tests.
3. **Backend kernel** (`Epms.Kernel`):
   - tenancy: subdomain resolver, `ITenantContext`, mismatch → 403 `tenant_mismatch`
   - EF Core + Npgsql: `SET LOCAL app.tenant_id` per transaction, global filters
   - SQL migrations: `kernel` schema, RLS policies, the three Postgres roles, audit append-only trigger
   - `IAuditWriter` + hash chain + `IAuditChainVerifier`
   - `IOutbox`, dispatcher, `inbox_dedup`, retries
   - Problem Details (RFC 9457) with `code`, `traceId` and localized field errors
   - cursor pagination, `Idempotency-Key`, ETag/If-Match, rate limiting (Valkey)
   - `IPermissionService` + `[RequirePermission]` + scope helpers; dev identity headers
   - `IFeatureFlags`, `IClock`, `ICalendar`, `INotifier` (log), `IAiGateway` (disabled)
   - `IJobScheduler` (Hangfire), `IFileService` (S3 + ClamAV + DEK), `ISearchIndexer`/`ISearchQuery` (OpenSearch)
   - `IImportPipeline` / `IImporter`
4. **Sample module**: five folders, items CRUD, importer, event handler.
5. **Host**: `role=api|worker`, health probes, OpenAPI + Scalar, OpenTelemetry, seeder command.
6. **Tests**: unit, integration (Testcontainers), architecture tests (NetArchTest), cross-tenant sweep.
7. **Frontend**: `packages/ui` (tokens, components), `packages/i18n`, `apps/web` shell (sidebar, header, toggles, states, modal host, toasts), `/dev/design-kit`, `/dev/sample`, ESLint rules (`epms/no-role-checks`, physical-direction ban, literal strings), i18n parity script.
8. **Compose stack**: all services, seed on start, self-hosted fonts.
9. **CI + Helm skeleton**: GitHub Actions workflow, `deploy/helm/epms`.
10. **Verify**: full suite, Playwright E2E + axe, browser demo with screenshots, QA report.

## Contracts exposed
`ITenantContext`, `IPermissionService`, `IAuditWriter`, `IAuditChainVerifier`, `IOutbox`, `IIntegrationEventHandler<T>`, `IJobScheduler`, `IFileService`, `ISearchIndexer`, `ISearchQuery`, `IFeatureFlags`, `IClock`, `ICalendar`, `INotifier`, `IAiGateway`, `IImportPipeline`, `IImporter`. Events: `Kernel.FileScanned`, `Kernel.FileRejected`, `Kernel.ImportCompleted`.

## Contracts consumed
None.
