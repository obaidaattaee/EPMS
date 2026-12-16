using System.Text.Json.Nodes;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Iam.Application;

/// <summary>Org data cached on user rows, kept current by M02 (IUserOrgCache).</summary>
internal sealed class UserOrgCache(IamDbContext db, IUnitOfWork uow) : IUserOrgCache
{
    public Task RefreshUnitAsync(OrgUnitRef unit, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var users = await db.Users.Where(u => u.OrgUnitCode == unit.Code).ToListAsync(c);
        foreach (var u in users.Where(u => u.OrgUnitId != unit.Id || u.OrgUnitEn != unit.NameEn || u.OrgUnitAr != unit.NameAr))
            u.SetOrgUnit(unit.Id, unit.Code, unit.NameEn, unit.NameAr);
    }, ct);

    public Task AssignLocationsWhereMissingAsync(IReadOnlyList<(Guid LocationId, int Weight)> locations, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var total = locations.Sum(l => l.Weight);
        if (total <= 0) return;
        foreach (var u in await db.Users.Where(u => u.LocationId == null).OrderBy(u => u.Id).ToListAsync(c))
        {
            var pick = (int)(BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(u.Id.ToByteArray()), 0) % (uint)total);
            foreach (var (id, w) in locations) { if (pick < w) { u.SetLocation(id); break; } pick -= w; }
        }
    }, ct);
}

/// <summary>Read access to people for every module (docs/14 IUserDirectory).</summary>
internal sealed class UserDirectory(IamDbContext db) : IUserDirectory
{
    private static readonly string[] Palette = ["#1E3A8A", "#0F766E", "#7C3AED", "#B45309", "#BE185D", "#0369A1", "#15803D", "#9333EA"];

    public async Task<UserSummary?> GetAsync(Guid userId, CancellationToken ct) =>
        (await GetManyAsync([userId], ct)).FirstOrDefault();

