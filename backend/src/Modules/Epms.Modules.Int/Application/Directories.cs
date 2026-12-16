using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

public sealed record DirectoryRulesDto(IReadOnlyList<GroupRoleRule> GroupRoles, IReadOnlyList<GroupGroupRule> GroupGroups, string? DefaultRoleKey,
    bool DeactivateOnRemoval, string? ScopeFilter);

public sealed record DirectoryScheduleDto(string Mode, string? At);

public sealed record DirRunDto(Guid Id, string Trigger, bool DryRun, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status, int Created, int Updated,
    int Deactivated, int Errors);

public sealed record DirectoryDto(Guid Id, string Kind, string Name, string Status, JsonObject Config, IReadOnlyList<string> SecretsSet,
    IReadOnlyDictionary<string, string> Mapping, DirectoryRulesDto Rules, DirectoryScheduleDto Schedule, bool Federation, DateTimeOffset? LastSyncAt,
    string? LastError, DirRunDto? LastRun);

public sealed record DirectoryKindDto(string Kind, bool AvailableInDeployment);

public sealed record DirectoryList(IReadOnlyList<DirectoryDto> Items, IReadOnlyList<DirectoryKindDto> Kinds);

public sealed record DirectoryRequest(string? Kind, string? Name, JsonObject? Config, Dictionary<string, string>? Secrets, Dictionary<string, string>? Mapping,
    DirectoryRulesDto? Rules, DirectoryScheduleDto? Schedule, bool? Federation);

public sealed record DirectoryTestDto(bool Ok, string? Code, string? Message, int? SampleUsers);

/// <summary>Per-kind connection fields (secrets apart). Types: string, host, url, int, bool.</summary>
internal static class DirectorySpec
{
    public static readonly IReadOnlyDictionary<string, (string Name, string Type, bool Required)[]> Config = new Dictionary<string, (string, string, bool)[]>
    {
        [DirectoryKinds.Ldap] = [("host", "host", true), ("port", "int", false), ("ldaps", "bool", false), ("bindDn", "string", true), ("baseDn", "string", true),
            ("userFilter", "string", false), ("groupFilter", "string", false)],
        [DirectoryKinds.Entra] = [("azureTenantId", "string", true), ("clientId", "string", true), ("groupId", "string", false)],
        [DirectoryKinds.Okta] = [("orgUrl", "url", true), ("groupId", "string", false)],
        [DirectoryKinds.Google] = [("adminEmail", "string", true), ("domain", "string", true), ("groupKey", "string", false)],
    };

    public static readonly IReadOnlyDictionary<string, string[]> Secrets = new Dictionary<string, string[]>
    {
        [DirectoryKinds.Ldap] = ["bindPassword"], [DirectoryKinds.Entra] = ["clientSecret"], [DirectoryKinds.Okta] = ["apiToken"],
        [DirectoryKinds.Google] = ["serviceAccountKey"],
    };

    /// <summary>The config key that names the scope group of a kind (members outside it leave scope).</summary>
    public static string? ScopeGroupKey(string kind) => kind switch { DirectoryKinds.Entra => "groupId", DirectoryKinds.Google => "groupKey", _ => null };
}

