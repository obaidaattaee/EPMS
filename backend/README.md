# EPMS backend

A .NET 10 modular monolith. One image (`epms-backend`) runs as `api`, `worker` or a one-off command, chosen by `EPMS_ROLE` and the first argument.

```
backend/
  src/Epms.Host/                 entry point: Program, HostSetup, HostCommands (migrate, seed)
  src/Epms.Kernel/               tenancy (RLS), security, audit chain, outbox, files, crypto, search, imports, API helpers
  src/Modules/Epms.Modules.*/    business modules (Sample is the template)
  tests/Epms.Kernel.Tests/       unit + integration (Testcontainers Postgres and Valkey)
  tests/Epms.Architecture.Tests/ module boundaries, licences, no role-name checks (SDC-23)
  tests/Epms.Modules.*.Tests/    per-module tests
```

## Run locally

```powershell
docker compose -f deploy/compose/docker-compose.yml up -d postgres valkey seaweedfs clamav
dotnet run --project backend/src/Epms.Host -- migrate   # SQL-first migrations, all modules
dotnet run --project backend/src/Epms.Host -- seed      # migrate + tenants nour/test-b + demo data
dotnet run --project backend/src/Epms.Host              # API on http://nour.localhost:8080, docs at /docs
```

In Development, `Epms:DevAuth` accepts `X-Dev-User` (u01…u12) and optional `X-Dev-Permissions` / `X-Dev-Roles` headers instead of Keycloak. The tenant comes from the host name (`nour.localhost`, `test-b.localhost`).

## Tests

```powershell
cd backend                                        # global.json here selects Microsoft.Testing.Platform
dotnet test                                       # everything (Docker must be running for Testcontainers)
dotnet test --filter-not-namespace "*Integration*" # fast, no containers
```

Stop any running API first, because it locks the build output on Windows.

## New-module checklist

Copy `Epms.Modules.Sample` and rename. A module is done when every item holds:

1. **Project** `src/Modules/Epms.Modules.<Name>` with the five folders `Domain`, `Application`, `Infrastructure`, `Endpoints` and `Contracts` (architecture test). Reference it from `Epms.Host.csproj` and add it to the `modules` list in `Program.cs`.
2. **Key and schema**: `IModule.Key` is the short key from `docs/14-module-contracts.md`. The module owns one Postgres schema with the same name.
3. **Migrations** are plain SQL in `Migrations/NNNN_<name>.sql`, embedded (`<EmbeddedResource Include="Migrations\*.sql" />`). Every tenant table has `tenant_id uuid not null`, `ENABLE` + `FORCE ROW LEVEL SECURITY`, and the `tenant_isolation` policy on `current_setting('app.tenant_id')`. Grant to `epms_app` only what is needed.
4. **DbContext** is configured with `ModuleDbContextOptions.Configure(o, sp)` so it uses the tenant-scoped connection. Never open your own connection.
5. **Writes** go through `IUnitOfWork.ExecuteAsync`. In the same transaction, call `IAuditWriter.Record(...)` for every state change and `IOutbox.Publish(...)` for every integration event.
6. **Contracts** hold only DTOs, requests, integration events (`[IntegrationEvent("<Module>.<Event>")]`) and permission constants. Other modules may reference `Contracts` and nothing else.
7. **Permissions**: endpoints use `RequirePermission(...)` with keys from `docs/14-module-contracts.md`, declared as constants in the module's Contracts and mirrored in `packages/permissions`. Never compare role names (SDC-23).
8. **Endpoints** live under `/api/v1/<key>`. Lists return `Page<T>` with cursor paging (`Cursor`). Mutations accept `Idempotency-Key`. Errors are RFC 9457 problem details. Validators label fields in English and Arabic with `.Label(en, ar)`.
9. **Import** (SDC-24): every data type registers an `IImporter` (template columns, `Validate`, `NaturalKey`, upsert) with an import permission.
10. **Events** are registered in `RegisterEvents`. Handlers are idempotent (the outbox may deliver more than once).
11. **Seed**: `SeedAsync` is idempotent and runs per tenant.
12. **Tests**: domain unit tests, validator tests, an integration test proving tenant isolation (tenant B cannot read A), and a 403 test for a missing permission.

## Identity and access contracts (M01)

Other modules use these from `Epms.Modules.Iam.Contracts`. They never check role names: only permission keys (SDC-23).

### `IScopeEvaluator`: who may see a record

One set of rules (own, assigned, team, audience, classification) in three forms: an in-memory check, a SQL fragment and an OpenSearch filter, so lists, detail pages and search agree.

```csharp
// Detail page: may the current user open this document?
var ok = await scopes.CanSeeAsync("doc.view_drafts", new ResourceScope(OwnerId: doc.OwnerId, AssigneeIds: doc.Reviewers,
    AudienceUserIds: doc.Audience, Classification: doc.Classification), ct);
if (!ok) throw new NotFoundException(); // don't reveal that it exists

// List: append the same rule to the query.
var f = await scopes.BuildSqlFilterAsync("doc.view_drafts", new ScopeColumns(Owner: "d.owner_id", Assignees: "d.reviewer_ids"), ct);
var sql = $"SELECT … FROM doc.document d WHERE d.status = 'draft' AND ({f.Sql})"; // f.Parameters go with it

// Search: the same rule as an OpenSearch bool filter.
var filter = await scopes.BuildSearchFilterAsync("doc.view_published", new ScopeColumns(), ct);
```

Restricted records are visible only through explicit audience assignment; holding a role is not enough (BR-11).

### `ISeparationOfDuties`: may this person approve?

```csharp
var check = await sod.CheckCanApproveAsync(approverId, version.EditorIds, ct);
if (!check.Allowed) { /* refuse; the workflow module (M08) registers its own error code and shows check.Reason */ }

var exc = await sod.CheckCanApproveExceptionAsync(approverId, request.RequesterId, otherApproverInChain: chain.Count > 1, ct);
```

Every decision is audited, including when a tenant has turned the policy off (it is then allowed but flagged in approval reports).

### `IUserDirectory`: people, managers and teams

```csharp
var owner = await users.GetAsync(doc.OwnerId, ct);                       // display name EN/AR, unit, avatar colour
var manager = await users.GetManagerAsync(requesterId, ct);              // for exception routing
var team = await users.ReportsOfAsync(managerId, ct);                    // direct and indirect reports (team scope)
var approvers = await users.ListByPermissionAsync("wf.review_approve", ct); // never "users with role X"
```

`FindAsync` backs people pickers; external users get 403 from `/iam/users/lookup` so they can't list the organization.

### Other M01 contracts

- `IUserProvisioning.UpsertAsync`: JIT sign-in, SCIM, HR sync and the `iam.users` importer all create or update people through it.
- `IPermissionCatalogue`: permission keys, groups, EN/AR labels and the scopes each permission allows.
- `IIdentityAdmin`: pushes the security policy and identity providers to Keycloak, inside the saving transaction (`KeycloakIdentityAdmin`; no-op when `Epms:KeycloakAdmin` isn't configured).
- Import options: an importer can read per-job options (e.g. assignment rules) from the scoped `ImportContext`; the wizard sets them with `PUT /api/v1/kernel/imports/{id}/options`.