    public async Task<IReadOnlyList<UserSummary>> GetManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0) return [];
        var ids = userIds.Distinct().ToList();
        return (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToListAsync(ct)).Select(ToSummary).ToList();
    }

    public async Task<IReadOnlyList<UserSummary>> FindAsync(string query, int limit, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active);
        if (!string.IsNullOrWhiteSpace(query))
        {
            // Names match anywhere; an email only from its start (every address shares the tenant domain, so "%nou%" would match everyone).
            var term = query.Trim().Replace("\\", "\\\\").Replace("%", @"\%").Replace("_", @"\_");
            var like = $"%{term}%";
            var prefix = $"{term}%";
            q = q.Where(u => EF.Functions.ILike(u.NameEn, like) || EF.Functions.ILike(u.NameAr ?? "", like) || EF.Functions.ILike(u.Email, prefix))
                .OrderBy(u => EF.Functions.ILike(u.NameEn, prefix) || EF.Functions.ILike(u.NameAr ?? "", prefix) ? 0 : 1).ThenBy(u => u.NameEn);
        }
        else q = q.OrderBy(u => u.NameEn);
        return (await q.Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct)).Select(ToSummary).ToList();
    }

    public async Task<UserSummary?> GetManagerAsync(Guid userId, CancellationToken ct)
    {
        var mid = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.ManagerId).FirstOrDefaultAsync(ct);
        return mid is { } m ? await GetAsync(m, ct) : null;
    }

    public async Task<IReadOnlyList<Guid>> ReportsOfAsync(Guid managerId, CancellationToken ct)
    {
        // Recursive walk of the manager chain in SQL; the cycle guard caps depth at 20 levels.
        var rows = await db.Database.SqlQueryRaw<Guid>("""
            WITH RECURSIVE r(id, depth) AS (
              SELECT id, 1 FROM iam."user" WHERE manager_id = @m
              UNION
              SELECT u.id, r.depth + 1 FROM iam."user" u JOIN r ON u.manager_id = r.id WHERE r.depth < 20)
            SELECT DISTINCT id AS "Value" FROM r
            """, new NpgsqlParameter("m", managerId)).ToListAsync(ct);
        return rows.Where(id => id != managerId).ToList();
    }

    public async Task<IReadOnlyList<UserSummary>> ListByPermissionAsync(string permission, CancellationToken ct)
    {
        var roleIds = db.RolePermissions.Where(p => p.PermissionKey == permission).Select(p => p.RoleId);
        var users = await db.Users.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active && db.UserRoles.Any(ur => ur.UserId == u.Id && roleIds.Contains(ur.RoleId)))
            .OrderBy(u => u.NameEn).ToListAsync(ct);
        return users.Select(ToSummary).ToList();
    }

    public async Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken ct) =>
        await db.Roles.AsNoTracking().OrderBy(r => r.SortOrder).ThenBy(r => r.NameEn).Select(r => new RoleSummary(r.Id, r.Key, r.NameEn, r.NameAr)).ToListAsync(ct);

    public async Task<IReadOnlyList<UserSummary>> ListByRoleAsync(Guid roleId, CancellationToken ct) =>
        (await db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active && db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == roleId))
            .OrderBy(u => u.NameEn).ToListAsync(ct)).Select(ToSummary).ToList();

    public async Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> ScopesByPermissionAsync(string permission, CancellationToken ct)
    {
        var rows = await (from ur in db.UserRoles
                          join p in db.RolePermissions on ur.RoleId equals p.RoleId
                          join u in db.Users on ur.UserId equals u.Id
                          where p.PermissionKey == permission && u.Status == UserStatus.Active
                          select new { ur.UserId, p.Scope }).AsNoTracking().ToListAsync(ct);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(r => r.Scope).ToHashSet());
    }

    public async Task<IReadOnlyList<PersonFacts>> PeopleAsync(IReadOnlyCollection<Guid>? userIds, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active);
        var roles = db.UserRoles.AsNoTracking().Where(ur => db.Users.Any(u => u.Id == ur.UserId && u.Status == UserStatus.Active));
        if (userIds is not null)
        {
            var ids = userIds.Distinct().ToList();
            q = q.Where(u => ids.Contains(u.Id));
            roles = roles.Where(ur => ids.Contains(ur.UserId));
        }
        var people = await q.Select(u => new { u.Id, u.OrgUnitCode, u.JobTitleEn, u.LocationId, u.EmploymentType }).ToListAsync(ct);
        var byUser = (await roles.Select(ur => new { ur.UserId, ur.RoleId }).ToListAsync(ct))
            .GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(r => r.RoleId).ToList());
        return people.Select(p => new PersonFacts(p.Id, p.OrgUnitCode, p.JobTitleEn, p.LocationId, p.EmploymentType,
            byUser.TryGetValue(p.Id, out var r) ? r : [])).ToList();
    }

    public async Task<IReadOnlyList<UserSummary>> ListByOrgUnitAsync(string orgUnitCode, CancellationToken ct) =>
        (await db.Users.AsNoTracking().Where(u => u.OrgUnitCode == orgUnitCode && u.Status == UserStatus.Active)
            .OrderBy(u => u.NameEn).ToListAsync(ct)).Select(ToSummary).ToList();

    public async Task<OrgPeopleCounts> CountsAsync(CancellationToken ct)
    {
        var active = db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active);
        var units = await active.Where(u => u.OrgUnitCode != null).GroupBy(u => u.OrgUnitCode!).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var locations = await active.Where(u => u.LocationId != null).GroupBy(u => u.LocationId!.Value).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var titles = await active.Where(u => u.JobTitleEn != null).GroupBy(u => u.JobTitleEn!).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        return new OrgPeopleCounts(await active.CountAsync(ct), units.ToDictionary(x => x.Key, x => x.N), locations.ToDictionary(x => x.Key, x => x.N),
            titles.ToDictionary(x => x.Key, x => x.N, StringComparer.OrdinalIgnoreCase));
    }

    public async Task<IReadOnlyList<Guid>> MatchAsync(UserFilter f, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active);
        if (f.OrgUnitCodes is { Count: > 0 } units) q = q.Where(u => u.OrgUnitCode != null && units.Contains(u.OrgUnitCode));
        if (f.LocationIds is { Count: > 0 } locs) q = q.Where(u => u.LocationId != null && locs.Contains(u.LocationId.Value));
        if (f.JobTitlesEn is { Count: > 0 } titles)
        {
            var lower = titles.Select(t => t.ToLower()).ToList();
            q = q.Where(u => u.JobTitleEn != null && lower.Contains(u.JobTitleEn.ToLower()));
        }
        if (f.EmploymentTypes is { Count: > 0 } kinds) q = q.Where(u => kinds.Contains(u.EmploymentType));
        return await q.Select(u => u.Id).ToListAsync(ct);
    }

    internal static UserSummary ToSummary(User u) => new(u.Id, u.NameEn, u.NameAr, u.Email, u.OrgUnitCode, u.OrgUnitEn, u.OrgUnitAr,
        u.JobTitleEn, u.JobTitleAr, u.ManagerId, u.Status, u.IsExternal, Initials(u.NameEn), Palette[Math.Abs(u.Id.GetHashCode()) % Palette.Length],
        u.PreferredLanguage);

    internal static string Initials(string name)
    {
        var parts = name.Replace("Dr. ", "").Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries).Where(p => p != "Al").ToArray();
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant(),
        };
    }
}