/// <summary>Directory connectors (§6.2, §7.2b): settings with secrets in the vault substitute, test, dry run, sync and history.</summary>
internal sealed class DirectoryService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, SecretBox secrets,
    IOutboundHttp outbound, IOptions<IntOptions> options, IEnumerable<IDirectoryConnector> connectors, IPermissionService permissions, RoleTemplates templates,
    IUserDirectory users, DirectorySync sync, IOrgDirectory orgDirectory)
{
    public async Task<DirectoryList> ListAsync(CancellationToken ct)
    {
        access.RequireDirectories();
        var rows = await db.Directories.AsNoTracking().OrderBy(d => d.CreatedAt).ToListAsync(ct);
        var items = new List<DirectoryDto>();
        foreach (var r in rows) items.Add(await ToDtoAsync(r, ct));
        return new DirectoryList(items, DirectoryKinds.All.Select(k => new DirectoryKindDto(k, Available(k))).ToList());
    }

    public async Task<DirectoryDto> CreateAsync(DirectoryRequest body, CancellationToken ct) => await SaveAsync(null, body, ct);

    public async Task<DirectoryDto> UpdateAsync(Guid id, DirectoryRequest body, CancellationToken ct) => await SaveAsync(id, body, ct);

    private async Task<DirectoryDto> SaveAsync(Guid? id, DirectoryRequest body, CancellationToken ct)
    {
        access.RequireDirectories();
        var existing = id is { } x ? await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == x, ct) ?? throw new NotFoundException("directory_not_found") : null;
        var kind = existing?.Kind ?? body.Kind ?? "";
        if (!DirectoryKinds.All.Contains(kind)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["kind"] = ["invalid"] });
        if (!Available(kind)) throw new ConflictException("unavailable_in_deployment");
        var errors = new Dictionary<string, string[]>();
        var name = (body.Name ?? existing?.Name ?? "").Trim();
        if (name.Length is < 1 or > 120) errors["name"] = ["required"];
        var config = await ValidateConfigAsync(kind, body.Config ?? (existing is null ? [] : JsonCfg.Parse(existing.Config)), errors, ct);
        var mapping = body.Mapping ?? (existing is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(existing.Mapping) ?? []);
        foreach (var k in mapping.Keys.Where(k => !DirectoryFields.All.Contains(k))) errors[$"mapping.{k}"] = ["unknown_field"];
        var rulesDto = body.Rules ?? (existing is null ? new DirectoryRulesDto([], [], null, false, null) : ReadRules(existing.Rules));
        var schedule = body.Schedule is { } s ? new DirectorySchedule(s.Mode, s.At) : existing is null ? DirectorySchedule.Manual : ReadSchedule(existing.Schedule);
        if (!schedule.IsValid) errors["schedule"] = ["invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await CheckGrantableAsync(rulesDto, ct);
        await CheckGroupsOwnedAsync(existing?.Id, rulesDto, ct);

        var row = await uow.ExecuteAsync(async c =>
        {
            var r = id is { } rid ? await db.Directories.FirstAsync(d => d.Id == rid, c) : null;
            var now = clock.UtcNow;
            var created = r is null;
            if (created && await db.Directories.AnyAsync(d => d.Kind == kind, c)) throw new ConflictException("directory_exists");
            r ??= new DirectoryConnectorRow { Id = Guid.CreateVersion7(), Kind = kind, CreatedAt = now, CreatedBy = access.MeOrNull, Status = ConnectorStatus.NotConnected };
            var before = created ? null : Snapshot(r);
            var (blob, set) = await secrets.MergeAsync(r.SecretEnc, body.Secrets, DirectorySpec.Secrets[kind], c);
            (r.Name, r.Config, r.SecretEnc, r.SecretsSet, r.Mapping, r.Rules, r.Schedule, r.Federation, r.UpdatedAt) =
                (name, config.ToJsonString(), blob, set, JsonSerializer.Serialize(mapping), JsonSerializer.Serialize(rulesDto, JsonCfg.Web),
                    JsonSerializer.Serialize(new DirectoryScheduleDto(schedule.Mode, schedule.At), JsonCfg.Web), body.Federation ?? r.Federation, now);
            if (created) db.Directories.Add(r);
            audit.Record(created ? "int.directory.created" : "int.directory.updated", "int.directory", r.Id.ToString(), before, Snapshot(r));
            return r;
        }, ct);
        return await ToDtoAsync(row, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        access.RequireDirectories();
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Directories.FirstOrDefaultAsync(d => d.Id == id, c) ?? throw new NotFoundException("directory_not_found");
            await db.DirectoryMembers.Where(m => m.ConnectorId == id).ExecuteDeleteAsync(c);
            await db.DirectoryRuns.Where(m => m.ConnectorId == id).ExecuteDeleteAsync(c);
            await db.DirectoryGroups.Where(m => m.ConnectorId == id).ExecuteDeleteAsync(c);
            db.Directories.Remove(r);
            audit.Record("int.directory.deleted", "int.directory", r.Id.ToString(), before: Snapshot(r));
        }, ct);
    }

    public async Task<DirectoryTestDto> TestAsync(Guid id, CancellationToken ct)
    {
        access.RequireDirectories();
        var r = await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("directory_not_found");
        if (!Available(r.Kind)) return new DirectoryTestDto(false, "unavailable_in_deployment", null, null);
        DirectoryTestDto result;
        try
        {
            var t = await connectors.First(k => k.Kind == r.Kind).TestConnectionAsync(await sync.ConnectionAsync(r, ct), ct);
            result = new DirectoryTestDto(t.Ok, t.Code, t.Message, t.SampleUsers);
        }
        catch (Exception e) when (DirectorySync.SafeCode(e) is { } code) { result = new DirectoryTestDto(false, code, (e as DirectoryException)?.Message is { } m && m != code ? m : null, null); }
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Directories.FirstAsync(d => d.Id == id, c);
            (row.Status, row.LastError) = result.Ok ? (ConnectorStatus.Connected, null) : (ConnectorStatus.Error, result.Code);
            audit.Record("int.directory.tested", "int.directory", row.Id.ToString(), after: new { result.Ok, result.Code });
        }, ct);
        return result;
    }

    public async Task<DirRunDto> RunAsync(Guid id, bool dryRun, CancellationToken ct)
    {
        access.RequireDirectories();
        var r = await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("directory_not_found");
        if (!Available(r.Kind)) throw new ConflictException("unavailable_in_deployment");
        return ToDto(await sync.RunAsync(r.Id, dryRun, "manual", access.MeOrNull, ct));
    }

    public async Task<IReadOnlyList<DirRunDto>> RunsAsync(Guid id, CancellationToken ct)
    {
        access.RequireDirectories();
        if (!await db.Directories.AnyAsync(d => d.Id == id, ct)) throw new NotFoundException("directory_not_found");
        return (await db.DirectoryRuns.AsNoTracking().Where(x => x.ConnectorId == id).OrderByDescending(x => x.StartedAt).Take(100).ToListAsync(ct)).Select(ToDto).ToList();
    }

    /// <summary>
    /// Privilege-escalation guard (§9 M20-US-15): a rule may grant only roles whose permissions the configuring admin already holds, unless the
    /// admin holds <c>roles.manage</c> (the same rule M01 applies to role assignment). Role grants are read from the seed templates; a tenant
    /// role that isn't a template needs <c>roles.manage</c>.
    /// </summary>
    /// <summary>A group → EPMS group rule may only name a new group or one this connector created (security review): never take over a group.</summary>
    private async Task CheckGroupsOwnedAsync(Guid? connectorId, DirectoryRulesDto rules, CancellationToken ct)
    {
        if (rules.GroupGroups.Count == 0) return;
        var groups = await orgDirectory.GroupsAsync(ct);
        var owned = connectorId is { } id ? await db.DirectoryGroups.AsNoTracking().Where(g => g.ConnectorId == id).Select(g => g.EpmsGroupId).ToListAsync(ct) : [];
        var taken = rules.GroupGroups.Select(r => r.GroupName.Trim())
            .Where(n => groups.FirstOrDefault(g => g.NameEn.Equals(n, StringComparison.OrdinalIgnoreCase)) is { } g && !owned.Contains(g.Id)).ToList();
        if (taken.Count > 0) throw new EpmsProblemException(422, "group_not_owned", new Dictionary<string, string[]> { ["rules.groupGroups"] = [.. taken] });
    }

    private async Task CheckGrantableAsync(DirectoryRulesDto rules, CancellationToken ct)
    {
        var keys = new DirectoryRules(rules.GroupRoles, rules.GroupGroups, rules.DefaultRoleKey, rules.DeactivateOnRemoval, rules.ScopeFilter).RoleKeys.ToList();
        if (keys.Count == 0) return;
        var tenantRoles = (await users.ListRolesAsync(ct)).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!tenantRoles.Contains(key) && !templates.Templates.ContainsKey(key))
                throw new EpmsProblemException(422, "role_unknown", new Dictionary<string, string[]> { ["rules"] = [key] });
            if (permissions.Has(IamPermissions.RolesManage)) continue;
            var grants = templates.Templates.GetValueOrDefault(key);
            if (grants is null || grants.Any(g => !permissions.HasAnyScope(g.Key, Scope.All, g.Value)))
                throw new EpmsProblemException(422, "role_not_grantable", new Dictionary<string, string[]> { ["rules"] = [key] });
        }
    }

    private async Task<JsonObject> ValidateConfigAsync(string kind, JsonObject input, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var output = new JsonObject();
        foreach (var (name, type, required) in DirectorySpec.Config[kind])
        {
            var node = input.FirstOrDefault(kv => kv.Key == name).Value;
            var text = node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : node?.ToJsonString();
            if (string.IsNullOrEmpty(text)) { if (required) errors[$"config.{name}"] = ["required"]; continue; }
            switch (type)
            {
                case "int" when int.TryParse(text, out var i) && i is > 0 and < 65536: output[name] = i; break;
                case "bool" when bool.TryParse(text, out var b): output[name] = b; break;
                case "int" or "bool": errors[$"config.{name}"] = ["invalid"]; break;
                case "url":
                    if (await outbound.CheckUrlAsync(text, ct) is { } code) errors[$"config.{name}"] = [code]; else output[name] = text.TrimEnd('/');
                    break;
                case "host":
                    if (!ConnectorSpec.HostName().IsMatch(text) && !System.Net.IPAddress.TryParse(text, out _)) errors[$"config.{name}"] = ["host_invalid"];
                    else if (await outbound.CheckUrlAsync($"https://{text}/", ct) is { } hc) errors[$"config.{name}"] = [hc];
                    else output[name] = text;
                    break;
                default:
                    if (text.Length > 1000) errors[$"config.{name}"] = ["too_long"]; else output[name] = text;
                    break;
            }
        }
        return output;
    }

    private bool Available(string kind) => !(options.Value.AirGapped && connectors.FirstOrDefault(c => c.Kind == kind)?.Cloud != false);

    private static object Snapshot(DirectoryConnectorRow r) => new
    {
        r.Kind, r.Name, config = JsonCfg.Parse(r.Config), r.SecretsSet, mapping = JsonCfg.Parse(r.Mapping), rules = JsonCfg.Parse(r.Rules),
        schedule = JsonCfg.Parse(r.Schedule), r.Federation,
    };

    internal static DirectoryRulesDto ReadRules(string json) =>
        JsonSerializer.Deserialize<DirectoryRulesDto>(json, JsonCfg.Web) is { } r
            ? r with { GroupRoles = r.GroupRoles ?? [], GroupGroups = r.GroupGroups ?? [] }
            : new DirectoryRulesDto([], [], null, false, null);

    internal static DirectorySchedule ReadSchedule(string json) =>
        JsonSerializer.Deserialize<DirectoryScheduleDto>(json, JsonCfg.Web) is { } s ? new DirectorySchedule(s.Mode ?? "manual", s.At) : DirectorySchedule.Manual;

    private async Task<DirectoryDto> ToDtoAsync(DirectoryConnectorRow r, CancellationToken ct)
    {
        var last = await db.DirectoryRuns.AsNoTracking().Where(x => x.ConnectorId == r.Id).OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(ct);
        var sch = ReadSchedule(r.Schedule);
        return new DirectoryDto(r.Id, r.Kind, r.Name, r.Status, JsonCfg.Parse(r.Config), r.SecretsSet,
            JsonSerializer.Deserialize<Dictionary<string, string>>(r.Mapping) ?? [], ReadRules(r.Rules), new DirectoryScheduleDto(sch.Mode, sch.At), r.Federation,
            r.LastSyncAt, r.LastError, last is null ? null : ToDto(last));
    }

    internal static DirRunDto ToDto(DirectoryRun r) =>
        new(r.Id, r.Trigger, r.DryRun, r.StartedAt, r.FinishedAt, r.Status, r.Created, r.Updated, r.Deactivated, r.Errors);
}