/// <summary>Write side for SCIM / HR / directory sync and the users importer. Idempotent by email.</summary>
internal sealed class UserProvisioning(IamDbContext db, IAuditWriter audit, IOutbox outbox, IClock clock, TemplateData templates,
    IamCache cache, SessionService sessions, IIdentityAdmin identity, ITenantContext tenant) : IUserProvisioning
{
    public async Task SendInvitationAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct) ?? throw new Epms.Kernel.Api.NotFoundException();
        if (user.Status != UserStatus.Invited || user.AuthSource != AuthSource.Local) return;
        await identity.InviteAsync(await Invitations.BuildAsync(db, user, tenant, ct), ct);
        audit.Record("iam.user.invitation_sent", "iam.user", user.Id.ToString(), after: new { source = "operator" });
    }

    /// <summary>Must run inside the caller's unit of work (importer chunk or sync batch).</summary>
    public async Task<ProvisionResult> UpsertAsync(ProvisionedUser p, CancellationToken ct)
    {
        var email = p.Email.Trim();
        var user = await db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Email.ToLower() == email.ToLower(), ct);
        var now = clock.UtcNow;
        var created = user is null;
        var changed = false;
        if (user is null)
        {
            user = User.Create(email, p.NameEn, p.NameAr, p.Source, p.Source == AuthSource.Local ? UserStatus.Invited : UserStatus.Active,
                p.EmploymentType, now);
            db.Users.Add(user);
            changed = true;
        }
        else changed |= user.UpdateProfile(email, p.NameEn, p.NameAr, now);

        if (p.OrgUnitCode is not null && (p.OrgUnitCode != user.OrgUnitCode || p.OrgUnitEn is not null && p.OrgUnitEn != user.OrgUnitEn))
        {
            user.SetOrgUnit(user.OrgUnitId, p.OrgUnitCode, p.OrgUnitEn ?? user.OrgUnitEn ?? p.OrgUnitCode, p.OrgUnitAr ?? user.OrgUnitAr);
            changed = true;
        }
        if (p.JobTitleEn != user.JobTitleEn || p.JobTitleAr != user.JobTitleAr) { user.SetJobTitle(p.JobTitleEn, p.JobTitleAr); changed = true; }
        if (p.ManagerEmail is { Length: > 0 } me)
        {
            var mid = await db.Users.Where(u => u.Email.ToLower() == me.Trim().ToLower()).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct)
                      ?? db.Users.Local.FirstOrDefault(u => u.Email.Equals(me.Trim(), StringComparison.OrdinalIgnoreCase))?.Id;
            if (mid is not null && mid != user.ManagerId) { user.SetManager(mid); changed = true; }
        }

        var roleKeys = p.RoleKeys is { Count: > 0 } ? p.RoleKeys
            : created ? [p.EmploymentType == EmploymentTypes.External ? templates.ExternalTemplate : templates.BaselineTemplate] : null;
        if (roleKeys is not null)
        {
            var roles = await db.Roles.Where(r => roleKeys.Contains(r.Key) || (r.TemplateKey != null && roleKeys.Contains(r.TemplateKey)))
                .Select(r => r.Id).ToListAsync(ct);
            var add = roles.Where(r => user.Roles.All(x => x.RoleId != r)).ToList();
            foreach (var rid in add)
                user.Roles.Add(new UserRole { UserId = user.Id, RoleId = rid, GrantedAt = now, GrantedBy = "system:" + p.Source, Source = p.Source });
            if (add.Count > 0) { changed = true; outbox.Publish(new RolesChanged([user.Id], add)); }
        }

        if (!changed) return new ProvisionResult(user.Id, false, false);
        if (!created) user.Touch(now);
        audit.Record(created ? "iam.user.provisioned" : "iam.user.updated", "iam.user", user.Id.ToString(),
            after: new { user.Status, user.OrgUnitCode, user.EmploymentType, source = p.Source });
        if (created) outbox.Publish(new UserProvisioned(user.Id, p.Source)); else outbox.Publish(new UserUpdated(user.Id, ["profile"]));
        return new ProvisionResult(user.Id, created, true);
    }

    public async Task DeactivateAsync(Guid userId, string reason, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) ?? throw new Epms.Kernel.Api.NotFoundException();
        if (user.Status == UserStatus.Deactivated) return;
        user.Deactivate(clock.UtcNow);
        audit.Record("iam.user.deactivated", "iam.user", user.Id.ToString(), after: new { user.Status, reason });
        outbox.Publish(new UserDeactivated(user.Id, user.Status, reason));
        await sessions.RevokeAllForUserAsync(user.Id, "account_deactivated", ct);
        await cache.BumpAsync(ct);
    }

    public async Task ReactivateAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) ?? throw new Epms.Kernel.Api.NotFoundException();
        if (user.Status == UserStatus.Active) return;
        user.Activate(clock.UtcNow);
        audit.Record("iam.user.reactivated", "iam.user", user.Id.ToString(), after: new { user.Status });
        outbox.Publish(new UserReactivated(user.Id));
        await cache.BumpAsync(ct);
    }
}