/// <summary>
/// The sync engine shared by dry run and sync: read (delta from the stored cursor where the connector supports it), plan against the
/// members seen last time, then — only for a real sync — provision through M01 (roles from the rules), keep EPMS groups in step through M02,
/// deactivate removed users when the switch is on, save the members and cursor, and publish Int.DirectorySyncCompleted once.
/// </summary>
internal sealed class DirectorySync(IntDbContext db, IUnitOfWork uow, IClock clock, SecretBox secrets, IEnumerable<IDirectoryConnector> connectors,
    IUserProvisioning provisioning, IUserDirectory users, IOrgDirectory org, IOrgDirectoryWriter orgWriter, IOutbox outbox, IAuditWriter audit,
    ILogger<DirectorySync> logger)
{
    public async Task<DirectoryConnection> ConnectionAsync(DirectoryConnectorRow r, CancellationToken ct)
    {
        var config = new Dictionary<string, string?>(JsonCfg.Flat(JsonCfg.Parse(r.Config)));
        var rules = DirectoryService.ReadRules(r.Rules);
        config[HttpDirectoryConnector.RuleGroupsKey] = string.Join(',', rules.GroupRoles.Select(g => g.Group).Concat(rules.GroupGroups.Select(g => g.Group)).Distinct());
        return new DirectoryConnection(config, await secrets.OpenAsync(r.SecretEnc, ct), JsonSerializer.Deserialize<Dictionary<string, string>>(r.Mapping) ?? []);
    }

    /// <summary>A safe error code for a read failure (never the exception text of unknown errors).</summary>
    internal static string? SafeCode(Exception e) => e switch
    {
        DirectoryException d => d.Code,
        OutboundBlockedException o => o.Code,
        HttpRequestException => "connection_failed",
        TaskCanceledException => "timeout",
        System.Net.Sockets.SocketException => "connection_failed",
        JsonException => "response_invalid",
        _ => null,
    };

    public async Task<DirectoryRun> RunAsync(Guid connectorId, bool dryRun, string trigger, Guid? by, CancellationToken ct)
    {
        var row = await db.Directories.AsNoTracking().FirstAsync(d => d.Id == connectorId, ct);
        var connector = connectors.First(c => c.Kind == row.Kind);
        var run = new DirectoryRun { Id = Guid.CreateVersion7(), ConnectorId = row.Id, Trigger = trigger, DryRun = dryRun, StartedAt = clock.UtcNow, Status = HrRunStatus.Running, StartedBy = by };
        await uow.ExecuteAsync(_ => { db.DirectoryRuns.Add(run); return Task.CompletedTask; }, ct);

        var rulesDto = DirectoryService.ReadRules(row.Rules);
        var rules = new DirectoryRules(rulesDto.GroupRoles, rulesDto.GroupGroups, rulesDto.DefaultRoleKey, rulesDto.DeactivateOnRemoval, rulesDto.ScopeFilter);
        List<DirectoryUser> read;
        HashSet<string> removedIds;
        string? delta;
        bool fullRead;
        try
        {
            var conn = await ConnectionAsync(row, ct);
            var cursor = connector.Capabilities.Delta ? row.DeltaCursor : null;
            fullRead = cursor is null;
            (read, removedIds, delta) = await ReadAllAsync(connector, conn, cursor, ct);
            var groups = rules.Groups.Any() || DirectorySpec.ScopeGroupKey(row.Kind) is not null ? await connector.ReadGroupsAsync(conn, ct) : [];
            read = AttachGroups(read, groups);
            if (!fullRead && DirectorySpec.ScopeGroupKey(row.Kind) is { } key && conn.Config.GetValueOrDefault(key) is { Length: > 0 } scopeId
                && groups.FirstOrDefault(g => g.ExternalId == scopeId) is { } scopeGroup)
            {
                // Delta reads only list changed users: someone taken out of the scope group shows up here.
                var inScope = scopeGroup.MemberExternalIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var m in await db.DirectoryMembers.AsNoTracking().Where(m => m.ConnectorId == row.Id && m.InScope).Select(m => m.ExternalId).ToListAsync(ct))
                    if (!inScope.Contains(m)) removedIds.Add(m);
            }
        }
        catch (Exception e) when (SafeCode(e) is { } code)
        {
            logger.LogWarning("Directory {Connector} read failed: {Code}", row.Id, code);
            return await FinishAsync(run.Id, HrRunStatus.Failed, 0, 0, 0, 1, new { error = code }, connectorError: code, ct: ct);
        }

        var known = (await db.DirectoryMembers.AsNoTracking().Where(m => m.ConnectorId == row.Id).ToListAsync(ct))
            .Select(m => new KnownMember(m.ExternalId, m.UserId, m.Email, m.Hash, m.InScope)).ToList();
        var knownEmails = known.Select(k => k.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in read.Where(u => !knownEmails.Contains(u.Email)))
            if ((await users.FindAsync(u.Email, 3, ct)).Any(x => x.Email.Equals(u.Email, StringComparison.OrdinalIgnoreCase))) existing.Add(u.Email);
        var plan = DirectoryPlanner.Plan(known, read, removedIds, fullRead, rules, existing.Contains);
        var toDeactivate = rules.DeactivateOnRemoval ? plan.Removed.Where(r => r.UserId is not null).ToList() : [];

        if (dryRun)
            return await FinishAsync(run.Id, HrRunStatus.Success, plan.Creates, plan.Updates, toDeactivate.Count, 0, new
            {
                samples = plan.Users.Where(u => u.Action != "unchanged").Take(20).Select(u => new { u.User.Email, u.Action, roles = u.RoleKeys }),
                removed = plan.Removed.Take(20).Select(r => r.Email),
            }, ct: ct);

        int created = 0, updated = 0, deactivated = 0, errors = 0;
        var errorSamples = new List<object>();
        var userIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var k in known.Where(k => k.UserId is not null)) userIds[k.ExternalId] = k.UserId!.Value;
        foreach (var p in plan.Users)
        {
            try
            {
                Guid? userId = userIds.TryGetValue(p.User.ExternalId, out var uid) ? uid : null;
                if (p.Action != "unchanged")
                {
                    var unit = p.User.OrgUnitCode is { } code ? await org.GetUnitAsync(code, ct) : null;
                    var type = p.User.EmploymentType?.ToLowerInvariant();
                    var roles = p.Action == "create" && rules.DefaultRoleKey is { Length: > 0 } d ? p.RoleKeys.Append(d).Distinct().ToList() : p.RoleKeys;
                    var person = new ProvisionedUser(p.User.Email, p.User.NameEn, p.User.NameAr, p.User.EmployeeNo, unit?.Code, unit?.NameEn, unit?.NameAr,
                        p.User.ManagerEmail, p.User.JobTitleEn, null,
                        type is not null && UserEmploymentTypes.All.Contains(type) ? type : UserEmploymentTypes.Of(UserEmployment.Employee), "sso");
                    var result = await uow.ExecuteAsync(async c =>
                    {
                        // New people get the baseline role first (no default role set), then the roles their groups grant (additive).
                        var r = await provisioning.UpsertAsync(roles.Count > 0 && p.Action == "create" && rules.DefaultRoleKey is not { Length: > 0 } ? person : person with { RoleKeys = roles.Count > 0 ? roles : null }, c);
                        if (roles.Count > 0 && p.Action == "create" && rules.DefaultRoleKey is not { Length: > 0 })
                        {
                            await uow.FlushAsync(c);
                            await provisioning.UpsertAsync(person with { RoleKeys = roles }, c);
                        }
                        return r;
                    }, ct);
                    userId = result.UserId;
                    if (result.Created) created++; else updated++;
                }
                await SaveMemberAsync(row.Id, p.User.ExternalId, userId, p.User.Email, p.Hash, true, ct);
                if (userId is { } id) userIds[p.User.ExternalId] = id;
            }
            catch (EpmsProblemException e)
            {
                errors++;
                if (errorSamples.Count < 50) errorSamples.Add(new { p.User.Email, code = e.Code });
            }
        }
        foreach (var r in plan.Removed)
        {
            try
            {
                if (rules.DeactivateOnRemoval && r.UserId is { } id && (await users.GetAsync(id, ct))?.Status != "deactivated")
                {
                    await uow.ExecuteAsync(c => provisioning.DeactivateAsync(id, "directory_removed", c), ct);
                    deactivated++;
                }
                await SaveMemberAsync(row.Id, r.ExternalId, r.UserId, r.Email, r.Hash, false, ct);
            }
            catch (EpmsProblemException e)
            {
                errors++;
                if (errorSamples.Count < 50) errorSamples.Add(new { r.Email, code = e.Code });
            }
        }
        foreach (var gr in rules.GroupGroups)
        {
            try
            {
                var members = read.Where(u => u.Active && u.Groups.Any(g => DirectoryRules.GroupMatches(gr.Group, g)) && userIds.ContainsKey(u.ExternalId))
                    .Select(u => userIds[u.ExternalId]).Distinct().ToList();
                await uow.ExecuteAsync(async c =>
                {
                    // Only groups this connector created (security review): a name owned by any other EPMS group is an error, never a takeover.
                    var name = gr.GroupName.Trim();
                    var owner = await db.DirectoryGroups.FirstOrDefaultAsync(o => o.ConnectorId == row.Id && o.GroupName == name.ToLowerInvariant(), c);
                    var existing = (await org.GroupsAsync(c)).FirstOrDefault(x => x.NameEn.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null && existing.Id != owner?.EpmsGroupId) throw new EpmsProblemException(422, "group_not_owned");
                    var g = await orgWriter.UpsertGroupAsync(new NamedUpsert(name, name, "import"), c);
                    // Judge the upsert's own result too (its name matching may differ from the check above): a new owner must have created the
                    // group, an existing owner must have landed on its own group. Anything else is someone else's group: refuse, roll back.
                    if (owner is null ? !g.Created : g.Id != owner.EpmsGroupId) throw new EpmsProblemException(422, "group_not_owned");
                    if (owner is null) db.DirectoryGroups.Add(new DirectoryGroupOwner { ConnectorId = row.Id, GroupName = name.ToLowerInvariant(), EpmsGroupId = g.Id, CreatedAt = clock.UtcNow });
                    await orgWriter.SetGroupMembersAsync(g.Id, members, c);
                }, ct);
            }
            catch (EpmsProblemException e)
            {
                errors++;
                if (errorSamples.Count < 50) errorSamples.Add(new { group = gr.GroupName, code = e.Code });
            }
        }

        var status = errors == 0 ? HrRunStatus.Success : created + updated + deactivated > 0 ? HrRunStatus.Partial : HrRunStatus.Failed;
        return await FinishAsync(run.Id, status, created, updated, deactivated, errors, new { errors = errorSamples }, delta: delta ?? row.DeltaCursor, real: true,
            kind: row.Kind, ct: ct);
    }

    private static List<DirectoryUser> AttachGroups(List<DirectoryUser> users, IReadOnlyList<DirectoryGroup> groups)
    {
        if (groups.Count == 0) return users;
        return users.Select(u =>
        {
            var dn = u.Raw.GetValueOrDefault("dn");
            var extra = groups.Where(g => g.MemberExternalIds.Any(m => m.Equals(u.ExternalId, StringComparison.OrdinalIgnoreCase)
                                                                      || dn is not null && m.Equals(dn, StringComparison.OrdinalIgnoreCase)
                                                                      || m.Equals(u.Email, StringComparison.OrdinalIgnoreCase)))
                .SelectMany(g => new[] { g.ExternalId, g.Name }).ToList();
            return extra.Count == 0 ? u : u with { Groups = u.Groups.Concat(extra).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        }).ToList();
    }

    private static async Task<(List<DirectoryUser>, HashSet<string>, string?)> ReadAllAsync(IDirectoryConnector connector, DirectoryConnection conn, string? cursor,
        CancellationToken ct)
    {
        var users = new Dictionary<string, DirectoryUser>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        string? delta = null;
        for (var page = 0; page < 10_000; page++)
        {
            var p = await connector.ReadUsersAsync(conn, cursor, ct);
            foreach (var u in p.Users) { users[u.ExternalId] = u; removed.Remove(u.ExternalId); }
            foreach (var r in p.Removed) { removed.Add(r); users.Remove(r); }
            delta = p.DeltaCursor ?? delta;
            if (p.NextCursor is null || p.NextCursor == cursor) break;
            cursor = p.NextCursor;
        }
        return ([.. users.Values], removed, delta);
    }

    private async Task SaveMemberAsync(Guid connectorId, string externalId, Guid? userId, string email, byte[] hash, bool inScope, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var m = await db.DirectoryMembers.FirstOrDefaultAsync(x => x.ConnectorId == connectorId && x.ExternalId == externalId, c);
            if (m is null) db.DirectoryMembers.Add(m = new DirectoryMember { ConnectorId = connectorId, ExternalId = externalId });
            (m.UserId, m.Email, m.Hash, m.InScope, m.UpdatedAt) = (userId ?? m.UserId, email, hash, inScope, clock.UtcNow);
        }, ct);

    private async Task<DirectoryRun> FinishAsync(Guid runId, string status, int created, int updated, int deactivated, int errors, object details,
        string? connectorError = null, string? delta = null, bool real = false, string? kind = null, CancellationToken ct = default) =>
        await uow.ExecuteAsync(async c =>
        {
            var run = await db.DirectoryRuns.FirstAsync(r => r.Id == runId, c);
            (run.Status, run.Created, run.Updated, run.Deactivated, run.Errors, run.Details, run.FinishedAt) =
                (status, created, updated, deactivated, errors, JsonSerializer.Serialize(details, JsonCfg.Web), clock.UtcNow);
            var row = await db.Directories.FirstAsync(d => d.Id == run.ConnectorId, c);
            if (connectorError is not null) (row.Status, row.LastError) = (ConnectorStatus.Error, connectorError);
            else if (status != HrRunStatus.Failed) (row.Status, row.LastError) = (ConnectorStatus.Connected, null);
            if (real)
            {
                (row.LastSyncAt, row.DeltaCursor) = (clock.UtcNow, delta);
                outbox.Publish(new DirectorySyncCompleted(row.Id, kind!, created, updated, deactivated, errors));
                audit.Record("int.directory.synced", "int.directory", row.Id.ToString(), after: new { run.Trigger, created, updated, deactivated, errors });
            }
            return run;
        }, ct);
}

/// <summary>Every 15 minutes: runs each directory whose schedule (manual / hourly / daily at HH:mm tenant time) is due.</summary>
internal sealed class DirectoryScheduleJob(IntDbContext db, IClock clock, ITenantContext tenant, DirectorySync sync, IOptions<IntOptions> options,
    IEnumerable<IDirectoryConnector> connectors, ILogger<DirectoryScheduleJob> logger) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tenant.Tenant?.TimeZone ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
        var now = TimeZoneInfo.ConvertTime(clock.UtcNow, tz).DateTime;
        foreach (var r in await db.Directories.AsNoTracking().Where(d => d.Status != ConnectorStatus.Disabled).ToListAsync(ct))
        {
            if (options.Value.AirGapped && connectors.First(c => c.Kind == r.Kind).Cloud) continue;
            var last = r.LastSyncAt is { } l ? TimeZoneInfo.ConvertTime(l, tz).DateTime : (DateTime?)null;
            if (!DirectoryService.ReadSchedule(r.Schedule).IsDue(last, now)) continue;
            var run = await sync.RunAsync(r.Id, false, "schedule", null, ct);
            logger.LogInformation("Scheduled directory sync {Connector}: {Status}", r.Id, run.Status);
        }
    }
}