/// <summary>SoD checks (BR-02, BR-09). Every decision is audited so auditors can see what was allowed and why.</summary>
internal sealed class SeparationOfDuties(IamDbContext db, IAuditWriter audit, IUnitOfWork uow) : ISeparationOfDuties
{
    public async Task<bool> PolicyEnabledAsync(CancellationToken ct) =>
        await db.SodPolicies.AsNoTracking().Select(p => (bool?)p.BlockSelfApproval).FirstOrDefaultAsync(ct) ?? true;

    public async Task<SodCheck> CheckCanApproveAsync(Guid approverId, IReadOnlyCollection<Guid> versionEditors, CancellationToken ct)
    {
        var d = SodRules.CanApproveVersion(await PolicyEnabledAsync(ct), approverId, versionEditors);
        await RecordAsync("version", approverId, d, ct);
        return new SodCheck(d.Allowed, d.Reason);
    }

    public async Task<SodCheck> CheckCanApproveExceptionAsync(Guid approverId, Guid requesterId, bool otherApproverInChain, CancellationToken ct)
    {
        var manager = await db.Users.AsNoTracking().Where(u => u.Id == requesterId).Select(u => u.ManagerId).FirstOrDefaultAsync(ct);
        var d = SodRules.CanApproveException(await PolicyEnabledAsync(ct), approverId, requesterId, manager, otherApproverInChain);
        await RecordAsync("exception", approverId, d, ct);
        return new SodCheck(d.Allowed, d.Reason);
    }

    private Task RecordAsync(string kind, Guid approver, SodDecision d, CancellationToken ct)
    {
        // Joins the caller's transaction when there is one; otherwise writes its own.
        if (uow.InTransaction)
        {
            audit.Record("iam.sod.checked", "iam.sod", kind, after: new { approver, d.Allowed, d.Reason });
            return Task.CompletedTask;
        }
        return uow.ExecuteAsync(_ =>
        {
            audit.Record("iam.sod.checked", "iam.sod", kind, after: new { approver, d.Allowed, d.Reason });
            return Task.CompletedTask;
        }, ct);
    }
}

/// <summary>
/// The scope engine (IAM-05). Scopes: all, own, own_docs, asg (assigned), team (manager chain), aud (audience),
/// view (read-only, treated as all for reads). "cases" and "config_events" are filtered by their owning module.
/// Restricted resources need explicit audience or ownership whatever the scope (BR-11).
/// </summary>
internal sealed class ScopeEvaluator(ICurrentUser me, IUserDirectory directory) : IScopeEvaluator
{
    private IReadOnlyList<Guid>? _team;

    private Guid? Me => Guid.TryParse(me.UserId, out var id) ? id : null;
    private IReadOnlySet<string> Scopes(string permission) => me.Permissions.TryGetValue(permission, out var s) ? s : new HashSet<string>();

    private async Task<IReadOnlyList<Guid>> TeamAsync(CancellationToken ct) =>
        _team ??= Me is { } id ? await directory.ReportsOfAsync(id, ct) : [];

    public async Task<bool> CanSeeAsync(string permission, ResourceScope r, CancellationToken ct)
    {
        var scopes = Scopes(permission);
        if (scopes.Count == 0 || Me is not { } uid) return false;
        var isOwner = r.OwnerId == uid;
        var inAudience = r.AudienceUserIds?.Contains(uid) == true;
        if (r.Classification == "restricted" && !isOwner && !inAudience && r.AssigneeIds?.Contains(uid) != true) return false;
        if (scopes.Contains("all") || scopes.Contains("view")) return true;
        if ((scopes.Contains("own") || scopes.Contains("own_docs")) && (isOwner || (scopes.Contains("own") && r.SubjectUserId == uid))) return true;
        if (scopes.Contains("asg") && r.AssigneeIds?.Contains(uid) == true) return true;
        if (scopes.Contains("aud") && inAudience) return true;
        if (scopes.Contains("team"))
        {
            var team = await TeamAsync(ct);
            if (r.SubjectUserId is { } s && (s == uid || team.Contains(s))) return true;
            if (r.OwnerId is { } o && team.Contains(o)) return true;
        }
        return false;
    }

    public async Task<SqlFilter> BuildSqlFilterAsync(string permission, ScopeColumns c, CancellationToken ct)
    {
        var scopes = Scopes(permission);
        if (scopes.Count == 0 || Me is not { } uid) return new SqlFilter("FALSE", []);
        var parameters = new List<object> { new NpgsqlParameter("scope_user", uid) };
        var restricted = c.Classification is null ? null
            : $"({c.Classification} <> 'restricted'" +
              (c.Owner is null ? "" : $" OR {c.Owner} = @scope_user") +
              (c.Audience is null ? "" : $" OR @scope_user = ANY({c.Audience})") +
              (c.Assignees is null ? "" : $" OR @scope_user = ANY({c.Assignees})") + ")";
        var any = new List<string>();
        if (scopes.Contains("all") || scopes.Contains("view")) any.Add("TRUE");
        if (c.Owner is not null && (scopes.Contains("own") || scopes.Contains("own_docs"))) any.Add($"{c.Owner} = @scope_user");
        if (c.SubjectUser is not null && scopes.Contains("own")) any.Add($"{c.SubjectUser} = @scope_user");
        if (c.Assignees is not null && scopes.Contains("asg")) any.Add($"@scope_user = ANY({c.Assignees})");
        if (c.Audience is not null && scopes.Contains("aud")) any.Add($"@scope_user = ANY({c.Audience})");
        if (scopes.Contains("team"))
        {
            var team = (await TeamAsync(ct)).Append(uid).ToArray();
            parameters.Add(new NpgsqlParameter("scope_team", team));
            if (c.SubjectUser is not null) any.Add($"{c.SubjectUser} = ANY(@scope_team)");
            if (c.Owner is not null) any.Add($"{c.Owner} = ANY(@scope_team)");
        }
        var visible = any.Count == 0 ? "FALSE" : "(" + string.Join(" OR ", any) + ")";
        return new SqlFilter(restricted is null ? visible : $"{visible} AND {restricted}", parameters);
    }

    public async Task<JsonObject> BuildSearchFilterAsync(string permission, ScopeColumns c, CancellationToken ct)
    {
        var scopes = Scopes(permission);
        if (scopes.Count == 0 || Me is not { } uid) return new JsonObject { ["match_none"] = new JsonObject() };
        var u = uid.ToString();
        static JsonObject Term(string field, string value) => new() { ["term"] = new JsonObject { [field] = value } };
        static JsonObject Terms(string field, IEnumerable<string> values) => new() { ["terms"] = new JsonObject { [field] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) } };

        var should = new JsonArray();
        if (scopes.Contains("all") || scopes.Contains("view")) should.Add(new JsonObject { ["match_all"] = new JsonObject() });
        if (c.Owner is not null && (scopes.Contains("own") || scopes.Contains("own_docs"))) should.Add(Term(c.Owner, u));
        if (c.SubjectUser is not null && scopes.Contains("own")) should.Add(Term(c.SubjectUser, u));
        if (c.Assignees is not null && scopes.Contains("asg")) should.Add(Term(c.Assignees, u));
        if (c.Audience is not null && scopes.Contains("aud")) should.Add(Term(c.Audience, u));
        if (scopes.Contains("team"))
        {
            var team = (await TeamAsync(ct)).Append(uid).Select(g => g.ToString()).ToList();
            if (c.SubjectUser is not null) should.Add(Terms(c.SubjectUser, team));
            if (c.Owner is not null) should.Add(Terms(c.Owner, team));
        }
        var boolQ = new JsonObject { ["should"] = should, ["minimum_should_match"] = 1 };
        if (c.Classification is not null)
        {
            var allowRestricted = new JsonArray { new JsonObject { ["bool"] = new JsonObject { ["must_not"] = Term(c.Classification, "restricted") } } };
            if (c.Owner is not null) allowRestricted.Add(Term(c.Owner, u));
            if (c.Audience is not null) allowRestricted.Add(Term(c.Audience, u));
            if (c.Assignees is not null) allowRestricted.Add(Term(c.Assignees, u));
            boolQ["filter"] = new JsonArray { new JsonObject { ["bool"] = new JsonObject { ["should"] = allowRestricted, ["minimum_should_match"] = 1 } } };
        }
        return new JsonObject { ["bool"] = boolQ };
    }
}
